using System;
using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace DeskCraft.Services;

public sealed class TrayService : IDisposable
{
    private readonly App app;
    private readonly Forms.NotifyIcon icon;
    private readonly Forms.ContextMenuStrip menu;
    private readonly Forms.ToolStripMenuItem desktopItem;
    private readonly Forms.ToolStripMenuItem nextItem;
    private readonly Forms.ToolStripMenuItem previousItem;
    private readonly Forms.ToolStripMenuItem exitItem;
    private readonly Icon trayImage;

    public TrayService(App app)
    {
        this.app = app;
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Brand/app-icon-latest.ico")).Stream;
        using var sourceIcon = new Icon(stream, 32, 32);
        trayImage = (Icon)sourceIcon.Clone();
        menu = new Forms.ContextMenuStrip { ShowImageMargin = false, Font = new Font("Microsoft YaHei UI", 9F) };
        menu.Items.Add("打开 DeskCat", null, (_, _) => app.ShowWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        desktopItem = new Forms.ToolStripMenuItem("隐藏桌面图标", null, async (_, _) => await app.ToggleDesktopAsync());
        nextItem = new Forms.ToolStripMenuItem("下一张壁纸", null, async (_, _) => await app.NextWallpaperAsync());
        previousItem = new Forms.ToolStripMenuItem("上一张壁纸", null, async (_, _) => await app.PreviousWallpaperAsync());
        menu.Items.Add(desktopItem);
        menu.Items.Add(previousItem);
        menu.Items.Add(nextItem);
        menu.Items.Add("显示 Dock", null, (_, _) => app.RevealDock());
        menu.Items.Add("Dock 设置", null, (_, _) => app.ShowDockPage());
        menu.Items.Add("恢复任务栏", null, async (_, _) => await app.SetTaskbarModeAsync("Always"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("设置", null, (_, _) => app.ShowWindow(true));
        exitItem = new Forms.ToolStripMenuItem("退出", null, (_, _) => app.ExitApplication());
        menu.Items.Add(exitItem);
        menu.Opening += (_, _) => Refresh();
        icon = new Forms.NotifyIcon { Text = "DeskCat · 桌面工坊", Icon = trayImage, ContextMenuStrip = menu, Visible = true };
        icon.DoubleClick += (_, _) => app.ShowWindow();
        app.Themes.Changed += ApplyTheme;
        ApplyTheme();
    }

    public void Notify(string message)
    {
        icon.BalloonTipTitle = "DeskCat";
        icon.BalloonTipText = message.Length > 220 ? message[..220] : message;
        icon.BalloonTipIcon = Forms.ToolTipIcon.Info;
        icon.ShowBalloonTip(4000);
    }

    private void Refresh()
    {
        try
        {
            desktopItem.Text = DesktopIconService.IsVisible() ? "隐藏桌面图标" : "显示桌面图标";
            desktopItem.Enabled = !app.IsBusy;
        }
        catch (Exception)
        {
            desktopItem.Text = "桌面暂不可用";
            desktopItem.Enabled = false;
        }
        nextItem.Enabled = !app.IsBusy && !string.IsNullOrWhiteSpace(app.Store.Snapshot().WallpaperFolder);
        previousItem.Enabled = !app.IsBusy && app.Wallpapers.CanGoPrevious;
        exitItem.Enabled = !app.IsBusy;
    }

    private void ApplyTheme()
    {
        bool dark = app.Themes.IsDark;
        menu.BackColor = ColorTranslator.FromHtml(dark ? "#272727" : "#FAFAF8");
        menu.ForeColor = ColorTranslator.FromHtml(dark ? "#ECECE8" : "#252525");
        menu.Renderer = new FlatMenuRenderer(dark);
    }

    public void Dispose()
    {
        app.Themes.Changed -= ApplyTheme;
        icon.Visible = false;
        icon.Dispose();
        menu.Dispose();
        trayImage.Dispose();
    }

    private sealed class MenuColors(bool dark) : Forms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => ColorTranslator.FromHtml(dark ? "#272727" : "#FAFAF8");
        public override Color MenuItemSelected => ColorTranslator.FromHtml(dark ? "#40403C" : "#E6E6E1");
        public override Color MenuItemBorder => MenuItemSelected;
        public override Color MenuBorder => ColorTranslator.FromHtml(dark ? "#444440" : "#DDDDD7");
        public override Color SeparatorDark => MenuBorder;
        public override Color SeparatorLight => ToolStripDropDownBackground;
    }

    private sealed class FlatMenuRenderer(bool dark) : Forms.ToolStripProfessionalRenderer(new MenuColors(dark))
    {
        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs args)
        {
            if (!args.Item.Selected && !args.Item.Pressed) return;
            using var brush = new SolidBrush(Color.FromArgb(224, 224, 224));
            args.Graphics.FillRectangle(brush, new Rectangle(2, 0, args.Item.Width - 4, args.Item.Height));
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs args)
        {
            if (args.Item.Selected && args.Item.Enabled) args.TextColor = Color.FromArgb(35, 35, 35);
            base.OnRenderItemText(args);
        }

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e) { }
    }
}
