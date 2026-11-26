using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Clauntrol.Core;
using Microsoft.Win32;

namespace Clauntrol;

/// <summary>Everything the tray icon and the flyout show, refreshed on timers.</summary>
public sealed class AppModel
{
    public IReadOnlyList<SessionRow> Rows { get; private set; } = [];
    public UsageState Usage { get; private set; } = new();
    public Settings Settings { get; private set; } = Settings.Load(Paths.SettingsFile);
    public string Notice { get; private set; } = "";
    public bool ShowIdle { get; set; }
    public bool ShowSnoozed { get; set; }
    public DateTimeOffset Now { get; private set; } = DateTimeOffset.Now;

    /// <summary>Raised on the UI thread whenever anything shown changed.</summary>
    public event Action? Changed;

    private readonly bool demo;
    private readonly SnoozeStore snoozes = new(System.IO.Path.Combine(Paths.State, "snoozes.json"));
    private readonly WindowsJobs jobs = new();
    private List<SessionRow> demoRows = [];
    private Dictionary<string, Snooze> demoSnoozes = new();
    private DispatcherTimer? sessionTimer, limitsTimer;
    private bool refreshingLimits;

    public AppModel(bool demo = false)
    {
        this.demo = demo;
        if (demo) { LoadDemo(); return; }
        Usage = UsageCache.Load(Paths.State);
    }

    public void Start()
    {
        if (demo) return;
        RefreshSessions();
        _ = RefreshLimitsAsync(false);
        sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        sessionTimer.Tick += (_, _) =>
        {
            RefreshSessions();
            Usage = UsageCache.Load(Paths.State); // another copy may have fetched newer numbers
            Changed?.Invoke();
        };
        sessionTimer.Start();
        limitsTimer = new DispatcherTimer { Interval = Pacer.Interval };
        limitsTimer.Tick += (_, _) => _ = RefreshLimitsAsync(false);
        limitsTimer.Start();
    }

    public int NeedsYouCount => Format.Counts(Rows).NeedsYou;

    public void NotifyChanged() => Changed?.Invoke();

    public void RefreshSessions()
    {
        Now = DateTimeOffset.Now;
        if (demo)
        {
            var (rows, kept) = Snoozing.Apply(demoRows, demoSnoozes, Now);
            demoSnoozes = kept;
            Rows = rows;
            return;
        }
        var reader = new SessionReader
        {
            ConfigDir = Paths.ClaudeConfig,
            DesktopDirs = Paths.DesktopSessionDirs(Settings.DesktopSessionsDir),
            Jobs = jobs.Counts,
            EtaDir = Eta.DefaultDir,
        };
        IReadOnlyList<SessionRow> loaded;
        try { loaded = reader.Load(); } catch { loaded = []; }
        Rows = snoozes.Apply(loaded, Now);
    }

    public async Task RefreshLimitsAsync(bool manual)
    {
        if (demo || refreshingLimits) return;
        refreshingLimits = true;
        try
        {
            var client = new UsageClient
            {
                Store = new FileCredentialStore(System.IO.Path.Combine(Paths.ClaudeConfig, ".credentials.json")),
                Http = new RealHttp(),
                AllowRenewal = Settings.RenewLogin,
            };
            Usage = await Task.Run(() => UsageCache.RefreshAsync(Paths.State, client, manual));
        }
        catch { /* keep the last numbers */ }
        finally { refreshingLimits = false; }
        Changed?.Invoke();
    }

    public void Refresh()
    {
        RefreshSessions();
        Changed?.Invoke();
        _ = RefreshLimitsAsync(true);
    }

    public void Snooze(SessionRow row, int hours)
    {
        if (demo) demoSnoozes[row.Id] = new Snooze(DateTimeOffset.Now.AddHours(hours), row.Detail);
        else snoozes.SnoozeRow(row, hours, DateTimeOffset.Now);
        RefreshSessions();
        Changed?.Invoke();
    }

    public void Wake(SessionRow row)
    {
        if (demo) demoSnoozes.Remove(row.Id);
        else snoozes.Wake(row.Id);
        RefreshSessions();
        Changed?.Invoke();
    }

    /// <summary>Takes the user to a session: the desktop app, VS Code, or the resume command.</summary>
    public void Open(SessionRow row)
    {
        if (row.DesktopId.Length > 0 && Launch("claude://claude.ai/epitaxy/" + row.DesktopId)) return;
        if (row.Entrypoint == "claude-vscode" && row.SessionId.Length > 0 &&
            Launch("vscode://anthropic.claude-code/open?session=" + Uri.EscapeDataString(row.SessionId))) return;
        if (row.SessionId.Length > 0)
        {
            try
            {
                Clipboard.SetText($"cd /d \"{row.Cwd}\" && claude --resume {row.SessionId}");
                SetNotice($"Copied the command that resumes \"{row.Title}\". Paste it in a terminal.");
                return;
            }
            catch { }
        }
        if (row.Cwd.Length > 0) Launch(row.Cwd);
    }

    private static bool Launch(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private void SetNotice(string text)
    {
        Notice = text;
        Changed?.Invoke();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) => { timer.Stop(); if (Notice == text) { Notice = ""; Changed?.Invoke(); } };
        timer.Start();
    }

    public void SetRenewLogin(bool on)
    {
        Settings.RenewLogin = on;
        Settings.Save(Paths.SettingsFile);
        Changed?.Invoke();
        if (on) _ = RefreshLimitsAsync(true);
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public bool LaunchAtLogin
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Clauntrol") is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("Clauntrol", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("Clauntrol", throwOnMissingValue: false);
            Changed?.Invoke();
        }
    }

    /// <summary>Made-up sessions and limits, for screenshots that show nobody's real work.</summary>
    private void LoadDemo()
    {
        var t = DateTimeOffset.Now;
        DateTimeOffset Ago(double minutes) => t.AddMinutes(-minutes);
        Usage = new UsageState
        {
            Snapshot = new UsageSnapshot(
            [
                new LimitWindow("five_hour", "5-hour", 64, t.AddMinutes(102)),
                new LimitWindow("seven_day", "Weekly", 41, t.AddDays(3).AddHours(5)),
                new LimitWindow("seven_day_opus", "Weekly · Opus", 18, t.AddDays(3).AddHours(5)),
            ], null, t),
        };
        demoRows =
        [
            new() { Id = "d1", Title = "Refactor payment webhooks", Folder = "shop-api", Group = Group.Working, LastActivity = t,
                    Etas = [new EtaEstimate("Running the test suite", EtaState.FinishesAt, t.AddSeconds(130), 0.7)] },
            new() { Id = "d2", Title = "Migrate blog to Astro", Folder = "blog", Group = Group.Background, BackgroundJobs = 1,
                    Detail = "building 1,240 pages; will check the output when done", LastActivity = Ago(6),
                    Etas = [new EtaEstimate("Building pages", EtaState.FinishesAt, t.AddMinutes(4), 0.42)] },
            new() { Id = "d3", Title = "Fix flaky login test", Folder = "web-app", Group = Group.NeedsYou,
                    Detail = "Should I remove the retry, or keep it and raise the timeout?", LastActivity = Ago(12) },
            new() { Id = "d4", Title = "Weekly analytics report", Folder = "reports", Group = Group.NeedsYou,
                    Detail = "Send the draft to the team channel now?", LastActivity = Ago(48) },
            new() { Id = "d5", Title = "Dark mode for settings", Folder = "web-app", Group = Group.Unseen,
                    Detail = "dark mode done; screenshots in docs/", LastActivity = Ago(25) },
            new() { Id = "d6", Title = "Dependency upgrades", Folder = "shop-api", Group = Group.Idle,
                    Detail = "all packages current; tests pass", LastActivity = Ago(180) },
            new() { Id = "d7", Title = "Pricing page copy", Folder = "marketing", Group = Group.NeedsYou,
                    Detail = "Go with the shorter headline?", LastActivity = Ago(95) },
        ];
        demoSnoozes = new() { ["d7"] = new Snooze(t.AddHours(5.5), "Go with the shorter headline?") };
        ShowIdle = ShowSnoozed = true;
        RefreshSessions();
    }
}
