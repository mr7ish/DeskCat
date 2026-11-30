using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace DeskCraft.Services;

// Use per-pixel alpha, rather than a whole-window Acrylic surface that can leak
// rectangular corners on Windows 11. Unsupported regional blur falls back to tint.
public sealed class DockGlassWindow : Window
{
    private readonly Border surface = new();
    private IntPtr handle;
    private bool disposed;

    public DockGlassWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        Content = surface;
        Title = "DeskCat Dock Glass";
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000 | 0x80 | 0x20);
            HwndSource.FromHwnd(handle)?.AddHook((IntPtr window, int message, IntPtr parameter, IntPtr data, ref bool handled) =>
            {
                if (message == 0x84) { handled = true; return new IntPtr(-1); }
                if (message == 0x21) { handled = true; return new IntPtr(3); }
                return IntPtr.Zero;
            });
        };
    }

    public void Update(Window dock, double height, bool dark, double opacity)
    {
        if (disposed) return;
        if (opacity <= 0) { Hide(); return; }
        Left = dock.Left + 8;
        Top = dock.Top + dock.Height - height - 4;
        Width = Math.Max(1, dock.Width - 16);
        Height = height;
        surface.CornerRadius = new CornerRadius(height / 2);
        surface.Background = new SolidColorBrush(dark
            ? Color.FromArgb((byte)Math.Round(opacity * 255), 32, 32, 36)
            : Color.FromArgb((byte)Math.Round(opacity * 255), 245, 247, 248));
        surface.Clip = new RectangleGeometry(new Rect(0, 0, Width, height), height / 2, height / 2);
        if (!IsVisible) Show();
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        IntPtr region = CreateRoundRectRgn(0, 0, (int)Math.Ceiling(Width * dpi.DpiScaleX),
            (int)Math.Ceiling(height * dpi.DpiScaleY), (int)Math.Ceiling(height * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY));
        if (region != IntPtr.Zero)
        {
            try
            {
                var blur = new BlurBehind { Flags = 3, Enable = true, Region = region };
                DwmEnableBlurBehindWindow(handle, ref blur);
            }
            finally { DeleteObject(region); }
        }
        SetWindowPos(handle, new WindowInteropHelper(dock).Handle, 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurBehind
    {
        public uint Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Enable;
        public IntPtr Region;
        [MarshalAs(UnmanagedType.Bool)] public bool TransitionOnMaximized;
    }
    [DllImport("dwmapi.dll")] private static extern int DwmEnableBlurBehindWindow(IntPtr window, ref BlurBehind blur);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int left, int top, int width, int height, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
}
