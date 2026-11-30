using System;
using Microsoft.Win32;

namespace DeskCat.Services;

public static class StartupService
{
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DeskCat";
    private const string LegacyValueName = "DeskCraft";

    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistryPath);
        string command = Command();
        return string.Equals(key?.GetValue(ValueName) as string, command, StringComparison.OrdinalIgnoreCase)
            || string.Equals(key?.GetValue(LegacyValueName) as string, command, StringComparison.OrdinalIgnoreCase);
    }

    public static void SetEnabled(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath);
        if (enabled)
        {
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException("无法获取应用位置。");
            if (!string.Equals(System.IO.Path.GetFileName(executable), "DeskCat.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请从发布目录启动 DeskCat 后设置开机自启动。");
            key.SetValue(ValueName, Command());
            key.DeleteValue(LegacyValueName, false);
        }
        else
        {
            key.DeleteValue(ValueName, false);
            key.DeleteValue(LegacyValueName, false);
        }
    }

    private static string Command() => $"\"{Environment.ProcessPath}\" --startup";

    internal static void MigrateExecutableName()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: true);
        if (key is null) return;

        string? current = key.GetValue(ValueName) as string;
        string? legacy = key.GetValue(LegacyValueName) as string;
        if (string.IsNullOrEmpty(current) && string.IsNullOrEmpty(legacy)) return;

        string command = Command();
        string oldExecutable = System.IO.Path.Combine(AppContext.BaseDirectory, "DeskCraft.exe");
        string oldCommand = $"\"{oldExecutable}\" --startup";

        bool pointsHere =
            string.Equals(current, command, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(current, oldCommand, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(legacy, command, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(legacy, oldCommand, StringComparison.OrdinalIgnoreCase);

        if (pointsHere)
        {
            SetEnabled(true);
            return;
        }

        if (!string.IsNullOrEmpty(legacy) && string.IsNullOrEmpty(current))
        {
            key.SetValue(ValueName, legacy);
            key.DeleteValue(LegacyValueName, false);
        }
    }
}
