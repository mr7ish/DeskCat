using System.Collections.Generic;

namespace DeskCraft.Models;

public sealed class AppSettings
{
    public string Theme { get; set; } = "System";
    public string IconStyle { get; set; } = "Cute";
    public bool NavigationIconsOnly { get; set; }
    public string WallpaperFolder { get; set; } = "";
    public string WallpaperEdgeMode { get; set; } = "Hover";
    public string WallpaperEdgeSize { get; set; } = "Medium";
    public string LastWallpaper { get; set; } = "";
    public List<string> UsedWallpapers { get; set; } = new();
    public List<string> WallpaperHistory { get; set; } = new();
    public int WallpaperHistoryIndex { get; set; } = -1;
    public bool FirstRunCompleted { get; set; }
    public bool DockEnabled { get; set; } = true;
    public string DockMode { get; set; } = "AutoHide";
    public double DockHeight { get; set; } = 52;
    public double DockIconSize { get; set; } = 32;
    public double DockMagnification { get; set; } = 1.35;
    public double DockOpacity { get; set; } = 0.65;
    public bool DockHoverHighlight { get; set; } = true;
    public bool DockHoverDot { get; set; } = true;
    public string DockDotColor { get; set; } = "Auto";
    public bool ShowDateTime { get; set; }
    public bool ShowWeather { get; set; }
    public string WeatherLocationMode { get; set; } = "System";
    public string WeatherCity { get; set; } = "";
    public double? WeatherLatitude { get; set; }
    public double? WeatherLongitude { get; set; }
    public List<string> DockGroups { get; set; } = new() { "默认" };
    public bool TaskbarFullyHidden { get; set; }
    public List<DockEntry> DockEntries { get; set; } = new();
}
