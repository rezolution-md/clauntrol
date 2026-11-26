using System;
using Clauntrol.Core;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Clauntrol;

/// <summary>The notification-area icon: left click opens the panel, right click a small menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly AppModel model;
    private readonly FlyoutWindow flyout;
    private readonly Forms.NotifyIcon icon = new();
    private IntPtr iconHandle;

    public TrayIcon(AppModel model, FlyoutWindow flyout)
    {
        this.model = model;
        this.flyout = flyout;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Clauntrol", null, (_, _) => Toggle());
        menu.Items.Add("Refresh", null, (_, _) => model.Refresh());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => System.Windows.Application.Current.Shutdown());
        icon.ContextMenuStrip = menu;
        icon.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Toggle(); };
        model.Changed += Update;
        SystemEvents.UserPreferenceChanged += OnThemeChanged;
        Update();
        icon.Visible = true;
    }

    public void Toggle()
    {
        // A click on the icon first takes focus from the open panel, which hides it; that
        // click should not open it again.
        if (flyout.IsVisible) { flyout.HideFlyout(); return; }
        if (flyout.JustHidden) return;
        flyout.ShowNear(Forms.Cursor.Position);
    }

    public void ShowPanel() => flyout.ShowNear(Forms.Cursor.Position);

    private void OnThemeChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { Update(); if (flyout.IsVisible) flyout.Rebuild(); });
    }

    private void Update()
    {
        var size = Forms.SystemInformation.SmallIconSize.Width;
        using var bmp = IconRenderer.Draw(size, model.Usage.Snapshot?.Headline?.Percent, model.NeedsYouCount > 0, Theme.TaskbarIsLight);
        var previous = iconHandle;
        icon.Icon = IconRenderer.ToIcon(bmp, out iconHandle);
        if (previous != IntPtr.Zero) IconRenderer.DestroyIcon(previous);
        var tip = "Clauntrol  " + Format.Title(model.Rows, model.Usage.Snapshot);
        icon.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnThemeChanged;
        icon.Visible = false;
        icon.Dispose();
        if (iconHandle != IntPtr.Zero) IconRenderer.DestroyIcon(iconHandle);
    }
}
