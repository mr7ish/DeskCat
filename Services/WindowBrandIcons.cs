using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskCraft.Services;

// Windows uses ICON_SMALL for the title bar and ICON_BIG for the taskbar/Alt+Tab.
// Keep both handles alive for the complete lifetime of the window.
public sealed class WindowBrandIcons : IDisposable
{
    private readonly Window window;
    private readonly HwndSource? source;
    private readonly Icon titleIcon;
    private readonly Icon taskbarIcon;
    private readonly Icon smallTaskbarIcon;

    public WindowBrandIcons(Window window)
    {
        this.window = window;
        titleIcon = Load("title-mark.ico", 32);
        taskbarIcon = Load("app-icon-latest.ico", 256);
        smallTaskbarIcon = Load("app-icon-latest.ico", 32);
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (Environment.ProcessPath is string executable)
            WindowActivationService.SetTaskbarIdentity(handle, executable,
                Path.Combine(AppContext.BaseDirectory, "TaskbarIcons", "DeskCat.ico"));
        source = HwndSource.FromHwnd(handle);
        source?.AddHook(Hook);
        Apply();
    }

    private static Icon Load(string file, int size)
    {
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Brand/" + file)).Stream;
        using var original = new Icon(stream, size, size);
        return (Icon)original.Clone();
    }

    private void Apply()
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        SendMessage(handle, 0x80, IntPtr.Zero, titleIcon.Handle);
        SendMessage(handle, 0x80, new IntPtr(1), taskbarIcon.Handle);
    }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr parameter, IntPtr data, ref bool handled)
    {
        if (message == 0x7F)
        {
            handled = true;
            return parameter.ToInt64() switch { 0 => titleIcon.Handle, 1 => taskbarIcon.Handle, _ => smallTaskbarIcon.Handle };
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        source?.RemoveHook(Hook);
        titleIcon.Dispose();
        taskbarIcon.Dispose();
        smallTaskbarIcon.Dispose();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, IntPtr data);
}
