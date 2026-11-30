using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskCraft.Models;

namespace DeskCraft;

public partial class MainWindow
{
    private const string GroupDrag = "DeskCraft.DockGroup";
    private const string EntryDrag = "DeskCraft.DockEntry";
    private static readonly Brush DropBrush = new SolidColorBrush(Color.FromRgb(96, 165, 250));

    private void RefreshDotColor(string color)
    {
        if (!DotColorChoice.Items.OfType<ComboBoxItem>().Any(item => (string?)item.Tag == color))
            DotColorChoice.Items.Add(new ComboBoxItem { Content = "自定义 " + color, Tag = color });
        DotColorChoice.SelectedValue = color;
    }

    private void OnDotColorChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || syncing || DotColorChoice.SelectedValue is not string color) return;
        try { app.Store.Update(settings => settings.DockDotColor = color); app.Dock.Refresh(); }
        catch (Exception exception) { app.ReportError(exception); }
    }

    private void OnChooseDotColor(object sender, RoutedEventArgs args)
    {
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
        string current = app.Store.Snapshot().DockDotColor;
        if (current != "Auto") dialog.Color = System.Drawing.ColorTranslator.FromHtml(current);
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        RefreshDotColor($"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}");
    }

    private void RenderGroupCards()
    {
        GroupCards.Children.Clear();
        var settings = app.Store.Snapshot();
        foreach (string group in settings.DockGroups)
        {
            var entries = app.Dock.Entries.Where(entry => entry.Group == group).ToArray();
            var card = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10), AllowDrop = true };
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            card.SetResourceReference(Border.BackgroundProperty, "WindowBrush");
            var body = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Background = Brushes.Transparent };
            var remove = SmallButton("删除组", () => app.Dock.RemoveGroup(group));
            remove.IsEnabled = group != "默认";
            remove.ToolTip = "应用会移回默认组";
            DockPanel.SetDock(remove, Dock.Right);
            header.Children.Add(remove);
            var rename = SmallButton("重命名", () => BeginRenameGroup(group, header));
            rename.IsEnabled = group != "默认";
            DockPanel.SetDock(rename, Dock.Right);
            header.Children.Add(rename);
            var title = new TextBlock { Text = $"⠿  {group}   {entries.Length}", FontWeight = FontWeights.SemiBold, Padding = new Thickness(4, 9, 4, 9), Cursor = Cursors.SizeAll, ToolTip = "拖动这里移动整组" };
            header.Children.Add(title);
            EnableDrag(title, GroupDrag, group);
            body.Children.Add(header);
            foreach (DockEntry entry in entries)
            {
                var row = new Border { Padding = new Thickness(8, 5, 8, 5), BorderThickness = new Thickness(0, 2, 0, 2), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, AllowDrop = true };
                var layout = new DockPanel();
                var delete = SmallButton("移除", () => app.Dock.Remove(entry.Id));
                DockPanel.SetDock(delete, Dock.Right);
                layout.Children.Add(delete);
                var name = new TextBlock { Text = "⠿  " + entry.Name, ToolTip = entry.Target, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Cursor = Cursors.SizeAll, Padding = new Thickness(0, 7, 0, 7) };
                EnableDrag(name, EntryDrag, entry.Id);
                layout.Children.Add(name);
                row.Child = layout;
                row.DragOver += (_, args) =>
                {
                    if (!args.Data.GetDataPresent(EntryDrag)) return;
                    args.Handled = true; args.Effects = DragDropEffects.Move;
                    row.BorderBrush = DropBrush;
                    row.BorderThickness = args.GetPosition(row).Y < row.ActualHeight / 2 ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
                };
                row.DragLeave += (_, _) => ResetRow(row);
                row.Drop += (_, args) =>
                {
                    if (args.Data.GetData(EntryDrag) is not string id) return;
                    args.Handled = true;
                    bool before = args.GetPosition(row).Y < row.ActualHeight / 2;
                    string? target = before ? entry.Id : entries.SkipWhile(item => item.Id != entry.Id).Skip(1).FirstOrDefault()?.Id;
                    ResetRow(row);
                    RunGroupAction(() => app.Dock.Move(id, target, group));
                };
                body.Children.Add(row);
            }
            var empty = new TextBlock { Text = entries.Length == 0 ? "将应用拖到这里" : "拖到这里追加到组末尾", FontSize = 11, Padding = new Thickness(8, 12, 8, 8) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            body.Children.Add(empty);
            card.Child = body;
            card.DragOver += (_, args) =>
            {
                bool isGroup = args.Data.GetDataPresent(GroupDrag);
                if (!isGroup && !args.Data.GetDataPresent(EntryDrag)) { args.Effects = DragDropEffects.None; return; }
                args.Handled = true; args.Effects = DragDropEffects.Move;
                card.BorderBrush = DropBrush;
                card.BorderThickness = isGroup ? (args.GetPosition(card).Y < card.ActualHeight / 2 ? new Thickness(1, 3, 1, 1) : new Thickness(1, 1, 1, 3)) : new Thickness(2);
            };
            card.DragLeave += (_, _) => ResetCard(card);
            card.Drop += (_, args) =>
            {
                args.Handled = true;
                if (args.Data.GetData(GroupDrag) is string source)
                {
                    bool before = args.GetPosition(card).Y < card.ActualHeight / 2;
                    string? target = before ? group : settings.DockGroups.SkipWhile(item => item != group).Skip(1).FirstOrDefault();
                    if (source != group) RunGroupAction(() => app.Dock.MoveGroup(source, target));
                }
                else if (args.Data.GetData(EntryDrag) is string id) RunGroupAction(() => app.Dock.Move(id, null, group));
                ResetCard(card);
            };
            GroupCards.Children.Add(card);
        }
    }

    private void BeginRenameGroup(string group, DockPanel header)
    {
        var input = new TextBox { Text = group, MaxLength = 30, Padding = new Thickness(6) };
        header.Children.Clear();
        var save = SmallButton("保存", () => app.Dock.RenameGroup(group, input.Text));
        DockPanel.SetDock(save, Dock.Right); header.Children.Add(save);
        var cancel = SmallButton("取消", RenderGroupCards);
        DockPanel.SetDock(cancel, Dock.Right); header.Children.Add(cancel);
        header.Children.Add(input);
        input.KeyDown += (_, args) => { if (args.Key == Key.Enter) RunGroupAction(() => app.Dock.RenameGroup(group, input.Text)); else if (args.Key == Key.Escape) RenderGroupCards(); };
        input.Focus(); input.SelectAll();
    }

    private Button SmallButton(string text, Action action)
    {
        var button = new Button { Content = text, Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(6, 0, 0, 0), FontSize = 11 };
        button.Click += (_, _) => RunGroupAction(action);
        return button;
    }

    private void RunGroupAction(Action action)
    {
        try { action(); } catch (Exception exception) { app.ReportError(exception); }
    }

    private static void EnableDrag(FrameworkElement element, string format, string value)
    {
        Point? origin = null;
        element.MouseLeftButtonDown += (_, args) => origin = args.GetPosition(element);
        element.MouseLeftButtonUp += (_, _) => origin = null;
        element.MouseMove += (_, args) =>
        {
            if (args.LeftButton != MouseButtonState.Pressed || origin is not Point start) return;
            Point current = args.GetPosition(element);
            if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            origin = null;
            DragDrop.DoDragDrop(element, new DataObject(format, value), DragDropEffects.Move);
        };
    }

    private static void ResetRow(Border row) { row.BorderBrush = Brushes.Transparent; row.BorderThickness = new Thickness(0, 2, 0, 2); }
    private static void ResetCard(Border card) { card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush"); card.BorderThickness = new Thickness(1); }
}
