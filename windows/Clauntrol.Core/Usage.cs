using System.Globalization;

namespace Clauntrol.Core;

public sealed record LimitWindow(string Id, string Label, double Percent, DateTimeOffset? ResetsAt);

public sealed record UsageSnapshot(IReadOnlyList<LimitWindow> Windows, LimitWindow? Extra, DateTimeOffset FetchedAt)
{
    /// <summary>The 5-hour window if present, otherwise the first one.</summary>
    public LimitWindow? Headline => Windows.FirstOrDefault(w => w.Id == "five_hour") ?? Windows.FirstOrDefault();
}

public enum Level { Normal, Warn, Critical }

public static class UsageParser
{
    public static Level LevelFor(double percent) => percent >= 95 ? Level.Critical : percent >= 80 ? Level.Warn : Level.Normal;
}

public static class Format
{
    /// <summary>Time left: "27m", "1h 27m", "2d 14h", "now", or "" if unknown.</summary>
    public static string ResetText(DateTimeOffset? t, DateTimeOffset now)
    {
        if (t is null) return "";
        var d = t.Value - now;
        if (d <= TimeSpan.Zero) return "now";
        var minutes = Math.Max(1, (int)d.TotalMinutes);
        if (minutes < 60) return $"{minutes}m";
        var hours = minutes / 60;
        return hours < 24 ? $"{hours}h {minutes % 60}m" : $"{hours / 24}d {hours % 24}h";
    }

    public static string Ago(DateTimeOffset? t, DateTimeOffset now)
    {
        if (t is null) return "";
        var d = now - t.Value;
        return d.TotalMinutes < 1 ? "just now"
            : d.TotalHours < 1 ? $"{(int)d.TotalMinutes}m ago"
            : d.TotalDays < 1 ? $"{(int)d.TotalHours}h ago"
            : $"{(int)d.TotalDays}d ago";
    }

    /// <summary>A wake-up time: "16:54" within 20 hours, else "Thu 09:30".</summary>
    public static string Until(DateTimeOffset t, DateTimeOffset now)
    {
        var local = t.ToLocalTime();
        return t - now < TimeSpan.FromHours(20)
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("ddd HH:mm", CultureInfo.InvariantCulture);
    }

    public static (int Running, int NeedsYou) Counts(IEnumerable<SessionRow> rows)
    {
        int running = 0, needs = 0;
        foreach (var r in rows)
        {
            if (r.Group == Group.Working || r.BackgroundJobs > 0) running++;
            if (r.Group == Group.NeedsYou) needs++;
        }
        return (running, needs);
    }

    /// <summary>"64% ▶2" — the part of the summary before the waiting count.</summary>
    public static string BaseTitle(IEnumerable<SessionRow> rows, UsageSnapshot? usage)
    {
        var parts = new List<string> { usage?.Headline is { } h ? $"{Math.Round(h.Percent, MidpointRounding.AwayFromZero):0}%" : "–" };
        var (running, _) = Counts(rows);
        if (running > 0) parts.Add($"▶{running}");
        return string.Join(" ", parts);
    }

    /// <summary>"64% ▶2 ?2": limit used, sessions running something, sessions waiting on you.</summary>
    public static string Title(IEnumerable<SessionRow> rows, UsageSnapshot? usage)
    {
        var list = rows as IReadOnlyCollection<SessionRow> ?? rows.ToList();
        var (_, needs) = Counts(list);
        var t = BaseTitle(list, usage);
        return needs > 0 ? $"{t} ?{needs}" : t;
    }
}
