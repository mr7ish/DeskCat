using System;
using System.Windows;
using DeskCat.Services;

namespace DeskCat;

public partial class ConfirmWindow : Window
{
    public ConfirmWindow(string title, string message, string confirmText = "确定")
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
    }

    public static bool Ask(Window? owner, string title, string message, string confirmText = "确定")
    {
        var dialog = new ConfirmWindow(title, message, confirmText);
        if (owner != null && owner.IsVisible) dialog.Owner = owner;
        return dialog.ShowDialog() == true;
    }

    private void OnConfirm(object sender, RoutedEventArgs args) => DialogResult = true;
    private void OnCancel(object sender, RoutedEventArgs args) => DialogResult = false;
    private void OnSourceInitialized(object? sender, EventArgs args)
    {
        if (Application.Current is App app) app.Themes.ApplyTitleBar(this);
    }
}
