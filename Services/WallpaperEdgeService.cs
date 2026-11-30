using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DeskCraft.Services;

internal sealed class WallpaperEdgeService : IDisposable
{
    private sealed class Edge(WallpaperEdgeWindow window)
    {
        public WallpaperEdgeWindow Window { get; } = window;
        public Rectangle Bounds;
        public Rectangle Trigger;
        public int DwellMilliseconds;
        public long? Entered;
        public long LastInside;
    }

    private readonly App app;
    private readonly Edge[] edges;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private string mode = "Off";
    private bool disposed;

    internal WallpaperEdgeService(App app)
    {
        this.app = app;
        edges = [new(new WallpaperEdgeWindow(this, true)), new(new WallpaperEdgeWindow(this, false))];
        timer.Tick += OnTick;
        app.BusyChanged += UpdateAvailability;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Refresh();
    }

    internal void Refresh()
    {
        if (disposed) return;
        timer.Stop();
        foreach (var edge in edges) Reset(edge);
        var settings = app.Store.Snapshot();
        mode = settings.WallpaperEdgeMode;
        if (mode == "Off" || Forms.Screen.PrimaryScreen is not { } primary) return;

        int diameter = settings.WallpaperEdgeSize switch
        {
            "Small" => 36, "Large" => 52, _ => 44
        };
        Rectangle screen = primary.Bounds;
        int centerY = screen.Top + screen.Height / 2;
        // The primary monitor contains physical (0,0). Its scale is the system DPI.
        double scale = GetDpiForSystem() / 96d;
        int pixels(double dip) => (int)Math.Round(dip * scale);
        foreach (var edge in edges)
        {
            var window = edge.Window;
            bool left = window.Previous;
            int seamX = left ? screen.Left - 1 : screen.Right;
            bool shared = Array.Exists(Forms.Screen.AllScreens, other => other.Bounds.Contains(seamX, centerY));
            int inset = pixels(shared ? 22 : 14);
            int size = pixels(diameter);
            int x = left ? screen.Left + inset : screen.Right - inset - size;
            int y = centerY - size / 2;
            edge.Bounds = new Rectangle(x, y, size, size);
            int triggerWidth = inset + pixels(10);
            int triggerHeight = pixels(diameter + 40);
            edge.Trigger = new Rectangle(left ? screen.Left : screen.Right - triggerWidth,
                centerY - triggerHeight / 2, triggerWidth, triggerHeight);
            edge.DwellMilliseconds = shared ? 350 : 250;
            window.SetIconStyle(settings.IconStyle);
            window.Width = diameter;
            window.Height = diameter;
            window.Left = x / scale;
            window.Top = y / scale;
        }
        UpdateAvailability();
        timer.Start();
    }

    private void UpdateAvailability()
    {
        var settings = app.Store.Snapshot();
        foreach (var edge in edges)
            edge.Window.SwitchButton.IsEnabled = !app.IsBusy && (edge.Window.Previous
                ? settings.WallpaperHistoryIndex > 0 : !string.IsNullOrWhiteSpace(settings.WallpaperFolder));
    }

    private void OnDisplayChanged(object? sender, EventArgs args) => app.Dispatcher.BeginInvoke(new Action(Refresh));

    private void OnTick(object? sender, EventArgs args)
    {
        if (!GetCursorPos(out Point cursor) || IsFullscreen())
        {
            foreach (var edge in edges) Reset(edge);
            return;
        }
        bool mouseDown = Forms.Control.MouseButtons != Forms.MouseButtons.None;
        long now = Environment.TickCount64;
        foreach (var edge in edges)
        {
            var window = edge.Window;
            bool inside = edge.Bounds.Contains(cursor);
            // Accept only a press that started on this button. Desktop drags never arm a button.
            if (mouseDown && !window.SwitchButton.IsMouseCaptured)
            {
                Reset(edge);
                continue;
            }
            bool inTrigger = edge.Trigger.Contains(cursor);
            if (mode == "Hover" && !window.IsVisible && !inTrigger)
            {
                edge.Entered = null;
                continue;
            }
            var bounds = edge.Bounds;
            Point probe = inside ? cursor : new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            IntPtr surface = SurfaceAt(probe);
            bool overButton = surface != IntPtr.Zero && surface == window.Handle;
            bool desktop = IsDesktop(surface);
            if ((!overButton && !desktop) || (inTrigger && !inside && !IsDesktop(SurfaceAt(cursor))))
            {
                Reset(edge);
                continue;
            }
            bool hovering = inside || inTrigger;
            if (hovering) edge.LastInside = now;
            if (!window.Revealed && (mode == "Always" || inTrigger || (inside && window.IsVisible)))
            {
                edge.Entered ??= now;
                if (mode == "Always" || window.IsVisible || now - edge.Entered.Value >= edge.DwellMilliseconds)
                {
                    window.Reveal(surface);
                }
            }
            else edge.Entered = null;
            if (mode == "Hover" && !hovering && now - edge.LastInside >= 800)
                window.Conceal(false);
        }
    }

    internal async Task SwitchAsync(WallpaperEdgeWindow window)
    {
        if (disposed || !window.Revealed || !window.SwitchButton.IsEnabled || app.IsBusy ||
            IsFullscreen() || !GetCursorPos(out Point point) || SurfaceAt(point) != window.Handle) return;
        if (window.Previous) await app.PreviousWallpaperAsync(notifyOnError: true);
        else await app.NextWallpaperAsync(notifyOnError: true);
    }

    private static void Reset(Edge edge)
    {
        edge.Entered = null;
        edge.Window.Conceal(true);
    }

    private static IntPtr SurfaceAt(Point point) => GetAncestor(WindowFromPoint(point), 2); // GA_ROOT

    private static bool IsDesktop(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        if (window == GetShellWindow()) return true;
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        return name.ToString() == "WorkerW";
    }

    private static bool IsFullscreen()
    {
        IntPtr foreground = WindowActivationService.GetForegroundWindow();
        if (foreground == IntPtr.Zero || IsDesktop(foreground) || !GetWindowRect(foreground, out var rect)) return false;
        Rectangle screen = Forms.Screen.FromHandle(foreground).Bounds;
        return rect.Left <= screen.Left && rect.Top <= screen.Top && rect.Right >= screen.Right && rect.Bottom >= screen.Bottom;
    }

    public void Dispose()
    {
        disposed = true;
        timer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        app.BusyChanged -= UpdateAvailability;
        foreach (var edge in edges) edge.Window.Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
}
