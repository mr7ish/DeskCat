using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using DeskCraft.Models;

namespace DeskCraft.Services;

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
            if (window == IntPtr.Zero) return;
            lastActive[window] = Environment.TickCount64;
            if (lastActive.Count > 512)
                foreach (IntPtr handle in lastActive.Keys)
                    if (!IsWindow(handle)) lastActive.TryRemove(handle, out _);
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
        if (windows.Count > 0)
        {
            await ActivateAsync(windows[0].Handle);
            return;
        }
        if (!string.IsNullOrWhiteSpace(entry.AppId))
        {
            Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            {
                UseShellExecute = true,
                Arguments = "\"shell:AppsFolder\\" + entry.AppId + "\""
            })?.Dispose();
        }
        else Process.Start(new ProcessStartInfo(entry.Target) { UseShellExecute = true })?.Dispose();
    }

    public static async Task ActivateAsync(IntPtr handle)
    {
        if (!IsWindow(handle)) throw new InvalidOperationException("该窗口已关闭，请重新点击应用。");
        if (IsIconic(handle))
        {
            ShowWindowAsync(handle, 9);
            await Task.Delay(60);
        }
        IntPtr popup = GetLastActivePopup(handle);
        if (popup != IntPtr.Zero && IsWindowVisible(popup)) handle = popup;
        if (IsIconic(handle)) ShowWindowAsync(handle, 9);
        SetForegroundWindow(handle);
        await Task.Delay(120);
        if (GetForegroundWindow() == handle) return;
        var flash = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle, Flags = 3, Count = 3 };
        FlashWindowEx(ref flash);
        throw new InvalidOperationException("Windows 未允许切换到已有窗口，已闪烁提示。请点击系统任务栏中的应用窗口。");
    }

    private IReadOnlyList<ApplicationWindow> FindWindows(LaunchIdentity identity)
    {
        var matches = new List<ApplicationWindow>();
        var processes = new Dictionary<uint, (string Path, string AppId)>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero) return true;
            GetWindowThreadProcessId(window, out uint processId);
            if (processId == Environment.ProcessId) return true;
            int cloaked = 0;
            DwmGetWindowAttribute(window, 14, out cloaked, sizeof(int));
            if (cloaked != 0) return true;
            var title = new StringBuilder(1024);
            GetWindowText(window, title, title.Capacity);
            if (title.Length == 0) return true;
            string windowAppId = string.IsNullOrEmpty(identity.AppId) ? "" : ReadWindowAppId(window);
            bool matched = !string.IsNullOrEmpty(identity.AppId) && string.Equals(windowAppId, identity.AppId, StringComparison.OrdinalIgnoreCase);
            if (!matched && string.IsNullOrEmpty(windowAppId)) matched = MatchesProcess(processId, identity, processes);
            if (!matched && string.IsNullOrEmpty(windowAppId) && !string.IsNullOrEmpty(identity.AppId))
            {
                EnumChildWindows(window, (child, _) =>
                {
                    GetWindowThreadProcessId(child, out uint childId);
                    matched = MatchesProcess(childId, identity, processes);
                    return !matched;
                }, IntPtr.Zero);
            }
            if (matched) matches.Add(new ApplicationWindow(window, title.ToString()));
            return true;
        }, IntPtr.Zero);
        return matches.OrderByDescending(window => lastActive.GetValueOrDefault(window.Handle)).ToArray();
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
        return !string.IsNullOrEmpty(identity.Path) && string.Equals(identity.Path, process.Path, StringComparison.OrdinalIgnoreCase);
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
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder title, int length);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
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
