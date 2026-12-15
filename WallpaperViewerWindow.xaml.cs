using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskCat.Services;

namespace DeskCat;

public partial class WallpaperViewerWindow : Window
{
    private const double MinZoom = 0.6;
    private const double MaxZoom = 8;
    private const double SideButtonReserve = 58; // 44px button + 14px margin
    private const int ThumbnailDecodeWidth = 144;
    private const int DrawerColumns = 2;
    private const double DrawerRowHeightEstimate = 120;
    private const int MinDrawerDecodeWidth = 240;
    private const int MaxDrawerDecodeWidth = 1280;
    private const double DefaultThumbnailAspect = 16.0 / 9.0;
    private const int DrawerLoadBufferRows = 2;
    private const int MaxConcurrentThumbnailLoads = 4;

    private readonly App app;
    private readonly List<string> files = new();
    private readonly ObservableCollection<ThumbnailItem> drawerItems = new();
    private readonly ObservableCollection<DrawerRow> drawerRows = new();
    private ScrollViewer? drawerScroll;
    private readonly Dictionary<string, BitmapImage> thumbnailCache =
        new(StringComparer.OrdinalIgnoreCase);
    // Decode width that was requested for each cached thumbnail (the source may be smaller).
    private readonly Dictionary<string, int> thumbnailCacheWidths =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> thumbnailLoadWidths =
        new(StringComparer.OrdinalIgnoreCase);
    private int drawerDecodeWidth = MinDrawerDecodeWidth;
    private readonly HashSet<string> thumbnailLoadQueued =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim thumbnailLoadGate = new(MaxConcurrentThumbnailLoads);
    private readonly DispatcherTimer zoomCursorResetTimer;

    private int index = -1;
    private string currentPath = "";
    private string menuTargetPath = "";
    private double zoom = 1;
    private bool closingAnimated;
    private bool panning;
    private bool drawerOpen;
    private bool drawerAnimating;
    private bool navLeftVisible;
    private bool navRightVisible;
    private bool zoomCursorActive;
    private Point panStart;
    private Point panOrigin;
    private Cursor? zoomInCursor;
    private Cursor? zoomOutCursor;
    private Cursor? cursorBeforeZoom;
    private MemoryStream? zoomInCursorStream;
    private MemoryStream? zoomOutCursorStream;

    public WallpaperViewerWindow(App app, string initialPath)
    {
        this.app = app;
        InitializeComponent();
        currentPath = initialPath;
        menuTargetPath = initialPath;
        DrawerList.ItemsSource = drawerRows;
        zoomCursorResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        zoomCursorResetTimer.Tick += (_, _) => RestoreZoomCursor();
        EnsureZoomCursors();
        app.Starred.Changed += OnStarredChanged;
        Closed += (_, _) =>
        {
            app.Starred.Changed -= OnStarredChanged;
            zoomCursorResetTimer.Stop();
            RestoreZoomCursor();
            zoomInCursorStream?.Dispose();
            zoomOutCursorStream?.Dispose();
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        AnimateOpacity(0, 1, null);
        await LoadLibraryAsync();
        ShowCurrent();
    }

    private async Task LoadLibraryAsync()
    {
        try
        {
            WallpaperLibrary library = await app.Wallpapers.ReadLibraryAsync();
            files.Clear();
            files.AddRange(SortByNewest(library.Files));
            if (files.Count == 0)
            {
                index = -1;
                currentPath = "";
                return;
            }

            int found = files.FindIndex(path => string.Equals(path, currentPath, StringComparison.OrdinalIgnoreCase));
            if (found < 0 && !string.IsNullOrWhiteSpace(currentPath))
            {
                files.Insert(0, currentPath);
                found = 0;
            }
            index = found >= 0 ? found : 0;
            currentPath = files[index];
        }
        catch (Exception exception)
        {
            StatusText.Text = exception.Message;
            files.Clear();
            index = -1;
        }
    }

    // Newest first by last write time (Explorer's "date modified"); equal times fall back to file name.
    private static IEnumerable<string> SortByNewest(IEnumerable<string> paths)
    {
        return paths
            .Select(path => (Path: path, Time: SafeLastWriteTime(path)))
            .OrderByDescending(item => item.Time)
            .ThenBy(item => Path.GetFileName(item.Path), StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Select(item => item.Path);
    }

    private static DateTime SafeLastWriteTime(string path)
    {
        try { return File.GetLastWriteTime(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DateTime.MinValue;
        }
    }

    private void ShowCurrent()
    {
        if (index < 0 || index >= files.Count)
        {
            PreviewImage.Source = null;
            EmptyText.Visibility = Visibility.Visible;
            TitleText.Text = "当前文件夹没有可显示的图片";
            StatusText.Text = "0 / 0";
            PreviousButton.IsEnabled = false;
            NextButton.IsEnabled = false;
            ThumbnailStrip.ItemsSource = null;
            SyncDrawerItems(scrollToCurrent: false);
            RefreshStarMenu();
            return;
        }

        currentPath = files[index];
        menuTargetPath = currentPath;
        EmptyText.Visibility = Visibility.Collapsed;
        TitleText.Text = Path.GetFileName(currentPath);
        StatusText.Text = $"{index + 1} / {files.Count}";
        PreviousButton.IsEnabled = files.Count > 1;
        NextButton.IsEnabled = files.Count > 1;
        ResetView();
        try
        {
            PreviewImage.Source = LoadImage(currentPath);
        }
        catch (Exception exception)
        {
            PreviewImage.Source = null;
            EmptyText.Text = "无法读取这张图片";
            EmptyText.Visibility = Visibility.Visible;
            StatusText.Text = exception.Message;
        }
        RefreshStarMenu();
        RefreshThumbnails();
        if (drawerOpen)
        {
            SyncDrawerItems(scrollToCurrent: true);
            RequestVisibleDrawerThumbnails();
        }
    }

    private void RefreshThumbnails()
    {
        if (index < 0 || files.Count == 0)
        {
            ThumbnailStrip.ItemsSource = null;
            return;
        }

        int start = Math.Max(0, index - 4);
        int end = Math.Min(files.Count - 1, index + 4);
        var items = new List<ThumbnailItem>();
        for (int i = start; i <= end; i++)
        {
            string path = files[i];
            items.Add(new ThumbnailItem
            {
                Path = path,
                Name = Path.GetFileName(path),
                Thumbnail = GetCachedThumbnailOrLoadSync(path),
                IsSelected = i == index
            });
        }
        ThumbnailStrip.ItemsSource = items;
    }

    private void SyncDrawerItems(bool scrollToCurrent)
    {
        bool sameList = drawerItems.Count == files.Count;
        if (sameList)
        {
            for (int i = 0; i < files.Count; i++)
            {
                if (!string.Equals(drawerItems[i].Path, files[i], StringComparison.OrdinalIgnoreCase))
                {
                    sameList = false;
                    break;
                }
            }
        }

        if (!sameList)
        {
            drawerItems.Clear();
            for (int i = 0; i < files.Count; i++)
            {
                string path = files[i];
                var item = new ThumbnailItem
                {
                    Path = path,
                    Name = Path.GetFileName(path),
                    IsSelected = i == index
                };
                if (thumbnailCache.TryGetValue(path, out BitmapImage? cached))
                {
                    item.Thumbnail = cached;
                    ApplyAspect(item, cached);
                }
                drawerItems.Add(item);
            }
            RebuildDrawerRows();
        }
        else
        {
            for (int i = 0; i < drawerItems.Count; i++)
            {
                drawerItems[i].IsSelected = i == index;
            }
        }

        if (scrollToCurrent) ScrollDrawerToCurrent();
    }

    private void RebuildDrawerRows()
    {
        drawerRows.Clear();
        for (int i = 0; i < drawerItems.Count; i += DrawerColumns)
        {
            drawerRows.Add(new DrawerRow
            {
                Left = drawerItems[i],
                Right = i + 1 < drawerItems.Count ? drawerItems[i + 1] : null
            });
        }
    }

    private ScrollViewer? GetDrawerScroll()
    {
        if (drawerScroll != null) return drawerScroll;
        DrawerList.ApplyTemplate();
        drawerScroll = DrawerList.Template?.FindName("DrawerScroll", DrawerList) as ScrollViewer;
        return drawerScroll;
    }

    private void ScrollDrawerToCurrent()
    {
        if (index < 0 || index >= drawerItems.Count) return;
        int rowIndex = index / DrawerColumns;
        void Pass()
        {
            ScrollViewer? scroll = GetDrawerScroll();
            DrawerList.UpdateLayout();
            scroll?.UpdateLayout();
            if (scroll != null && drawerRows.Count > 0
                && DrawerList.ItemContainerGenerator.ContainerFromIndex(rowIndex) == null)
            {
                double rowHeight = EstimateDrawerRowHeight();
                double target = Math.Max(0, rowIndex * rowHeight - Math.Max(0, scroll.ViewportHeight) * 0.25);
                scroll.ScrollToVerticalOffset(target);
                DrawerList.UpdateLayout();
                scroll.UpdateLayout();
            }
            if (DrawerList.ItemContainerGenerator.ContainerFromIndex(rowIndex) is FrameworkElement element)
            {
                element.BringIntoView();
            }
            RequestVisibleDrawerThumbnails();
        }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            Pass();
            Dispatcher.BeginInvoke(new Action(Pass), DispatcherPriority.ContextIdle);
        }), DispatcherPriority.Loaded);
    }

    private double EstimateDrawerRowHeight()
    {
        double itemWidth = EstimateDrawerItemWidth();
        double height = itemWidth / DefaultThumbnailAspect + 10;
        return Math.Max(80, height);
    }

    private double EstimateDrawerItemWidth()
    {
        for (int i = 0; i < drawerRows.Count; i++)
        {
            if (DrawerList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement container
                && container.ActualWidth > 20)
            {
                return Math.Max(80, container.ActualWidth / DrawerColumns - 10);
            }
        }
        double drawerWidth = DrawerPanel.ActualWidth > 1 ? DrawerPanel.ActualWidth : Math.Max(240, ActualWidth * 0.5);
        return Math.Max(80, (drawerWidth - 28 - 14) / DrawerColumns - 10);
    }

    private void OnDrawerScrollChanged(object sender, ScrollChangedEventArgs args)
    {
        if (!drawerOpen) return;
        if (args.VerticalChange == 0 && args.ViewportHeightChange == 0 && args.ExtentHeightChange == 0)
        {
            return;
        }
        RequestVisibleDrawerThumbnails();
    }

    private void RequestVisibleDrawerThumbnails()
    {
        if (!drawerOpen || drawerItems.Count == 0) return;

        drawerDecodeWidth = ComputeDrawerDecodeWidth();
        GetVisibleDrawerRange(out int firstIndex, out int lastIndex);

        // Prefer current image neighborhood first when just opened / jumped.
        if (index >= 0 && index < drawerItems.Count)
        {
            QueueThumbnailLoad(drawerItems[index], drawerDecodeWidth);
            for (int radius = 1; radius <= DrawerColumns * 2; radius++)
            {
                int left = index - radius;
                int right = index + radius;
                if (left >= firstIndex && left <= lastIndex) QueueThumbnailLoad(drawerItems[left], drawerDecodeWidth);
                if (right >= firstIndex && right <= lastIndex) QueueThumbnailLoad(drawerItems[right], drawerDecodeWidth);
            }
        }

        for (int i = firstIndex; i <= lastIndex; i++)
        {
            QueueThumbnailLoad(drawerItems[i], drawerDecodeWidth);
        }
    }

    private int ComputeDrawerDecodeWidth()
    {
        double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double itemWidth = EstimateDrawerItemWidth();
        int pixels = (int)Math.Ceiling(itemWidth * dpiScale);
        return Math.Clamp(pixels, MinDrawerDecodeWidth, MaxDrawerDecodeWidth);
    }

    private void GetVisibleDrawerRange(out int firstIndex, out int lastIndex)
    {
        ScrollViewer? scroll = GetDrawerScroll();
        if (scroll == null)
        {
            firstIndex = 0;
            lastIndex = Math.Min(drawerItems.Count - 1, DrawerColumns * 8 - 1);
            return;
        }

        double offset = scroll.VerticalOffset;
        double viewport = Math.Max(1, scroll.ViewportHeight);

        int firstRow = -1;
        int lastRow = -1;
        double rowHeight = 0;
        for (int i = 0; i < drawerRows.Count; i++)
        {
            if (DrawerList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement element
                || element.ActualHeight <= 0)
            {
                continue;
            }
            double top;
            try
            {
                top = element.TransformToAncestor(scroll).Transform(new Point(0, 0)).Y;
            }
            catch (InvalidOperationException)
            {
                continue;
            }
            rowHeight = Math.Max(rowHeight, element.ActualHeight);
            double buffer = Math.Max(DrawerRowHeightEstimate, element.ActualHeight) * DrawerLoadBufferRows;
            if (top + element.ActualHeight >= -buffer && top <= viewport + buffer)
            {
                if (firstRow < 0) firstRow = i;
                lastRow = i;
            }
        }

        if (firstRow >= 0)
        {
            firstIndex = firstRow * DrawerColumns;
            lastIndex = Math.Min(drawerItems.Count - 1, (lastRow + 1) * DrawerColumns - 1);
            return;
        }

        double estimate = rowHeight > 0 ? rowHeight : EstimateDrawerRowHeight();
        firstRow = Math.Max(0, (int)(offset / estimate) - DrawerLoadBufferRows);
        lastRow = (int)((offset + viewport) / estimate) + DrawerLoadBufferRows;
        firstIndex = Math.Min(drawerItems.Count - 1, firstRow * DrawerColumns);
        lastIndex = Math.Min(drawerItems.Count - 1, (lastRow + 1) * DrawerColumns - 1);
    }

    private bool CacheIsSharpEnough(string path, int neededWidth)
    {
        if (!thumbnailCache.ContainsKey(path)) return false;
        int cachedWidth = thumbnailCacheWidths.TryGetValue(path, out int stored) ? stored : ThumbnailDecodeWidth;
        return cachedWidth >= neededWidth;
    }

    private void QueueThumbnailLoad(ThumbnailItem item, int neededWidth)
    {
        if (CacheIsSharpEnough(item.Path, neededWidth))
        {
            if (thumbnailCache.TryGetValue(item.Path, out BitmapImage? cached)
                && !ReferenceEquals(item.Thumbnail, cached))
            {
                item.Thumbnail = cached;
                ApplyAspect(item, cached);
            }
            return;
        }

        if (item.Thumbnail == null && thumbnailCache.TryGetValue(item.Path, out BitmapImage? small))
        {
            // Show the smaller cached image while the sharper one decodes.
            item.Thumbnail = small;
            ApplyAspect(item, small);
        }

        if (!thumbnailLoadQueued.Add(item.Path))
        {
            if (thumbnailLoadWidths.TryGetValue(item.Path, out int pending) && pending < neededWidth)
            {
                thumbnailLoadWidths[item.Path] = neededWidth;
            }
            return;
        }

        thumbnailLoadWidths[item.Path] = neededWidth;
        string path = item.Path;
        _ = LoadThumbnailAsync(path);
    }

    private async Task LoadThumbnailAsync(string path)
    {
        await thumbnailLoadGate.WaitAsync();
        try
        {
            int neededWidth = thumbnailLoadWidths.TryGetValue(path, out int requested) ? requested : ThumbnailDecodeWidth;
            if (CacheIsSharpEnough(path, neededWidth))
            {
                ApplyCachedThumbnail(path);
                return;
            }

            BitmapImage? image = await Task.Run(() => DecodeThumbnail(path, neededWidth));
            if (image != null)
            {
                thumbnailCache[path] = image;
                thumbnailCacheWidths[path] = neededWidth;
            }
            ApplyCachedThumbnail(path);
        }
        finally
        {
            thumbnailLoadGate.Release();
            thumbnailLoadQueued.Remove(path);
            int requested = thumbnailLoadWidths.TryGetValue(path, out int wanted) ? wanted : 0;
            thumbnailLoadWidths.Remove(path);
            // A larger size was requested while decoding (e.g. window maximized).
            if (requested > 0 && !CacheIsSharpEnough(path, requested) && thumbnailCache.ContainsKey(path)
                && thumbnailLoadQueued.Add(path))
            {
                thumbnailLoadWidths[path] = requested;
                _ = LoadThumbnailAsync(path);
            }
        }
    }

    private void ApplyCachedThumbnail(string path)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ApplyCachedThumbnail(path)));
            return;
        }

        if (!thumbnailCache.TryGetValue(path, out BitmapImage? image)) return;
        foreach (ThumbnailItem item in drawerItems)
        {
            if (string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                item.Thumbnail = image;
                ApplyAspect(item, image);
                break;
            }
        }
    }

    private static void ApplyAspect(ThumbnailItem item, BitmapSource image)
    {
        if (image.PixelWidth > 0 && image.PixelHeight > 0)
        {
            item.AspectRatio = (double)image.PixelWidth / image.PixelHeight;
        }
    }

    private BitmapImage? GetCachedThumbnailOrLoadSync(string path)
    {
        if (thumbnailCache.TryGetValue(path, out BitmapImage? cached)) return cached;
        BitmapImage? image = DecodeThumbnail(path, ThumbnailDecodeWidth);
        if (image != null)
        {
            thumbnailCache[path] = image;
            thumbnailCacheWidths[path] = ThumbnailDecodeWidth;
        }
        return image;
    }

    private static BitmapImage? DecodeThumbnail(string path, int decodeWidth)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = Math.Max(1, decodeWidth);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapImage LoadImage(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private double ComputeDefaultZoom()
    {
        double width = Viewport.ActualWidth;
        if (width <= 1) return 0.85;
        double scale = (width - SideButtonReserve * 2) / width;
        return Math.Clamp(scale, MinZoom, 0.95);
    }

    private void ResetView()
    {
        zoom = ComputeDefaultZoom();
        ZoomTransform.ScaleX = zoom;
        ZoomTransform.ScaleY = zoom;
        CenterDefaultView();
        Dispatcher.BeginInvoke(new Action(CenterDefaultView), DispatcherPriority.Loaded);
    }

    private void CenterDefaultView()
    {
        // RenderTransformOrigin is 0,0, so a scale below 1 shrinks toward the top-left.
        // Shift by half the lost size so the default view stays centered.
        double width = PreviewImage.ActualWidth;
        double height = PreviewImage.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            PanTransform.X = 0;
            PanTransform.Y = 0;
            return;
        }
        PanTransform.X = width * (1 - zoom) / 2;
        PanTransform.Y = height * (1 - zoom) / 2;
    }

    private void OnResetView(object sender, RoutedEventArgs args) => ResetView();

    private void OnMouseWheel(object sender, MouseWheelEventArgs args)
    {
        if (PreviewImage.Source == null) return;
        if (!IsPointerOverImage(args.GetPosition(Viewport))) return;
        double factor = args.Delta > 0 ? 1.12 : 1 / 1.12;
        Point imagePoint = args.GetPosition(PreviewImage);
        ShowZoomCursor(args.Delta > 0);
        ZoomAt(imagePoint, factor);
        args.Handled = true;
    }

    private void EnsureZoomCursors()
    {
        try
        {
            zoomInCursorStream = BuildZoomCursorStream(zoomIn: true);
            zoomOutCursorStream = BuildZoomCursorStream(zoomIn: false);
            zoomInCursor = new Cursor(zoomInCursorStream);
            zoomOutCursor = new Cursor(zoomOutCursorStream);
        }
        catch
        {
            zoomInCursor = Cursors.SizeNESW;
            zoomOutCursor = Cursors.SizeNWSE;
        }
    }

    private void ShowZoomCursor(bool zoomIn)
    {
        Cursor? next = zoomIn ? zoomInCursor : zoomOutCursor;
        if (next == null) return;
        if (!zoomCursorActive)
        {
            cursorBeforeZoom = Viewport.Cursor;
            zoomCursorActive = true;
        }
        Viewport.Cursor = next;
        zoomCursorResetTimer.Stop();
        zoomCursorResetTimer.Start();
    }

    private void RestoreZoomCursor()
    {
        zoomCursorResetTimer.Stop();
        if (!zoomCursorActive) return;
        Viewport.Cursor = cursorBeforeZoom ?? Cursors.Arrow;
        cursorBeforeZoom = null;
        zoomCursorActive = false;
    }

    private static MemoryStream BuildZoomCursorStream(bool zoomIn)
    {
        const int size = 32;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            var black = new Pen(new SolidColorBrush(Color.FromRgb(20, 20, 20)), 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var white = new Pen(Brushes.White, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)), black, new Point(13, 13), 8.5, 8.5);
            dc.DrawEllipse(null, white, new Point(13, 13), 8.5, 8.5);
            dc.DrawLine(black, new Point(19.2, 19.2), new Point(27, 27));
            dc.DrawLine(white, new Point(19.8, 19.8), new Point(26.4, 26.4));
            var mark = new Pen(Brushes.White, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(mark, new Point(9, 13), new Point(17, 13));
            if (zoomIn)
            {
                dc.DrawLine(mark, new Point(13, 9), new Point(13, 17));
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return BitmapSourceToCursorStream(bitmap, 13, 13);
    }

    private static MemoryStream BitmapSourceToCursorStream(BitmapSource source, int hotX, int hotY)
    {
        int width = source.PixelWidth;
        int height = source.PixelHeight;
        int stride = width * 4;
        byte[] pixels = new byte[height * stride];
        source.CopyPixels(pixels, stride, 0);

        byte[] xor = new byte[height * stride];
        for (int y = 0; y < height; y++)
        {
            Buffer.BlockCopy(pixels, y * stride, xor, (height - 1 - y) * stride, stride);
        }

        int maskStride = ((width + 31) / 32) * 4;
        byte[] andMask = new byte[maskStride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte alpha = pixels[(y * stride) + (x * 4) + 3];
                if (alpha >= 128) continue;
                int maskIndex = ((height - 1 - y) * maskStride) + (x / 8);
                andMask[maskIndex] |= (byte)(0x80 >> (x % 8));
            }
        }

        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)2);
            writer.Write((ushort)1);
            writer.Write((byte)width);
            writer.Write((byte)height);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)hotX);
            writer.Write((ushort)hotY);
            int imageSize = 40 + xor.Length + andMask.Length;
            writer.Write(imageSize);
            writer.Write(22);
            writer.Write(40);
            writer.Write(width);
            writer.Write(height * 2);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);
            writer.Write(xor.Length + andMask.Length);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(xor);
            writer.Write(andMask);
        }

        stream.Position = 0;
        return stream;
    }

    private bool IsPointerOverImage(Point viewportPoint)
    {
        if (PreviewImage.Source == null || PreviewImage.ActualWidth <= 0 || PreviewImage.ActualHeight <= 0)
        {
            return false;
        }

        try
        {
            GeneralTransform transform = PreviewImage.TransformToAncestor(Viewport);
            Rect bounds = transform.TransformBounds(new Rect(0, 0, PreviewImage.ActualWidth, PreviewImage.ActualHeight));
            return bounds.Contains(viewportPoint);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void ZoomAt(Point mouseOnImage, double factor)
    {
        double next = Math.Clamp(zoom * factor, MinZoom, MaxZoom);
        if (Math.Abs(next - zoom) < 0.0001) return;
        double scale = next / zoom;
        PanTransform.X = mouseOnImage.X - (mouseOnImage.X - PanTransform.X) * scale;
        PanTransform.Y = mouseOnImage.Y - (mouseOnImage.Y - PanTransform.Y) * scale;
        zoom = next;
        ZoomTransform.ScaleX = zoom;
        ZoomTransform.ScaleY = zoom;
    }

    private void OnViewportMouseDown(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left || PreviewImage.Source == null) return;
        panning = true;
        panStart = args.GetPosition(Viewport);
        panOrigin = new Point(PanTransform.X, PanTransform.Y);
        Viewport.CaptureMouse();
        args.Handled = true;
    }

    private void OnViewportMouseMove(object sender, MouseEventArgs args)
    {
        Point current = args.GetPosition(Viewport);
        UpdateNavButtons(current);

        if (!panning) return;
        PanTransform.X = panOrigin.X + (current.X - panStart.X);
        PanTransform.Y = panOrigin.Y + (current.Y - panStart.Y);
    }

    private void OnViewportMouseLeave(object sender, MouseEventArgs args)
    {
        if (panning) return;
        SetNavButtonVisible(PreviousButton, ref navLeftVisible, false);
        SetNavButtonVisible(NextButton, ref navRightVisible, false);
    }

    private void UpdateNavButtons(Point pos)
    {
        double width = Viewport.ActualWidth;
        if (width <= 0 || files.Count <= 1)
        {
            SetNavButtonVisible(PreviousButton, ref navLeftVisible, false);
            SetNavButtonVisible(NextButton, ref navRightVisible, false);
            return;
        }

        bool showLeft = false;
        bool showRight = false;
        double distLeft = pos.X;
        double distRight = width - pos.X;

        if (width < 200)
        {
            if (distLeft <= 100 || distRight <= 100)
            {
                if (distLeft <= distRight) showLeft = true;
                else showRight = true;
            }
        }
        else
        {
            showLeft = distLeft <= 100;
            showRight = distRight <= 100;
        }

        SetNavButtonVisible(PreviousButton, ref navLeftVisible, showLeft);
        SetNavButtonVisible(NextButton, ref navRightVisible, showRight);
    }

    private void SetNavButtonVisible(Button button, ref bool visibleState, bool visible)
    {
        if (visibleState == visible) return;
        visibleState = visible;
        button.IsHitTestVisible = visible;
        double from = button.Opacity;
        double to = visible ? 1 : 0;
        if (!SystemParameters.ClientAreaAnimation)
        {
            button.Opacity = to;
            return;
        }

        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        button.Opacity = to;
        button.BeginAnimation(UIElement.OpacityProperty, animation);
    }

    private void OnViewportMouseUp(object sender, MouseButtonEventArgs args)
    {
        if (!panning) return;
        panning = false;
        Viewport.ReleaseMouseCapture();
    }

    private void OnImageRightClick(object sender, MouseButtonEventArgs args)
    {
        if (PreviewImage.Source == null || string.IsNullOrWhiteSpace(currentPath)) return;
        menuTargetPath = currentPath;
        RefreshStarMenu();
        PreviewImage.ContextMenu.IsOpen = true;
        args.Handled = true;
    }

    private void OnImageMenuOpened(object sender, RoutedEventArgs args)
    {
        menuTargetPath = currentPath;
        RefreshStarMenu();
    }

    private void OnDrawerMenuOpened(object sender, RoutedEventArgs args)
    {
        if (sender is not ContextMenu menu) return;
        if (menu.PlacementTarget is FrameworkElement target && target.Tag is string path)
        {
            menuTargetPath = path;
        }

        bool starred = app.Starred.IsStarred(menuTargetPath);
        foreach (object item in menu.Items)
        {
            if (item is not MenuItem menuItem || menuItem.Header is not Panel panel) continue;
            foreach (object child in LogicalTreeHelper.GetChildren(panel))
            {
                if (child is TextBlock label)
                {
                    label.Text = starred ? "移除" : "放入";
                    return;
                }
            }
        }
    }

    private void RefreshStarMenu()
    {
        bool starred = app.Starred.IsStarred(string.IsNullOrWhiteSpace(menuTargetPath) ? currentPath : menuTargetPath);
        if (StarMenuText != null) StarMenuText.Text = starred ? "移除" : "放入";
    }

    private async void OnToggleStar(object sender, RoutedEventArgs args)
    {
        string path = string.IsNullOrWhiteSpace(menuTargetPath) ? currentPath : menuTargetPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            bool starred = await app.Starred.ToggleAsync(path);
            app.SetStatus(starred ? "已放入收藏壁纸。" : "已从收藏中移除。");
            RefreshStarMenu();
            // Do not rebuild/redecode the drawer list on star changes.
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private async void OnSetWallpaper(object sender, RoutedEventArgs args)
    {
        string path = string.IsNullOrWhiteSpace(menuTargetPath) ? currentPath : menuTargetPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            await app.Wallpapers.ApplyFileAsync(path);
            app.SetStatus("已将「" + Path.GetFileName(path) + "」设为壁纸。");
            app.RaiseStateChanged();
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private void OnOpenStarredFolder(object sender, RoutedEventArgs args)
    {
        try
        {
            StarredService.OpenFolder();
        }
        catch (Exception exception)
        {
            app.ReportError(exception);
        }
    }

    private void OnStarredChanged() => Dispatcher.BeginInvoke(new Action(() =>
    {
        RefreshStarMenu();
        // Selection borders are unrelated to starred state; avoid full drawer refresh.
    }));

    private void OnPrevious(object sender, RoutedEventArgs args) => Move(-1);
    private void OnNext(object sender, RoutedEventArgs args) => Move(1);

    private void OnThumbnailClick(object sender, RoutedEventArgs args)
    {
        if (sender is not Button button || button.Tag is not string path) return;
        JumpToPath(path);
    }

    private void OnDrawerThumbnailClick(object sender, RoutedEventArgs args)
    {
        if (sender is not Button button || button.Tag is not string path) return;
        JumpToPath(path);
    }

    private void OnDrawerThumbnailRightClick(object sender, MouseButtonEventArgs args)
    {
        if (sender is not Button button || button.Tag is not string path) return;
        menuTargetPath = path;
        if (button.ContextMenu != null)
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }
        args.Handled = true;
    }

    private void JumpToPath(string path)
    {
        int found = files.FindIndex(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
        if (found < 0 || found == index) return;
        index = found;
        ShowCurrent();
    }

    private void Move(int delta)
    {
        if (files.Count == 0) return;
        index = (index + delta) % files.Count;
        if (index < 0) index += files.Count;
        ShowCurrent();
    }

    private void OnGalleryToggle(object sender, RoutedEventArgs args)
    {
        if (drawerOpen) CloseDrawer();
        else OpenDrawer();
    }

    private void OnDrawerScrimClick(object sender, MouseButtonEventArgs args)
    {
        CloseDrawer();
        args.Handled = true;
    }

    private void OpenDrawer()
    {
        if (drawerOpen) return;
        drawerOpen = true;
        drawerAnimating = true;
        SyncDrawerItems(scrollToCurrent: false);
        double width = Math.Max(240, ActualWidth * 0.5);
        DrawerPanel.Width = width;
        DrawerHost.Visibility = Visibility.Visible;
        DrawerHost.IsHitTestVisible = true;
        DrawerTransform.BeginAnimation(TranslateTransform.XProperty, null);
        DrawerTransform.X = width;
        drawerScroll = null;
        GetDrawerScroll();
        DrawerList.UpdateLayout();
        GetDrawerScroll()?.UpdateLayout();
        RequestVisibleDrawerThumbnails();

        if (!SystemParameters.ClientAreaAnimation)
        {
            DrawerTransform.X = 0;
            drawerAnimating = false;
            ScrollDrawerToCurrent();
            return;
        }

        var animation = new DoubleAnimation(width, 0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) =>
        {
            DrawerTransform.X = 0;
            drawerAnimating = false;
            ScrollDrawerToCurrent();
        };
        DrawerTransform.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void CloseDrawer()
    {
        if (!drawerOpen) return;
        drawerOpen = false;
        drawerAnimating = true;
        double width = DrawerPanel.Width > 0 ? DrawerPanel.Width : Math.Max(240, ActualWidth * 0.5);
        double from = DrawerTransform.X;
        DrawerTransform.BeginAnimation(TranslateTransform.XProperty, null);
        DrawerTransform.X = from;

        if (!SystemParameters.ClientAreaAnimation)
        {
            DrawerTransform.X = width;
            DrawerHost.Visibility = Visibility.Collapsed;
            DrawerHost.IsHitTestVisible = false;
            drawerAnimating = false;
            return;
        }

        var animation = new DoubleAnimation(from, width, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) =>
        {
            DrawerTransform.X = width;
            DrawerHost.Visibility = Visibility.Collapsed;
            DrawerHost.IsHitTestVisible = false;
            drawerAnimating = false;
        };
        DrawerTransform.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!drawerOpen && !drawerAnimating) return;
        DrawerPanel.Width = Math.Max(240, ActualWidth * 0.5);
        RequestVisibleDrawerThumbnails();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Left) { Move(-1); args.Handled = true; }
        else if (args.Key == Key.Right) { Move(1); args.Handled = true; }
        else if (args.Key == Key.Escape)
        {
            if (drawerOpen) { CloseDrawer(); args.Handled = true; }
            else { RequestClose(); args.Handled = true; }
        }
        else if (args.Key == Key.OemPlus || args.Key == Key.Add) { ZoomBy(1.12); args.Handled = true; }
        else if (args.Key == Key.OemMinus || args.Key == Key.Subtract) { ZoomBy(1 / 1.12); args.Handled = true; }
    }

    private void ZoomBy(double factor)
    {
        if (PreviewImage.Source == null) return;
        Point center = new(PreviewImage.ActualWidth / 2, PreviewImage.ActualHeight / 2);
        ShowZoomCursor(factor > 1);
        ZoomAt(center, factor);
    }

    private void RequestClose()
    {
        if (closingAnimated) return;
        if (drawerOpen) CloseDrawer();
        closingAnimated = true;
        RestoreZoomCursor();
        AnimateOpacity(Opacity, 0, () =>
        {
            try { Close(); }
            catch (InvalidOperationException) { }
        });
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (closingAnimated || !IsVisible) return;
        args.Cancel = true;
        RequestClose();
    }

    private void AnimateOpacity(double from, double to, Action? completed)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            Opacity = to;
            completed?.Invoke();
            return;
        }

        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = to > from ? EasingMode.EaseOut : EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        if (completed != null) animation.Completed += (_, _) => completed();
        Opacity = to;
        BeginAnimation(OpacityProperty, animation);
    }

    private void OnSourceInitialized(object? sender, EventArgs args) => app.Themes.ApplyTitleBar(this);

    private void OnDrawerFrameSizeChanged(object sender, SizeChangedEventArgs args)
    {
        // Border clips to its rectangle only; clip to the rounded shape so image corners are round.
        if (sender is not Border border) return;
        double radius = border.CornerRadius.TopLeft;
        border.Clip = new RectangleGeometry(
            new Rect(0, 0, Math.Max(0, border.ActualWidth), Math.Max(0, border.ActualHeight)),
            radius,
            radius);
    }

    private sealed class DrawerRow
    {
        public ThumbnailItem? Left { get; init; }
        public ThumbnailItem? Right { get; init; }
    }

    private sealed class ThumbnailItem : INotifyPropertyChanged
    {
        private ImageSource? thumbnail;
        private Brush borderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        private bool isSelected;
        private double aspectRatio = DefaultThumbnailAspect;

        public string Path { get; set; } = "";
        public string Name { get; set; } = "";

        public ImageSource? Thumbnail
        {
            get => thumbnail;
            set
            {
                if (ReferenceEquals(thumbnail, value)) return;
                thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }

        public Brush BorderBrush
        {
            get => borderBrush;
            private set
            {
                borderBrush = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BorderBrush)));
            }
        }

        public bool IsSelected
        {
            get => isSelected;
            set
            {
                if (isSelected == value) return;
                isSelected = value;
                BorderBrush = value
                    ? new SolidColorBrush(Color.FromRgb(0x4C, 0xA0, 0xFF))
                    : new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public double AspectRatio
        {
            get => aspectRatio;
            set
            {
                if (value <= 0.05 || Math.Abs(aspectRatio - value) < 0.0001) return;
                aspectRatio = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AspectRatio)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}

/// <summary>Sizes itself to the available width with height = width / Ratio.</summary>
public sealed class AspectRatioBox : Decorator
{
    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio),
        typeof(double),
        typeof(AspectRatioBox),
        new FrameworkPropertyMetadata(16.0 / 9.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Ratio
    {
        get => (double)GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        double ratio = Ratio > 0.05 && !double.IsNaN(Ratio) && !double.IsInfinity(Ratio) ? Ratio : 16.0 / 9.0;
        double width = constraint.Width;
        if (double.IsInfinity(width) || double.IsNaN(width))
        {
            width = 0;
            if (Child != null)
            {
                Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                width = Child.DesiredSize.Width;
            }
        }
        double height = width / ratio;
        Child?.Measure(new Size(width, height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect(arrangeSize));
        return arrangeSize;
    }
}
