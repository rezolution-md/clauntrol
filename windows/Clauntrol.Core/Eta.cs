using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clauntrol.Core;

public enum EtaState { FinishesAt, Unknown, Finished }

/// <summary>A finish estimate for one piece of a session's background work.</summary>
public sealed record EtaEstimate(string Label, EtaState State, DateTimeOffset? FinishesAt, double? Fraction)
{
    /// <summary>"~4 min", "~1 h 20 min", "any moment", "overdue 3 min", "done" or "no estimate".</summary>
    public string Describe(DateTimeOffset now)
    {
        if (State == EtaState.Finished) return "done";
        if (State == EtaState.Unknown || FinishesAt is null) return "no estimate";
        var s = (FinishesAt.Value - now).TotalSeconds;
        return s < -60 ? "overdue " + Eta.Duration(-s) : s < 45 ? "any moment" : "~" + Eta.Duration(s);
    }
}

/// <summary>One task as the eta skill records it.</summary>
public sealed record EtaTask(string Label, DateTimeOffset? StartedAt = null, DateTimeOffset? EtaAt = null,
                             double? Done = null, double? Total = null, int? Pid = null,
                             string? WatchFile = null, string? WatchPattern = null);

/// <summary>
/// Reads the estimates sessions record with the eta skill in ~/.claude/eta/&lt;sessionId&gt;.json
/// and works out when each task will finish, re-reading progress from the watched output.
/// </summary>
public static partial class Eta
{
    /// <summary>A file nobody updated for this long, with nothing to re-read, is left out.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(6);

    public static string DefaultDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "eta");

    public static IReadOnlyList<EtaTask> Tasks(string dir, string sessionId, DateTimeOffset now)
    {
        if (dir.Length == 0 || sessionId.Length == 0) return [];
        JsonElement root;
        try { root = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, sessionId + ".json"))).RootElement; }
        catch { return []; }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tasks", out var tasks) ||
            tasks.ValueKind != JsonValueKind.Array) return [];
        var updated = Ms(root, "updatedAt");
        var list = new List<EtaTask>();
        foreach (var t in tasks.EnumerateArray())
        {
            if (t.ValueKind != JsonValueKind.Object || !t.TryGetProperty("label", out var l) ||
                l.ValueKind != JsonValueKind.String || l.GetString() is not { Length: > 0 } label) continue;
            string? file = null, pattern = null;
            if (t.TryGetProperty("watch", out var w) && w.ValueKind == JsonValueKind.Object)
            {
                file = Str(w, "file");
                pattern = Str(w, "pattern");
            }
            var pid = Num(t, "pid") is { } p ? (int?)(int)p : null;
            var task = new EtaTask(label, Ms(t, "startedAt"), Ms(t, "etaAt"), Num(t, "done"), Num(t, "total"), pid, file, pattern);
            if (file is null && pid is null && updated is { } u && now - u > StaleAfter) continue;
            list.Add(task);
        }
        return list;
    }

    /// <summary>
    /// When a task will finish: from fresh progress in its output if there is any, otherwise
    /// from the progress or finish time the session last reported.
    /// </summary>
    public static EtaEstimate Estimate(EtaTask t, DateTimeOffset now, Func<int, bool>? isAlive = null,
                                       Func<string, string?>? readTail = null)
    {
        isAlive ??= SessionReader.DefaultIsAlive;
        readTail ??= Tail;
        if (t.Pid is { } pid && !isAlive(pid)) return new EtaEstimate(t.Label, EtaState.Finished, null, 1);
        double? done = t.Done, total = t.Total;
        if (t.WatchFile is { } file && readTail(file) is { } text && LastProgress(text, t.WatchPattern) is { } found)
        {
            done = found.Done;
            total = found.Total ?? total;
        }
        double? fraction = done is { } d0 && total is { } t0 && t0 > 0 ? Math.Clamp(d0 / t0, 0, 1) : null;
        // Average rate since the start: steady enough for a countdown, and needs no history.
        if (done is { } d && total is { } tot && t.StartedAt is { } start && d > 0 && tot > d)
        {
            var elapsed = (now - start).TotalSeconds;
            if (elapsed > 0)
                return new EtaEstimate(t.Label, EtaState.FinishesAt, now.AddSeconds((tot - d) / (d / elapsed)), fraction);
        }
        if (t.EtaAt is { } eta) return new EtaEstimate(t.Label, EtaState.FinishesAt, eta, fraction);
        return new EtaEstimate(t.Label, EtaState.Unknown, null, fraction);
    }

    /// <summary>The last "done/total" in some output, or the last match of a custom pattern.</summary>
    public static (double Done, double? Total)? LastProgress(string text, string? pattern)
    {
        Regex re;
        try { re = pattern is { Length: > 0 } ? new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1)) : DefaultProgress(); }
        catch (ArgumentException) { return null; }
        Match? last = null;
        try { foreach (Match m in re.Matches(text)) last = m; }
        catch (RegexMatchTimeoutException) { return null; }
        if (last is null || last.Groups.Count < 2 || !TryNumber(last.Groups[1].Value, out var done)) return null;
        double? total = last.Groups.Count > 2 && last.Groups[2].Success && TryNumber(last.Groups[2].Value, out var t) ? t : null;
        return (done, total);
    }

    /// <summary>The last 64 KB of a file, with progress-bar redraws (carriage returns) as lines.</summary>
    public static string? Tail(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (f.Length > 65536) f.Seek(-65536, SeekOrigin.End);
            using var r = new StreamReader(f, Encoding.UTF8);
            return r.ReadToEnd().Replace('\r', '\n');
        }
        catch { return null; }
    }

    internal static string Duration(double seconds)
    {
        var minutes = Math.Max(1, (int)Math.Round(seconds / 60, MidpointRounding.AwayFromZero));
        if (minutes < 60) return $"{minutes} min";
        return minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }

    private static bool TryNumber(string s, out double value) =>
        double.TryParse(s.Replace(",", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static DateTimeOffset? Ms(JsonElement e, string name) =>
        Num(e, name) is { } ms && ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms) : null;

    [GeneratedRegex(@"(\d[\d,]*)\s*/\s*(\d[\d,]*)")] private static partial Regex DefaultProgress();
}
