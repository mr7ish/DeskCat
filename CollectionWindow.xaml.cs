using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskCat.Models;
using DeskCat.Services;
using Microsoft.Win32;

namespace DeskCat;

public partial class CollectionWindow : Window
{
    private readonly App app;
    private readonly DockService service;
    private readonly Stack<string> history = new();
    private List<CollectionItem> entries = new();
    private string directory = ShellEntryService.CollectionPath;
    private int revision;
    private bool ready;
    private bool busy;
    private bool dialogOpen;
    private bool closing;
    private bool IsRoot => string.Equals(directory, ShellEntryService.CollectionPath, StringComparison.OrdinalIgnoreCase);

    public CollectionWindow(App app, DockService service)
    {
        this.app = app;
        this.service = service;
        InitializeComponent();
        Closed += (_, _) => { ready = false; revision++; };
    }

    private async void OnLoaded(object sender, RoutedEventArgs args) { ready = true; await RefreshAsync(); }
    private async void OnActivated(object? sender, EventArgs args) { if (ready && !busy) await RefreshAsync(); }
    protected override void OnClosing(CancelEventArgs args)
    {
        closing = true;
        ready = false;
        base.OnClosing(args);
    }

    private void OnDeactivated(object? sender, EventArgs args)
    {
        if (closing || !IsLoaded || !IsVisible || dialogOpen || busy || EntriesList.ContextMenu?.IsOpen == true || AddButton.ContextMenu?.IsOpen == true) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (closing || !IsLoaded || !IsVisible || dialogOpen || busy || EntriesList.ContextMenu?.IsOpen == true || AddButton.ContextMenu?.IsOpen == true) return;
            try { Close(); }
            catch (InvalidOperationException) { }
        }), DispatcherPriority.Background);
    }

    private async Task RefreshAsync()
    {
        int version = ++revision;
        try
        {
            string target = directory;
            List<CollectionItem> items = await Task.Run(() => Directory.EnumerateFileSystemEntries(target)
                .Select(path => new CollectionItem(ShellEntryService.FromPath(path)))
                .OrderBy(item => item.Entry.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
            if (version != revision || !ready) return;
            entries = items;
            LocationText.Text = IsRoot ? "双击打开 · 拖入文件只创建快捷方式" : directory;
            LocationText.ToolTip = directory;
            BackButton.IsEnabled = history.Count > 0;
            AddButton.IsEnabled = IsRoot;
            Filter();
            foreach (CollectionItem item in entries)
            {
                ImageSource? icon = await ShellEntryService.OnStaAsync(() => ShellEntryService.LoadIcon(item.Entry));
                if (version != revision || !ready) return;
                item.Icon = icon;
            }
        }
        catch (Exception exception) { if (version == revision && ready) Hint.Text = "无法读取：" + exception.Message; }
    }

    private void Filter()
    {
        if (EntriesList == null) return;
        CollectionItem[] visible = entries.Where(item => item.Entry.Name.Contains(SearchBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
        EntriesList.ItemsSource = visible;
        Hint.Text = visible.Length == 0 ? "暂无内容，可拖入文件或应用。" : $"{visible.Length} 个入口 · 双击打开";
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs args) => Filter();
    private async void OnDoubleClick(object sender, MouseButtonEventArgs args)
    {
        if (args.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(EntriesList, source) is ListBoxItem) await OpenSelectedAsync();
    }
    private async void OnListKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter) { args.Handled = true; await OpenSelectedAsync(); }
        else if (args.Key == Key.Escape) Close();
    }

    private async Task OpenSelectedAsync()
    {
        if (EntriesList.SelectedItem is not CollectionItem selected) return;
        await RunAsync(() => OpenEntryAsync(selected.Entry));
    }

    private async Task OpenEntryAsync(DockEntry entry)
    {
        LaunchIdentity identity = await ShellEntryService.OnStaAsync(() => ShellEntryService.Resolve(entry));
        if (Directory.Exists(identity.Path))
        {
            history.Push(directory);
            directory = identity.Path;
            SearchBox.Clear();
            await RefreshAsync();
        }
        else
        {
            await service.OpenAsync(entry);
            Close();
        }
    }

    private async void OnBack(object sender, RoutedEventArgs args)
    {
        if (history.Count == 0) return;
        directory = history.Pop();
        SearchBox.Clear();
        await RefreshAsync();
    }

    private void OnRightButtonDown(object sender, MouseButtonEventArgs args)
    {
        if (args.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(EntriesList, source) is ListBoxItem item) item.IsSelected = true;
        else EntriesList.SelectedItem = null;
    }

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs args)
    {
        ContextMenu menu = EntriesList.ContextMenu;
        menu.Items.Clear();
        if (EntriesList.SelectedItem is not CollectionItem selected) { args.Handled = true; return; }
        AddAction(menu, "打开", () => OpenEntryAsync(selected.Entry));
        AddAction(menu, "固定到 Dock", () => { service.Add(new[] { selected.Entry }); return Task.CompletedTask; });
        if (IsRoot && ShellEntryService.IsCollectionShortcut(selected.Entry.Target))
        {
            AddAction(menu, "重新指定文件或应用…", async () =>
            {
                var dialog = new OpenFileDialog { Title = "重新指定入口目标", DereferenceLinks = false };
                dialogOpen = true;
                try
                {
                    if (dialog.ShowDialog(this) == true)
                    {
                        await ShellEntryService.OnStaAsync(() => { ShellEntryService.RetargetCollection(selected.Entry.Target, dialog.FileName); return true; });
                        await RefreshAsync();
                    }
                }
                finally { dialogOpen = false; }
            });
            AddAction(menu, "重新指定文件夹…", async () =>
            {
                var dialog = new OpenFolderDialog { Title = "重新指定文件夹" };
                dialogOpen = true;
                try
                {
                    if (dialog.ShowDialog(this) == true)
                    {
                        await ShellEntryService.OnStaAsync(() => { ShellEntryService.RetargetCollection(selected.Entry.Target, dialog.FolderName); return true; });
                        await RefreshAsync();
                    }
                }
                finally { dialogOpen = false; }
            });
            AddAction(menu, "移除快捷方式", async () => { File.Delete(selected.Entry.Target); await RefreshAsync(); });
        }
    }

    private void OnAddMenu(object sender, RoutedEventArgs args)
    {
        var menu = new ContextMenu { PlacementTarget = AddButton };
        AddAction(menu, "文件、应用或快捷方式…", async () =>
        {
            var dialog = new OpenFileDialog { Multiselect = true, DereferenceLinks = false, Title = "添加到收纳箱" };
            dialogOpen = true;
            try { if (dialog.ShowDialog(this) == true) await AddEntriesAsync(dialog.FileNames.Select(ShellEntryService.FromPath).ToArray()); }
            finally { dialogOpen = false; }
        });
        AddAction(menu, "文件夹…", async () =>
        {
            var dialog = new OpenFolderDialog { Title = "添加文件夹快捷方式" };
            dialogOpen = true;
            try { if (dialog.ShowDialog(this) == true) await AddEntriesAsync(new[] { ShellEntryService.FromPath(dialog.FolderName) }); }
            finally { dialogOpen = false; }
        });
        AddAction(menu, "从应用列表选择…", async () =>
        {
            dialogOpen = true;
            try { var picker = new AppPickerWindow { Owner = this }; if (picker.ShowDialog() == true) await AddEntriesAsync(picker.SelectedEntries.ToArray()); }
            finally { dialogOpen = false; }
        });
        AddButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void AddAction(ContextMenu menu, string text, Func<Task> action)
    {
        var item = new MenuItem { Header = text };
        item.Click += async (_, _) => await RunAsync(action);
        menu.Items.Add(item);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception exception) { Hint.Text = exception.Message; }
        finally { busy = false; }
    }

    private async Task AddEntriesAsync(DockEntry[] additions)
    {
        if (!IsRoot) throw new InvalidOperationException("请先返回收纳箱根目录，再添加快捷方式。");
        await ShellEntryService.OnStaAsync(() => { foreach (DockEntry entry in additions) ShellEntryService.AddToCollection(entry); return true; });
        await RefreshAsync();
    }

    private void OnDragOver(object sender, DragEventArgs args)
    {
        args.Effects = IsRoot && args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
    }
    private async void OnDrop(object sender, DragEventArgs args)
    {
        args.Handled = true;
        if (IsRoot && args.Data.GetData(DataFormats.FileDrop) is string[] paths) await RunAsync(() => AddEntriesAsync(paths.Select(ShellEntryService.FromPath).ToArray()));
    }
    private async void OnOpenExplorer(object sender, RoutedEventArgs args) => await RunAsync(() =>
    {
        Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
        Close();
        return Task.CompletedTask;
    });
    private void OnSourceInitialized(object? sender, EventArgs args) => app.Themes.ApplyTitleBar(this);

    private sealed class CollectionItem(DockEntry entry) : INotifyPropertyChanged
    {
        private ImageSource? icon;
        public DockEntry Entry { get; } = entry;
        public ImageSource? Icon { get => icon; set { icon = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
