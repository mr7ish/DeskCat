using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DeskCraft.Services;

public sealed class ThemeService : IDisposable
{
    private readonly SettingsStore store;
    private static readonly BitmapImage LightLogo = LoadLogo("primary-logo-light.png");
    private static readonly BitmapImage DarkLogo = LoadLogo("primary-logo-dark.png");
    public bool IsDark { get; private set; }
    public event Action? Changed;

    public ThemeService(SettingsStore store)
    {
        this.store = store;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        Apply();
    }

    public void SetTheme(string theme)
    {
        if (theme is not ("Light" or "Dark" or "System")) return;
        store.Update(settings => settings.Theme = theme);
        Apply();
    }

    public void Apply()
    {
        string mode = store.Snapshot().Theme;
        IsDark = mode == "Dark" || (mode == "System" && SystemIsDark());
        Application.Current.Resources["IsDarkTheme"] = IsDark;
        Application.Current.Resources["PrimaryLogoImage"] = IsDark ? DarkLogo : LightLogo;
        SetBrush("WindowBrush", "#FDFDFC", "#202020");
        SetBrush("SidebarBrush", "#F1F1EE", "#191919");
        SetBrush("CardBrush", "#FAFAF8", "#272727");
        SetBrush("TextBrush", "#252525", "#ECECE8");
        SetBrush("MutedBrush", "#77776F", "#AAAAA2");
        SetBrush("BorderBrush", "#E4E4DD", "#393936");
        SetBrush("HoverBrush", "#EAEAE5", "#2D2D2B");
        SetBrush("SelectedBrush", "#E1E1DC", "#353532");
        SetBrush("AccentBrush", "#292929", "#E8E8E2");
        SetBrush("AccentTextBrush", "#FFFFFF", "#232323");
        SetBrush("SwitchOffBrush", "#CCCCBF", "#5C5C55");
        SetBrush("ErrorBrush", "#A14232", "#EDAA96");
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
        Changed?.Invoke();
    }

    public void ApplyTitleBar(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        int color = IsDark ? 0x202020 : 0xFCFDFD;
        DwmSetWindowAttribute(handle, 35, ref color, sizeof(int));
    }

    private void SetBrush(string key, string light, string dark)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(IsDark ? dark : light));
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    private static BitmapImage LoadLogo(string file)
    {
        var image = new BitmapImage(new Uri("pack://application:,,,/Assets/Brand/" + file));
        image.Freeze();
        return image;
    }

    private static bool SystemIsDark()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (store.Snapshot().Theme == "System") Application.Current.Dispatcher.BeginInvoke(new Action(Apply));
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
