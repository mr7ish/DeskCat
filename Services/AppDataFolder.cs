using System;
using System.IO;

namespace DeskCat.Services;

internal static class AppDataFolder
{
    public const string CurrentName = "DeskCat";

    public static string Root { get; } = Resolve();

    private static string Resolve()
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), CurrentName);
        Directory.CreateDirectory(directory);
        return directory;
    }
}
