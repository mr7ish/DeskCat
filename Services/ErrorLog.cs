using System;
using System.IO;

namespace DeskCat.Services;

internal static class ErrorLog
{
    public static void Write(Exception exception) => Write(exception.ToString());

    public static void Write(string message)
    {
        try
        {
            string directory = AppDataFolder.Root;
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "errors.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Move(path, path + ".previous", true);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception) { }
    }
}
