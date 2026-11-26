using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clauntrol.Core;

namespace Clauntrol;

public static class Program
{
    private const string MutexName = @"Local\Clauntrol.SingleInstance";
    private const string ShowEventName = @"Local\Clauntrol.Show";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--dump")) return Dump();
        var snap = Array.IndexOf(args, "--snapshot");
        if (snap >= 0 && snap + 1 < args.Length) return Snapshot(args[snap + 1], args.Contains("--demo"));

        // One copy only; starting it again opens the panel of the running one.
        using var mutex = new Mutex(true, MutexName, out var first);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!first)
        {
            showEvent.Set();
            return 0;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var model = new AppModel();
        var flyout = new FlyoutWindow(model);
        using var tray = new TrayIcon(model, flyout);
        var listener = new Thread(() =>
        {
            while (showEvent.WaitOne())
                app.Dispatcher.BeginInvoke(tray.ShowPanel);
        }) { IsBackground = true };
        listener.Start();
        model.Start();
        return app.Run();
    }

    /// <summary>Prints sessions and limits as text, for checking without the tray.</summary>
    private static int Dump()
    {
        AttachConsole(-1);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var model = new AppModel();
        model.RefreshSessions();
        model.RefreshLimitsAsync(false).GetAwaiter().GetResult();
        foreach (var r in model.Rows)
        {
            var line = $"[{r.Group}] {r.Title} ({r.Folder})";
            if (r.BackgroundJobs > 0) line += $" +{r.BackgroundJobs} job";
            if (r.Detail.Length > 0) line += " -- " + r.Detail;
            Console.WriteLine(line);
            foreach (var e in r.Etas) Console.WriteLine($"    eta: {e.Describe(DateTimeOffset.UtcNow)} -- {e.Label}");
        }
        if (model.Usage.Snapshot is { } s)
            foreach (var w in s.Windows)
                Console.WriteLine($"{w.Label}: {Math.Round(w.Percent):0}%  resets in {Format.ResetText(w.ResetsAt, DateTimeOffset.Now)}");
        if (model.Usage.ProblemText.Length > 0) Console.WriteLine("limits: " + model.Usage.ProblemText);
        Console.WriteLine("title: " + Format.Title(model.Rows, model.Usage.Snapshot));
        return 0;
    }

    /// <summary>
    /// Renders the panel (dark and light) and the tray icons to PNG files without showing
    /// anything. The translucent backdrop can't be captured offscreen, so it's drawn solid.
    /// </summary>
    private static int Snapshot(string dir, bool demo)
    {
        AttachConsole(-1);
        Directory.CreateDirectory(dir);
        var model = new AppModel(demo);
        if (!demo) { model.RefreshSessions(); model.RefreshLimitsAsync(false).GetAwaiter().GetResult(); }
        foreach (var dark in new[] { true, false })
        {
            var theme = Theme.FromDark(dark);
            var content = FlyoutContent.Build(model, theme);
            var frame = new System.Windows.Controls.Border
            {
                Child = content, Background = new SolidColorBrush(theme.Background),
                CornerRadius = new CornerRadius(8),
            };
            frame.Measure(new Size(FlyoutContent.Width, double.PositiveInfinity));
            frame.Arrange(new Rect(frame.DesiredSize));
            frame.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(frame.ActualWidth * 2), (int)Math.Ceiling(frame.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            bmp.Render(frame);
            Save(bmp, Path.Combine(dir, dark ? "flyout-dark.png" : "flyout-light.png"));
        }
        var pct = model.Usage.Snapshot?.Headline?.Percent;
        foreach (var (name, light, p, needs) in new[]
        {
            ("tray-dark-taskbar.png", false, pct, model.NeedsYouCount > 0),
            ("tray-light-taskbar.png", true, pct, model.NeedsYouCount > 0),
            ("tray-warn.png", false, (double?)85, false),
            ("tray-critical.png", false, (double?)97, true),
        })
        {
            using var icon = IconRenderer.Draw(64, p, needs, light);
            icon.Save(Path.Combine(dir, name), System.Drawing.Imaging.ImageFormat.Png);
        }
        Console.WriteLine($"title: {Format.Title(model.Rows, model.Usage.Snapshot)}");
        Console.WriteLine($"wrote snapshots to {dir}");
        return 0;
    }

    private static void Save(BitmapSource bmp, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        encoder.Save(f);
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
