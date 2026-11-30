using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DeskCraft.Services;

public static class DesktopIconService
{
    public static bool IsVisible()
    {
        (_, IntPtr list) = FindDesktop();
        return (GetWindowLong(list, -16) & 0x10000000) != 0;
    }

    public static async Task SetVisibleAsync(bool visible)
    {
        if (IsVisible() == visible) return;
        (IntPtr view, _) = FindDesktop();
        IntPtr result = await Task.Run(() => SendMessageTimeout(view, 0x0111, new UIntPtr(0x7402), IntPtr.Zero, 0x0002, 1200, out _));
        if (result == IntPtr.Zero) throw new InvalidOperationException("Windows 桌面暂时未响应，请稍后重试。");
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(80);
            if (IsVisible() == visible) return;
        }
        throw new InvalidOperationException("未能确认桌面图标状态，请稍后重试。");
    }

    private static (IntPtr View, IntPtr List) FindDesktop()
    {
        IntPtr view = FindWindowEx(FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
        if (view == IntPtr.Zero)
        {
            EnumWindows((window, _) =>
            {
                view = FindWindowEx(window, IntPtr.Zero, "SHELLDLL_DefView", null);
                return view == IntPtr.Zero;
            }, IntPtr.Zero);
        }
        IntPtr list = view == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
        if (list == IntPtr.Zero) throw new InvalidOperationException("未找到 Windows 桌面。资源管理器可能正在重启，请稍后重试。");
        return (view, list);
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr parameter, IntPtr data, uint flags, uint timeout, out UIntPtr result);
}
