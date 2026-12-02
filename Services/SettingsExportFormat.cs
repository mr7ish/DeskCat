using System;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskCat.Models;

namespace DeskCat.Services;

/// <summary>
/// DeskCat 配置导入/导出的稳定文档格式。
///
/// 根对象字段（请勿重命名，新增字段必须有默认值）：
///   Format  — 恒为 "DeskCat"。其他值视为不兼容文件。
///   Version — 文档架构版本，整数。当前写入 CurrentVersion。
///   Settings — 应用设置对象。未知属性必须忽略（向前兼容）。
///
/// 版本约定：
///   1  初版导出（v1.0.x）。Settings 内 LastWallpaper 为当前壁纸的完整路径，
///      并可能包含 UsedWallpapers、WallpaperHistory、WallpaperHistoryIndex。
///   2  本次起的稳定格式。壁纸相关只保留两个稳定键：
///      Settings.WallpaperFolder = 壁纸文件夹路径；
///      Settings.LastWallpaper   = 当前壁纸的文件名（不含目录）。
///      导出时不再写入 UsedWallpapers / WallpaperHistory / WallpaperHistoryIndex。
///      导入时若这两个列表缺失则视为空，使用默认值。
///
/// 兼容规则：
///   - 导入必须接受 Version 1 以及 CurrentVersion，也必须尝试导入更高版本：
///     只读取已知字段，忽略新增或未知字段；不得仅因版本号更大而失败。
///   - 不得在未同时读取旧键的情况下重命名 WallpaperFolder / LastWallpaper。
///     若将来需要改名，新键与旧键都要读，旧键作为回退。
///   - LastWallpaper 在导入时既接受完整路径（版本 1）也接受纯文件名（版本 2+）。
///   - 真正不兼容（Format 不正确、JSON 无效、Settings 缺失、关键值非法）时
///     抛出 InvalidDataException，由界面以应用内风格提示，不得崩溃或静默写入错误配置。
/// </summary>
public static class SettingsExportFormat
{
    public const string FormatName = "DeskCat";
    public const int CurrentVersion = 2;
    public const int MinimumVersion = 1;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public sealed class Document
    {
        public string Format { get; set; } = FormatName;
        public int Version { get; set; } = CurrentVersion;
        public AppSettings? Settings { get; set; }
    }

    public sealed record WallpaperRef(string Folder, string FileName, string? FullPath, bool FolderExists, bool FileExists);

    public static string CreateExportJson(AppSettings snapshot)
    {
        AppSettings export = PrepareExportSettings(snapshot);
        var document = new Document
        {
            Format = FormatName,
            Version = CurrentVersion,
            Settings = export
        };
        JsonNode node = JsonSerializer.SerializeToNode(document, JsonOptions)
            ?? throw new InvalidOperationException("无法序列化配置。");
        if (node["Settings"] is JsonObject settings)
        {
            settings.Remove("UsedWallpapers");
            settings.Remove("WallpaperHistory");
            settings.Remove("WallpaperHistoryIndex");
        }
        return node.ToJsonString(JsonOptions);
    }

    public static AppSettings PrepareExportSettings(AppSettings snapshot)
    {
        // Caller must pass a copy. Export() uses SettingsStore.Snapshot().
        snapshot.UsedWallpapers = new();
        snapshot.WallpaperHistory = new();
        snapshot.WallpaperHistoryIndex = -1;
        snapshot.LastWallpaper = WallpaperFileName(snapshot.LastWallpaper);
        snapshot.WallpaperFolder = snapshot.WallpaperFolder ?? "";
        return snapshot;
    }

    public static Document ParseDocument(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("配置文件无效。");
        Document? document;
        try { document = JsonSerializer.Deserialize<Document>(json, JsonOptions); }
        catch (JsonException exception) { throw new InvalidDataException("配置文件不是有效的 JSON：" + exception.Message); }
        if (document == null) throw new InvalidDataException("配置文件无效。");
        if (!string.Equals(document.Format, FormatName, StringComparison.Ordinal))
            throw new InvalidDataException("不支持此配置文件格式。需要 DeskCat 导出的配置。");
        if (document.Version < MinimumVersion)
            throw new InvalidDataException("不支持此配置文件版本。");
        if (document.Settings == null)
            throw new InvalidDataException("配置文件缺少 Settings 对象，无法导入。");
        return document;
    }

    public static WallpaperRef ResolveWallpaper(AppSettings settings)
    {
        string folder = settings.WallpaperFolder?.Trim() ?? "";
        string last = settings.LastWallpaper?.Trim() ?? "";
        string fileName = "";
        string? fullPath = null;

        if (!string.IsNullOrWhiteSpace(last))
        {
            if (HasDirectory(last))
            {
                fileName = Path.GetFileName(last);
                if (string.IsNullOrWhiteSpace(folder))
                    folder = Path.GetDirectoryName(last) ?? "";
                try
                {
                    if (File.Exists(last))
                    {
                        fullPath = Path.GetFullPath(last);
                        fileName = Path.GetFileName(fullPath);
                    }
                }
                catch (Exception exception) when (exception is ArgumentException or PathTooLongException or NotSupportedException) { }
            }
            else fileName = last;
        }

        bool folderExists = false;
        try { folderExists = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) { }

        if (fullPath == null && folderExists && !string.IsNullOrWhiteSpace(fileName))
        {
            try
            {
                string combined = Path.Combine(folder, fileName);
                if (File.Exists(combined)) fullPath = Path.GetFullPath(combined);
            }
            catch (Exception exception) when (exception is ArgumentException or PathTooLongException or NotSupportedException or IOException) { }
        }

        return new WallpaperRef(folder, fileName, fullPath, folderExists, fullPath != null);
    }

    public static string WallpaperFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        return HasDirectory(path) ? Path.GetFileName(path) : path.Trim();
    }

    private static bool HasDirectory(string path)
    {
        if (Path.IsPathRooted(path)) return true;
        return path.IndexOf(Path.DirectorySeparatorChar) >= 0 || path.IndexOf(Path.AltDirectorySeparatorChar) >= 0;
    }
}
