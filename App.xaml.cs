using System;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using DeskCat.Services;

namespace DeskCat;

public partial class App : Application
{
    private Mutex? instanceMutex;
    private bool ownsMutex;
    private EventWaitHandle? activationEvent;
    private RegisteredWaitHandle? activationWait;
    private TrayService? tray;
    private MainWindow? settingsWindow;

    public SettingsStore Store { get; private set; } = null!;
    public ThemeService Themes { get; private set; } = null!;
    public WallpaperService Wallpapers { get; private set; } = null!;
    internal WallpaperEdgeService WallpaperEdges { get; private set; } = null!;
    public DockService Dock { get; private set; } = null!;
    public WeatherService Weather { get; private set; } = null!;
    public TaskbarVisibilityService Taskbar { get; private set; } = null!;
    public bool IsExiting { get; private set; }
    public bool IsBusy { get; private set; }
    public string Status { get; private set; } = "正在托盘中运行";
    public bool StatusIsError { get; private set; }
    public event Action? StateChanged;
    public event Action? BusyChanged;

    protected override async void OnStartup(StartupEventArgs args)
    {
        base.OnStartup(args);
        bool loginStartup = args.Args.Contains("--startup", StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Environment.OSVersion.Version.Build < 22000)
                throw new InvalidOperationException("DeskCat 第一版需要 Windows 11 或更高版本。");
            string identity = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
            string instanceName = @"Local\DeskCat-" + identity;
            instanceMutex = new Mutex(false, instanceName);
            try { ownsMutex = instanceMutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex)
            {
                if (!loginStartup) NotifyExistingInstance(instanceName + "-activate");
                Shutdown();
                return;
            }

            activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + "-activate");
            Store = new SettingsStore();
            Themes = new ThemeService(Store);
            Wallpapers = new WallpaperService(Store);
            try { await Wallpapers.InitializeDefaultsAsync(); }
            catch (Exception exception) { ReportError(exception, "默认壁纸初始化失败：" + exception.Message); }
            Taskbar = new TaskbarVisibilityService(Store);
            Weather = new WeatherService(Store);
            Dock = new DockService(this);
            tray = new TrayService(this);
            WallpaperEdges = new WallpaperEdgeService(this);
            Dock.Start();
            activationWait = ThreadPool.RegisterWaitForSingleObject(activationEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(() => ShowWindow())), null, Timeout.Infinite, false);

            if (!Store.Snapshot().FirstRunCompleted)
            {
                try
                {
                    StartupService.SetEnabled(true);
                    Store.Update(settings => settings.FirstRunCompleted = true);
                }
                catch (Exception exception) { ReportError(exception, "无法开启开机自启动，可稍后在设置中重试。"); }
            }
            if (Store.LoadWarning != null) SetStatus(Store.LoadWarning, true);
            if (loginStartup)
            {
                if (!string.IsNullOrWhiteSpace(Store.Snapshot().WallpaperFolder)) await NextWallpaperAsync();
                else tray.Notify("请打开 DeskCat，选择一个壁纸文件夹。");
            }
            else ShowWindow();
            Weather.Configure();
            SetBusy(true);
            try { await Taskbar.StartAsync(); }
            catch (Exception exception) { ReportError(exception, "任务栏模式恢复失败：" + exception.Message); }
            finally { SetBusy(false); }
            Dock.Start();
            StateChanged?.Invoke();
        }
        catch (Exception exception)
        {
            Log(exception);
            MessageBox.Show("DeskCat 无法启动：\n" + exception.Message, "DeskCat", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    public void ShowWindow(bool openSettings = false)
    {
        if (IsExiting) return;
        settingsWindow ??= new MainWindow(this);
        MainWindow = settingsWindow;
        settingsWindow.Show();
        if (settingsWindow.WindowState == WindowState.Minimized) settingsWindow.WindowState = WindowState.Normal;
        if (openSettings) settingsWindow.ShowSettings();
        settingsWindow.Activate();
    }

    public async Task NextWallpaperAsync(bool notifyOnError = false)
    {
        if (IsBusy) return;
        SetBusy(true);
        SetStatus("正在选择下一张壁纸…");
        try { SetStatus(await Wallpapers.NextAsync()); }
        catch (Exception exception) { ReportError(exception, notify: notifyOnError); }
        finally
        {
            SetBusy(false);
            StateChanged?.Invoke();
        }
    }

    public async Task PreviousWallpaperAsync(bool notifyOnError = false)
    {
        if (IsBusy) return;
        SetBusy(true);
        try { SetStatus(await Wallpapers.PreviousAsync()); }
        catch (Exception exception) { ReportError(exception, notify: notifyOnError); }
        finally { SetBusy(false); StateChanged?.Invoke(); }
    }

    public async Task ToggleDesktopAsync(bool? desired = null)
    {
        if (IsBusy) return;
        SetBusy(true);
        try
        {
            bool visible = desired ?? !DesktopIconService.IsVisible();
            await DesktopIconService.SetVisibleAsync(visible);
            SetStatus(visible ? "桌面图标已显示。" : "桌面图标已隐藏，文件仍保留在原处。");
        }
        catch (Exception exception) { ReportError(exception); }
        finally
        {
            SetBusy(false);
            StateChanged?.Invoke();
        }
    }

    public async Task SetTaskbarModeAsync(string mode)
    {
        if (IsBusy) return;
        SetBusy(true);
        try
        {
            await Taskbar.SetModeAsync(mode);
            Dock.Start();
            SetStatus(mode == "Hidden" ? "任务栏已完全隐藏，可在本页或 Dock 右键菜单恢复。" : mode == "AutoHide" ? "任务栏已设为自动隐藏。" : "任务栏已恢复始终显示。");
        }
        catch (Exception exception) { ReportError(exception); }
        finally
        {
            SetBusy(false);
            StateChanged?.Invoke();
        }
    }

    public async Task ResetConfigurationAsync()
    {
        if (IsBusy) return;
        SetBusy(true);
        try
        {
            bool restoreTaskbar = Store.Snapshot().TaskbarFullyHidden;
            Store.ResetToDefaults();
            string? warning = null;
            try { await Wallpapers.InitializeDefaultsAsync(); }
            catch (Exception exception)
            {
                Log(exception);
                warning = "默认壁纸初始化失败：" + exception.Message;
            }

            try { StartupService.SetEnabled(true); }
            catch (Exception exception)
            {
                Log(exception);
                warning = (warning == null ? "" : warning.TrimEnd('。') + "。") + "登录自启动未能自动开启，可稍后在设置中重试。";
            }

            Themes.Apply();
            WallpaperEdges.Refresh();
            Dock.Refresh();
            Weather.Configure();
            if (restoreTaskbar)
            {
                try { await Taskbar.SetModeAsync("Always"); }
                catch (Exception exception)
                {
                    Log(exception);
                    warning = (warning == null ? "" : warning.TrimEnd('。') + "。") + "任务栏未能恢复显示：" + exception.Message;
                }
            }

            string message = "已恢复默认设置。当前桌面壁纸与收纳箱内容未改动，可点击「下一张」开始使用默认壁纸。";
            if (warning != null) message += warning.TrimEnd('。') + "。";
            SetStatus(message, warning != null);
        }
        catch (Exception exception) { ReportError(exception); }
        finally
        {
            SetBusy(false);
            StateChanged?.Invoke();
        }
    }

    public void SetStartup(bool enabled)
    {
        try
        {
            StartupService.SetEnabled(enabled);
            SetStatus(enabled ? "已开启登录自启动，并在登录后切换一次壁纸。" : "已关闭登录自启动。");
        }
        catch (Exception exception) { ReportError(exception); }
        StateChanged?.Invoke();
    }

    public void SetDockMode(string mode)
    {
        if (IsBusy) { StateChanged?.Invoke(); return; }
        try
        {
            Dock.SetMode(mode);
            SetStatus(mode == "Hidden" ? "Dock 已完全隐藏，可在 Dock 页恢复显示。" : "Dock 显示模式已更新。");
        }
        catch (Exception exception) { ReportError(exception, "Dock：" + exception.Message); }
        StateChanged?.Invoke();
    }

    public void RevealDock()
    {
        try { Dock.Reveal(); }
        catch (Exception exception) { ReportError(exception, "Dock：" + exception.Message); }
        StateChanged?.Invoke();
    }

    public void ShowDockPage()
    {
        ShowWindow();
        settingsWindow?.ShowDock();
    }

    public void SetStatus(string message, bool error = false)
    {
        Status = message;
        StatusIsError = error;
        settingsWindow?.UpdateStatus();
    }

    public void ReportError(Exception exception, string? friendlyMessage = null, bool notify = false)
    {
        Log(exception);
        string message = friendlyMessage ?? (exception is System.Runtime.InteropServices.COMException
            ? "Windows 未能设置壁纸，请检查图片及系统个性化设置后重试。"
            : exception.Message);
        SetStatus(message, true);
        if (notify || settingsWindow?.IsVisible != true) tray?.Notify(message);
    }

    public void ExitApplication()
    {
        if (IsBusy) return;
        IsExiting = true;
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs args)
    {
        IsExiting = true;
        base.OnSessionEnding(args);
    }

    protected override void OnExit(ExitEventArgs args)
    {
        IsExiting = true;
        activationWait?.Unregister(null);
        activationEvent?.Dispose();
        WallpaperEdges?.Dispose();
        tray?.Dispose();
        Dock?.Dispose();
        Weather?.Dispose();
        Taskbar?.Dispose();
        Themes?.Dispose();
        if (ownsMutex) instanceMutex?.ReleaseMutex();
        instanceMutex?.Dispose();
        base.OnExit(args);
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        BusyChanged?.Invoke();
    }

    private static void NotifyExistingInstance(string name)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (EventWaitHandle.TryOpenExisting(name, out EventWaitHandle? existing))
            {
                using (existing) existing.Set();
                return;
            }
            Thread.Sleep(50);
        }
    }

    private static void Log(Exception exception)
    {
        try
        {
            string directory = AppDataFolder.Root;
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "errors.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Move(path, path + ".previous", true);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {exception}{Environment.NewLine}");
        }
        catch (Exception) { }
    }
}
