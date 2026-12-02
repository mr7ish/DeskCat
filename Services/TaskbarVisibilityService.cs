using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace DeskCat.Services;

public sealed class TaskbarVisibilityService : IDisposable
{
    private readonly SettingsStore store;
    private readonly DispatcherTimer guard = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly WinEventCallback visibilityCallback;
    private IntPtr visibilityHook;
    private bool hidden;
    private bool? previousAutoHide;
    public string Mode => hidden ? "Hidden" : TaskbarService.IsAutoHideEnabled() ? "AutoHide" : "Always";

    public TaskbarVisibilityService(SettingsStore store)
    {
        this.store = store;
        visibilityCallback = (_, _, window, objectId, _, _, _) =>
        {
            try
            {
                if (!hidden || objectId != 0 || window == IntPtr.Zero) return;
                var name = new StringBuilder(128);
                GetClassName(window, name, name.Capacity);
                if (name.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") ShowWindow(window, 0);
            }
            catch (Exception exception) { ErrorLog.Write(exception); }
        };
        guard.Tick += (_, _) =>
        {
            try { if (hidden) SetWindowsVisible(false); }
            catch (Exception exception) { ErrorLog.Write(exception); }
        };
    }

    public async Task StartAsync()
    {
        if (store.Snapshot().TaskbarFullyHidden) await SetModeAsync("Hidden");
    }

    public async Task SetModeAsync(string mode)
    {
        if (mode is not ("Always" or "AutoHide" or "Hidden")) throw new ArgumentException("无效的任务栏显示模式。");
        if (mode == "Hidden" && store.Snapshot().DockMode == "Hidden")
            throw new InvalidOperationException("Dock 已完全隐藏，请先恢复 Dock，再完全隐藏任务栏。");
        if (mode == "Hidden")
        {
            if (hidden) return;
            bool original = TaskbarService.IsAutoHideEnabled();
            try
            {
                await TaskbarService.SetAutoHideAsync(true);
                store.Update(settings => settings.TaskbarFullyHidden = true);
                previousAutoHide = original;
                hidden = true;
                visibilityHook = SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, visibilityCallback, 0, 0, 0);
                SetWindowsVisible(false);
                guard.Start();
            }
            catch
            {
                SetWindowsVisible(true);
                await TaskbarService.SetAutoHideAsync(original);
                throw;
            }
        }
        else
        {
            hidden = false;
            StopHook();
            guard.Stop();
            SetWindowsVisible(true);
            store.Update(settings => settings.TaskbarFullyHidden = false);
            await TaskbarService.SetAutoHideAsync(mode == "AutoHide");
            previousAutoHide = null;
        }
    }

    private static void SetWindowsVisible(bool visible)
    {
        foreach (IntPtr window in FindTaskbars())
            if (IsWindowVisible(window) != visible) ShowWindow(window, visible ? 8 : 0);
    }

    private static List<IntPtr> FindTaskbars()
    {
        var windows = new List<IntPtr>();
        EnumWindows((window, _) =>
        {
            var name = new StringBuilder(128);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") windows.Add(window);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    public void Dispose()
    {
        guard.Stop();
        StopHook();
        if (!hidden) return;
        hidden = false;
        SetWindowsVisible(true);
        if (previousAutoHide.HasValue)
        {
            try { TaskbarService.SetAutoHideAsync(previousAutoHide.Value).GetAwaiter().GetResult(); }
            catch (Exception) { }
        }
    }

    private void StopHook()
    {
        if (visibilityHook != IntPtr.Zero) { UnhookWinEvent(visibilityHook); visibilityHook = IntPtr.Zero; }
    }

    private delegate bool EnumCallback(IntPtr window, IntPtr parameter);
    private delegate void WinEventCallback(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint time);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventCallback callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
}
