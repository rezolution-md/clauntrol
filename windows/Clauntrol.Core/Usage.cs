using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clauntrol.Core;

public sealed record LimitWindow(string Id, string Label, double Percent, DateTimeOffset? ResetsAt);

public sealed record UsageSnapshot(IReadOnlyList<LimitWindow> Windows, LimitWindow? Extra, DateTimeOffset FetchedAt)
{
    /// <summary>The 5-hour window if present, otherwise the first one.</summary>
    public LimitWindow? Headline => Windows.FirstOrDefault(w => w.Id == "five_hour") ?? Windows.FirstOrDefault();
}

public enum Level { Normal, Warn, Critical }

public static partial class UsageParser
{
    public static Level LevelFor(double percent) => percent >= 95 ? Level.Critical : percent >= 80 ? Level.Warn : Level.Normal;

    /// <summary>
    /// Reads the usage reply. The `limits` list (what Claude's own usage card is drawn from,
    /// including per-model limits) is used when present; otherwise the per-window objects.
    /// </summary>
    public static UsageSnapshot Parse(string json, DateTimeOffset now)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(json).RootElement; }
        catch (JsonException) { throw new FormatException("not a usage reply"); }
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("not a usage reply");

        var windows = new List<LimitWindow>();
        if (root.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in limits.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object || !TryString(e, "kind", out var kind) ||
                    !e.TryGetProperty("percent", out var p) || p.ValueKind != JsonValueKind.Number) continue;
                var scope = ScopeName(e);
                var (id, label) = kind switch
                {
                    "session" => ("five_hour", "5-hour"),
                    "weekly_all" => ("seven_day", "Weekly"),
                    "weekly_scoped" => ("seven_day_" + (scope ?? "Other").ToLowerInvariant(), "Weekly · " + (scope ?? "Other")),
                    _ => (kind, LabelFor(kind) + (scope is null ? "" : " · " + scope)),
                };
                windows.Add(new LimitWindow(id, label, p.GetDouble(), Time(e)));
            }
        }
        if (windows.Count == 0)
        {
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name == "extra_usage" || prop.Value.ValueKind != JsonValueKind.Object) continue;
                if (!prop.Value.TryGetProperty("utilization", out var u) || u.ValueKind != JsonValueKind.Number) continue;
                windows.Add(new LimitWindow(prop.Name, LabelFor(prop.Name), u.GetDouble(), Time(prop.Value)));
            }
        }
        if (windows.Count == 0) throw new FormatException("not a usage reply");
        windows = windows.OrderBy(w => Rank(w.Id)).ThenBy(w => w.Id, StringComparer.Ordinal).ToList();

        LimitWindow? extra = null;
        if (root.TryGetProperty("extra_usage", out var x) && x.ValueKind == JsonValueKind.Object &&
            x.TryGetProperty("is_enabled", out var on) && on.ValueKind == JsonValueKind.True)
        {
            var pct = x.TryGetProperty("utilization", out var xu) && xu.ValueKind == JsonValueKind.Number ? xu.GetDouble() : 0;
            extra = new LimitWindow("extra_usage", "Extra usage", pct, null);
        }
        return new UsageSnapshot(windows, extra, now);
    }

    private static string? ScopeName(JsonElement e)
    {
        if (!e.TryGetProperty("scope", out var scope) || scope.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in new[] { "model", "surface" })
        {
            if (!scope.TryGetProperty(key, out var v)) continue;
            if (v.ValueKind == JsonValueKind.Object && TryString(v, "display_name", out var name)) return name;
            if (v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s) return s;
        }
        return null;
    }

    internal static string LabelFor(string key)
    {
        if (key == "five_hour") return "5-hour";
        if (key == "seven_day") return "Weekly";
        var weekly = key.StartsWith("seven_day_");
        var rest = weekly ? key["seven_day_".Length..] : key;
        var words = string.Join(" ", rest.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
        return weekly ? "Weekly · " + words : words;
    }

    private static int Rank(string id) =>
        id == "five_hour" ? 0 : id == "seven_day" ? 1 : id.StartsWith("seven_day_") ? 2 : 3;

    private static bool TryString(JsonElement e, string name, out string value)
    {
        value = "";
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return false;
        value = v.GetString() ?? "";
        return value.Length > 0;
    }

    private static DateTimeOffset? Time(JsonElement e)
    {
        if (!TryString(e, "resets_at", out var s)) return null;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)) return t;
        return DateTimeOffset.TryParse(Fraction().Replace(s, ""), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out t) ? t : null;
    }

    [GeneratedRegex(@"\.\d+")] private static partial Regex Fraction();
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
