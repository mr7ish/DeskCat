using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using DeskCat.Models;

namespace DeskCat.Services;

public sealed record ApplicationWindow(IntPtr Handle, string Title);

public sealed class WindowActivationService : IDisposable
{
    private readonly ConcurrentDictionary<IntPtr, long> lastActive = new();
    private readonly WinEventCallback foregroundCallback;
    private readonly IntPtr foregroundHook;

    public WindowActivationService()
    {
        foregroundCallback = (_, _, window, _, _, _, _) =>
        {
            try
            {
                if (window == IntPtr.Zero) return;
                lastActive[window] = Environment.TickCount64;
                if (lastActive.Count > 512)
                    foreach (IntPtr handle in lastActive.Keys)
                        if (!IsWindow(handle)) lastActive.TryRemove(handle, out _);
            }
            catch (Exception exception) { ErrorLog.Write(exception); }
        };
        foregroundHook = SetWinEventHook(3, 3, IntPtr.Zero, foregroundCallback, 0, 0, 2);
    }

    public async Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(DockEntry entry)
    {
        LaunchIdentity identity = await ShellEntryService.OnStaAsync(() => ShellEntryService.Resolve(entry));
        if (!identity.IsApplication) return Array.Empty<ApplicationWindow>();
        return await Task.Run(() => FindWindows(identity));
    }

    public async Task OpenAsync(DockEntry entry)
    {
        IReadOnlyList<ApplicationWindow> windows = await FindWindowsAsync(entry);
        ApplicationWindow? clickable = windows.FirstOrDefault(window => IsClickableFrame(window.Handle));
        if (clickable != null)
        {
            await ActivateAsync(clickable.Handle);
            return;
        }

        ApplicationWindow? minimized = windows.FirstOrDefault(window => IsIconic(window.Handle) && IsUserAppWindow(window.Handle, includeHidden: true, out _));
        if (minimized != null)
        {
            await ActivateAsync(minimized.Handle);
            return;
        }

        LaunchIdentity identity = await ShellEntryService.OnStaAsync(() => ShellEntryService.Resolve(entry));

        // Hidden classic Win32 frames can be shown directly. Do not ShowWindow a
        // hidden, non-minimized Chromium/Electron frame: Aliyun Drive keeps an
        // 800x600 TOPMOST preload that already has a RenderWidgetHost, and showing
        // it produces a black, empty window. QQ NT similarly has hollow preloads.
        // The real tray main frame often has its input widget reparented off, so
        // HasInputWidget is not a safe test. Let the app show itself (tray callback
        // or single-instance launch) instead.
        ApplicationWindow? hidden = windows.FirstOrDefault(window => !IsChromiumFrame(window.Handle));
        if (hidden != null)
        {
            await ActivateAsync(hidden.Handle);
            return;
        }

        // QQ-style restore: only spoof tray mouse messages when the app has a
        // tray host and does not keep a custom BrowserWindow as its tray menu.
        // Aliyun Drive uses a ~200x372 TOPMOST menu window; QQ only has a 32x39
        // TOPMOST helper, which is not a menu, so it still uses the tray callback.
        bool customTrayMenu = HasCustomElectronTrayMenu(identity);

        // Apps with a custom HTML tray menu (Aliyun Drive): a second launch of
        // the shortcut often does nothing, because the existing instance does
        // not show a window that was closed to the tray. A single left click
        // (DOWN+UP) is what the user would do on the tray icon to open the
        // window. Do not send the QQ double-click sequence: that is what
        // previously left the HTML "Quit" menu unable to work.
        if (identity.IsApplication && customTrayMenu)
        {
            if (await TryRestoreViaTrayAsync(identity, doubleClick: false))
                return;
            AllowForegroundForIdentity(identity);
            StartEntry(entry);
            if (await WaitForClickableFrameAsync(identity))
                return;
            return;
        }

        if (identity.IsApplication && await TryRestoreViaTrayAsync(identity, doubleClick: true))
            return;

        if (IsIdentityRunning(identity) && HasElectronNotifyIconHost(identity))
            throw new InvalidOperationException("应用已在运行，但未能从托盘唤起可点击的窗口。请点击系统托盘中的图标。");

        AllowForegroundForIdentity(identity);
        StartEntry(entry);
    }

    public static async Task ActivateAsync(IntPtr handle)
    {
        if (!IsWindow(handle)) throw new InvalidOperationException("该窗口已关闭，请重新点击应用。");
        if (IsIconic(handle))
        {
            ShowWindow(handle, 9); // SW_RESTORE only when minimized
            await Task.Delay(60);
        }
        else if (!IsWindowVisible(handle) || IsCloaked(handle))
        {
            // Hidden, not minimized: SW_SHOWNORMAL. SW_RESTORE on an Electron
            // helper can map a surface without its input widget, leaving a
            // visible QQ window whose close/title-bar buttons do not receive clicks.
            ShowWindow(handle, 1); // SW_SHOWNORMAL
            await Task.Delay(60);
            if (!IsWindowVisible(handle)) ShowWindow(handle, 5); // SW_SHOW
            ShowInputChildren(handle);
        }

        IntPtr popup = GetLastActivePopup(handle);
        if (popup != IntPtr.Zero && popup != handle && IsWindowVisible(popup) && IsUserAppWindow(popup, includeHidden: false, out _))
            handle = popup;
        if (IsIconic(handle)) ShowWindow(handle, 9);
        BringToFront(handle);
        await Task.Delay(120);
        if (GetForegroundWindow() == handle) return;
        var flash = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle, Flags = 3, Count = 3 };
        FlashWindowEx(ref flash);
        throw new InvalidOperationException("Windows 未允许切换到已有窗口，已闪烁提示。请点击系统任务栏中的应用窗口。");
    }

    private IReadOnlyList<ApplicationWindow> FindWindows(LaunchIdentity identity)
    {
        var matches = new List<(ApplicationWindow Window, int Score)>();
        var processes = new Dictionary<uint, (string Path, string AppId)>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint processId);
            if (processId == (uint)Environment.ProcessId) return true;
            if (!IsUserAppWindow(window, includeHidden: true, out string title)) return true;

            string windowAppId = ReadWindowAppId(window);
            bool matched = !string.IsNullOrEmpty(identity.AppId) && string.Equals(windowAppId, identity.AppId, StringComparison.OrdinalIgnoreCase);
            // Always also try the exe path. Chrome/Edge window AUMIDs are often
            // profile-specific (Chrome vs Chrome.<id>) and will not equal the
            // shortcut's System.AppUserModel.ID; skipping path matching in that
            // case used to miss a visible tab window entirely.
            if (!matched) matched = MatchesProcess(processId, identity, processes);
            if (!matched)
            {
                EnumChildWindows(window, (child, _) =>
                {
                    GetWindowThreadProcessId(child, out uint childId);
                    matched = MatchesProcess(childId, identity, processes);
                    return !matched;
                }, IntPtr.Zero);
            }
            if (!matched) return true;
            matches.Add((new ApplicationWindow(window, title), ScoreWindow(window, title.Length, IsWindowVisible(window), IsCloaked(window))));
            return true;
        }, IntPtr.Zero);
        return DeduplicateWindows(matches
            .OrderByDescending(match => match.Score)
            .ThenByDescending(match => lastActive.GetValueOrDefault(match.Window.Handle))
            .Select(match => match.Window)
            .ToArray());
    }

    /// <summary>
    /// Electron/Chromium apps often keep a hidden preload BrowserWindow with the
    /// same title as the real UI. Those are one window, not two documents.
    /// Keep every visible or minimized window (independent chats or documents).
    /// Drop hidden, non-minimized duplicates that share a title with a user-facing
    /// window. If a title group is only hidden preloads, keep the highest-scored
    /// one so OpenAsync still has a candidate.
    /// </summary>
    private static IReadOnlyList<ApplicationWindow> DeduplicateWindows(IReadOnlyList<ApplicationWindow> windows)
    {
        if (windows.Count <= 1) return windows;

        var facingTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ApplicationWindow window in windows)
        {
            if (IsUserFacingWindow(window.Handle))
                facingTitles.Add(window.Title.Trim());
        }

        var hiddenTitleUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ApplicationWindow>();
        foreach (ApplicationWindow window in windows)
        {
            if (IsUserFacingWindow(window.Handle))
            {
                result.Add(window);
                continue;
            }
            string title = window.Title.Trim();
            if (facingTitles.Contains(title)) continue;
            if (!hiddenTitleUsed.Add(title)) continue;
            result.Add(window);
        }
        return result;
    }

    /// <summary>
    /// A window the user can already see or restore from the taskbar: visible
    /// (and not cloaked) or minimized. Hidden preloads are not listed in the menu.
    /// </summary>
    public static bool IsUserFacingWindow(IntPtr window)
    {
        if (!IsWindow(window)) return false;
        if (IsIconic(window)) return true;
        // Visible but cloaked is still a real window (for example on another
        // virtual desktop). Hidden Electron preloads are not visible.
        return IsWindowVisible(window);
    }

    /// <summary>
    /// A genuine interactive top-level app window the user would expect in a Dock:
    /// enabled, reasonably sized, titled, not a tool/no-activate/transparent
    /// helper, and not an Electron/Chromium host or message window.
    /// Hidden windows are allowed so tray apps can be restored; they still
    /// have to look like a real panel, not a 0x0 notify-icon host.
    /// </summary>
    private static bool IsUserAppWindow(IntPtr window, bool includeHidden, out string title)
    {
        title = "";
        if (GetWindow(window, 4) != IntPtr.Zero) return false;
        if (!IsWindowEnabled(window)) return false;

        var className = new StringBuilder(256);
        GetClassName(window, className, className.Capacity);
        if (IsIgnoredWindowClass(className.ToString())) return false;

        int ex = GetWindowLong(window, -20);
        const int toolWindow = 0x00000080, noActivate = 0x08000000, transparent = 0x00000020;
        if ((ex & (toolWindow | noActivate | transparent)) != 0) return false;

        bool visible = IsWindowVisible(window);
        bool cloaked = IsCloaked(window);
        bool iconic = IsIconic(window);
        if (!includeHidden && !visible && !iconic) return false;
        if (!includeHidden && cloaked && !iconic) return false;

        var text = new StringBuilder(1024);
        GetWindowText(window, text, text.Capacity);
        title = text.ToString();
        if (string.IsNullOrWhiteSpace(title)) return false;

        if (!TryGetWindowSize(window, iconic, out int width, out int height)) return false;
        if (width < 200 || height < 150) return false;

        // Chrome_WidgetWin_0 is a host/surface, never a restorable frame.
        // Hidden Electron preloads (QQ NT) can be a large titled WidgetWin_1
        // with only an Intermediate D3D child - do not treat those as restorable.
        // Official Chrome/Edge keep Chrome_RenderWidgetHostHWND on a sibling
        // tool host, so a visible or minimized WidgetWin_1 is still the real tab
        // window and must be accepted even without a child input widget.
        if (className.ToString() == "Chrome_WidgetWin_0") return false;
        if (IsChromiumFrame(window) && !HasInputWidget(window) && !IsUserFacingWindow(window))
            return false;
        if (IsLikelyTrayFlyout(window)) return false;
        return true;
    }

    /// <summary>
    /// Compact TOPMOST windows used as Electron tray context menus, toasts, or
    /// hover flyouts (for example Aliyun Drive's ~200x372 hidden menu). These are
    /// not restorable app frames and must not be ShowWindow'd or listed in the Dock.
    /// </summary>
    private static bool IsLikelyTrayFlyout(IntPtr window)
    {
        if (IsIconic(window)) return false;
        int ex = GetWindowLong(window, -20);
        if ((ex & 0x00000008) == 0) return false;
        if (!TryGetWindowSize(window, false, out int width, out int height)) return false;
        // Must be large enough to be a context menu (Aliyun Drive ~200x372),
        // but not a main panel. Tiny TOPMOST WidgetWin_1 helpers (QQ 32x39)
        // are not custom HTML tray menus; treating them as such skipped the
        // tray callback and Process.Start opened a second QQ login window.
        if (width < 120 || height < 80) return false;
        return width < 480 || height < 400;
    }

    private static void AllowForegroundForIdentity(LaunchIdentity identity)
    {
        var processes = new Dictionary<uint, (string Path, string AppId)>();
        var granted = new HashSet<uint>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint processId);
            if (processId == 0 || !granted.Add(processId)) return true;
            if (!MatchesProcess(processId, identity, processes)) return true;
            AllowSetForegroundWindow(processId);
            return true;
        }, IntPtr.Zero);
    }

    private static bool HasCustomElectronTrayMenu(LaunchIdentity identity)
    {
        var processes = new Dictionary<uint, (string Path, string AppId)>();
        bool found = false;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint processId);
            if (!MatchesProcess(processId, identity, processes)) return true;
            var className = new StringBuilder(256);
            GetClassName(window, className, className.Capacity);
            if (!className.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return true;
            if (!IsLikelyTrayFlyout(window)) return true;
            found = true;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static bool IsIgnoredWindowClass(string className)
    {
        if (string.IsNullOrEmpty(className)) return true;
        if (className is "IME" or "MSCTFIME UI" or "tooltips_class32" or "SysShadow" or "#32768" or
            "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or
            "NotifyIconOverflowWindow" or "DummyDWMListenerWindow" or
            "Electron_NotifyIconHostWindow" or "Base_PowerMessageWindow" or
            "GDI+ Hook Window Class" or "Chrome_WidgetWin_0") return true;
        if (className.Contains("NotifyIcon", StringComparison.OrdinalIgnoreCase)) return true;
        if (className.Contains("MessageWindow", StringComparison.OrdinalIgnoreCase)) return true;
        if (className.Contains("GDI+ Hook", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool IsCloaked(IntPtr window)
    {
        DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int));
        return cloaked != 0;
    }

    private static bool TryGetWindowSize(IntPtr window, bool iconic, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (iconic)
        {
            var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
            if (!GetWindowPlacement(window, ref placement)) return false;
            width = placement.Normal.Right - placement.Normal.Left;
            height = placement.Normal.Bottom - placement.Normal.Top;
            return true;
        }
        if (!GetWindowRect(window, out Rect bounds)) return false;
        width = bounds.Right - bounds.Left;
        height = bounds.Bottom - bounds.Top;
        return true;
    }

    private static int ScoreWindow(IntPtr window, int titleLength, bool visible, bool cloaked)
    {
        int score = 0;
        if (titleLength > 0) score += 4;
        if (visible) score += 3;
        if (!cloaked) score += 1;
        if (HasInputWidget(window)) score += 6;
        int ex = GetWindowLong(window, -20);
        const int appWindow = 0x00040000;
        if ((ex & appWindow) != 0) score += 3;
        if (TryGetWindowSize(window, IsIconic(window), out int width, out int height))
        {
            if (width >= 200 && height >= 150) score += 8;
            else if (width >= 120 && height >= 80) score += 2;
        }
        var className = new StringBuilder(256);
        GetClassName(window, className, className.Capacity);
        // Chromium's interactive top-level frame is typically WidgetWin_1.
        if (className.ToString() == "Chrome_WidgetWin_1") score += 3;
        return score;
    }

    private static bool HasInputWidget(IntPtr window)
    {
        bool found = false;
        EnumChildWindows(window, (child, _) =>
        {
            var className = new StringBuilder(256);
            GetClassName(child, className, className.Capacity);
            if (className.ToString() == "Chrome_RenderWidgetHostHWND") { found = true; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static bool IsIdentityRunning(LaunchIdentity identity)
    {
        var processes = new Dictionary<uint, (string Path, string AppId)>();
        bool running = false;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint processId);
            if (processId == (uint)Environment.ProcessId) return true;
            if (!MatchesProcess(processId, identity, processes)) return true;
            running = true;
            return false;
        }, IntPtr.Zero);
        return running;
    }

    private static bool IsChromiumFrame(IntPtr window)
    {
        var className = new StringBuilder(256);
        GetClassName(window, className, className.Capacity);
        return className.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal);
    }

    private static bool HasVisibleInputWidget(IntPtr window)
    {
        bool found = false;
        EnumChildWindows(window, (child, _) =>
        {
            if (!IsWindowVisible(child)) return true;
            var className = new StringBuilder(256);
            GetClassName(child, className, className.Capacity);
            if (className.ToString() == "Chrome_RenderWidgetHostHWND") { found = true; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static bool IsClickableFrame(IntPtr window)
    {
        if (!IsWindow(window) || !IsWindowVisible(window) || IsIconic(window) || !IsWindowEnabled(window) || IsCloaked(window))
            return false;
        if (!IsUserAppWindow(window, includeHidden: false, out _)) return false;
        if (!IsChromiumFrame(window) || HasVisibleInputWidget(window)) return true;
        // Official Chrome/Edge: the visible WidgetWin_1 is the tab frame even
        // when the input widget is parented to a sibling host.
        var className = new StringBuilder(256);
        GetClassName(window, className, className.Capacity);
        return className.ToString() == "Chrome_WidgetWin_1";
    }

    /// <summary>
    /// Electron apps in the tray (QQ NT included) must be restored through their own
    /// tray callback. ShowWindow on a large hidden Chrome_WidgetWin_1 often maps a
    /// preload/D3D surface without the input widget, so the UI appears but close
    /// and title-bar buttons do not receive clicks.
    /// Icon ids are resolved with Shell_NotifyIconGetRect (Electron allocates from 2).
    /// The callback is WM_APP+1 with the icon id as wParam, matching Electron's
    /// notify_icon_host.cc. We require a unique host and a unique icon.
    /// </summary>
    private async Task<bool> TryRestoreViaTrayAsync(LaunchIdentity identity, bool doubleClick)
    {
        var hosts = new List<(IntPtr Window, uint ProcessId)>();
        var processes = new Dictionary<uint, (string Path, string AppId)>();
        EnumWindows((window, _) =>
        {
            var className = new StringBuilder(256);
            GetClassName(window, className, className.Capacity);
            if (className.ToString() != "Electron_NotifyIconHostWindow") return true;
            GetWindowThreadProcessId(window, out uint processId);
            if (MatchesProcess(processId, identity, processes))
                hosts.Add((window, processId));
            return true;
        }, IntPtr.Zero);
        if (hosts.Count != 1) return false;

        IntPtr tray = hosts[0].Window;
        uint processId = hosts[0].ProcessId;
        uint? iconId = null;
        for (uint id = 2; id <= 256; id++)
        {
            if (!NotifyIconExists(tray, id)) continue;
            if (iconId.HasValue) return false;
            iconId = id;
        }
        if (iconId is not uint chosen) return false;

        AllowSetForegroundWindow(processId);
        // QQ needs DOWN, UP, DBLCLK, UP. Aliyun Drive (and similar HTML tray
        // menus) only get a single left click so the "Quit" item keeps working.
        uint[] mouse = doubleClick
            ? new uint[] { 0x0201, 0x0202, 0x0203, 0x0202 }
            : new uint[] { 0x0201, 0x0202 };
        foreach (uint message in mouse)
        {
            if (SendMessageTimeout(tray, 0x8001, new IntPtr(chosen), new IntPtr(message), 0x0001 | 0x0002, 1000, out _) == IntPtr.Zero)
                return false;
        }
        return await WaitForClickableFrameAsync(identity);
    }

    private async Task<bool> WaitForClickableFrameAsync(LaunchIdentity identity)
    {
        for (int attempt = 0; attempt < 30; attempt++)
        {
            await Task.Delay(100);
            ApplicationWindow? clickable = FindWindows(identity).FirstOrDefault(window => IsClickableFrame(window.Handle));
            if (clickable == null) continue;
            BringToFront(clickable.Handle);
            return true;
        }
        return false;
    }

    private static void StartEntry(DockEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.AppId))
        {
            string explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            string argument = string.Format("\"shell:AppsFolder\\{0}\"", entry.AppId);
            Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = true, Arguments = argument })?.Dispose();
        }
        else Process.Start(new ProcessStartInfo(entry.Target) { UseShellExecute = true })?.Dispose();
    }
    private static bool NotifyIconExists(IntPtr window, uint id)
    {
        var identifier = new NotifyIconIdentifier { Size = (uint)Marshal.SizeOf<NotifyIconIdentifier>(), Window = window, Id = id };
        return Shell_NotifyIconGetRect(ref identifier, out _) >= 0;
    }

    private static void ShowInputChildren(IntPtr window)
    {
        EnumChildWindows(window, (child, _) =>
        {
            var className = new StringBuilder(256);
            GetClassName(child, className, className.Capacity);
            string name = className.ToString();
            if ((name is "Chrome_RenderWidgetHostHWND" or "Intermediate D3D Window") && !IsWindowVisible(child))
                ShowWindow(child, 8); // SW_SHOWNA
            return true;
        }, IntPtr.Zero);
    }

    private static void BringToFront(IntPtr handle)
    {
        ShowWindow(handle, IsIconic(handle) ? 9 : 5);
        BringWindowToTop(handle);
        SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002);
        uint targetThread = GetWindowThreadProcessId(handle, out _);
        uint currentThread = GetCurrentThreadId();
        bool attached = targetThread != currentThread && AttachThreadInput(currentThread, targetThread, true);
        try { SetForegroundWindow(handle); }
        finally { if (attached) AttachThreadInput(currentThread, targetThread, false); }
    }

    private static bool MatchesProcess(uint processId, LaunchIdentity identity, Dictionary<uint, (string Path, string AppId)> cache)
    {
        if (!cache.TryGetValue(processId, out var process))
        {
            process = ("", "");
            IntPtr handle = OpenProcess(0x1000, false, processId);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    var path = new StringBuilder(32768);
                    uint length = (uint)path.Capacity;
                    if (QueryFullProcessImageName(handle, 0, path, ref length)) process.Path = path.ToString();
                    uint appLength = 0;
                    if (GetApplicationUserModelId(handle, ref appLength, null) == 122 && appLength < 4096)
                    {
                        var appId = new StringBuilder((int)appLength);
                        if (GetApplicationUserModelId(handle, ref appLength, appId) == 0) process.AppId = appId.ToString();
                    }
                }
                finally { CloseHandle(handle); }
            }
            cache[processId] = process;
        }
        if (!string.IsNullOrEmpty(identity.AppId) && string.Equals(identity.AppId, process.AppId, StringComparison.OrdinalIgnoreCase)) return true;
        return PathsReferToSameExecutable(identity.Path, process.Path);
    }

    private static bool PathsReferToSameExecutable(string first, string second)
    {
        if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second)) return false;
        if (string.Equals(first, second, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            string fullFirst = System.IO.Path.GetFullPath(first);
            string fullSecond = System.IO.Path.GetFullPath(second);
            if (string.Equals(fullFirst, fullSecond, StringComparison.OrdinalIgnoreCase)) return true;
            return string.Equals(System.IO.Path.GetFileName(fullFirst), System.IO.Path.GetFileName(fullSecond), StringComparison.OrdinalIgnoreCase)
                && string.Equals(System.IO.Path.GetDirectoryName(fullFirst), System.IO.Path.GetDirectoryName(fullSecond), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool HasElectronNotifyIconHost(LaunchIdentity identity)
    {
        var processes = new Dictionary<uint, (string Path, string AppId)>();
        bool found = false;
        EnumWindows((window, _) =>
        {
            var className = new StringBuilder(256);
            GetClassName(window, className, className.Capacity);
            if (className.ToString() != "Electron_NotifyIconHostWindow") return true;
            GetWindowThreadProcessId(window, out uint processId);
            if (!MatchesProcess(processId, identity, processes)) return true;
            found = true;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    internal static void SetTaskbarIdentity(IntPtr window, string executable, string iconPath)
    {
        Guid identifier = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(window, ref identifier, out var store) < 0 || store == null) return;
        try
        {
            SetString(2, "\"" + executable + "\"");
            SetString(3, iconPath + ",0");
            SetString(4, "DeskCat");
            SetString(5, "DeskCat.Desktop");
            store.Commit();
        }
        catch (COMException exception) { System.Diagnostics.Trace.TraceWarning(exception.Message); }
        finally { Marshal.FinalReleaseComObject(store); }

        void SetString(uint id, string text)
        {
            var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = id };
            var value = new PropVariant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(text) };
            try { store.SetValue(ref key, ref value); }
            finally { PropVariantClear(ref value); }
        }
    }

    private static string ReadWindowAppId(IntPtr window)
    {
        IPropertyStore? store = null;
        var value = new PropVariant();
        try
        {
            Guid identifier = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(window, ref identifier, out store) < 0 || store == null) return "";
            var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            store.GetValue(ref key, out value);
            return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? "" : "";
        }
        catch (COMException) { return ""; }
        finally { PropVariantClear(ref value); if (store != null) Marshal.FinalReleaseComObject(store); }
    }

    public void Dispose() { if (foregroundHook != IntPtr.Zero) UnhookWinEvent(foregroundHook); }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public uint Size; public IntPtr Window; public uint Flags; public uint Count; public uint Timeout; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }
    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
    private delegate void WinEventCallback(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint time);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool connect);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier identifier, out Rect location);
    [StructLayout(LayoutKind.Sequential)] private struct NotifyIconIdentifier { public uint Size; public IntPtr Window; public uint Id; public Guid Guid; }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window, ref WindowPlacement placement);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct WindowPlacement { public int Length; public int Flags; public int ShowCmd; public Point Min; public Point Max; public Rect Normal; }
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder title, int length);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left; public int Top; public int Right; public int Bottom; }
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventCallback callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr handle, uint flags, StringBuilder path, ref uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder? appId);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid identifier, out IPropertyStore? store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
}
