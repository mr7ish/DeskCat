using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace DeskCat.Services;

public sealed record WallpaperLibrary(string[] Files, int UsedCount);

public sealed class WallpaperService
{
    private readonly SettingsStore store;
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".bmp" };

    public WallpaperService(SettingsStore store) => this.store = store;

    public bool CanGoPrevious => store.Snapshot().WallpaperHistoryIndex > 0;

    public async Task InitializeDefaultsAsync()
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "Wallpapers");
        string destination = Path.Combine(AppDataFolder.Root, "Wallpapers");
        string configured = store.Snapshot().WallpaperFolder;
        bool usesDefault = string.IsNullOrWhiteSpace(configured)
            || string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)),
                StringComparison.OrdinalIgnoreCase);
        if (!usesDefault) return;

        await Task.Run(() =>
        {
            Directory.CreateDirectory(destination);
            if (!Directory.Exists(bundled)) throw new DirectoryNotFoundException("默认壁纸缺失，请保留程序目录中的 Wallpapers 文件夹。");
            foreach (string source in Directory.EnumerateFiles(bundled))
            {
                if (!Extensions.Contains(Path.GetExtension(source))) continue;
                string target = Path.Combine(destination, Path.GetFileName(source));
                if (!File.Exists(target)) File.Copy(source, target);
            }
        });
        if (string.IsNullOrWhiteSpace(configured))
            store.Update(settings => { if (string.IsNullOrWhiteSpace(settings.WallpaperFolder)) settings.WallpaperFolder = destination; });
    }

    public async Task<string> PreviousAsync()
    {
        await gate.WaitAsync();
        try
        {
            var settings = store.Snapshot();
            for (int index = settings.WallpaperHistoryIndex - 1; index >= 0; index--)
            {
                string path = settings.WallpaperHistory[index];
                if (!await Task.Run(() => IsReadableImage(path))) continue;
                await ApplyAsync(path);
                store.Update(next => { next.LastWallpaper = path; next.WallpaperHistoryIndex = index; });
                return "已返回上一张壁纸。";
            }
            throw new InvalidOperationException("没有可用的上一张壁纸，历史图片可能已被移动或删除。");
        }
        finally { gate.Release(); }
    }

    public async Task<WallpaperLibrary> ReadLibraryAsync()
    {
        var settings = store.Snapshot();
        string[] files = await Task.Run(() => Scan(settings.WallpaperFolder));
        var used = new HashSet<string>(settings.UsedWallpapers, StringComparer.OrdinalIgnoreCase);
        return new WallpaperLibrary(files, files.Count(used.Contains));
    }

    public async Task<string> NextAsync()
    {
        await gate.WaitAsync();
        try
        {
            var settings = store.Snapshot();
            for (int index = settings.WallpaperHistoryIndex + 1; index < settings.WallpaperHistory.Count; index++)
            {
                string path = settings.WallpaperHistory[index];
                if (!await Task.Run(() => IsReadableImage(path))) continue;
                await ApplyAsync(path);
                store.Update(next => { next.LastWallpaper = path; next.WallpaperHistoryIndex = index; });
                return "已切换到历史记录中的下一张壁纸。";
            }
            string[] files = await Task.Run(() => Scan(settings.WallpaperFolder));
            if (files.Length == 0) throw new InvalidOperationException("文件夹内没有支持的图片，请添加 JPG、PNG 或 BMP 图片。");
            var available = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<string>(settings.UsedWallpapers.Where(available.Contains), StringComparer.OrdinalIgnoreCase);
            var candidates = files.Where(file => !used.Contains(file)).ToList();
            if (candidates.Count == 0)
            {
                used.Clear();
                candidates.AddRange(files);
            }
            var unreadable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool retriedUsed = false;
            int invalidCount = 0;
            while (true)
            {
                if (candidates.Count == 0)
                {
                    if (retriedUsed || used.Count == 0) break;
                    retriedUsed = true;
                    used.Clear();
                    candidates.AddRange(files.Where(file => !unreadable.Contains(file)));
                    if (candidates.Count == 0) break;
                }
                var preferred = candidates.Where(file => !string.Equals(file, settings.LastWallpaper, StringComparison.OrdinalIgnoreCase)).ToList();
                var pool = preferred.Count > 0 ? preferred : candidates;
                string selected = pool[Random.Shared.Next(pool.Count)];
                candidates.Remove(selected);
                bool valid = await Task.Run(() => IsReadableImage(selected));
                if (!valid)
                {
                    invalidCount++;
                    unreadable.Add(selected);
                    continue;
                }
                await ApplyAsync(selected);
                used.Add(selected);
                store.Update(next =>
                {
                    next.LastWallpaper = selected;
                    next.UsedWallpapers = used.ToList();
                    if (next.WallpaperHistoryIndex < next.WallpaperHistory.Count - 1)
                        next.WallpaperHistory.RemoveRange(next.WallpaperHistoryIndex + 1, next.WallpaperHistory.Count - next.WallpaperHistoryIndex - 1);
                    next.WallpaperHistory.Add(selected);
                    if (next.WallpaperHistory.Count > 200) next.WallpaperHistory.RemoveAt(0);
                    next.WallpaperHistoryIndex = next.WallpaperHistory.Count - 1;
                });
                return invalidCount > 0 ? $"已切换壁纸，跳过 {invalidCount} 张无法读取的图片。" : "壁纸已更新，所有显示器使用同一张。";
            }
            throw new InvalidOperationException("文件夹中的图片均无法读取，当前壁纸已保留。请检查图片及文件访问权限。");
        }
        finally { gate.Release(); }
    }

    private static string[] Scan(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return Array.Empty<string>();
        if (!Directory.Exists(folder)) throw new IOException("壁纸文件夹无法访问，当前壁纸已保留。请检查文件夹位置。");
        return Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
            .Where(file => Extensions.Contains(Path.GetExtension(file))).ToArray();
    }

    private static bool IsReadableImage(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.DecodePixelWidth = 32;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            return image.PixelWidth > 0 && image.PixelHeight > 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or COMException)
        {
            return false;
        }
    }

    public async Task ApplyFileAsync(string path)
    {
        await gate.WaitAsync();
        try
        {
            if (!await Task.Run(() => IsReadableImage(path)))
                throw new InvalidOperationException("无法读取该壁纸文件，请检查图片格式和权限。");
            await ApplyAsync(path);
            store.Update(next =>
            {
                next.LastWallpaper = path;
                if (!next.UsedWallpapers.Contains(path, StringComparer.OrdinalIgnoreCase))
                    next.UsedWallpapers.Add(path);
                int existing = next.WallpaperHistory.FindIndex(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
                if (existing >= 0)
                {
                    next.WallpaperHistoryIndex = existing;
                    return;
                }
                if (next.WallpaperHistoryIndex < next.WallpaperHistory.Count - 1)
                    next.WallpaperHistory.RemoveRange(next.WallpaperHistoryIndex + 1, next.WallpaperHistory.Count - next.WallpaperHistoryIndex - 1);
                next.WallpaperHistory.Add(path);
                if (next.WallpaperHistory.Count > 200) next.WallpaperHistory.RemoveAt(0);
                next.WallpaperHistoryIndex = next.WallpaperHistory.Count - 1;
            });
        }
        finally { gate.Release(); }
    }

    private static Task ApplyAsync(string path)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            object? instance = null;
            try
            {
                Type type = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), true)!;
                instance = Activator.CreateInstance(type)!;
                var wallpaper = (IDesktopWallpaper)instance;
                wallpaper.SetPosition(4);
                wallpaper.SetWallpaper(null, path);
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
            finally { if (instance != null && Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance); }
        }) { IsBackground = true, Name = "DeskCat Wallpaper" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitor);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor, out MonitorRect rectangle);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(int position);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorRect { public int Left; public int Top; public int Right; public int Bottom; }
}
