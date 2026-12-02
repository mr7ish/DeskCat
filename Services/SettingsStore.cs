using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DeskCat.Models;

namespace DeskCat.Services;

public sealed class SettingsStore
{
    private readonly object gate = new();
    private readonly string filePath;
    private AppSettings settings;
    private static readonly JsonSerializerOptions JsonOptions = SettingsExportFormat.JsonOptions;

    public string? LoadWarning { get; }

    public SettingsStore()
    {
        string directory = AppDataFolder.Root;
        Directory.CreateDirectory(directory);
        filePath = Path.Combine(directory, "settings.json");
        settings = new AppSettings();
        if (!File.Exists(filePath)) return;
        try
        {
            settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(filePath), JsonOptions) ?? throw new JsonException();
            settings.WallpaperFolder ??= "";
            settings.LastWallpaper ??= "";
            settings.UsedWallpapers ??= new();
            settings.WallpaperHistory ??= new();
            if (settings.WallpaperHistory.Count == 0 && !string.IsNullOrWhiteSpace(settings.LastWallpaper))
                settings.WallpaperHistory.Add(settings.LastWallpaper);
            settings.WallpaperHistoryIndex = Math.Clamp(settings.WallpaperHistoryIndex, -1, settings.WallpaperHistory.Count - 1);
            if (settings.WallpaperHistoryIndex < 0 && settings.WallpaperHistory.Count > 0)
                settings.WallpaperHistoryIndex = settings.WallpaperHistory.Count - 1;
            settings.DockEntries ??= new();
            settings.DockEntries.RemoveAll(entry => entry == null || string.IsNullOrWhiteSpace(entry.Target));
            if (!settings.DockEnabled) settings.DockMode = "Hidden";
            if (settings.DockMode is not ("Always" or "AutoHide" or "Hidden")) settings.DockMode = "AutoHide";
            if (settings.DockMode == "Hidden" && settings.TaskbarFullyHidden)
            {
                settings.DockMode = "AutoHide";
                settings.DockEnabled = true;
            }
            settings.DockHeight = Math.Clamp(settings.DockHeight, 40, 88);
            settings.DockIconSize = Math.Clamp(settings.DockIconSize, 24, settings.DockHeight - 12);
            settings.DockMagnification = Math.Clamp(settings.DockMagnification, 1, 1.6);
            settings.DockOpacity = Math.Clamp(settings.DockOpacity, 0, 1);
            if (settings.Theme is not ("Light" or "Dark" or "System")) settings.Theme = "System";
            NormalizeExtras(settings);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            string backup = filePath + ".backup-" + DateTime.Now.ToString("yyyyMMddHHmmssfff");
            File.Copy(filePath, backup);
            settings = new AppSettings();
            LoadWarning = "配置无法读取，已备份原文件并恢复默认设置。";
        }
    }

    public AppSettings Snapshot()
    {
        lock (gate) return Clone(settings);
    }

    public void Export(string path)
    {
        File.WriteAllText(path, SettingsExportFormat.CreateExportJson(Snapshot()));
    }

    public void ResetToDefaults()
    {
        AppSettings defaults = new()
        {
            FirstRunCompleted = true,
            WallpaperFolder = Path.Combine(AppDataFolder.Root, "Wallpapers")
        };
        lock (gate)
        {
            File.WriteAllText(filePath + ".before-reset.json", JsonSerializer.Serialize(settings, JsonOptions));
            string temporary = filePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(defaults, JsonOptions));
            File.Move(temporary, filePath, true);
            settings = Clone(defaults);
        }
    }

    public SettingsImportResult Import(string path)
    {
        if (new FileInfo(path).Length > 2_000_000) throw new InvalidDataException("配置文件不能超过 2 MB。");
        var document = SettingsExportFormat.ParseDocument(File.ReadAllText(path));
        AppSettings imported = document.Settings!;
        if (imported.Theme is not ("System" or "Light" or "Dark") || imported.DockMode is not ("Always" or "AutoHide" or "Hidden"))
            throw new InvalidDataException("配置中的主题或显示模式无效。");
        if (!double.IsFinite(imported.DockHeight) || imported.DockHeight < 40 || imported.DockHeight > 88 ||
            !double.IsFinite(imported.DockIconSize) || imported.DockIconSize < 24 || imported.DockIconSize > imported.DockHeight - 12 ||
            !double.IsFinite(imported.DockMagnification) || imported.DockMagnification < 1 || imported.DockMagnification > 1.6 ||
            !double.IsFinite(imported.DockOpacity) || imported.DockOpacity < 0 || imported.DockOpacity > 1)
            throw new InvalidDataException("配置中的 Dock 尺寸或透明度无效。");
        imported.WallpaperFolder ??= "";
        imported.LastWallpaper ??= "";
        imported.UsedWallpapers ??= new();
        imported.WallpaperHistory ??= new();
        imported.WallpaperHistory = imported.WallpaperHistory.Where(item => !string.IsNullOrWhiteSpace(item)).TakeLast(200).ToList();
        imported.WallpaperHistoryIndex = Math.Clamp(imported.WallpaperHistoryIndex, -1, imported.WallpaperHistory.Count - 1);
        imported.DockEntries ??= new();
        if (imported.DockEntries.Count > 500 || imported.DockEntries.Any(entry => entry == null || string.IsNullOrWhiteSpace(entry.Target) || string.IsNullOrWhiteSpace(entry.Id)) ||
            imported.DockEntries.Select(entry => entry.Id).Distinct().Count() != imported.DockEntries.Count)
            throw new InvalidDataException("Dock 入口无效或超过 500 个。");
        NormalizeExtras(imported);

        var wallpaper = SettingsExportFormat.ResolveWallpaper(imported);
        imported.WallpaperFolder = wallpaper.Folder;
        if (wallpaper.FileExists && wallpaper.FullPath != null)
        {
            imported.LastWallpaper = wallpaper.FullPath;
            if (document.Version >= 2 || imported.WallpaperHistory.Count == 0)
            {
                imported.UsedWallpapers = new() { wallpaper.FullPath };
                imported.WallpaperHistory = new() { wallpaper.FullPath };
                imported.WallpaperHistoryIndex = 0;
            }
        }
        else
            imported.LastWallpaper = wallpaper.FileName;

        lock (gate)
        {
            // Machine-level switches are not portable preferences; importing never hides the taskbar or alters startup registration.
            imported.FirstRunCompleted = settings.FirstRunCompleted;
            imported.TaskbarFullyHidden = settings.TaskbarFullyHidden;
            if (imported.TaskbarFullyHidden && imported.DockMode == "Hidden") imported.DockMode = "AutoHide";
            imported.DockEnabled = imported.DockMode != "Hidden";
            File.WriteAllText(filePath + ".before-import.json", JsonSerializer.Serialize(settings, JsonOptions));
            string temporary = filePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(imported, JsonOptions));
            File.Move(temporary, filePath, true);
            settings = Clone(imported);
        }
        return new SettingsImportResult(wallpaper);
    }

    private static void NormalizeExtras(AppSettings value)
    {
        if (value.IconStyle is not ("Cute" or "Simple")) value.IconStyle = "Cute";
        if (value.WallpaperEdgeMode is not ("Off" or "Hover" or "Always")) value.WallpaperEdgeMode = "Hover";
        if (value.WallpaperEdgeSize is not ("Small" or "Medium" or "Large")) value.WallpaperEdgeSize = "Medium";
        if (value.DockDotColor != "Auto" && !System.Text.RegularExpressions.Regex.IsMatch(value.DockDotColor ?? "", "^#[0-9a-fA-F]{6}$")) value.DockDotColor = "Auto";
        value.DockGroups ??= new();
        value.DockGroups = value.DockGroups.Where(group => !string.IsNullOrWhiteSpace(group)).Select(group => group.Trim()).Distinct().ToList();
        if (!value.DockGroups.Contains("默认")) value.DockGroups.Insert(0, "默认");
        value.DockEntries = value.DockEntries.Select(entry => entry with { Group = string.IsNullOrWhiteSpace(entry.Group) ? "默认" : entry.Group.Trim() }).ToList();
        foreach (var entry in value.DockEntries) if (!value.DockGroups.Contains(entry.Group)) value.DockGroups.Add(entry.Group);
        value.DockEntries = value.DockGroups.SelectMany(group => value.DockEntries.Where(entry => entry.Group == group)).ToList();
        if (value.WeatherLocationMode is not ("System" or "Manual")) value.WeatherLocationMode = "System";
        value.WeatherCity ??= "";
        if (value.WeatherLatitude is not double lat || !double.IsFinite(lat) || lat < -90 || lat > 90 ||
            value.WeatherLongitude is not double lon || !double.IsFinite(lon) || lon < -180 || lon > 180)
            value.WeatherLatitude = value.WeatherLongitude = null;
    }

    public void Update(Action<AppSettings> update)
    {
        lock (gate)
        {
            AppSettings next = Clone(settings);
            update(next);
            if (next.DockMode == "Hidden" && next.TaskbarFullyHidden)
                throw new InvalidOperationException("Dock 与任务栏不能同时完全隐藏，请先恢复其中一项。");
            string temporary = filePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, JsonOptions));
            File.Move(temporary, filePath, true);
            settings = next;
        }
    }

    private static AppSettings Clone(AppSettings value) => new()
    {
        Theme = value.Theme,
        IconStyle = value.IconStyle,
        NavigationIconsOnly = value.NavigationIconsOnly,
        WallpaperFolder = value.WallpaperFolder,
        WallpaperEdgeMode = value.WallpaperEdgeMode,
        WallpaperEdgeSize = value.WallpaperEdgeSize,
        LastWallpaper = value.LastWallpaper,
        UsedWallpapers = new(value.UsedWallpapers),
        WallpaperHistory = new(value.WallpaperHistory),
        WallpaperHistoryIndex = value.WallpaperHistoryIndex,
        FirstRunCompleted = value.FirstRunCompleted,
        DockEnabled = value.DockEnabled,
        DockMode = value.DockMode,
        DockHeight = value.DockHeight,
        DockIconSize = value.DockIconSize,
        DockMagnification = value.DockMagnification,
        DockOpacity = value.DockOpacity,
        DockHoverHighlight = value.DockHoverHighlight,
        DockHoverDot = value.DockHoverDot,
        DockDotColor = value.DockDotColor,
        ShowDateTime = value.ShowDateTime,
        ShowWeather = value.ShowWeather,
        WeatherLocationMode = value.WeatherLocationMode,
        WeatherCity = value.WeatherCity,
        WeatherLatitude = value.WeatherLatitude,
        WeatherLongitude = value.WeatherLongitude,
        DockGroups = new(value.DockGroups),
        TaskbarFullyHidden = value.TaskbarFullyHidden,
        DockEntries = new(value.DockEntries)
    };
}

public sealed record SettingsImportResult(SettingsExportFormat.WallpaperRef Wallpaper);
