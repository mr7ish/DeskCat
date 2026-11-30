using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskCraft.Models;

namespace DeskCraft.Services;

public sealed record LaunchIdentity(string Path, string AppId, bool IsApplication);

public static class ShellEntryService
{
    private static readonly object CollectionGate = new();
    public static string CollectionPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskCraft", "Collection");

    public static DockEntry FromPath(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("此入口的目标已移动或删除，请重新指定位置。", path);
        return new DockEntry { Name = Directory.Exists(path) ? new DirectoryInfo(path).Name : Path.GetFileNameWithoutExtension(path), Target = path };
    }

    public static Task<T> OnStaAsync<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(action()); }
            catch (Exception exception) { completion.SetException(exception); }
        }) { IsBackground = true, Name = "DeskCraft Shell" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    public static LaunchIdentity Resolve(DockEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.AppId)) return new LaunchIdentity("", entry.AppId, true);
        string path = entry.Target;
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("入口已失效，请右键重新指定位置。", path);
        if (string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            object? shell = null;
            object? shortcut = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!);
                shortcut = ((dynamic)shell!).CreateShortcut(path);
                string target = ((dynamic)shortcut).TargetPath;
                string arguments = ((dynamic)shortcut).Arguments;
                string appId = ReadAppId(path);
                if (!string.IsNullOrEmpty(appId)) return new LaunchIdentity(target, appId, true);
                const string appsPrefix = "shell:AppsFolder\\";
                int marker = arguments.IndexOf(appsPrefix, StringComparison.OrdinalIgnoreCase);
                if (marker >= 0) return new LaunchIdentity("", arguments[(marker + appsPrefix.Length)..].Trim().Trim('"'), true);
                if (!string.IsNullOrWhiteSpace(target)) path = target;
            }
            finally { Release(shortcut); Release(shell); }
        }
        bool application = string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase);
        if (application && !File.Exists(path)) throw new FileNotFoundException("应用已移动或卸载，请重新指定位置。", path);
        return new LaunchIdentity(path, "", application);
    }

    public static Task<IReadOnlyList<DockEntry>> GetApplicationsAsync() => OnStaAsync<IReadOnlyList<DockEntry>>(() =>
    {
        var entries = new List<DockEntry>();
        foreach (string directory in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) })
        {
            if (!Directory.Exists(directory)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (string path in Directory.EnumerateFiles(directory, "*.lnk", options))
            {
                try
                {
                    DockEntry entry = FromPath(path);
                    if (Resolve(entry).IsApplication) entries.Add(entry);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException) { }
            }
        }
        object? shell = null;
        object? folder = null;
        object? items = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            folder = ((dynamic)shell!).NameSpace("shell:AppsFolder");
            if (folder != null)
            {
                items = ((dynamic)folder).Items();
                int count = ((dynamic)items).Count;
                for (int index = 0; index < count; index++)
                {
                    object? item = null;
                    try
                    {
                        item = ((dynamic)items).Item(index);
                        string appId = ((dynamic)item).Path;
                        if (!appId.Contains('!')) continue;
                        entries.Add(new DockEntry { Name = ((dynamic)item).Name, Target = "shell:AppsFolder\\" + appId, AppId = appId });
                    }
                    finally { Release(item); }
                }
            }
        }
        catch (COMException) { }
        finally { Release(items); Release(folder); Release(shell); }
        return entries.DistinctBy(entry => entry.Target, StringComparer.OrdinalIgnoreCase).OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    });

    public static void AddToCollection(DockEntry entry)
    {
        lock (CollectionGate) WriteCollectionShortcut(entry);
    }

    private static void WriteCollectionShortcut(DockEntry entry)
    {
        Directory.CreateDirectory(CollectionPath);
        string name = string.Concat(entry.Name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        if (string.IsNullOrWhiteSpace(name)) name = "快捷方式";
        string destination = Path.Combine(CollectionPath, name + ".lnk");
        for (int suffix = 2; File.Exists(destination); suffix++) destination = Path.Combine(CollectionPath, $"{name} ({suffix}).lnk");
        if (string.IsNullOrEmpty(entry.AppId) && string.Equals(Path.GetExtension(entry.Target), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(entry.Target, destination);
            return;
        }
        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!);
            shortcut = ((dynamic)shell!).CreateShortcut(destination);
            if (!string.IsNullOrEmpty(entry.AppId))
            {
                ((dynamic)shortcut).TargetPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                ((dynamic)shortcut).Arguments = "\"shell:AppsFolder\\" + entry.AppId + "\"";
            }
            else
            {
                ((dynamic)shortcut).TargetPath = entry.Target;
                ((dynamic)shortcut).WorkingDirectory = Directory.Exists(entry.Target) ? entry.Target : Path.GetDirectoryName(entry.Target);
            }
            ((dynamic)shortcut).Save();
        }
        finally { Release(shortcut); Release(shell); }
    }

    public static bool IsCollectionShortcut(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), CollectionPath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase);

    public static void RetargetCollection(string shortcutPath, string target)
    {
        if (!IsCollectionShortcut(shortcutPath)) throw new InvalidOperationException("只能修改收纳箱中的快捷方式。");
        FromPath(target);
        if (string.Equals(shortcutPath, target, StringComparison.OrdinalIgnoreCase)) return;
        if (string.Equals(Path.GetExtension(target), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(target, shortcutPath, true);
            return;
        }
        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!);
            shortcut = ((dynamic)shell!).CreateShortcut(shortcutPath);
            ((dynamic)shortcut).TargetPath = target;
            ((dynamic)shortcut).Arguments = "";
            ((dynamic)shortcut).IconLocation = "";
            ((dynamic)shortcut).WorkingDirectory = Directory.Exists(target) ? target : Path.GetDirectoryName(target);
            ((dynamic)shortcut).Save();
        }
        finally { Release(shortcut); Release(shell); }
    }

    public static ImageSource? LoadIcon(DockEntry entry)
    {
        IntPtr image = IntPtr.Zero;
        object? item = null;
        try
        {
            Guid identifier = typeof(IShellItemImageFactory).GUID;
            int result = SHCreateItemFromParsingName(entry.Target, IntPtr.Zero, ref identifier, out item);
            if (result < 0 || item == null) return null;
            ((IShellItemImageFactory)item).GetImage(new NativeSize { Width = 64, Height = 64 }, 0x4 | 0x1, out image);
            BitmapSource bitmap = Imaging.CreateBitmapSourceFromHBitmap(image, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception exception) when (exception is COMException or ArgumentException) { return null; }
        finally { if (image != IntPtr.Zero) DeleteObject(image); Release(item); }
    }

    private static string ReadAppId(string path)
    {
        object? shell = null;
        object? folder = null;
        object? item = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            folder = ((dynamic)shell!).NameSpace(Path.GetDirectoryName(path));
            item = ((dynamic)folder!).ParseName(Path.GetFileName(path));
            return item == null ? "" : ((dynamic)item).ExtendedProperty("System.AppUserModel.ID") as string ?? "";
        }
        finally { Release(item); Release(folder); Release(shell); }
    }

    private static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Width; public int Height; }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { void GetImage(NativeSize size, uint flags, out IntPtr bitmap); }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid identifier, [MarshalAs(UnmanagedType.Interface)] out object? item);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr value);
}
