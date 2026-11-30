using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeskCraft.Models;
using DeskCraft.Services;

namespace DeskCraft;

public partial class AppPickerWindow : Window
{
    private IReadOnlyList<DockEntry> entries = Array.Empty<DockEntry>();
    private readonly HashSet<string> selectedTargets = new(StringComparer.OrdinalIgnoreCase);
    private bool filtering;
    public IReadOnlyList<DockEntry> SelectedEntries { get; private set; } = Array.Empty<DockEntry>();
    public AppPickerWindow() => InitializeComponent();

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        try
        {
            entries = await ShellEntryService.GetApplicationsAsync();
            if (!IsVisible) return;
            Filter();
            SearchBox.Focus();
        }
        catch (Exception exception) { Hint.Text = "无法读取列表：" + exception.Message; }
    }

    private void Filter()
    {
        if (Applications == null) return;
        DockEntry[] filtered = entries.Where(entry => entry.Name.Contains(SearchBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
        filtering = true;
        Applications.ItemsSource = filtered;
        foreach (DockEntry entry in filtered)
            if (selectedTargets.Contains(entry.Target)) Applications.SelectedItems.Add(entry);
        filtering = false;
        UpdateSelectionHint();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs args) => Filter();
    private void OnAdd(object sender, RoutedEventArgs args)
    {
        SelectedEntries = entries.Where(entry => selectedTargets.Contains(entry.Target)).ToArray();
        if (SelectedEntries.Count == 0) return;
        DialogResult = true;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (filtering) return;
        foreach (DockEntry entry in args.AddedItems) selectedTargets.Add(entry.Target);
        foreach (DockEntry entry in args.RemovedItems) selectedTargets.Remove(entry.Target);
        UpdateSelectionHint();
    }

    private void UpdateSelectionHint()
    {
        if (Hint == null || AddButton == null) return;
        Hint.Text = $"点击可多选 · 已选 {selectedTargets.Count} 个（含搜索外）";
        AddButton.IsEnabled = selectedTargets.Count > 0;
    }
    private void OnListKeyDown(object sender, KeyEventArgs args) { if (args.Key == Key.Enter) { OnAdd(sender, args); args.Handled = true; } }
    private void OnSourceInitialized(object? sender, EventArgs args) => ((App)Application.Current).Themes.ApplyTitleBar(this);
}
