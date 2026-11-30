using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DeskCraft.Models;

namespace DeskCraft.Services;

public sealed class DockService : IDisposable
{
    private readonly App app;
    private readonly WindowActivationService activation = new();
    private DockWindow? window;
    public event Action? EntriesChanged;
    public IReadOnlyList<DockEntry> Entries
    {
        get { var settings = app.Store.Snapshot(); return settings.DockGroups.SelectMany(group => settings.DockEntries.Where(entry => entry.Group == group)).ToList(); }
    }
    public string Mode => app.Store.Snapshot().DockMode;
    public bool Enabled => Mode != "Hidden";

    public DockService(App app)
    {
        this.app = app;
        Directory.CreateDirectory(ShellEntryService.CollectionPath);
    }

    public void Start()
    {
        if (Enabled) { window ??= new DockWindow(app, this); window.Start(); }
    }

    public void SetMode(string mode)
    {
        if (mode is not ("Always" or "AutoHide" or "Hidden")) throw new ArgumentException("无效的 Dock 显示模式。");
        if (mode == "Hidden" && app.Store.Snapshot().TaskbarFullyHidden)
            throw new InvalidOperationException("任务栏已完全隐藏，请先恢复任务栏，再完全隐藏 Dock。");
        app.Store.Update(settings => { settings.DockMode = mode; settings.DockEnabled = mode != "Hidden"; });
        if (Enabled) Start();
        else window?.Suspend();
    }

    public void UpdateAppearance(double height, double iconSize, double magnification, double transparency)
    {
        app.Store.Update(settings =>
        {
            settings.DockHeight = Math.Clamp(height, 40, 88);
            settings.DockIconSize = Math.Clamp(iconSize, 24, settings.DockHeight - 12);
            settings.DockMagnification = Math.Clamp(magnification, 1, 1.6);
            settings.DockOpacity = 1 - Math.Clamp(transparency, 0, 1);
        });
        if (Enabled) Start();
    }

    public void Reveal()
    {
        if (!Enabled) SetMode("AutoHide");
        Start();
        window!.Reveal();
    }

    public void Add(IEnumerable<DockEntry> entries)
    {
        app.Store.Update(settings =>
        {
            foreach (DockEntry entry in entries)
                if (!settings.DockEntries.Any(existing => string.Equals(existing.Target, entry.Target, StringComparison.OrdinalIgnoreCase))) settings.DockEntries.Add(entry);
        });
        EntriesChanged?.Invoke();
    }

    public void Remove(string id)
    {
        app.Store.Update(settings => settings.DockEntries.RemoveAll(entry => entry.Id == id));
        EntriesChanged?.Invoke();
    }

    public void RemoveMany(IEnumerable<string> ids)
    {
        var selected = ids.ToHashSet();
        app.Store.Update(settings => settings.DockEntries.RemoveAll(entry => selected.Contains(entry.Id)));
        EntriesChanged?.Invoke();
    }

    public void Replace(string id, DockEntry replacement)
    {
        app.Store.Update(settings =>
        {
            int index = settings.DockEntries.FindIndex(entry => entry.Id == id);
            if (index >= 0) settings.DockEntries[index] = replacement with { Id = id, Group = settings.DockEntries[index].Group };
        });
        EntriesChanged?.Invoke();
    }

    public void Move(string id, string? beforeId, string? group = null)
    {
        if (id == beforeId) return;
        app.Store.Update(settings =>
        {
            DockEntry? entry = settings.DockEntries.FirstOrDefault(candidate => candidate.Id == id);
            if (entry == null) return;
            settings.DockEntries.Remove(entry);
            string destination = group ?? settings.DockEntries.FirstOrDefault(candidate => candidate.Id == beforeId)?.Group ?? entry.Group;
            if (!settings.DockGroups.Contains(destination)) destination = "默认";
            entry = entry with { Group = destination };
            int index = beforeId == null ? -1 : settings.DockEntries.FindIndex(candidate => candidate.Id == beforeId);
            if (index < 0) settings.DockEntries.Add(entry);
            else settings.DockEntries.Insert(index, entry);
        });
        EntriesChanged?.Invoke();
    }

    public void Refresh()
    {
        EntriesChanged?.Invoke();
        if (Enabled) Start(); else window?.Suspend();
    }

    public void AddGroup(string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 30) throw new ArgumentException("组名长度应为 1–30 个字符。");
        app.Store.Update(settings => { if (!settings.DockGroups.Contains(name)) settings.DockGroups.Add(name); });
        EntriesChanged?.Invoke();
    }

    public void RemoveGroup(string name)
    {
        if (name == "默认") throw new InvalidOperationException("默认组不能删除。");
        app.Store.Update(settings =>
        {
            settings.DockGroups.Remove(name);
            settings.DockEntries = settings.DockEntries.Select(entry => entry.Group == name ? entry with { Group = "默认" } : entry).ToList();
        });
        EntriesChanged?.Invoke();
    }

    public void AssignGroup(IEnumerable<string> ids, string group)
    {
        var selected = ids.ToHashSet();
        app.Store.Update(settings =>
        {
            if (!settings.DockGroups.Contains(group)) throw new InvalidOperationException("分组不存在。");
            settings.DockEntries = settings.DockEntries.Select(entry => selected.Contains(entry.Id) ? entry with { Group = group } : entry).ToList();
        });
        EntriesChanged?.Invoke();
    }

    public void MoveGroup(string group, string? beforeGroup)
    {
        if (group == beforeGroup) return;
        app.Store.Update(settings =>
        {
            if (!settings.DockGroups.Contains(group)) return;
            settings.DockGroups.Remove(group);
            int index = beforeGroup == null ? -1 : settings.DockGroups.IndexOf(beforeGroup);
            if (index < 0) settings.DockGroups.Add(group); else settings.DockGroups.Insert(index, group);
        });
        EntriesChanged?.Invoke();
    }

    public void RenameGroup(string group, string name)
    {
        name = name.Trim();
        if (name == group) return;
        if (name.Length is < 1 or > 30) throw new ArgumentException("组名长度应为 1–30 个字符。");
        if (group == "默认") throw new InvalidOperationException("默认组不能重命名。");
        app.Store.Update(settings =>
        {
            int index = settings.DockGroups.IndexOf(group);
            if (index < 0) return;
            if (settings.DockGroups.Contains(name)) throw new InvalidOperationException("该组名已存在。");
            settings.DockGroups[index] = name;
            settings.DockEntries = settings.DockEntries.Select(entry => entry.Group == group ? entry with { Group = name } : entry).ToList();
        });
        EntriesChanged?.Invoke();
    }

    public Task OpenAsync(DockEntry entry) => activation.OpenAsync(entry);
    public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(DockEntry entry) => activation.FindWindowsAsync(entry);

    public void Dispose()
    {
        window?.Dispose();
        activation.Dispose();
    }
}
