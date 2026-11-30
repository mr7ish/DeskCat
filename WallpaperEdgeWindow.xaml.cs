using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using DeskCraft.Services;

namespace DeskCraft;

internal partial class WallpaperEdgeWindow : Window
{
    private readonly WallpaperEdgeService service;
    internal bool Previous { get; }
    internal bool Revealed { get; private set; }
    internal IntPtr Handle => new WindowInteropHelper(this).Handle;

    internal WallpaperEdgeWindow(WallpaperEdgeService service, bool previous)
    {
        this.service = service;
        Previous = previous;
        InitializeComponent();
        AutomationProperties.SetName(SwitchButton, previous ? "上一张壁纸" : "下一张壁纸");
    }

    internal void SetIconStyle(string style)
    {
        string name = Previous ? "prev" : "next";
        if (style == "Simple") name += "-simple";
        var source = new Uri($"pack://application:,,,/Assets/Icon/{name}.png");
        if (IconImage.Source is BitmapImage current && current.UriSource == source) return;
        var icon = new BitmapImage();
        icon.BeginInit();
        icon.UriSource = source;
        icon.DecodePixelWidth = 160;
        icon.EndInit();
        icon.Freeze();
        IconImage.Source = icon;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        const int extendedStyle = -20, noActivate = 0x08000000, toolWindow = 0x80;
        SetWindowLong(Handle, extendedStyle, GetWindowLong(Handle, extendedStyle) | noActivate | toolWindow);
        HwndSource.FromHwnd(Handle)?.AddHook(WindowHook);
    }

    private static IntPtr WindowHook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != 0x0021) return IntPtr.Zero; // WM_MOUSEACTIVATE
        handled = true;
        return new IntPtr(3); // MA_NOACTIVATE still delivers the button press.
    }

    internal void Reveal(IntPtr desktop)
    {
        if (Revealed) return;
        double from = IsVisible ? Opacity : 0;
        Revealed = true;
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        // Keep the buttons directly above Explorer's desktop, below ordinary applications.
        if (desktop != Handle)
        {
            IntPtr aboveDesktop = GetWindow(desktop, 3); // GW_HWNDPREV
            if (aboveDesktop != Handle)
                SetWindowPos(Handle, aboveDesktop, 0, 0, 0, 0, 0x0013); // NOMOVE | NOSIZE | NOACTIVATE
        }
        if (SystemParameters.ClientAreaAnimation)
            IconOffset.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(Previous ? -4 : 4, 0, TimeSpan.FromMilliseconds(170)) { FillBehavior = FillBehavior.Stop });
        AnimateOpacity(from, 1);
    }

    internal void Conceal(bool immediate)
    {
        if (!IsVisible || (!immediate && !Revealed)) return;
        Revealed = false;
        if (immediate)
        {
            BeginAnimation(OpacityProperty, null);
            Hide();
        }
        else AnimateOpacity(Opacity, 0);
    }

    private void AnimateOpacity(double from, double to)
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = to;
        if (!SystemParameters.ClientAreaAnimation)
        {
            if (!Revealed) Hide();
            return;
        }
        var fade = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(170)) { FillBehavior = FillBehavior.Stop };
        if (to == 0) fade.Completed += (_, _) => { if (!Revealed && IsVisible) Hide(); };
        BeginAnimation(OpacityProperty, fade);
    }

    private async void OnSwitch(object sender, RoutedEventArgs e) => await service.SwitchAsync(this);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
