using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clauntrol.Core;

/// <summary>Reads the end of Claude Code transcripts to find the last message.</summary>
public static partial class Transcript
{
    private const int TailBytes = 512 * 1024;

    public sealed record Message(string Text, DateTimeOffset? At);

    /// <summary>Claude Code's transcript folder name: every non-letter/digit becomes "-".</summary>
    public static string ProjectDirName(string cwd) => NonAlnum().Replace(cwd, "-");

    /// <summary>
    /// The last assistant message of a session, if the conversation ended on one. The folder
    /// is looked up by name first, then by scanning, since Windows paths encode differently.
    /// </summary>
    public static Message? LastAssistant(string configDir, string sessionId, string cwd)
    {
        if (sessionId.Length == 0) return null;
        var projects = Path.Combine(configDir, "projects");
        var name = sessionId + ".jsonl";
        if (cwd.Length > 0 && LastAssistantText(Path.Combine(projects, ProjectDirName(cwd), name)) is { } direct)
            return direct;
        if (!Directory.Exists(projects)) return null;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(projects))
                if (LastAssistantText(Path.Combine(dir, name)) is { } found) return found;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    public static Message? LastAssistantText(string path)
    {
        string data;
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (f.Length > TailBytes) f.Seek(-TailBytes, SeekOrigin.End);
            using var r = new StreamReader(f);
            data = r.ReadToEnd();
        }
        catch { return null; }

        Message? found = null;
        foreach (var line in data.Split('\n'))
        {
            if (line.Length == 0) continue;
            JsonElement e;
            try { e = JsonDocument.Parse(line).RootElement; }
            catch { continue; } // includes a partial first line after seeking
            if (e.TryGetProperty("isSidechain", out var sc) && sc.ValueKind == JsonValueKind.True) continue;
            var type = e.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (!e.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object ||
                !m.TryGetProperty("content", out var content)) continue;
            if (type == "assistant" && content.ValueKind == JsonValueKind.Array)
            {
                var parts = content.EnumerateArray()
                    .Where(p => p.ValueKind == JsonValueKind.Object &&
                                p.TryGetProperty("type", out var pt) && pt.GetString() == "text" &&
                                p.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String &&
                                !string.IsNullOrWhiteSpace(tx.GetString()))
                    .Select(p => p.GetProperty("text").GetString()!)
                    .ToList();
                if (parts.Count > 0)
                {
                    DateTimeOffset? at = e.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(ts.GetString(), out var parsed) ? parsed : null;
                    found = new Message(string.Join("\n", parts), at);
                }
            }
            else if (type == "user")
            {
                var meta = e.TryGetProperty("isMeta", out var im) && im.ValueKind == JsonValueKind.True;
                if (!meta && IsPrompt(content)) found = null; // a new turn started
            }
        }
        return found;
    }

    /// <summary>A typed prompt (a string, or text/image parts), as opposed to tool results.</summary>
    private static bool IsPrompt(JsonElement content) => content.ValueKind switch
    {
        JsonValueKind.String => !string.IsNullOrWhiteSpace(content.GetString()),
        JsonValueKind.Array => content.GetArrayLength() > 0 && !content.EnumerateArray().Any(p =>
            p.ValueKind == JsonValueKind.Object && p.TryGetProperty("type", out var t) && t.GetString() == "tool_result"),
        _ => false,
    };

    /// <summary>
    /// The question a message ends with, or null: the last non-empty line, cleaned of markdown
    /// and closing quotes, cut to its final sentence.
    /// </summary>
    public static string? QuestionLine(string text)
    {
        var lines = text.Trim().Split('\n');
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (!TrailingNoise().Replace(line, "").EndsWith('?')) return null;
            return LastSentence(CleanLine(line));
        }
        return null;
    }

    public static string FirstLine(string text) =>
        text.Split('\n').Select(CleanLine).FirstOrDefault(l => l.Length > 0) ?? "";

    private static string LastSentence(string line)
    {
        var body = line.TrimEnd('?', '*', '_', '`', '"', '\'', '”', '’', ')', ']', ' ');
        var cut = -1;
        foreach (var sep in new[] { ". ", "! ", "? " })
        {
            var i = body.LastIndexOf(sep, StringComparison.Ordinal);
            if (i >= 0 && i + sep.Length - 1 > cut) cut = i + sep.Length - 1;
        }
        return cut < 0 ? line : line[(cut + 1)..].Trim();
    }

    private static string CleanLine(string line)
    {
        var l = LeadingMarkers().Replace(line.Trim(), "");
        return l.Replace("**", "").Replace("`", "").Trim();
    }

    [GeneratedRegex("[^a-zA-Z0-9]")] private static partial Regex NonAlnum();
    [GeneratedRegex("[\\s*_`\"'”’)\\]]+$")] private static partial Regex TrailingNoise();
    [GeneratedRegex(@"^(#+\s*|[-*]\s+|\d+\.\s+|>\s*)")] private static partial Regex LeadingMarkers();
}
