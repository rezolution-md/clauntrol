using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Clauntrol;

/// <summary>
/// The panel that opens from the tray icon: borderless, rounded, with the Windows 11
/// acrylic backdrop where available, placed next to the taskbar where the icon was clicked.
/// It hides when it loses focus or on Esc.
/// </summary>
public sealed class FlyoutWindow : Window
{
    private readonly AppModel model;
    private DateTime hiddenAt = DateTime.MinValue;

    public FlyoutWindow(AppModel model)
    {
        this.model = model;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Clauntrol";
        Deactivated += (_, _) => HideFlyout();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) HideFlyout(); };
        model.Changed += () => { if (IsVisible) Rebuild(); };
        SourceInitialized += (_, _) => ApplyBackdrop();
    }

    /// <summary>True right after the panel closed itself because the tray icon took focus.</summary>
    public bool JustHidden => (DateTime.UtcNow - hiddenAt).TotalMilliseconds < 300;

    public void Rebuild()
    {
        var theme = Theme.Current;
        Content = FlyoutContent.Build(model, theme, HideFlyout);
        Background = backdropOn ? Brushes.Transparent : new SolidColorBrush(theme.Background);
        SetDarkMode(theme.Dark);
    }

    public void ShowNear(System.Drawing.Point click)
    {
        model.RefreshSessions();
        Rebuild();
        Opacity = 0;
        Show();
        UpdateLayout();
        Place(click);
        Opacity = 1;
        Activate();
    }

    public void HideFlyout()
    {
        if (!IsVisible) return;
        hiddenAt = DateTime.UtcNow;
        Hide();
    }

    /// <summary>
    /// Next to the taskbar, wherever it is: above it at the bottom, below it at the top,
    /// beside it on the left or right; kept inside the monitor's work area.
    /// </summary>
    private void Place(System.Drawing.Point click)
    {
        var screen = Forms.Screen.FromPoint(click);
        var work = screen.WorkingArea;
        var bounds = screen.Bounds;
        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        double w = ActualWidth * scaleX, h = ActualHeight * scaleY, gap = 12 * scaleX;

        double x, y;
        if (work.Bottom < bounds.Bottom) { x = click.X - w / 2; y = work.Bottom - h - gap; }      // taskbar at the bottom
        else if (work.Top > bounds.Top) { x = click.X - w / 2; y = work.Top + gap; }             // at the top
        else if (work.Left > bounds.Left) { x = work.Left + gap; y = click.Y - h / 2; }          // on the left
        else if (work.Right < bounds.Right) { x = work.Right - w - gap; y = click.Y - h / 2; }   // on the right
        else { x = work.Right - w - gap; y = work.Bottom - h - gap; }                             // hidden taskbar
        x = Math.Clamp(x, work.Left + gap, work.Right - w - gap);
        y = Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - h - gap));
        Left = x / scaleX;
        Top = y / scaleY;
    }

    private bool backdropOn;

    private void ApplyBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        int acrylic = 3; // DWMSBT_TRANSIENTWINDOW
        if (DwmSetWindowAttribute(hwnd, 38, ref acrylic, sizeof(int)) == 0)
        {
            // The backdrop shows through the window's glass frame.
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            HwndSource.FromHwnd(hwnd)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
            backdropOn = true;
        }
        Rebuild();
    }

    private void SetDarkMode(bool dark)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int on = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
}
