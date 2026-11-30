using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DeskCraft.Services;

public static class TaskbarService
{
    private const uint GetStateMessage = 0x00000004;
    private const uint SetStateMessage = 0x0000000A;
    private const ulong AutoHideFlag = 0x00000001;

    public static bool IsAutoHideEnabled()
    {
        AppBarData data = CreateData();
        return (SHAppBarMessage(GetStateMessage, ref data).ToUInt64() & AutoHideFlag) != 0;
    }

    public static async Task SetAutoHideAsync(bool enabled)
    {
        await Task.Run(() =>
        {
            AppBarData data = CreateData();
            ulong current = SHAppBarMessage(GetStateMessage, ref data).ToUInt64();
            ulong desired = enabled ? current | AutoHideFlag : current & ~AutoHideFlag;
            if (current == desired) return;
            data.Parameter = new IntPtr(unchecked((long)desired));
            SHAppBarMessage(SetStateMessage, ref data);
        }).ConfigureAwait(false);

        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (await Task.Run(IsAutoHideEnabled).ConfigureAwait(false) == enabled) return;
            await Task.Delay(100).ConfigureAwait(false);
        }
        throw new InvalidOperationException("未能确认任务栏自动隐藏状态，请在 Windows 任务栏设置中检查后重试。");
    }

    private static AppBarData CreateData()
    {
        IntPtr window = FindWindow("Shell_TrayWnd", null);
        if (window == IntPtr.Zero)
            throw new InvalidOperationException("暂时无法访问 Windows 任务栏，资源管理器可能正在重启，请稍后重试。");
        return new AppBarData { Size = (uint)Marshal.SizeOf<AppBarData>(), Window = window };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public IntPtr Window;
        public uint CallbackMessage;
        public uint Edge;
        public AppBarRect Rectangle;
        public IntPtr Parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("shell32.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern UIntPtr SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? title);
}
