using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clauntrol.Core;

/// <summary>Where a session is shown. The order is the display order.</summary>
public enum Group { Working, Background, NeedsYou, Unseen, Idle, Snoozed }

public static class GroupNames
{
    public static string Title(this Group g) => g switch
    {
        Group.Working => "Working now",
        Group.Background => "Running in background",
        Group.NeedsYou => "Needs you",
        Group.Unseen => "Finished · not seen",
        Group.Idle => "Idle",
        _ => "Snoozed",
    };
}

/// <summary>One session as shown to the user.</summary>
public sealed record SessionRow
{
    /// <summary>Desktop local_… id when known, else the session id.</summary>
    public required string Id { get; init; }
    public string SessionId { get; init; } = "";
    /// <summary>Desktop app id; empty when the session is not a desktop-app session.</summary>
    public string DesktopId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Folder { get; init; } = "";
    public string Cwd { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Entrypoint { get; init; } = "";
    public Group Group { get; init; }
    public DateTimeOffset? LastActivity { get; init; }
    public int BackgroundJobs { get; init; }
    public DateTimeOffset? SnoozedUntil { get; init; }
    /// <summary>Finish estimates recorded with the eta skill.</summary>
    public IReadOnlyList<EtaEstimate> Etas { get; init; } = [];

    public string ShortId
    {
        get
        {
            var id = (SessionId.Length > 0 ? SessionId : Id);
            if (id.StartsWith("local_")) id = id["local_".Length..];
            return id.Length > 8 ? id[..8] : id;
        }
    }
}

/// <summary>
/// Lists live Claude Code sessions and works out which are working, running something in
/// the background, waiting on the user, unread or idle. Bad files are skipped.
/// </summary>
public sealed class SessionReader
{
    public required string ConfigDir { get; init; }
    /// <summary>Folders where the desktop app may keep its per-session files.</summary>
    public IReadOnlyList<string> DesktopDirs { get; init; } = [];
    public Func<int, bool> IsAlive { get; init; } = DefaultIsAlive;
    /// <summary>Shell commands started by Claude Code, counted per parent process id.</summary>
    public Func<IReadOnlyDictionary<int, int>> Jobs { get; init; } = () => new Dictionary<int, int>();
    /// <summary>Where the eta skill records estimates; empty to skip.</summary>
    public string EtaDir { get; init; } = "";

    private Dictionary<string, string> desktopPaths = new();

    public static bool DefaultIsAlive(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    public IReadOnlyList<SessionRow> Load()
    {
        var dir = Path.Combine(ConfigDir, "sessions");
        if (!Directory.Exists(dir)) return [];
        IReadOnlyDictionary<int, int> jobs;
        try { jobs = Jobs(); } catch { jobs = new Dictionary<int, int>(); }

        var rows = new List<SessionRow>();
        var seen = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            var live = ReadObject(file);
            if (live is null || !TryNumber(live["pid"], out var pidValue)) continue;
            var pid = (int)pidValue;
            if (!IsAlive(pid)) continue;
            var hostId = Str(live["hostSessionId"]);
            var desktop = hostId.Length > 0 ? DesktopRecord(hostId) : null;
            if (desktop?["isArchived"] is JsonValue a && a.TryGetValue<bool>(out var archived) && archived) continue;
            var id = FirstNonEmpty(hostId, Str(live["sessionId"]), Path.GetFileName(file));
            if (!seen.Add(id)) continue;
            var row = MakeRow(id, live, desktop, jobs.TryGetValue(pid, out var j) ? j : 0);
            var now = DateTimeOffset.UtcNow;
            var etas = Eta.Tasks(EtaDir, row.SessionId, now).Select(t => Eta.Estimate(t, now, IsAlive)).ToList();
            rows.Add(etas.Count > 0 ? row with { Etas = etas } : row);
        }
        return Sort(rows);
    }

    internal static List<SessionRow> Sort(IEnumerable<SessionRow> rows) =>
        rows.OrderBy(r => r.Group).ThenByDescending(r => r.LastActivity ?? DateTimeOffset.MinValue).ToList();

    private SessionRow MakeRow(string id, JsonObject live, JsonObject? desktop, int jobs)
    {
        var cwd = FirstNonEmpty(Str(desktop?["cwd"]), Str(live["cwd"]));
        var folder = FolderName(cwd);
        var sessionId = Str(live["sessionId"]);
        var busy = Str(live["status"]) == "busy";
        var last = Millis(desktop?["lastActivityAt"]) ?? Millis(live["updatedAt"]);

        string question = "", detail = "";
        bool blocked = false, unseen = false;
        if (desktop is not null)
        {
            (question, detail, blocked, unseen) = DesktopState(desktop);
        }
        else if (Transcript.LastAssistant(ConfigDir, sessionId, cwd) is { } msg)
        {
            if (Transcript.QuestionLine(msg.Text) is { } q) { question = q; blocked = true; }
            else detail = Transcript.FirstLine(msg.Text);
            if (msg.At is { } at && (last is null || at > last)) last = at;
        }

        var group = busy ? Group.Working
            : blocked ? Group.NeedsYou
            : jobs > 0 ? Group.Background
            : unseen ? Group.Unseen
            : Group.Idle;
        return new SessionRow
        {
            Id = id,
            SessionId = sessionId,
            DesktopId = desktop is null ? "" : id,
            Title = FirstNonEmpty(Str(desktop?["title"]), Str(live["name"]), folder, "Untitled session"),
            Cwd = cwd,
            Folder = folder,
            Entrypoint = Str(live["entrypoint"]),
            Group = group,
            Detail = group switch
            {
                Group.Working => "",
                Group.NeedsYou => FirstNonEmpty(question, detail),
                _ => detail,
            },
            LastActivity = last,
            BackgroundJobs = busy ? 0 : jobs, // a busy session's shell is just its current step
        };
    }

    /// <summary>The macOS rules for a desktop-app session record.</summary>
    internal static (string question, string detail, bool blocked, bool unseen) DesktopState(JsonObject d)
    {
        var summary = d["postTurnSummary"] as JsonObject;
        var wrap = d["turnWrapUp"] as JsonObject;
        if (summary is not null)
        {
            string last = Str(d["lastAssistantUuid"]), sum = Str(summary["summarizes_uuid"]);
            if (last.Length > 0 && sum.Length > 0 && last != sum) summary = null; // stale summary
        }
        var question = FirstNonEmpty(Str(wrap?["needsUser"]), Str(summary?["needs_action"]));
        var blocked = Str(summary?["status_category"]) == "blocked" || (summary is null && Str(wrap?["needsUser"]).Length > 0);
        var detail = FirstNonEmpty(Str(summary?["status_detail"]), Str(wrap?["description"]));
        var end = Millis(d["lastTurnEdgeAt"]);
        var focus = Millis(d["lastFocusedAt"]);
        var unseen = end is not null && focus is not null && end > focus;
        return (question, detail, blocked, unseen);
    }

    private JsonObject? DesktopRecord(string id)
    {
        if (desktopPaths.TryGetValue(id, out var p) && ReadObject(p) is { } cached) return cached;
        desktopPaths = new();
        foreach (var dir in DesktopDirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "local_*.json", SearchOption.AllDirectories))
                    desktopPaths[Path.GetFileNameWithoutExtension(f)] = f;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return desktopPaths.TryGetValue(id, out p) ? ReadObject(p) : null;
    }

    internal static string FolderName(string cwd)
    {
        var trimmed = cwd.TrimEnd('/', '\\');
        var i = trimmed.LastIndexOfAny(['/', '\\']);
        return i >= 0 ? trimmed[(i + 1)..] : trimmed;
    }

    internal static JsonObject? ReadObject(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonObject; }
        catch { return null; }
    }

    internal static string Str(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    internal static bool TryNumber(JsonNode? n, out double value)
    {
        value = 0;
        if (n is not JsonValue v) return false;
        if (v.GetValueKind() == JsonValueKind.Number) { value = v.GetValue<double>(); return true; }
        return v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    internal static DateTimeOffset? Millis(JsonNode? n) =>
        TryNumber(n, out var ms) && ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms) : null;

    internal static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => v.Length > 0) ?? "";
}
