using System;
using Microsoft.Win32;

namespace DeskCat.Services;

public static class StartupService
{
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DeskCat";

    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistryPath);
        return string.Equals(key?.GetValue(ValueName) as string, Command(), StringComparison.OrdinalIgnoreCase);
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
        }
        else key.DeleteValue(ValueName, false);
    }

    private static string Command() => $"\"{Environment.ProcessPath}\" --startup";
}
