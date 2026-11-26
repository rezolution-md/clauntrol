using System.Text.Json;
using Clauntrol.Core;

namespace Clauntrol.Core.Tests;

public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "clauntrol-" + Guid.NewGuid().ToString("N"));
    public string Config => Path.Combine(Root, "claude");
    public string Desktop => Path.Combine(Root, "desktop");
    public HashSet<int> Dead { get; } = [];
    public Dictionary<int, int> Jobs { get; } = new();

    public Sandbox()
    {
        Directory.CreateDirectory(Path.Combine(Config, "sessions"));
        Directory.CreateDirectory(Path.Combine(Desktop, "a", "b"));
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch { }
    }

    private static void Write(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value));

    public void Live(int pid, Dictionary<string, object?>? extra = null)
    {
        var d = new Dictionary<string, object?>
        {
            ["pid"] = pid, ["sessionId"] = $"sess-{pid}", ["cwd"] = $@"C:\Users\x\proj{pid}", ["status"] = "idle",
            ["name"] = $"name{pid}", ["updatedAt"] = 1_000_000 + pid, ["entrypoint"] = "cli",
        };
        foreach (var (k, v) in extra ?? new()) d[k] = v;
        Write(Path.Combine(Config, "sessions", $"{pid}.json"), d);
    }

    public void DesktopRecord(string id, Dictionary<string, object?>? extra = null)
    {
        var d = new Dictionary<string, object?>
        {
            ["sessionId"] = id, ["title"] = "Title " + id, ["cwd"] = @"C:\Users\x\work", ["isArchived"] = false,
            ["lastFocusedAt"] = 2000, ["lastTurnEdgeAt"] = 1000, ["lastActivityAt"] = 1000,
        };
        foreach (var (k, v) in extra ?? new()) d[k] = v;
        Write(Path.Combine(Desktop, "a", "b", id + ".json"), d);
    }

    /// <summary>A transcript in a folder whose name doesn't match the encoding, as on Windows.</summary>
    public void Transcript(int pid, params object[] lines)
    {
        var dir = Path.Combine(Config, "projects", "C--Users-x-proj" + pid);
        Directory.CreateDirectory(dir);
        File.WriteAllLines(Path.Combine(dir, $"sess-{pid}.jsonl"), lines.Select(l => JsonSerializer.Serialize(l)));
    }

    public IReadOnlyList<SessionRow> Load() => new SessionReader
    {
        ConfigDir = Config, DesktopDirs = [Desktop], IsAlive = pid => !Dead.Contains(pid), Jobs = () => Jobs,
    }.Load();

    public static object Assistant(string text, string at = "2026-01-01T10:00:00Z") =>
        new { type = "assistant", timestamp = at, message = new { content = new[] { new { type = "text", text } } } };

    public static object User(string text) => new { type = "user", message = new { content = text } };
    public static object ToolResult() => new { type = "user", message = new { content = new[] { new { type = "tool_result" } } } };
}

public class SessionTests
{
    private static readonly Dictionary<string, object?> Blocked = new()
    {
        ["postTurnSummary"] = new { status_category = "blocked", status_detail = "detail", needs_action = "Ship it?" },
    };

    [Fact]
    public void BusyWins()
    {
        using var s = new Sandbox();
        s.Live(1, new() { ["status"] = "busy", ["hostSessionId"] = "local_a" });
        s.DesktopRecord("local_a", Blocked);
        var r = Assert.Single(s.Load());
        Assert.Equal(Group.Working, r.Group);
        Assert.Equal("", r.Detail);
    }

    [Fact]
    public void DesktopBlockedIsNeedsYou()
    {
        using var s = new Sandbox();
        s.Live(1, new() { ["hostSessionId"] = "local_a" });
        s.DesktopRecord("local_a", Blocked);
        var r = Assert.Single(s.Load());
        Assert.Equal((Group.NeedsYou, "Ship it?", "Title local_a", "work", "local_a"), (r.Group, r.Detail, r.Title, r.Folder, r.DesktopId));
    }

    [Fact]
    public void StaleSummaryIgnoredButWrapUpQuestionCounts()
    {
        using var s = new Sandbox();
        var old = new { status_category = "blocked", needs_action = "old?", summarizes_uuid = "old" };
        s.Live(1, new() { ["hostSessionId"] = "local_a" });
        s.DesktopRecord("local_a", new() { ["postTurnSummary"] = old, ["lastAssistantUuid"] = "new" });
        s.Live(2, new() { ["hostSessionId"] = "local_b" });
        s.DesktopRecord("local_b", new() { ["postTurnSummary"] = old, ["lastAssistantUuid"] = "new", ["turnWrapUp"] = new { needsUser = "Go ahead?" } });
        var rows = s.Load().ToDictionary(r => r.Id);
        Assert.Equal(Group.Idle, rows["local_a"].Group);
        Assert.Equal((Group.NeedsYou, "Go ahead?"), (rows["local_b"].Group, rows["local_b"].Detail));
    }

    [Fact]
    public void UnseenOnlyForDesktop()
    {
        using var s = new Sandbox();
        s.Live(1, new() { ["hostSessionId"] = "local_a" });
        s.DesktopRecord("local_a", new() { ["lastFocusedAt"] = 1000, ["lastTurnEdgeAt"] = 5000, ["postTurnSummary"] = new { status_category = "completed", status_detail = "all done" } });
        s.Live(2);
        s.Transcript(2, Sandbox.User("go"), Sandbox.Assistant("All done."));
        var rows = s.Load().ToDictionary(r => r.Id);
        Assert.Equal((Group.Unseen, "all done"), (rows["local_a"].Group, rows["local_a"].Detail));
        Assert.Equal((Group.Idle, "All done."), (rows["sess-2"].Group, rows["sess-2"].Detail));
    }

    [Fact]
    public void TranscriptQuestionIsNeedsYou()
    {
        using var s = new Sandbox();
        s.Live(1);
        s.Transcript(1, Sandbox.User("fix it"), Sandbox.Assistant("thinking"), Sandbox.ToolResult(),
            Sandbox.Assistant("I found two causes.\n\n**Should I fix both, or only the first?**", "2026-01-01T10:05:00Z"));
        var r = Assert.Single(s.Load());
        Assert.Equal((Group.NeedsYou, "Should I fix both, or only the first?"), (r.Group, r.Detail));
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 10, 5, 0, TimeSpan.Zero), r.LastActivity);
    }

    [Fact]
    public void QuestionAnsweredByPromptIsNotNeedsYou_ButMetaEntryDoesNotEndTurn()
    {
        using var s = new Sandbox();
        s.Live(1);
        s.Transcript(1, Sandbox.Assistant("Go ahead?"), new { type = "user", message = new { content = new[] { new { type = "text", text = "yes" } } } });
        s.Live(2);
        s.Transcript(2, Sandbox.Assistant("Go ahead?"), new { type = "user", isMeta = true, message = new { content = "note" } });
        var rows = s.Load().ToDictionary(r => r.Id);
        Assert.Equal(Group.Idle, rows["sess-1"].Group);
        Assert.Equal(Group.NeedsYou, rows["sess-2"].Group);
    }

    [Fact]
    public void MissingTranscriptIsIdle()
    {
        using var s = new Sandbox();
        s.Live(1);
        var r = Assert.Single(s.Load());
        Assert.Equal((Group.Idle, "", "name1", "proj1"), (r.Group, r.Detail, r.Title, r.Folder));
    }

    [Fact]
    public void DeadMalformedArchivedSkipped()
    {
        using var s = new Sandbox();
        s.Live(1);
        s.Live(2);
        s.Dead.Add(2);
        File.WriteAllText(Path.Combine(s.Config, "sessions", "3.json"), "{\"pid\": 3, \"sess");
        s.Live(4, new() { ["hostSessionId"] = "local_d" });
        s.DesktopRecord("local_d", new() { ["isArchived"] = true });
        s.Live(5, new() { ["hostSessionId"] = "local_e" });
        File.WriteAllText(Path.Combine(s.Desktop, "a", "b", "local_e.json"), "nope");
        var rows = s.Load().ToDictionary(r => r.Id);
        Assert.Equal(["local_e", "sess-1"], rows.Keys.Order().ToArray());
        Assert.Equal("name5", rows["local_e"].Title);
    }

    [Fact]
    public void BackgroundAndPrecedenceAndOrder()
    {
        using var s = new Sandbox();
        s.Live(1, new() { ["updatedAt"] = 10 });
        s.Live(2, new() { ["updatedAt"] = 99 });
        s.Live(3, new() { ["status"] = "busy" });
        s.Live(4);
        s.Transcript(4, Sandbox.Assistant("OK?"));
        s.Live(5);
        s.Transcript(5, Sandbox.Assistant("Download is 25% done."));
        s.Jobs[5] = 2;
        s.Jobs[4] = 1;
        s.Jobs[3] = 1;
        var rows = s.Load();
        Assert.Equal(["sess-3", "sess-5", "sess-4", "sess-2", "sess-1"], rows.Select(r => r.Id).ToArray());
        var byId = rows.ToDictionary(r => r.Id);
        Assert.Equal((Group.Background, 2, "Download is 25% done."), (byId["sess-5"].Group, byId["sess-5"].BackgroundJobs, byId["sess-5"].Detail));
        Assert.Equal((Group.NeedsYou, 1), (byId["sess-4"].Group, byId["sess-4"].BackgroundJobs));
        Assert.Equal(0, byId["sess-3"].BackgroundJobs);
    }

    [Fact]
    public void MissingSessionsFolderIsEmpty()
    {
        var rows = new SessionReader { ConfigDir = Path.Combine(Path.GetTempPath(), "nothing-" + Guid.NewGuid()) }.Load();
        Assert.Empty(rows);
    }

    [Theory]
    [InlineData("Done.\n\nShould I push?", "Should I push?")]
    [InlineData("**Go ahead with A?**", "Go ahead with A?")]
    [InlineData("Want the `fast` path?\n\n", "Want the fast path?")]
    [InlineData("The next step is the check. It takes a minute. Should I run it now, or hold off?", "Should I run it now, or hold off?")]
    [InlineData("Two options: keep it, or drop it?", "Two options: keep it, or drop it?")]
    [InlineData("Version 2.1 is out. Upgrade?", "Upgrade?")]
    [InlineData("Is it ok? Yes, it is.", null)]
    [InlineData("All set.", null)]
    [InlineData("", null)]
    public void QuestionLine(string input, string? expected) => Assert.Equal(expected, Core.Transcript.QuestionLine(input));

    [Fact]
    public void ProjectDirNameAndShortId()
    {
        Assert.Equal("C--Users-x-a-b", Core.Transcript.ProjectDirName(@"C:\Users\x\a_b"));
        Assert.Equal("9f8e7d6c", new SessionRow { Id = "local_x", SessionId = "9f8e7d6c-1111" }.ShortId);
    }
}
