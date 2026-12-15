using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeskCat.Models;
using DeskCat.Services;
using Microsoft.Win32;

namespace DeskCat;

public partial class MainWindow : Window
{
    public static readonly DependencyProperty NavigationIconsOnlyProperty =
        DependencyProperty.Register(nameof(NavigationIconsOnly), typeof(bool), typeof(MainWindow));

    public bool NavigationIconsOnly
    {
        get => (bool)GetValue(NavigationIconsOnlyProperty);
        set => SetValue(NavigationIconsOnlyProperty, value);
    }

    private readonly App app;
    private bool syncing;
    private bool ready;
    private int refreshVersion;
    private string previewPath = "";
    private WallpaperViewerWindow? viewerWindow;
    private CancellationTokenSource? citySearch;
    private WindowBrandIcons? brandIcons;
    private readonly DispatcherTimer dockSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };

    public MainWindow(App app)
    {
        this.app = app;
        InitializeComponent();
        ApplySidebar(app.Store.Snapshot().NavigationIconsOnly, false);
        Closed += (_, _) => { brandIcons?.Dispose(); app.Starred.Changed -= OnStarredChanged; };
        ready = true;
        WallpaperNav.IsChecked = true;
        app.StateChanged += OnStateChanged;
        app.BusyChanged += UpdateBusy;
        app.Dock.EntriesChanged += RefreshDockEntries;
        dockSaveTimer.Tick += (_, _) => SaveDockAppearance();
        app.Weather.Changed += RefreshWeatherStatus;
        app.Starred.Changed += OnStarredChanged;
        UpdateStatus();
    }

    public void ShowSettings() => SettingsNav.IsChecked = true;
    public void ShowDock() => DockNav.IsChecked = true;

    public void UpdateStatus()
    {
        StatusText.Text = app.Status;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, app.StatusIsError ? "ErrorBrush" : "MutedBrush");
    }

    private async void OnStateChanged()
    {
        if (IsVisible) await RefreshAsync();
    }

    private async void OnActivated(object? sender, EventArgs args)
    {
        if (ready) await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        int version = ++refreshVersion;
        syncing = true;
        try
        {
            var settings = app.Store.Snapshot();
            FolderText.Text = string.IsNullOrWhiteSpace(settings.WallpaperFolder) ? "选择一个存放壁纸的文件夹" : settings.WallpaperFolder;
            FolderText.ToolTip = settings.WallpaperFolder;
            FolderButton.Content = string.IsNullOrWhiteSpace(settings.WallpaperFolder) ? "选择文件夹" : "更改";
            bool startup = StartupService.IsEnabled();
            StartupSwitch.SelectedValue = startup.ToString();
            StartupQuickSwitch.SelectedValue = startup.ToString();
            ThemeChoice.SelectedValue = settings.Theme;
            IconStyleChoice.SelectedValue = settings.IconStyle;
            if (NavigationIconsOnly != settings.NavigationIconsOnly) ApplySidebar(settings.NavigationIconsOnly, false);
            EdgeModeChoice.SelectedValue = settings.WallpaperEdgeMode;
            EdgeSizeChoice.SelectedValue = settings.WallpaperEdgeSize;
            EdgeSizeChoice.IsEnabled = settings.WallpaperEdgeMode != "Off";
            RefreshDockSettings();
            RefreshDesktop();
            UpdateBusy();
        }
        catch (Exception exception) { app.ReportError(exception); }
        finally { syncing = false; }

        string candidatePreview = "";
        try
        {
            WallpaperLibrary library = await app.Wallpapers.ReadLibraryAsync();
            if (version != refreshVersion || !IsVisible) return;
            ProgressText.Text = library.Files.Length == 0 ? "尚无可用壁纸" : $"本轮已使用 {library.UsedCount} / {library.Files.Length} 张";
            candidatePreview = library.Files.FirstOrDefault() ?? "";
        }
        catch (Exception exception)
        {
            if (version != refreshVersion || !IsVisible) return;
            ProgressText.Text = "文件夹暂不可用";
            app.ReportError(exception);
        }

        string path = app.Store.Snapshot().LastWallpaper;
        bool isCandidate = string.IsNullOrWhiteSpace(path);
        if (isCandidate) path = candidatePreview;
        PreviewHint.Text = isCandidate ? "预览 · 点击下一张开始使用" : "应用于所有显示器";
        UpdateStarButton(path);
        if (path == previewPath) return;
        try
        {
            BitmapImage? image = string.IsNullOrWhiteSpace(path) ? null : await Task.Run(() => LoadPreview(path));
            if (version != refreshVersion || !IsVisible) return;
            previewPath = path;
            if (image == null) ClearPreview();
            else
            {
                Preview.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top, AlignmentX = AlignmentX.Center };
                EmptyPreview.Visibility = Visibility.Collapsed;
                PreviewCaption.Visibility = Visibility.Visible;
                PreviewActions.Visibility = Visibility.Visible;
                WallpaperName.Text = Path.GetFileName(path);
                UpdateStarButton(path);
            }
        }
        catch (Exception)
        {
            if (version == refreshVersion && IsVisible) ClearPreview();
        }
    }

    private void RefreshDesktopCore()
    {
        try
        {
            bool visible = DesktopIconService.IsVisible();
            DesktopSwitch.SelectedValue = visible.ToString();
            DesktopSwitch.IsEnabled = !app.IsBusy;
            DesktopSwitch.ToolTip = "控制所有桌面图标的显示状态";
        }
        catch (Exception exception)
        {
            DesktopSwitch.IsEnabled = false;
            DesktopSwitch.ToolTip = exception.Message;
        }
    }

    private void RefreshDesktop()
    {
        bool previous = syncing;
        syncing = true;
        try { RefreshDesktopCore(); } finally { syncing = previous; }
    }

    private void RefreshTaskbar()
    {
        bool previous = syncing;
        syncing = true;
        try { RefreshTaskbarCore(); } finally { syncing = previous; }
    }

    private void UpdateBusy()
    {
        NextButton.IsEnabled = !app.IsBusy && !string.IsNullOrWhiteSpace(app.Store.Snapshot().WallpaperFolder);
        PreviousButton.IsEnabled = !app.IsBusy && app.Wallpapers.CanGoPrevious;
        NextButtonLabel.Text = app.IsBusy ? "正在处理…" : "下一张";
        NextChevron.Visibility = app.IsBusy ? Visibility.Collapsed : Visibility.Visible;
        FolderButton.IsEnabled = !app.IsBusy;
        RefreshDesktop();
        RefreshTaskbar();
    }

    private void RefreshTaskbarCore()
    {
        try
        {
            string mode = app.Taskbar.Mode;
            TaskbarModes.SelectedValue = mode;
            TaskbarModes.IsEnabled = !app.IsBusy;
            TaskbarHidden.IsEnabled = app.Dock.Mode != "Hidden";
            TaskbarHidden.ToolTip = TaskbarHidden.IsEnabled ? "隐藏任务栏，保留 Dock 入口" : "请先将 Dock 改为始终显示或自动隐藏";
            TaskbarHint.Text = mode == "Hidden" ? "完全隐藏：鼠标移到底部也不会显示，可点击下方按钮恢复。" : "自动隐藏可从底部唤出；完全隐藏时不会从底部唤出。";
        }
        catch (Exception exception)
        {
            TaskbarModes.IsEnabled = false;
            TaskbarHint.Text = exception.Message;
        }
    }

    private async void OnChooseFolder(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFolderDialog { Title = "选择壁纸文件夹", Multiselect = false };
        string folder = app.Store.Snapshot().WallpaperFolder;
        if (Directory.Exists(folder)) dialog.InitialDirectory = folder;
        if (dialog.ShowDialog(this) != true) return;
        if (app.IsBusy)
        {
            app.SetStatus("请等待当前操作完成后再更改壁纸文件夹。");
            return;
        }
        try
        {
            if (!string.Equals(folder, dialog.FolderName, StringComparison.OrdinalIgnoreCase))
                app.Store.Update(settings =>
                {
                    settings.WallpaperFolder = dialog.FolderName;
                    settings.UsedWallpapers.Clear();
                    settings.WallpaperHistory.Clear();
                    // Keep the current image as a return point, but discard forward history from the old folder.
                    if (!string.IsNullOrWhiteSpace(settings.LastWallpaper)) settings.WallpaperHistory.Add(settings.LastWallpaper);
                    settings.WallpaperHistoryIndex = settings.WallpaperHistory.Count - 1;
                });
            app.SetStatus("壁纸文件夹已保存，点击「下一张」开始使用。");
            app.WallpaperEdges.Refresh();
            await RefreshAsync();
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private async void OnNextWallpaper(object sender, RoutedEventArgs args) => await app.NextWallpaperAsync();
    private async void OnPreviousWallpaper(object sender, RoutedEventArgs args) => await app.PreviousWallpaperAsync();

    private void OnWallpaperEdgeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || syncing || EdgeModeChoice.SelectedValue is not string mode || EdgeSizeChoice.SelectedValue is not string size) return;
        try
        {
            app.Store.Update(settings => { settings.WallpaperEdgeMode = mode; settings.WallpaperEdgeSize = size; });
            EdgeSizeChoice.IsEnabled = mode != "Off";
            app.WallpaperEdges.Refresh();
        }
        catch (Exception exception) { app.ReportError(exception); OnStateChanged(); }
    }

    private async void OnToggleDesktop(object sender, SelectionChangedEventArgs args)
    {
        if (ready && !syncing && sender is ComboBox toggle) await app.ToggleDesktopAsync((string?)toggle.SelectedValue == "True");
    }

    private void OnToggleStartup(object sender, SelectionChangedEventArgs args)
    {
        if (ready && !syncing && sender is ComboBox toggle) app.SetStartup((string?)toggle.SelectedValue == "True");
    }

    private void OnDockModeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ready && !syncing && sender is ComboBox { SelectedValue: string mode }) app.SetDockMode(mode);
    }

    private async void OnTaskbarModeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ready && !syncing && sender is ComboBox { SelectedValue: string mode }) await app.SetTaskbarModeAsync(mode);
    }

    private async void OnRestoreTaskbar(object sender, RoutedEventArgs args) => await app.SetTaskbarModeAsync("Always");

    private void RefreshDockSettings()
    {
        bool previous = syncing;
        syncing = true;
        try
        {
            var settings = app.Store.Snapshot();
            DockModes.SelectedValue = settings.DockMode;
            DockHidden.IsEnabled = !settings.TaskbarFullyHidden && !app.IsBusy;
            DockHidden.ToolTip = settings.TaskbarFullyHidden ? "请先恢复任务栏显示，再完全隐藏 Dock" : "完全隐藏 Dock，保留任务栏入口";
            if (!dockSaveTimer.IsEnabled)
            {
                DockHeightSlider.Value = settings.DockHeight;
                DockIconSlider.Maximum = settings.DockHeight - 12;
                DockIconSlider.Value = settings.DockIconSize;
                DockZoomSlider.Value = settings.DockMagnification;
                DockTransparencySlider.Value = 1 - settings.DockOpacity;
            }
            HoverHighlightChoice.SelectedValue = settings.DockHoverHighlight.ToString();
            HoverDotChoice.SelectedValue = settings.DockHoverDot.ToString();
            RefreshDotColor(settings.DockDotColor);
            DateTimeChoice.SelectedValue = settings.ShowDateTime.ToString();
            WeatherChoice.SelectedValue = settings.ShowWeather.ToString();
            WeatherLocationChoice.SelectedValue = settings.WeatherLocationMode;
            ManualWeatherPanel.Visibility = settings.WeatherLocationMode == "Manual" ? Visibility.Visible : Visibility.Collapsed;
            RefreshWeatherStatus();
            RefreshDockEntries();
        }
        finally { syncing = previous; }
    }

    private void RefreshDockEntries()
    {
        RenderGroupCards();
    }

    private void OnDockSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (!ready || syncing) return;
        DockIconSlider.Maximum = DockHeightSlider.Value - 12;
        dockSaveTimer.Stop();
        dockSaveTimer.Start();
    }

    private void OnDockOptionsChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || syncing) return;
        try
        {
            app.Store.Update(settings =>
            {
                settings.DockHoverHighlight = (string?)HoverHighlightChoice.SelectedValue == "True";
                settings.DockHoverDot = (string?)HoverDotChoice.SelectedValue == "True";
                settings.ShowDateTime = (string?)DateTimeChoice.SelectedValue == "True";
                settings.ShowWeather = (string?)WeatherChoice.SelectedValue == "True";
                settings.WeatherLocationMode = (string?)WeatherLocationChoice.SelectedValue ?? "System";
            });
            ManualWeatherPanel.Visibility = (string?)WeatherLocationChoice.SelectedValue == "Manual" ? Visibility.Visible : Visibility.Collapsed;
            app.Dock.Refresh();
            app.Weather.Configure();
            app.SetStatus("Dock 显示偏好已保存。");
        }
        catch (Exception exception) { app.ReportError(exception); RefreshDockSettings(); }
    }

    private void RefreshWeatherStatus()
    {
        if (!ready) return;
        var settings = app.Store.Snapshot();
        WeatherStatusText.Text = app.Weather.Text + (string.IsNullOrWhiteSpace(app.Weather.Detail) ? "" : " · " + app.Weather.Detail)
            + (settings.WeatherLocationMode == "Manual" && settings.WeatherCity.Length > 0 ? "\n已选城市：" + settings.WeatherCity : "");
    }

    private async void OnSearchCity(object sender, RoutedEventArgs args)
    {
        citySearch?.Cancel();
        using var request = new CancellationTokenSource();
        citySearch = request;
        CitySearchButton.IsEnabled = false;
        try
        {
            var cities = await WeatherService.SearchAsync(CitySearchText.Text, request.Token);
            if (request.IsCancellationRequested) return;
            bool previous = syncing;
            syncing = true;
            try { WeatherCityChoice.ItemsSource = cities; WeatherCityChoice.SelectedIndex = -1; }
            finally { syncing = previous; }
            app.SetStatus(cities.Count == 0 ? "未找到城市，请尝试完整名称或拼音。" : "请从下拉框选择对应城市。");
            WeatherCityChoice.IsDropDownOpen = cities.Count > 0;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) { app.ReportError(exception, "城市搜索失败，请检查名称和网络连接。"); }
        finally { if (ReferenceEquals(citySearch, request)) { citySearch = null; CitySearchButton.IsEnabled = true; } }
    }

    private void OnWeatherCityChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || syncing || WeatherCityChoice.SelectedItem is not WeatherCity city) return;
        try
        {
            app.Store.Update(settings => { settings.WeatherCity = city.Name; settings.WeatherLatitude = city.Latitude; settings.WeatherLongitude = city.Longitude; });
            app.Weather.Configure();
            RefreshWeatherStatus();
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private async void OnRefreshWeather(object sender, RoutedEventArgs args) => await app.Weather.RefreshAsync();

    private void OnAddGroup(object sender, RoutedEventArgs args)
    {
        try { app.Dock.AddGroup(GroupNameText.Text); GroupNameText.Clear(); }
        catch (Exception exception) { app.ReportError(exception); }
    }


    private void OnExportSettings(object sender, RoutedEventArgs args)
    {
        var dialog = new SaveFileDialog { Title = "导出 DeskCat 配置", Filter = "DeskCat 配置|*.json", FileName = "DeskCat-settings.json" };
        if (dialog.ShowDialog(this) != true) return;
        try { if (dockSaveTimer.IsEnabled) SaveDockAppearance(); app.Store.Export(dialog.FileName); app.SetStatus("配置已导出。"); }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private async void OnImportSettings(object sender, RoutedEventArgs args)
    {
        if (app.IsBusy) { app.SetStatus("请等待当前操作完成后再导入。"); return; }
        var dialog = new OpenFileDialog { Title = "导入 DeskCat 配置", Filter = "DeskCat 配置|*.json" };
        if (dialog.ShowDialog(this) != true || app.IsBusy) return;
        try
        {
            if (dockSaveTimer.IsEnabled) SaveDockAppearance();
            citySearch?.Cancel();
            var imported = app.Store.Import(dialog.FileName);
            app.WallpaperEdges.Refresh();
            previewPath = "";
            app.Themes.Apply();
            app.Dock.Refresh();
            app.Weather.Configure();
            await app.ApplyImportedWallpaperAsync(imported);
            await RefreshAsync();
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private async void OnResetSettings(object sender, RoutedEventArgs args)
    {
        if (app.IsBusy) { app.SetStatus("请等待当前操作完成后再重置。"); return; }
        bool confirmed = ConfirmWindow.Ask(this, "重置所有配置",
            "将恢复 DeskCat 的默认设置，包括主题、壁纸文件夹与切换进度、Dock 入口与外观、天气、显示偏好和登录自启动，并把桌面图标恢复为显示、任务栏恢复为始终显示，同时补全默认文件夹中缺失的内置壁纸。\n\n不会删除你在自定义文件夹中的壁纸，也不会清空收纳箱。当前桌面壁纸保持不变。当前配置会备份为 settings.json.before-reset.json。\n\n此操作不可撤销，是否继续？",
            "重置");
        if (!confirmed || app.IsBusy) return;
        dockSaveTimer.Stop();
        citySearch?.Cancel();
        previewPath = "";
        await app.ResetConfigurationAsync();
        await RefreshAsync();
    }

    private void SaveDockAppearance()
    {
        dockSaveTimer.Stop();
        try
        {
            app.Dock.UpdateAppearance(DockHeightSlider.Value, DockIconSlider.Value, DockZoomSlider.Value, DockTransparencySlider.Value);
            app.SetStatus("Dock 外观已保存。");
        }
        catch (Exception exception) { app.ReportError(exception); RefreshDockSettings(); }
    }

    private void OnAddDockApps(object sender, RoutedEventArgs args)
    {
        try
        {
            var picker = new AppPickerWindow { Owner = this };
            if (picker.ShowDialog() == true) app.Dock.Add(picker.SelectedEntries);
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private void OnAddDockFiles(object sender, RoutedEventArgs args)
    {
        try
        {
            var dialog = new OpenFileDialog { Title = "添加到 Dock", Multiselect = true, DereferenceLinks = false };
            if (dialog.ShowDialog(this) == true) app.Dock.Add(dialog.FileNames.Select(ShellEntryService.FromPath).ToArray());
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private void OnAddDockFolder(object sender, RoutedEventArgs args)
    {
        try
        {
            var dialog = new OpenFolderDialog { Title = "添加文件夹到 Dock" };
            if (dialog.ShowDialog(this) == true) app.Dock.Add(new[] { ShellEntryService.FromPath(dialog.FolderName) });
        }
        catch (Exception exception) { app.ReportError(exception); }
    }


    private void OnToggleSidebar(object sender, RoutedEventArgs args)
    {
        bool collapsed = !NavigationIconsOnly;
        try
        {
            app.Store.Update(settings => settings.NavigationIconsOnly = collapsed);
            ApplySidebar(collapsed, SystemParameters.ClientAreaAnimation);
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private void ApplySidebar(bool collapsed, bool animate)
    {
        NavigationIconsOnly = collapsed;
        SidebarToggle.ToolTip = collapsed ? "展开侧边栏" : "收起侧边栏";
        SidebarFooter.Visibility = Visibility.Visible;
        SidebarFooter.Measure(new Size(182, double.PositiveInfinity));
        if (double.IsNaN(FooterViewport.Height)) FooterViewport.Height = SidebarFooter.DesiredSize.Height;
        Animate(FooterViewport, HeightProperty, collapsed ? 0 : SidebarFooter.DesiredSize.Height);
        Animate(Sidebar, WidthProperty, collapsed ? 88 : 206);
        Animate(LogoViewport, WidthProperty, collapsed ? 57 : 164);
        Animate(SloganRow, HeightProperty, collapsed ? 0 : 32);
        Animate(SloganRow, OpacityProperty, collapsed ? 0 : 1);
        Animate(SidebarFooter, OpacityProperty, collapsed ? 0 : 1);
        double direction = collapsed ? -1 : 1;
        var flip = Transition(ToggleDirection.ScaleX, direction);
        ToggleDirection.ScaleX = direction;
        ToggleDirection.BeginAnimation(ScaleTransform.ScaleXProperty, flip);
        if (collapsed && !animate) SidebarFooter.Visibility = Visibility.Collapsed;

        DoubleAnimation? Transition(double from, double to) => animate
            ? new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(220))
              { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop }
            : null;

        void Animate(FrameworkElement element, DependencyProperty property, double target)
        {
            var animation = Transition((double)element.GetValue(property), target);
            if (element == SidebarFooter && collapsed && animation != null)
                animation.Completed += (_, _) => { if (NavigationIconsOnly) SidebarFooter.Visibility = Visibility.Collapsed; };
            element.SetValue(property, target);
            element.BeginAnimation(property, animation);
        }
    }

    private void OnIconStyleChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || syncing || IconStyleChoice.SelectedValue is not string style) return;
        try
        {
            app.Store.Update(settings => settings.IconStyle = style);
            app.WallpaperEdges.Refresh();
        }
        catch (Exception exception) { app.ReportError(exception); OnStateChanged(); }
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || syncing || sender is not ComboBox { SelectedValue: string theme }) return;
        try
        {
            app.Themes.SetTheme(theme);
            app.SetStatus("主题已保存。" + (theme == "System" ? "将随 Windows 应用主题自动变化。" : ""));
        }
        catch (Exception exception)
        {
            app.ReportError(exception);
            OnStateChanged();
        }
    }

    private void OnNavigate(object sender, RoutedEventArgs args)
    {
        if (!ready || sender is not RadioButton { Tag: string page }) return;
        WallpaperPage.Visibility = page == "Wallpaper" ? Visibility.Visible : Visibility.Collapsed;
        DesktopPage.Visibility = page == "Desktop" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        DockPage.Visibility = page == "Dock" ? Visibility.Visible : Visibility.Collapsed;
        FrameworkElement selected = page switch
        {
            "Wallpaper" => WallpaperPage, "Desktop" => DesktopPage,
            "Dock" => DockPage, _ => SettingsPage
        };
        selected.BeginAnimation(OpacityProperty, SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(170)) { FillBehavior = FillBehavior.Stop }
            : null);
        if (page == "Desktop") RefreshTaskbar();
        if (page == "Dock") RefreshDockSettings();
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        citySearch?.Cancel();
        if (dockSaveTimer.IsEnabled) SaveDockAppearance();
        if (app.IsExiting) return;
        args.Cancel = true;
        Hide();
        refreshVersion++;
        ClearPreview();
    }

    private void OnSourceInitialized(object? sender, EventArgs args)
    {
        app.Themes.ApplyTitleBar(this);
        brandIcons = new WindowBrandIcons(this);
    }


    private void OnStarredChanged()
    {
        Dispatcher.BeginInvoke(new Action(() => UpdateStarButton(previewPath)));
    }

    private void UpdateStarButton(string path)
    {
        if (StarButton == null) return;
        bool starred = !string.IsNullOrWhiteSpace(path) && app.Starred.IsStarred(path);
        StarButton.Tag = starred ? "Starred" : "";
        StarButton.ToolTip = starred ? "取消收藏当前壁纸" : "收藏当前壁纸";
        StarButton.IsEnabled = !string.IsNullOrWhiteSpace(path);
        ViewerButton.IsEnabled = !string.IsNullOrWhiteSpace(path);
    }

    private async void OnToggleStar(object sender, RoutedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(previewPath)) return;
        PlayJelly(StarButton);
        try
        {
            bool starred = await app.Starred.ToggleAsync(previewPath);
            UpdateStarButton(previewPath);
            app.SetStatus(starred ? "已放入收藏壁纸。" : "已从收藏中移除。");
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private void OnPreviewRightClick(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Right) return;
        // Opens for the whole preview, including the magnifier and star buttons on top.
        // Open after this mouse-up finishes, so a right-click on the star or magnifier button does not dismiss it again.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            PreviewMenu.PlacementTarget = Preview;
            PreviewMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            PreviewMenu.IsOpen = true;
        }));
        args.Handled = true;
    }

    private void OnOpenStarredFolder(object sender, RoutedEventArgs args)
    {
        try { StarredService.OpenFolder(); }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private void OnOpenViewer(object sender, RoutedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(previewPath)) return;
        PlayJelly(ViewerButton);
        try
        {
            if (viewerWindow != null)
            {
                if (viewerWindow.WindowState == WindowState.Minimized) viewerWindow.WindowState = WindowState.Normal;
                viewerWindow.Activate();
                return;
            }
            viewerWindow = new WallpaperViewerWindow(app, previewPath);
            if (IsVisible) viewerWindow.Owner = this;
            viewerWindow.Closed += (_, _) => viewerWindow = null;
            viewerWindow.Show();
        }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private static void PlayJelly(Button? button)
    {
        if (button == null) return;
        button.ApplyTemplate();
        if (button.Template?.FindName("Chrome", button) is not FrameworkElement chrome) return;
        if (chrome.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform(1, 1);
            chrome.RenderTransformOrigin = new Point(0.5, 0.5);
            chrome.RenderTransform = scale;
        }

        var x = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420), FillBehavior = FillBehavior.Stop };
        x.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0)));
        x.KeyFrames.Add(new EasingDoubleKeyFrame(0.82, KeyTime.FromPercent(0.22)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        x.KeyFrames.Add(new EasingDoubleKeyFrame(1.16, KeyTime.FromPercent(0.48)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } });
        x.KeyFrames.Add(new EasingDoubleKeyFrame(0.94, KeyTime.FromPercent(0.72)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } });
        x.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });

        var y = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420), FillBehavior = FillBehavior.Stop };
        y.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0)));
        y.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromPercent(0.22)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        y.KeyFrames.Add(new EasingDoubleKeyFrame(0.86, KeyTime.FromPercent(0.48)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } });
        y.KeyFrames.Add(new EasingDoubleKeyFrame(1.06, KeyTime.FromPercent(0.72)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } });
        y.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, x);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, y);
    }

    private void ClearPreview()
    {
        Preview.SetResourceReference(Border.BackgroundProperty, "SelectedBrush");
        EmptyPreview.Visibility = Visibility.Visible;
        PreviewCaption.Visibility = Visibility.Collapsed;
        PreviewActions.Visibility = Visibility.Collapsed;
        previewPath = "";
        UpdateStarButton("");
    }

    private static BitmapImage LoadPreview(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 1440;
        image.EndInit();
        image.Freeze();
        return image;
    }
}


