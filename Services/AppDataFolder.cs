using System;
using System.IO;
using System.Text;

namespace DeskCraft.Services;

internal static class AppDataFolder
{
    public const string CurrentName = "DeskCat";
    public const string LegacyName = "DeskCraft";

    public static string Root { get; } = Resolve();

    private static string Resolve()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string current = Path.Combine(local, CurrentName);
        string legacy = Path.Combine(local, LegacyName);

        if (!Directory.Exists(current) && Directory.Exists(legacy))
        {
            try
            {
                Directory.Move(legacy, current);
                RewriteLegacyPaths(current, legacy, current);
            }
            catch (Exception)
            {
                try
                {
                    CopyDirectory(legacy, current);
                    RewriteLegacyPaths(current, legacy, current);
                }
                catch (Exception)
                {
                }
            }
        }

        Directory.CreateDirectory(current);
        return current;
    }

    private static void RewriteLegacyPaths(string directory, string legacyRoot, string currentRoot)
    {
        string settingsPath = Path.Combine(directory, "settings.json");
        if (!File.Exists(settingsPath)) return;

        string text = File.ReadAllText(settingsPath);
        string updated = ReplacePath(text, legacyRoot, currentRoot);
        if (!string.Equals(text, updated, StringComparison.Ordinal))
            File.WriteAllText(settingsPath, updated);
    }

    private static string ReplacePath(string text, string from, string to)
    {
        string result = ReplaceOrdinalIgnoreCase(text, from, to);
        return ReplaceOrdinalIgnoreCase(result, from.Replace("\\", "\\\\"), to.Replace("\\", "\\\\"));
    }

    private static string ReplaceOrdinalIgnoreCase(string text, string from, string to)
    {
        if (string.IsNullOrEmpty(from)) return text;
        var builder = new StringBuilder(text.Length);
        int index = 0;
        while (index < text.Length)
        {
            int found = text.IndexOf(from, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                builder.Append(text, index, text.Length - index);
                break;
            }

            builder.Append(text, index, found - index);
            builder.Append(to);
            index = found + from.Length;
        }

        return builder.ToString();
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string target = Path.Combine(destination, relative);
            string? folder = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            if (!File.Exists(target)) File.Copy(file, target);
        }
    }
}
