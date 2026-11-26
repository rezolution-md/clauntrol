using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clauntrol.Core;

/// <summary>
/// Plan limits as Claude Code hands them to its status line command, which includes
/// <c>rate_limits</c> for claude.ai subscribers after the session's first reply:
/// <c>{"five_hour": {"used_percentage": 23.5, "resets_at": 1738425600}, "seven_day": {...}}</c>.
/// Clauntrol runs as that command, saves the limits to a small file and reads them from there,
/// so it never touches a login.
/// </summary>
public static class StatusLineLimits
{
    /// <summary>%USERPROFILE%\.claude\clauntrol: the saved limits and the previous status line.</summary>
    public static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "clauntrol");

    public static string LimitsFile => Path.Combine(Dir, "limits.json");

    private static readonly Dictionary<string, string> Labels = new() { ["five_hour"] = "5-hour", ["seven_day"] = "Weekly" };

    /// <summary>
    /// Saves the limits from one status line update. Input without limits (before the first
    /// reply, or an API-key login) leaves the saved ones alone. Returns whether it saved.
    /// </summary>
    public static bool Record(string statusLineInput, DateTimeOffset now, string file)
    {
        JsonObject? limits;
        try { limits = JsonNode.Parse(statusLineInput)?["rate_limits"] as JsonObject; }
        catch { return false; }
        if (limits is null) return false;
        var windows = new JsonObject();
        foreach (var (key, value) in limits)
        {
            if (value is not JsonObject w || !TryNumber(w["used_percentage"], out var pct)) continue;
            var entry = new JsonObject { ["used_percentage"] = pct };
            if (TryNumber(w["resets_at"], out var reset)) entry["resets_at"] = reset;
            windows[key] = entry;
        }
        if (windows.Count == 0) return false;
        var saved = new JsonObject { ["version"] = 1, ["updatedAt"] = now.ToUnixTimeMilliseconds(), ["windows"] = windows };
        try
        {
            AtomicFile.Write(file, System.Text.Encoding.UTF8.GetBytes(saved.ToJsonString()));
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// The saved limits, without windows whose reset time has passed (their number is no longer
    /// true). Null when nothing was saved yet or nothing current is left.
    /// </summary>
    public static UsageSnapshot? Read(string file, DateTimeOffset now)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; }
        catch { return null; }
        if (root?["windows"] is not JsonObject windows || !TryNumber(root["updatedAt"], out var updated)) return null;
        var list = new List<LimitWindow>();
        foreach (var (key, value) in windows)
        {
            if (value is not JsonObject w || !TryNumber(w["used_percentage"], out var pct)) continue;
            DateTimeOffset? reset = TryNumber(w["resets_at"], out var r) ? DateTimeOffset.FromUnixTimeSeconds((long)r) : null;
            if (reset is { } at && at <= now) continue;
            list.Add(new LimitWindow(key, Labels.GetValueOrDefault(key) ?? Readable(key), pct, reset));
        }
        if (list.Count == 0) return null;
        list = list.OrderBy(w => w.Id == "five_hour" ? 0 : w.Id == "seven_day" ? 1 : 2).ThenBy(w => w.Id, StringComparer.Ordinal).ToList();
        return new UsageSnapshot(list, null, DateTimeOffset.FromUnixTimeMilliseconds((long)updated));
    }

    private static string Readable(string key) =>
        string.Join(" ", key.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    private static bool TryNumber(JsonNode? n, out double value)
    {
        value = 0;
        if (n is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return false;
        value = v.GetValue<double>();
        return true;
    }
}

/// <summary>
/// Connects Clauntrol to Claude Code by making it the status line command in Claude Code's
/// settings.json. A status line that was there before is kept, still run by Clauntrol, and
/// put back on disconnect. Only ever done when the user asks for it.
/// </summary>
public sealed class ClaudeSettings(string settingsFile, string previousFile)
{
    public string SettingsFile { get; } = settingsFile;
    public string PreviousFile { get; } = previousFile;

    public static ClaudeSettings Default =>
        new(Path.Combine(Paths.ClaudeConfig, "settings.json"), Path.Combine(StatusLineLimits.Dir, "previous-statusline.json"));

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    public static bool IsOurs(string? command) =>
        command is not null && command.Contains("clauntrol", StringComparison.OrdinalIgnoreCase) &&
        command.Contains("--statusline", StringComparison.OrdinalIgnoreCase);

    public bool IsConnected()
    {
        try { return IsOurs((string?)Load()["statusLine"]?["command"]); }
        catch { return false; }
    }

    /// <summary>The status line command that was set before Clauntrol, which it keeps running.</summary>
    public string? PreviousCommand()
    {
        try { return (string?)JsonNode.Parse(File.ReadAllText(PreviousFile))?["command"]; }
        catch { return null; }
    }

    /// <summary>Makes <paramref name="command"/> Claude Code's status line, keeping the previous one.</summary>
    public void Connect(string command)
    {
        var settings = Load();
        var current = settings["statusLine"] as JsonObject;
        if (current is not null && !IsOurs((string?)current["command"]))
            AtomicFile.Write(PreviousFile, System.Text.Encoding.UTF8.GetBytes(current.ToJsonString(Pretty)));
        var line = new JsonObject { ["type"] = "command", ["command"] = command };
        if (current?["padding"] is { } padding) line["padding"] = padding.DeepClone();
        settings["statusLine"] = line;
        BackupOnce();
        Save(settings);
    }

    public void Disconnect()
    {
        if (!IsConnected()) return;
        var settings = Load();
        settings.Remove("statusLine");
        try
        {
            if (JsonNode.Parse(File.ReadAllText(PreviousFile)) is JsonObject previous) settings["statusLine"] = previous;
        }
        catch { }
        Save(settings);
        File.Delete(PreviousFile);
    }

    private JsonObject Load()
    {
        if (!File.Exists(SettingsFile)) return new JsonObject();
        try { return JsonNode.Parse(File.ReadAllText(SettingsFile)) as JsonObject ?? throw new InvalidDataException(); }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            throw new InvalidDataException("Claude Code's settings.json isn't valid JSON; not changing it.");
        }
    }

    private void Save(JsonObject settings) =>
        AtomicFile.Write(SettingsFile, System.Text.Encoding.UTF8.GetBytes(settings.ToJsonString(Pretty) + "\n"));

    /// <summary>A copy of settings.json from before Clauntrol first changed it.</summary>
    private void BackupOnce()
    {
        var backup = SettingsFile + ".before-clauntrol";
        if (File.Exists(SettingsFile) && !File.Exists(backup)) File.Copy(SettingsFile, backup);
    }
}

public static class AtomicFile
{
    /// <summary>Writes through a temp file in the same folder, then swaps it in.</summary>
    public static void Write(string path, byte[] data)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(tmp, data);
        try
        {
            // File.Replace keeps the target's access controls on Windows.
            if (File.Exists(path) && OperatingSystem.IsWindows()) File.Replace(tmp, path, null);
            else File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
