using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Windows.Shapes;
using DeskCat.Models;
using DeskCat.Services;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DeskCat;

public partial class DockWindow : Window, IDisposable
{
    private const string DragFormat = "DeskCat.DockEntry";
    private const string GroupDragFormat = "DeskCat.DockGroup";
    private readonly App app;
    private readonly DockService service;
    private readonly DispatcherTimer edgeTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromMilliseconds(850) };
    private readonly List<DockVisual> visuals = new();
    private readonly Dictionary<string, ImageSource?> iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stopwatch animationClock = new();
    private readonly DockGlassWindow glass = new();
    private double barHeight = 52;
    private double iconSize = 32;
    private double magnification = 1.35;
    private double backgroundOpacity = 0.65;
    private double ButtonSize => iconSize + 8;
    private double Pitch => ButtonSize + 12;
    private bool AutoHide => service.Mode == "AutoHide";
    private CollectionWindow? collection;
    private int page;
    private int pageSize = 8;
    private int generation;
    private int holdCount;
    private bool running;
    private bool disposed;
    private bool animating;
    private bool hiding;
    private double? pointer;
    private Point dragOrigin;
    private readonly DispatcherTimer clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<(int Index, Border Line)> separators = new();
    private readonly TextBlock clockText = new() { FontSize = 11, Height = 16, TextAlignment = TextAlignment.Center };
    private readonly TextBlock weatherText = new() { FontSize = 12, Height = 18, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = new FontFamily("Segoe UI, Segoe UI Emoji") };
    private StackPanel? information;
    private double informationWidth;
    private bool hoverHighlight;
    private bool hoverDot;

    public DockWindow(App app, DockService service)
    {
        this.app = app;
        this.service = service;
        InitializeComponent();
        service.EntriesChanged += Rebuild;
        edgeTimer.Tick += OnEdgeTick;
        hideTimer.Tick += (_, _) => { hideTimer.Stop(); if (AutoHide && !IsMouseOver && holdCount == 0 && collection?.IsVisible != true) Conceal(); };
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        app.Themes.Changed += UpdateGlass;
        app.Weather.Changed += UpdateInformation;
        clockTimer.Tick += (_, _) => UpdateInformation();
        IsVisibleChanged += (_, _) => { if (IsVisible && app.Store.Snapshot().ShowDateTime) clockTimer.Start(); else clockTimer.Stop(); };
        Closing += (_, args) => { if (!disposed && !app.IsExiting) { args.Cancel = true; Conceal(); } };
    }

    public void Start()
    {
        running = true;
        hideTimer.Stop();
        if (AutoHide) edgeTimer.Start();
        else edgeTimer.Stop();
        Rebuild();
        Reveal();
    }

    public void Suspend()
    {
        running = false;
        edgeTimer.Stop();
        hideTimer.Stop();
        collection?.Close();
        clockTimer.Stop();
        StopAnimation();
        glass.Hide();
        hiding = false;
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        Surface.BeginAnimation(OpacityProperty, null);
        Surface.Opacity = 0;
        Hide();
    }

    public void Reveal()
    {
        if (!running || disposed) return;
        hideTimer.Stop();
        PositionDock();
        if (!IsVisible || hiding)
        {
            hiding = false;
            Show();
            AnimateVisibility(true);
        }
        UpdateGlass();
        if (AutoHide && !IsMouseOver) hideTimer.Start();
    }

    private void Conceal()
    {
        if (!AutoHide || !IsVisible || hiding || holdCount > 0) return;
        hiding = true;
        glass.Hide();
        pointer = null;
        StartAnimation();
        AnimateVisibility(false);
    }

    private void AnimateVisibility(bool visible)
    {
        var duration = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 200 : 1);
        var slide = new DoubleAnimation(visible ? 0 : 65, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        if (visible && !hiding && Surface.Opacity == 0) Slide.Y = 65;
        if (!visible) slide.Completed += (_, _) => { if (hiding) { Hide(); StopAnimation(); } };
        Slide.BeginAnimation(TranslateTransform.YProperty, slide);
        Surface.BeginAnimation(OpacityProperty, new DoubleAnimation(visible ? 1 : 0, duration));
    }

    private void PositionDock()
    {
        Forms.Screen screen = Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        Left = (screen.Bounds.Left + screen.Bounds.Width / 2.0) / dpi.DpiScaleX - Width / 2;
        Top = screen.WorkingArea.Bottom / dpi.DpiScaleY - Height - 4;
        UpdateGlass();
    }

    private void UpdateGlass()
    {
        if (running && !disposed && IsVisible && !hiding) glass.Update(this, barHeight, app.Themes.IsDark, backgroundOpacity);
    }

    private void OnEdgeTick(object? sender, EventArgs args)
    {
        if (!running || !AutoHide || holdCount > 0 || collection?.IsVisible == true || !GetCursorPos(out NativePoint cursor)) return;
        Forms.Screen screen = Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        if (cursor.Y >= screen.Bounds.Bottom - 3 && cursor.Y < screen.Bounds.Bottom &&
            cursor.X >= Left * dpi.DpiScaleX && cursor.X <= (Left + Width) * dpi.DpiScaleX)
        {
            IntPtr foreground = WindowActivationService.GetForegroundWindow();
            if (foreground != new WindowInteropHelper(this).Handle && (GetWindowLong(foreground, -16) & 0x00C00000) == 0 && GetWindowRect(foreground, out NativeRect rectangle) &&
                rectangle.Left <= screen.Bounds.Left && rectangle.Top <= screen.Bounds.Top &&
                rectangle.Right >= screen.Bounds.Right && rectangle.Bottom >= screen.Bounds.Bottom)
            {
                var className = new System.Text.StringBuilder(128);
                GetClassName(foreground, className, className.Capacity);
                if (className.ToString() is not ("Progman" or "WorkerW")) return;
            }
            Reveal();
        }
    }

    private async void Rebuild()
    {
        if (disposed) return;
        try
        {
            int revision = ++generation;
            var settings = app.Store.Snapshot();
            barHeight = settings.DockHeight;
            iconSize = settings.DockIconSize;
            magnification = settings.DockMagnification;
            backgroundOpacity = settings.DockOpacity;
            hoverHighlight = settings.DockHoverHighlight;
            hoverDot = settings.DockHoverDot;
            informationWidth = settings.ShowDateTime || settings.ShowWeather ? 166 : 0;
            GlassRim.Opacity = backgroundOpacity;
            Height = barHeight + ButtonSize * (magnification - 1) + 16;
            GlassRim.Height = barHeight;
            GlassRim.CornerRadius = new CornerRadius(barHeight / 2);
            StopAnimation();
            visuals.Clear();
            separators.Clear();
            if (information != null) information.Children.Clear();
            ItemsCanvas.Children.Clear();
            var screen = Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
            double availableWidth = screen.WorkingArea.Width / VisualTreeHelper.GetDpi(this).DpiScaleX;
            pageSize = Math.Max(1, (int)((availableWidth - 150 - informationWidth) / (Pitch + 18)) - 4);
            int pages = Math.Max(1, (service.Entries.Count + pageSize - 1) / pageSize);
            page = Math.Clamp(page, 0, pages - 1);
            DockVisual home = AddVisual(null, "DeskCat · 打开主窗口", "D", () => { app.ShowWindow(); return Task.CompletedTask; }, isDeskCat: true);
            SetIcon(home, (ImageSource)FindResource("DeskCatDockIcon"));
            if (pages > 1) AddVisual(null, "上一页", "‹", () => { page = (page + pages - 1) % pages; Rebuild(); return Task.CompletedTask; });
            string? previousGroup = null;
            foreach (DockEntry entry in service.Entries.Skip(page * pageSize).Take(pageSize))
            {
                if (previousGroup != null && previousGroup != entry.Group)
                {
                    var line = new Border { Width = 1, Height = Math.Min(28, barHeight - 16), Opacity = 0.5, IsHitTestVisible = false };
                    line.SetResourceReference(Border.BackgroundProperty, "TextBrush");
                    separators.Add((visuals.Count, line));
                    ItemsCanvas.Children.Add(line);
                    Canvas.SetTop(line, Height - 4 - barHeight / 2 - line.Height / 2);
                }
                previousGroup = entry.Group;
                DockVisual visual = AddVisual(entry, entry.Name, "▧", () => service.OpenAsync(entry));
                if (iconCache.TryGetValue(entry.Target, out ImageSource? cached)) SetIcon(visual, cached);
            }
            if (pages > 1) AddVisual(null, $"下一页 · {page + 1}/{pages}", "›", () => { page = (page + 1) % pages; Rebuild(); return Task.CompletedTask; });
            DockVisual collectionVisual = AddVisual(null, "收纳箱 · Ctrl 拖入应用可创建快捷方式", "", () => { OpenCollection(); return Task.CompletedTask; }, isCollection: true);
            SetIcon(collectionVisual, (ImageSource)FindResource("CollectionFolderIcon"));
            Width = visuals.Count * Pitch + separators.Count * 18 + informationWidth + Math.Max(48, ButtonSize * (magnification - 1) * 3);
            information = new StackPanel { Width = 150, IsHitTestVisible = true };
            if (settings.ShowWeather) information.Children.Add(weatherText);
            if (settings.ShowDateTime) information.Children.Add(clockText);
            ItemsCanvas.Children.Add(information);
            Canvas.SetLeft(information, Width - informationWidth - 12);
            Canvas.SetTop(information, Height - 4 - barHeight / 2 - (settings.ShowWeather && settings.ShowDateTime ? 17 : 9));
            UpdateInformation();
            if (settings.ShowDateTime && IsVisible) clockTimer.Start(); else clockTimer.Stop();
            PositionDock();
            LayoutIcons(1);
            foreach (DockVisual visual in visuals.ToArray())
            {
                DockEntry? entry = visual.Entry;
                if (entry == null || iconCache.ContainsKey(entry.Target)) continue;
                ImageSource? icon = await ShellEntryService.OnStaAsync(() => ShellEntryService.LoadIcon(entry));
                if (disposed || revision != generation) return;
                iconCache[entry.Target] = icon;
                SetIcon(visual, icon);
            }
            var targets = service.Entries.Select(entry => entry.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string key in iconCache.Keys.Where(key => !targets.Contains(key)).ToArray()) iconCache.Remove(key);
        }
        catch (Exception exception) { app.ReportError(exception, "Dock 加载失败：" + exception.Message); }
    }

    private DockVisual AddVisual(DockEntry? entry, string title, string glyph, Func<Task> action, bool isCollection = false, bool isDeskCat = false)
    {
        var content = new Grid();
        var highlight = new Border { CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)), Opacity = 0, Margin = new Thickness(-4) };
        ControlTransitions.SetOpacity(highlight, 0);
        content.Children.Add(highlight);
        var image = new Image { Width = iconSize, Height = iconSize, Visibility = Visibility.Collapsed };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var fallback = new TextBlock { Text = glyph, FontSize = iconSize * 0.8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(fallback);
        content.Children.Add(image);
        var scale = new ScaleTransform(1, 1);
        var translation = new TranslateTransform();
        var transforms = new TransformGroup();
        transforms.Children.Add(scale);
        transforms.Children.Add(translation);
        var button = new Button
        {
            Width = ButtonSize, Height = ButtonSize, Content = content, ToolTip = title, Padding = new Thickness(4),
            Style = (Style)FindResource("DockButton"),
            BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            RenderTransformOrigin = new Point(0.5, 1), RenderTransform = transforms, Tag = entry
        };
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        button.Click += async (_, _) => await RunAsync(action);
        var visual = new DockVisual(entry, button, image, fallback, scale, translation, isCollection);
        visuals.Add(visual);
        Canvas.SetTop(button, Height - 4 - (barHeight + ButtonSize) / 2);
        ItemsCanvas.Children.Add(button);
        var dot = new Ellipse { Width = 4, Height = 4, Fill = Brushes.White, Opacity = 0, IsHitTestVisible = false };
        string dotColor = app.Store.Snapshot().DockDotColor;
        if (dotColor == "Auto") dot.SetResourceReference(Ellipse.FillProperty, "TextBrush");
        else dot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dotColor));
        ControlTransitions.SetOpacity(dot, 0);
        ItemsCanvas.Children.Add(dot);
        visual.Dot = dot;
        button.MouseEnter += (_, _) =>
        {
            ControlTransitions.SetOpacity(highlight, hoverHighlight ? 1 : 0);
            ControlTransitions.SetOpacity(dot, hoverDot && (entry != null || isDeskCat || isCollection) ? 1 : 0);
        };
        button.MouseLeave += (_, _) => { ControlTransitions.SetOpacity(highlight, 0); ControlTransitions.SetOpacity(dot, 0); };
        button.PreviewMouseLeftButtonDown += (_, args) => dragOrigin = args.GetPosition(this);
        button.PreviewMouseMove += (_, args) =>
        {
            if (entry == null || args.LeftButton != MouseButtonState.Pressed) return;
            Point current = args.GetPosition(this);
            if (Math.Abs(current.X - dragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - dragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            args.Handled = true;
            button.ReleaseMouseCapture();
            holdCount++;
            try
            {
                bool wholeGroup = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                DragDrop.DoDragDrop(button, new DataObject(wholeGroup ? GroupDragFormat : DragFormat, wholeGroup ? entry.Group : entry.Id), DragDropEffects.Move | DragDropEffects.Copy);
            }
            finally { holdCount--; ScheduleHide(); }
        };
        button.PreviewDrop += async (_, args) =>
        {
            args.Handled = true;
            await RunAsync(async () =>
            {
                if (args.Data.GetData(GroupDragFormat) is string group) MoveGroupAtPointer(group, args.GetPosition(ItemsCanvas).X);
                else if (args.Data.GetData(DragFormat) is string id)
                {
                    if (isCollection && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                    {
                        DockEntry? source = service.Entries.FirstOrDefault(candidate => candidate.Id == id);
                        if (source != null) await ShellEntryService.OnStaAsync(() => { ShellEntryService.AddToCollection(source); return true; });
                    }
                    else MoveAtPointer(id, args.GetPosition(ItemsCanvas).X);
                }
                else if (args.Data.GetData(DataFormats.FileDrop) is string[] paths)
                {
                    if (isCollection) await AddPathsAsync(paths, true);
                    else app.SetStatus("请在 Dock 页添加应用、文件或文件夹。");
                }
            });
        };
        if (entry != null) button.MouseRightButtonUp += async (_, args) => { args.Handled = true; await EntryMenuAsync(entry, button); };
        else if (isCollection || isDeskCat) button.MouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            var menu = NewMenu(button);
            AddMenuItem(menu, "Dock 设置", () => { app.ShowDockPage(); return Task.CompletedTask; });
            AddMenuItem(menu, "恢复任务栏", () => app.SetTaskbarModeAsync("Always"));
            menu.IsOpen = true;
        };
        return visual;
    }

    private static void SetIcon(DockVisual visual, ImageSource? icon)
    {
        if (icon == null) return;
        visual.Image.Source = icon;
        visual.Image.Visibility = Visibility.Visible;
        visual.Fallback.Visibility = Visibility.Collapsed;
    }

    private async Task EntryMenuAsync(DockEntry entry, Button button)
    {
        holdCount++;
        try
        {
            var menu = NewMenu(button);
            try
            {
                var windows = (await service.FindWindowsAsync(entry))
                    .Where(window => WindowActivationService.IsUserFacingWindow(window.Handle))
                    .ToArray();
                if (windows.Length > 1)
                {
                    foreach (ApplicationWindow window in windows)
                        AddMenuItem(menu, window.Title, () => WindowActivationService.ActivateAsync(window.Handle));
                    menu.Items.Add(new Separator());
                }
            }
            catch (Exception exception) { AddMenuItem(menu, exception.Message, null); }
            AddMenuItem(menu, "打开", () => service.OpenAsync(entry));
            AddMenuItem(menu, "Dock 设置", () => { app.ShowDockPage(); return Task.CompletedTask; });
            AddMenuItem(menu, "恢复任务栏", () => app.SetTaskbarModeAsync("Always"));
            AddMenuItem(menu, "添加到收纳箱", async () => { await ShellEntryService.OnStaAsync(() => { ShellEntryService.AddToCollection(entry); return true; }); });
            AddMenuItem(menu, "重新指定位置…", () => { var path = PickFiles(false).FirstOrDefault(); if (path != null) service.Replace(entry.Id, ShellEntryService.FromPath(path)); return Task.CompletedTask; });
            AddMenuItem(menu, "重新指定文件夹…", () => { string? path = PickFolder(); if (path != null) service.Replace(entry.Id, ShellEntryService.FromPath(path)); return Task.CompletedTask; });
            menu.Items.Add(new Separator());
            AddMenuItem(menu, "从 Dock 移除", () => { service.Remove(entry.Id); return Task.CompletedTask; });
            menu.IsOpen = true;
        }
        catch (Exception exception) { app.ReportError(exception); }
        finally { holdCount--; ScheduleHide(); }
    }

    private ContextMenu NewMenu(FrameworkElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        menu.Opened += (_, _) => { holdCount++; hideTimer.Stop(); };
        menu.Closed += (_, _) => { holdCount--; ScheduleHide(); };
        return menu;
    }

    private void AddMenuItem(ContextMenu menu, string text, Func<Task>? action)
    {
        var item = new MenuItem { Header = text, IsEnabled = action != null };
        if (action != null) item.Click += async (_, _) => await RunAsync(action);
        menu.Items.Add(item);
    }

    private async Task RunAsync(Func<Task> action)
    {
        holdCount++;
        hideTimer.Stop();
        try { await action(); }
        catch (Exception exception) { app.ReportError(exception, "Dock：" + exception.Message); }
        finally { holdCount--; ScheduleHide(); }
    }

    private async Task AddPathsAsync(IEnumerable<string> paths, bool toCollection)
    {
        DockEntry[] entries = paths.Select(ShellEntryService.FromPath).ToArray();
        if (toCollection) await ShellEntryService.OnStaAsync(() => { foreach (DockEntry entry in entries) ShellEntryService.AddToCollection(entry); return true; });
        else service.Add(entries);
    }

    internal string[] PickFiles(bool multiple)
    {
        var dialog = new OpenFileDialog { Title = "选择文件、应用或快捷方式", Multiselect = multiple, DereferenceLinks = false, Filter = "所有文件|*.*" };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : Array.Empty<string>();
    }

    internal string? PickFolder()
    {
        var dialog = new OpenFolderDialog { Title = "选择文件夹" };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private void OpenCollection()
    {
        if (collection?.IsVisible == true) { collection.Activate(); return; }
        collection = new CollectionWindow(app, service) { Owner = this };
        collection.Closed += (_, _) => { collection = null; ScheduleHide(); };
        collection.Show();
        collection.Left = Math.Max(0, Left + Width / 2 - collection.ActualWidth / 2);
        collection.Top = Math.Max(0, Top - collection.ActualHeight + 20);
    }

    private void OnMouseEnter(object sender, MouseEventArgs args) { hideTimer.Stop(); if (hiding) Reveal(); }
    private void OnMouseLeave(object sender, MouseEventArgs args) { pointer = null; StartAnimation(); ScheduleHide(); }
    private void OnMouseMove(object sender, MouseEventArgs args) { pointer = args.GetPosition(ItemsCanvas).X; StartAnimation(); }
    private void ScheduleHide() { if (running && AutoHide && !disposed && !IsMouseOver && holdCount == 0 && collection?.IsVisible != true) { hideTimer.Stop(); hideTimer.Start(); } }

    private void StartAnimation()
    {
        if (animating || !IsVisible) return;
        animating = true;
        animationClock.Restart();
        CompositionTarget.Rendering += OnRender;
    }

    private void StopAnimation()
    {
        CompositionTarget.Rendering -= OnRender;
        animating = false;
        animationClock.Stop();
    }

    private void OnRender(object? sender, EventArgs args)
    {
        double elapsed = Math.Min(animationClock.Elapsed.TotalSeconds, 0.05);
        animationClock.Restart();
        if (!LayoutIcons(SystemParameters.ClientAreaAnimation ? 1 - Math.Exp(-elapsed * 22) : 1)) StopAnimation();
    }

    private bool LayoutIcons(double interpolation)
    {
        double applicationWidth = Width - informationWidth;
        double normalCursor = (applicationWidth - visuals.Count * Pitch - separators.Count * 18) / 2;
        var centers = new double[visuals.Count];
        for (int i = 0; i < visuals.Count; i++)
        {
            if (separators.Any(separator => separator.Index == i)) normalCursor += 18;
            centers[i] = normalCursor + ButtonSize / 2;
            normalCursor += Pitch;
        }
        double[] scales = visuals.Select((visual, index) =>
        {
            double distance = pointer.HasValue ? (pointer.Value - centers[index]) / (Pitch * 1.25) : 10;
            return 1 + (magnification - 1) * Math.Exp(-distance * distance * 1.5);
        }).ToArray();
        double cursor = (applicationWidth - scales.Sum(scale => scale * ButtonSize + 12) - separators.Count * 18) / 2;
        bool moving = false;
        for (int index = 0; index < visuals.Count; index++)
        {
            DockVisual visual = visuals[index];
            foreach (var separator in separators.Where(separator => separator.Index == index))
            {
                Canvas.SetLeft(separator.Line, cursor + 3);
                cursor += 18;
            }
            double targetX = cursor + scales[index] * ButtonSize / 2 - ButtonSize / 2;
            double targetScale = scales[index];
            double nextScale = visual.Scale.ScaleX + (targetScale - visual.Scale.ScaleX) * interpolation;
            double nextX = visual.Translation.X + (targetX - visual.Translation.X) * interpolation;
            moving |= Math.Abs(nextScale - targetScale) > 0.001 || Math.Abs(nextX - targetX) > 0.05;
            visual.Scale.ScaleX = visual.Scale.ScaleY = nextScale;
            visual.Translation.X = nextX;
            if (visual.Dot != null)
            {
                Canvas.SetLeft(visual.Dot, nextX + ButtonSize / 2 - 2);
                Canvas.SetTop(visual.Dot, Height - 9);
            }
            cursor += scales[index] * ButtonSize + 12;
        }
        return moving;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs args)
    {
        int pages = Math.Max(1, (service.Entries.Count + pageSize - 1) / pageSize);
        if (pages > 1) { page = (page + (args.Delta < 0 ? 1 : pages - 1)) % pages; Rebuild(); }
        args.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs args)
    {
        hideTimer.Stop();
        Point point = args.GetPosition(ItemsCanvas);
        DockVisual? collectionVisual = visuals.FirstOrDefault(visual => visual.IsCollection);
        bool overCollection = collectionVisual?.Button.IsMouseOver == true;
        if (!overCollection && collectionVisual != null)
        {
            double left = collectionVisual.Translation.X - ButtonSize * (collectionVisual.Scale.ScaleX - 1) / 2;
            double top = Canvas.GetTop(collectionVisual.Button) - ButtonSize * (collectionVisual.Scale.ScaleY - 1);
            overCollection = point.X >= left && point.X <= left + ButtonSize * collectionVisual.Scale.ScaleX &&
                point.Y >= top && point.Y <= top + ButtonSize * collectionVisual.Scale.ScaleY;
        }
        args.Effects = args.Data.GetDataPresent(GroupDragFormat) ? DragDropEffects.Move : args.Data.GetDataPresent(DragFormat) ? (overCollection && (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? DragDropEffects.Copy : DragDropEffects.Move) :
            overCollection && args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs args)
    {
        args.Handled = true;
        await RunAsync(async () =>
        {
            if (args.Data.GetData(GroupDragFormat) is string group) MoveGroupAtPointer(group, args.GetPosition(ItemsCanvas).X);
            else if (args.Data.GetData(DragFormat) is string id) MoveAtPointer(id, args.GetPosition(ItemsCanvas).X);
            else if (args.Data.GetDataPresent(DataFormats.FileDrop)) app.SetStatus("请在 Dock 页添加应用、文件或文件夹。");
            await Task.CompletedTask;
        });
    }

    private void MoveAtPointer(string id, double x)
    {
        var applications = visuals.Where(visual => visual.Entry != null).ToList();
        var next = applications.FirstOrDefault(visual => x < visual.Translation.X + ButtonSize / 2);
        var nearest = applications.OrderBy(visual => Math.Abs(x - visual.Translation.X - ButtonSize / 2)).FirstOrDefault();
        string? group = nearest?.Entry?.Group;
        if (next != null) service.Move(id, next.Entry!.Id, group);
        else
        {
            var last = applications.LastOrDefault()?.Entry;
            var entries = service.Entries.ToList();
            int index = last == null ? -1 : entries.FindIndex(entry => entry.Id == last.Id);
            service.Move(id, index >= 0 && index + 1 < entries.Count ? entries[index + 1].Id : null, group);
        }
    }

    private void MoveGroupAtPointer(string group, double x)
    {
        var groups = visuals.Where(visual => visual.Entry != null).GroupBy(visual => visual.Entry!.Group).ToList();
        var target = groups.FirstOrDefault(items => x < items.Average(item => item.Translation.X + ButtonSize / 2));
        string? before = target?.Key;
        if (target == null && groups.Count > 0)
        {
            var all = app.Store.Snapshot().DockGroups;
            int last = all.IndexOf(groups[^1].Key);
            before = last + 1 < all.Count ? all[last + 1] : null;
        }
        service.MoveGroup(group, before);
    }

    private void UpdateInformation()
    {
        clockText.Text = DateTime.Now.ToString("MM月dd日 ddd  HH:mm");
        weatherText.Text = app.Weather.Text;
        weatherText.ToolTip = app.Weather.Detail;
    }

    private void OnDisplayChanged(object? sender, EventArgs args) => Dispatcher.BeginInvoke(new Action(() => { if (!disposed) Rebuild(); }));
    private void OnSourceInitialized(object? sender, EventArgs args)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        int style = GetWindowLong(handle, -20);
        SetWindowLong(handle, -20, style | 0x08000000 | 0x80);
        HwndSource.FromHwnd(handle)?.AddHook(WindowHook);
    }
    private IntPtr WindowHook(IntPtr window, int message, IntPtr parameter, IntPtr data, ref bool handled)
    {
        if (message == 0x0021) { handled = true; return new IntPtr(3); }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Suspend();
        service.EntriesChanged -= Rebuild;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        app.Themes.Changed -= UpdateGlass;
        app.Weather.Changed -= UpdateInformation;
        clockTimer.Stop();
        glass.Dispose();
        if (IsLoaded) Close();
    }

    private sealed record DockVisual(DockEntry? Entry, Button Button, Image Image, TextBlock Fallback, ScaleTransform Scale, TranslateTransform Translation, bool IsCollection)
    {
        public Ellipse? Dot { get; set; }
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder value, int length);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}
