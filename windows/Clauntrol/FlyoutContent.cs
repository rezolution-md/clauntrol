using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Clauntrol.Core;
using WpfButton = System.Windows.Controls.Button;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace Clauntrol;

/// <summary>
/// Builds the flyout's contents from the model: the same layout as the macOS popover.
/// Rebuilt whenever the model changes; there is little enough on it that this is instant.
/// </summary>
public static class FlyoutContent
{
    public const double Width = 360;
    public const double MaxListHeight = 520;
    private static readonly WpfFontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly WpfFontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static FrameworkElement Build(AppModel model, Theme theme, Action? close = null)
    {
        Brush B(Color c) => new SolidColorBrush(c);
        var root = new DockPanel { Width = Width, LastChildFill = true };
        TextElement(root, theme);

        // Footer
        var footer = new DockPanel { Margin = new Thickness(12, 8, 12, 10) };
        var menuButton = IconButton("", "More", theme); // "…"
        menuButton.Click += (_, _) => ShowMenu(menuButton, model);
        DockPanel.SetDock(menuButton, Dock.Right);
        footer.Children.Add(menuButton);
        var refresh = new WpfButton
        {
            Content = "Refresh", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0),
            Background = B(theme.Hover), Foreground = B(theme.Text), BorderThickness = new Thickness(0), FontSize = 12,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        refresh.Click += (_, _) => model.Refresh();
        DockPanel.SetDock(refresh, Dock.Right);
        footer.Children.Add(refresh);
        if (model.Usage is { } snap)
            footer.Children.Add(Text($"Limits from Claude Code {Format.Ago(snap.FetchedAt, model.Now)}", 12, theme.Secondary, verticalCenter: true));
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var footerLine = Divider(theme);
        DockPanel.SetDock(footerLine, Dock.Bottom);
        root.Children.Add(footerLine);

        // Limits
        var limits = new StackPanel { Margin = new Thickness(12, 12, 12, 12) };
        if (model.Usage is { } usage)
        {
            foreach (var w in usage.Windows) limits.Children.Add(LimitRow(w, model.Now, theme));
            if (usage.Extra is { } extra) limits.Children.Add(LimitRow(extra, model.Now, theme));
        }
        else if (model.Connected)
        {
            limits.Children.Add(Text("Limits appear after your next message in a Claude Code session that shows a status line (a terminal or an editor). Desktop-app sessions don't run one.",
                12, theme.Secondary, wrap: true));
        }
        if (!model.Connected)
        {
            limits.Children.Add(Text("To show your plan limits, Clauntrol reads what Claude Code passes to its status line. Connecting adds Clauntrol as the status line in Claude Code's settings.json and keeps any status line you already have.",
                12, theme.Secondary, wrap: true, bottom: 6));
            var connect = new WpfButton
            {
                Content = "Connect to Claude Code", Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = WpfHorizontalAlignment.Left,
                Background = new SolidColorBrush(theme.Hover), Foreground = new SolidColorBrush(theme.Text), BorderThickness = new Thickness(0),
                FontSize = 12, Cursor = System.Windows.Input.Cursors.Hand,
            };
            connect.Click += (_, _) => model.ConnectToClaudeCode();
            limits.Children.Add(connect);
        }
        if (model.ConnectProblem.Length > 0)
            limits.Children.Add(Text("⚠ " + model.ConnectProblem, 12, theme.Secondary, wrap: true, top: 4));
        DockPanel.SetDock(limits, Dock.Top);
        root.Children.Add(limits);
        var limitsLine = Divider(theme);
        DockPanel.SetDock(limitsLine, Dock.Top);
        root.Children.Add(limitsLine);

        // Sessions
        var list = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
        if (model.Notice.Length > 0)
            list.Children.Add(Text("✓ " + model.Notice, 12, theme.Accent, wrap: true, bottom: 8));
        AddGroup(list, model, theme, Group.Working, Color.FromRgb(0x0A, 0x84, 0xFF), collapsible: false, close);
        AddGroup(list, model, theme, Group.Background, Color.FromRgb(0x40, 0xC8, 0xE0), collapsible: false, close);
        AddGroup(list, model, theme, Group.NeedsYou, Theme.ClaudeOrange, collapsible: false, close);
        AddGroup(list, model, theme, Group.Unseen, Color.FromRgb(0x30, 0xD1, 0x58), collapsible: false, close);
        AddGroup(list, model, theme, Group.Idle, Color.FromRgb(0x8E, 0x8E, 0x93), collapsible: true, close);
        AddGroup(list, model, theme, Group.Snoozed, Color.FromRgb(0xAF, 0x52, 0xDE), collapsible: true, close);
        if (model.Rows.Count == 0) list.Children.Add(Text("No open Claude Code sessions.", 13, theme.Secondary));
        var scroller = new ScrollViewer
        {
            Content = list, MaxHeight = MaxListHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        scroller.Resources.Add(typeof(ScrollBar), ThinScrollBar(theme));
        root.Children.Add(scroller);
        return root;
    }

    /// <summary>A thin rounded scrollbar in the theme's colours, like Windows 11's own.</summary>
    private static Style ThinScrollBar(Theme theme)
    {
        var thumbColor = theme.Dark ? "#66FFFFFF" : "#59000000";
        var xaml = $$"""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ScrollBar">
              <Setter Property="Width" Value="8"/>
              <Setter Property="MinWidth" Value="8"/>
              <Setter Property="Background" Value="Transparent"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="ScrollBar">
                    <Grid Background="Transparent" Margin="0,4,2,4">
                      <Track x:Name="PART_Track" IsDirectionReversed="True">
                        <Track.Thumb>
                          <Thumb>
                            <Thumb.Template>
                              <ControlTemplate TargetType="Thumb">
                                <Border CornerRadius="3" Background="{{thumbColor}}" Width="5" HorizontalAlignment="Right"/>
                              </ControlTemplate>
                            </Thumb.Template>
                          </Thumb>
                        </Track.Thumb>
                      </Track>
                    </Grid>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
    }

    private static void TextElement(FrameworkElement e, Theme theme)
    {
        TextElementDefaults.Apply(e, theme);
    }

    private static void AddGroup(StackPanel list, AppModel model, Theme theme, Group group, Color tint, bool collapsible, Action? close)
    {
        var rows = model.Rows.Where(r => r.Group == group).ToList();
        if (rows.Count == 0) return;
        var expanded = !collapsible || (group == Group.Idle ? model.ShowIdle : model.ShowSnoozed);
        var header = new StackPanel { Orientation = WpfOrientation.Horizontal, Margin = new Thickness(0, list.Children.Count > 0 ? 8 : 0, 0, 2) };
        header.Children.Add(Text($"{group.Title().ToUpperInvariant()} ({rows.Count})", 11, theme.Secondary, bold: true));
        if (collapsible)
        {
            header.Children.Add(new TextBlock
            {
                Text = expanded ? "" : "", FontFamily = IconFont, FontSize = 9, Margin = new Thickness(6, 2, 0, 0),
                Foreground = new SolidColorBrush(theme.Secondary),
            });
            header.Cursor = System.Windows.Input.Cursors.Hand;
            header.Background = Brushes.Transparent;
            header.MouseLeftButtonUp += (_, _) =>
            {
                if (group == Group.Idle) model.ShowIdle = !model.ShowIdle; else model.ShowSnoozed = !model.ShowSnoozed;
                model.RefreshSessions();
                model.NotifyChanged();
            };
        }
        list.Children.Add(header);
        if (!expanded) return;
        foreach (var r in rows) list.Children.Add(SessionRowView(r, model, theme, tint, close));
    }

    private static FrameworkElement SessionRowView(SessionRow row, AppModel model, Theme theme, Color tint, Action? close)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var body = new Border { Padding = new Thickness(6, 4, 6, 4), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand };
        body.ToolTip = "Open in Claude";
        body.MouseEnter += (_, _) => body.Background = new SolidColorBrush(theme.Hover);
        body.MouseLeave += (_, _) => body.Background = Brushes.Transparent;
        body.MouseLeftButtonUp += (_, _) => { model.Open(row); if (row.DesktopId.Length > 0 || row.Entrypoint == "claude-vscode") close?.Invoke(); };

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(15) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var dot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(tint), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0) };
        content.Children.Add(dot);

        var text = new StackPanel();
        Grid.SetColumn(text, 1);
        var titleLine = new DockPanel();
        var when = row.Group == Group.Snoozed && row.SnoozedUntil is { } until ? "until " + Format.Until(until, model.Now)
            : row.Group == Group.Working ? "" : Format.Ago(row.LastActivity, model.Now);
        if (when.Length > 0)
        {
            var whenText = Text(when, 11, theme.Tertiary, left: 6);
            DockPanel.SetDock(whenText, Dock.Right);
            titleLine.Children.Add(whenText);
        }
        titleLine.Children.Add(new TextBlock { Text = row.Title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(theme.Text), TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = UiFont });
        text.Children.Add(titleLine);
        if (row.Detail.Length > 0)
            text.Children.Add(new TextBlock
            {
                Text = row.Detail, FontSize = 12, Foreground = new SolidColorBrush(theme.Secondary), TextWrapping = TextWrapping.Wrap,
                MaxHeight = 34, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = UiFont,
            });
        foreach (var eta in row.Etas) text.Children.Add(EtaLine(eta, model.Now, theme));
        var meta = new StackPanel { Orientation = WpfOrientation.Horizontal };
        meta.Children.Add(Text(row.Folder, 11, theme.Tertiary));
        if (row.BackgroundJobs > 0)
            meta.Children.Add(Text(row.BackgroundJobs == 1 ? "↻ 1 command running" : $"↻ {row.BackgroundJobs} commands running", 11, Color.FromRgb(0x40, 0xC8, 0xE0), left: 8));
        text.Children.Add(meta);
        content.Children.Add(text);
        body.Child = content;
        grid.Children.Add(body);

        if (row.Group is Group.NeedsYou or Group.Snoozed)
        {
            var button = IconButton(row.Group == Group.NeedsYou ? "" : "",
                row.Group == Group.NeedsYou ? "Snooze: hide from Needs you and the count for a while" : "Wake now: move back to Needs you", theme);
            button.VerticalAlignment = VerticalAlignment.Top;
            button.Margin = new Thickness(2, 4, 0, 0);
            Grid.SetColumn(button, 1);
            if (row.Group == Group.NeedsYou)
            {
                button.Click += (_, _) =>
                {
                    var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
                    menu.Items.Add(new MenuItem { Header = "Snooze", IsEnabled = false });
                    foreach (var h in Snoozing.Choices)
                    {
                        var item = new MenuItem { Header = $"For {h} hours" };
                        item.Click += (_, _) => model.Snooze(row, h);
                        menu.Items.Add(item);
                    }
                    menu.IsOpen = true;
                };
            }
            else
            {
                button.Click += (_, _) => model.Wake(row);
            }
            grid.Children.Add(button);
        }
        return grid;
    }

    /// <summary>"⏱ ~4 min · Building pages" with a thin progress bar when progress is known.</summary>
    private static FrameworkElement EtaLine(EtaEstimate eta, DateTimeOffset now, Theme theme)
    {
        var finished = eta.State == EtaState.Finished;
        var overdue = eta.State == EtaState.FinishesAt && eta.FinishesAt is { } at && (at - now).TotalSeconds < -60;
        var color = finished ? Color.FromRgb(0x30, 0xD1, 0x58) : overdue ? Theme.Orange : theme.Secondary;
        var panel = new StackPanel { Margin = new Thickness(0, 1, 0, 1) };
        var line = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(color), FontFamily = UiFont, TextTrimming = TextTrimming.CharacterEllipsis };
        line.Inlines.Add(new System.Windows.Documents.Run((finished ? "✓ " : "⏱ ") + eta.Describe(now)) { FontWeight = FontWeights.SemiBold });
        line.Inlines.Add(new System.Windows.Documents.Run(" · " + eta.Label));
        panel.Children.Add(line);
        if (eta.Fraction is { } f && !finished)
        {
            var bar = new Grid { Width = 140, Height = 3, HorizontalAlignment = WpfHorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(f, 0.02), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - f, 0), GridUnitType.Star) });
            var track = new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(theme.Track) };
            Grid.SetColumnSpan(track, 2);
            bar.Children.Add(track);
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(Color.FromRgb(0x40, 0xC8, 0xE0)) });
            panel.Children.Add(bar);
        }
        return panel;
    }

    private static FrameworkElement LimitRow(LimitWindow w, DateTimeOffset now, Theme theme)
    {
        var level = UsageParser.LevelFor(w.Percent);
        var color = level switch { Level.Critical => Theme.Red, Level.Warn => Theme.Orange, _ => theme.Accent };
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var line = new DockPanel();
        var pct = Text($"{Math.Round(w.Percent, MidpointRounding.AwayFromZero):0}%", 13.5, level == Level.Normal ? theme.Text : color, bold: true);
        pct.Width = 46;
        pct.TextAlignment = TextAlignment.Right;
        DockPanel.SetDock(pct, Dock.Right);
        line.Children.Add(pct);
        var reset = Format.ResetText(w.ResetsAt, now);
        if (reset.Length > 0)
        {
            var r = Text("resets in " + reset, 12, theme.Secondary, verticalCenter: true);
            DockPanel.SetDock(r, Dock.Right);
            line.Children.Add(r);
        }
        line.Children.Add(Text(w.Label, 13.5, theme.Text));
        panel.Children.Add(line);
        var bar = new Grid { Height = 5, Margin = new Thickness(0, 4, 0, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(w.Percent, 0, 100), GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - Math.Clamp(w.Percent, 0, 100), GridUnitType.Star) });
        var track = new Border { CornerRadius = new CornerRadius(2.5), Background = new SolidColorBrush(theme.Track) };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = new SolidColorBrush(color), MinWidth = 4 });
        panel.Children.Add(bar);
        return panel;
    }

    private static WpfButton IconButton(string glyph, string tip, Theme theme)
    {
        var b = new WpfButton
        {
            Content = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 14 },
            ToolTip = tip, Width = 28, Height = 26, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(theme.Secondary), Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false,
        };
        b.Template = FlatTemplate(theme);
        return b;
    }

    private static ControlTemplate FlatTemplate(Theme theme)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, WpfHorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(WpfButton)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(theme.Hover)));
        template.Triggers.Add(hover);
        return template;
    }

    private static void ShowMenu(WpfButton anchor, AppModel model)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Top };
        var login = new MenuItem { Header = "Launch at login", IsCheckable = true, IsChecked = model.LaunchAtLogin };
        login.Click += (_, _) => model.LaunchAtLogin = login.IsChecked;
        var about = new MenuItem { Header = "Made by Less Work" };
        about.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://less-work.com") { UseShellExecute = true }); }
            catch { }
        };
        var quit = new MenuItem { Header = "Quit Clauntrol" };
        quit.Click += (_, _) => System.Windows.Application.Current.Shutdown();
        menu.Items.Add(login);
        if (model.Connected)
        {
            var disconnect = new MenuItem
            {
                Header = "Disconnect from Claude Code",
                ToolTip = "Removes Clauntrol from Claude Code's status line and puts back the one you had before.",
            };
            disconnect.Click += (_, _) => model.DisconnectFromClaudeCode();
            menu.Items.Add(disconnect);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(about);
        menu.Items.Add(quit);
        menu.IsOpen = true;
    }

    private static Border Divider(Theme theme) => new() { Height = 1, Background = new SolidColorBrush(theme.Divider) };

    private static TextBlock Text(string text, double size, Color color, bool bold = false, bool wrap = false,
                                  double left = 0, double top = 0, double bottom = 0, bool verticalCenter = false) => new()
    {
        Text = text, FontSize = size, Foreground = new SolidColorBrush(color), FontFamily = UiFont,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(left, top, 0, bottom),
        VerticalAlignment = verticalCenter ? VerticalAlignment.Center : VerticalAlignment.Top,
    };
}

internal static class TextElementDefaults
{
    public static void Apply(FrameworkElement e, Theme theme)
    {
        System.Windows.Documents.TextElement.SetForeground(e, new SolidColorBrush(theme.Text));
        System.Windows.Documents.TextElement.SetFontFamily(e, new WpfFontFamily("Segoe UI Variable Text, Segoe UI"));
    }
}
