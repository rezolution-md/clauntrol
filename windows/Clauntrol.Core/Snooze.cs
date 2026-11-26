using System.Text.Json;

namespace Clauntrol.Core;

/// <summary>
/// A waiting session hidden from "Needs you" until a time. Question is what it was waiting
/// on; a different question means something new happened and ends the snooze.
/// </summary>
public sealed record Snooze(DateTimeOffset Until, string Question);

public static class Snoozing
{
    public static readonly int[] Choices = [2, 6, 24];

    /// <summary>
    /// Moves snoozed sessions from NeedsYou to Snoozed and returns the snoozes still in force.
    /// A snooze ends when its time is up, the session stops waiting, or it asks something new.
    /// A snooze for a session that isn't open right now is kept until it expires.
    /// </summary>
    public static (IReadOnlyList<SessionRow> Rows, Dictionary<string, Snooze> Kept) Apply(
        IReadOnlyList<SessionRow> rows, IReadOnlyDictionary<string, Snooze> snoozes, DateTimeOffset now)
    {
        var present = rows.Select(r => r.Id).ToHashSet();
        var kept = snoozes.Where(s => !present.Contains(s.Key) && s.Value.Until > now)
                          .ToDictionary(s => s.Key, s => s.Value);
        var output = rows.Select(r =>
        {
            if (!snoozes.TryGetValue(r.Id, out var s) || r.Group != Group.NeedsYou ||
                s.Until <= now || s.Question != r.Detail) return r;
            kept[r.Id] = s;
            return r with { Group = Group.Snoozed, SnoozedUntil = s.Until };
        });
        // Stable: keeps the reader's order within each group.
        return (output.Select((r, i) => (r, i)).OrderBy(x => x.r.Group).ThenBy(x => x.i).Select(x => x.r).ToList(), kept);
    }
}

/// <summary>Snoozes kept in a file, shared by every running copy.</summary>
public sealed class SnoozeStore(string path)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Path { get; } = path;

    public Dictionary<string, Snooze> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Snooze>>(File.ReadAllText(Path), Json) ?? new(); }
        catch { return new(); }
    }

    public void Save(IReadOnlyDictionary<string, Snooze> snoozes)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        AtomicFile.Write(Path, JsonSerializer.SerializeToUtf8Bytes(snoozes, Json));
    }

    public IReadOnlyList<SessionRow> Apply(IReadOnlyList<SessionRow> rows, DateTimeOffset now)
    {
        var current = Load();
        var (output, kept) = Snoozing.Apply(rows, current, now);
        if (kept.Count != current.Count) Save(kept);
        return output;
    }

    public void SnoozeRow(SessionRow row, int hours, DateTimeOffset now)
    {
        var m = Load();
        m[row.Id] = new Snooze(now.AddHours(hours), row.Detail);
        Save(m);
    }

    public void Wake(string id)
    {
        var m = Load();
        m.Remove(id);
        Save(m);
    }
}
