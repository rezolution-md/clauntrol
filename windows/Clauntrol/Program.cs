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
        if (args.Contains("--statusline")) return StatusLine();
        if (args.Contains("--connect")) return Connect(true);
        if (args.Contains("--disconnect")) return Connect(false);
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

    /// <summary>
    /// Run by Claude Code as its status line command: saves the plan limits it passes in, then
    /// shows whatever status line the user had before (or nothing).
    /// </summary>
    private static int StatusLine()
    {
        string input;
        using (var stdin = new StreamReader(Console.OpenStandardInput(), System.Text.Encoding.UTF8)) input = stdin.ReadToEnd();
        StatusLineLimits.Record(input, DateTimeOffset.UtcNow, StatusLineLimits.LimitsFile);
        var previous = ClaudeSettings.Default.PreviousCommand();
        if (string.IsNullOrEmpty(previous)) return 0;
        // Run it the way Claude Code would: Git Bash when installed, otherwise PowerShell.
        var bash = StatusLineCommand.GitBashPath();
        var start = bash is not null
            ? new System.Diagnostics.ProcessStartInfo(bash) { ArgumentList = { "-c", previous } }
            : new System.Diagnostics.ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoProfile", "-Command", previous } };
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        try
        {
            using var p = System.Diagnostics.Process.Start(start)!;
            p.StandardInput.Write(input);
            p.StandardInput.Close();
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10_000);
            using var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
            stdout.Write(output);
            return p.HasExited ? p.ExitCode : 0;
        }
        catch { return 0; }
    }

    /// <summary>--connect / --disconnect: the same as the panel's button, from a terminal.</summary>
    private static int Connect(bool on)
    {
        AttachConsole(-1);
        try
        {
            if (on) ClaudeSettings.Default.Connect(StatusLineCommand.For(Environment.ProcessPath ?? "Clauntrol.exe"));
            else ClaudeSettings.Default.Disconnect();
            Console.WriteLine(on ? "Connected: Clauntrol is now Claude Code's status line." : "Disconnected: your previous status line is back.");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("couldn't update Claude Code's settings.json: " + e.Message);
            return 1;
        }
    }

    /// <summary>Prints sessions and limits as text, for checking without the tray.</summary>
    private static int Dump()
    {
        AttachConsole(-1);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var model = new AppModel();
        model.RefreshSessions();
        foreach (var r in model.Rows)
        {
            var line = $"[{r.Group}] {r.Title} ({r.Folder})";
            if (r.BackgroundJobs > 0) line += $" +{r.BackgroundJobs} job";
            if (r.Detail.Length > 0) line += " -- " + r.Detail;
            Console.WriteLine(line);
            foreach (var e in r.Etas) Console.WriteLine($"    eta: {e.Describe(DateTimeOffset.UtcNow)} -- {e.Label}");
        }
        Console.WriteLine("connected to Claude Code's status line: " + (model.Connected ? "yes" : "no"));
        if (model.Usage is { } s)
            foreach (var w in s.Windows)
                Console.WriteLine($"{w.Label}: {Math.Round(w.Percent):0}%  resets in {Format.ResetText(w.ResetsAt, DateTimeOffset.Now)}");
        if (model.Usage is null) Console.WriteLine("limits: none yet; they arrive with a Claude Code status line update");
        Console.WriteLine("title: " + Format.Title(model.Rows, model.Usage));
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
        if (!demo) model.RefreshSessions();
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
        var pct = model.Usage?.Headline?.Percent;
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
        Console.WriteLine($"title: {Format.Title(model.Rows, model.Usage)}");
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
