using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DeskCat.Services;

public sealed class StarredService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object gate = new();
    private readonly SemaphoreSlim io = new(1, 1);
    private StarredIndex index;

    public static string Folder { get; } = Path.Combine(AppContext.BaseDirectory, "Starred");
    private static string IndexPath => Path.Combine(Folder, "starred-index.json");

    public event Action? Changed;

    public StarredService()
    {
        Directory.CreateDirectory(Folder);
        index = Load();
    }

    /// <summary>Opens the Starred folder in Explorer, creating it first if needed.</summary>
    public static void OpenFolder()
    {
        Directory.CreateDirectory(Folder);
        Process.Start(new ProcessStartInfo
        {
            FileName = Folder,
            UseShellExecute = true
        });
    }

    public bool IsStarred(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return false;
        string normalized = Normalize(sourcePath);
        lock (gate)
        {
            if (index.Items.Any(item => string.Equals(item.SourcePath, normalized, StringComparison.OrdinalIgnoreCase)))
                return true;
            try
            {
                if (!File.Exists(sourcePath)) return false;
                string hash = ComputeHash(sourcePath);
                return index.Items.Any(item => string.Equals(item.Sha256, hash, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public async Task<bool> ToggleAsync(string sourcePath)
    {
        if (IsStarred(sourcePath))
        {
            await UnstarAsync(sourcePath);
            return false;
        }

        await StarAsync(sourcePath);
        return true;
    }

    public async Task StarAsync(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) throw new ArgumentException("壁纸路径无效。");
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("找不到壁纸文件。", sourcePath);

        await io.WaitAsync();
        try
        {
            string normalized = Normalize(sourcePath);
            string hash = await Task.Run(() => ComputeHash(sourcePath));
            string extension = Path.GetExtension(sourcePath);
            if (string.IsNullOrWhiteSpace(extension)) extension = ".png";
            string originalName = Path.GetFileName(sourcePath);

            string? existingStored = null;
            string storedName;
            lock (gate)
            {
                StarredItem? existing = index.Items.FirstOrDefault(item =>
                    string.Equals(item.SourcePath, normalized, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Sha256, hash, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.SourcePath = normalized;
                    existing.Sha256 = hash;
                    existingStored = existing.StoredName;
                    storedName = existing.StoredName;
                }
                else
                {
                    storedName = ChooseStoredName(originalName, hash, extension);
                }
            }

            string destination = Path.Combine(Folder, storedName);
            if (!File.Exists(destination))
                await Task.Run(() => File.Copy(sourcePath, destination, true));

            lock (gate)
            {
                StarredItem? existing = index.Items.FirstOrDefault(item =>
                    string.Equals(item.SourcePath, normalized, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Sha256, hash, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    index.Items.Add(new StarredItem
                    {
                        SourcePath = normalized,
                        StoredName = storedName,
                        Sha256 = hash
                    });
                }
                else
                {
                    existing.SourcePath = normalized;
                    existing.StoredName = storedName;
                    existing.Sha256 = hash;
                }
                SaveLocked();
            }

            Changed?.Invoke();
        }
        finally { io.Release(); }
    }

    public async Task UnstarAsync(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return;

        await io.WaitAsync();
        try
        {
            string normalized = Normalize(sourcePath);
            string? hash = null;
            try { if (File.Exists(sourcePath)) hash = await Task.Run(() => ComputeHash(sourcePath)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }

            List<string> removeFiles = new();
            lock (gate)
            {
                for (int i = index.Items.Count - 1; i >= 0; i--)
                {
                    StarredItem item = index.Items[i];
                    bool match = string.Equals(item.SourcePath, normalized, StringComparison.OrdinalIgnoreCase)
                        || (hash != null && string.Equals(item.Sha256, hash, StringComparison.OrdinalIgnoreCase));
                    if (!match) continue;
                    removeFiles.Add(Path.Combine(Folder, item.StoredName));
                    index.Items.RemoveAt(i);
                }
                SaveLocked();
            }

            await Task.Run(() =>
            {
                foreach (string path in removeFiles)
                {
                    try { if (File.Exists(path)) File.Delete(path); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                }
            });
            Changed?.Invoke();
        }
        finally { io.Release(); }
    }

    private string ChooseStoredName(string originalName, string hash, string extension)
    {
        string safeName = string.Join("_", originalName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (string.IsNullOrWhiteSpace(safeName)) safeName = hash[..12] + extension;
        string candidate = safeName;
        if (!File.Exists(Path.Combine(Folder, candidate)) && index.Items.All(item => !string.Equals(item.StoredName, candidate, StringComparison.OrdinalIgnoreCase)))
            return candidate;

        string prefixed = hash[..12] + "_" + safeName;
        if (prefixed.Length > 180) prefixed = hash[..12] + extension;
        return prefixed;
    }

    private StarredIndex Load()
    {
        try
        {
            if (!File.Exists(IndexPath)) return new StarredIndex();
            StarredIndex? loaded = JsonSerializer.Deserialize<StarredIndex>(File.ReadAllText(IndexPath), JsonOptions);
            loaded ??= new StarredIndex();
            loaded.Items ??= new();
            loaded.Items.RemoveAll(item => item == null || string.IsNullOrWhiteSpace(item.StoredName));
            return loaded;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return new StarredIndex();
        }
    }

    private void SaveLocked()
    {
        Directory.CreateDirectory(Folder);
        string temporary = IndexPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(index, JsonOptions));
        File.Move(temporary, IndexPath, true);
    }

    private static string Normalize(string path) => Path.GetFullPath(path);

    private static string ComputeHash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private sealed class StarredIndex
    {
        public List<StarredItem> Items { get; set; } = new();
    }

    private sealed class StarredItem
    {
        public string SourcePath { get; set; } = "";
        public string StoredName { get; set; } = "";
        public string Sha256 { get; set; } = "";
    }
}
