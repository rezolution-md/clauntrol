using System.Text.Json.Nodes;
using Clauntrol.Core;

namespace Clauntrol.Core.Tests;

public class StatusLineTests
{
    private static readonly DateTimeOffset T0 = UsageTests.T0;

    private const string Input = """
        {"session_id":"s","rate_limits":{"five_hour":{"used_percentage":39,"resets_at":1800003600},
         "seven_day":{"used_percentage":60.5,"resets_at":1800300000}}}
        """;

    private static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "sl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void RecordsAndReads()
    {
        var file = Path.Combine(TempDir(), "c", "limits.json");
        Assert.True(StatusLineLimits.Record(Input, T0, file));
        var s = StatusLineLimits.Read(file, T0)!;
        Assert.Equal(["5-hour", "Weekly"], s.Windows.Select(w => w.Label).ToArray());
        Assert.Equal([39, 60.5], s.Windows.Select(w => w.Percent).ToArray());
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_800_003_600), s.Windows[0].ResetsAt);
        Assert.Equal((T0, "five_hour"), (s.FetchedAt, s.Headline!.Id));
    }

    [Fact]
    public void InputWithoutLimitsKeepsSaved_AndPastWindowsDrop()
    {
        var file = Path.Combine(TempDir(), "limits.json");
        StatusLineLimits.Record(Input, T0, file);
        Assert.False(StatusLineLimits.Record("""{"session_id":"s"}""", T0, file));
        Assert.False(StatusLineLimits.Record("nope", T0, file));
        Assert.Equal(2, StatusLineLimits.Read(file, T0)!.Windows.Count);
        Assert.Equal(["seven_day"], StatusLineLimits.Read(file, DateTimeOffset.FromUnixTimeSeconds(1_800_003_600))!.Windows.Select(w => w.Id).ToArray());
        Assert.Null(StatusLineLimits.Read(file, DateTimeOffset.FromUnixTimeSeconds(1_900_000_000)));
        Assert.Null(StatusLineLimits.Read(file + ".missing", T0));
    }

    [Fact]
    public void ConnectKeepsOtherSettingsAndPreviousStatusLine()
    {
        var dir = TempDir();
        var s = new ClaudeSettings(Path.Combine(dir, "settings.json"), Path.Combine(dir, "c", "prev.json"));
        File.WriteAllText(s.SettingsFile, """{"model":"opus","statusLine":{"type":"command","command":"~/bin/line.sh","padding":1},"hooks":{"x":[1]}}""");
        Assert.False(s.IsConnected());
        s.Connect("C:/Users/x/AppData/Local/Clauntrol/Clauntrol.exe --statusline");
        var m = JsonNode.Parse(File.ReadAllText(s.SettingsFile))!;
        Assert.Equal("C:/Users/x/AppData/Local/Clauntrol/Clauntrol.exe --statusline", (string?)m["statusLine"]!["command"]);
        Assert.Equal(1, (int)m["statusLine"]!["padding"]!);
        Assert.Equal("opus", (string?)m["model"]);
        Assert.NotNull(m["hooks"]);
        Assert.True(s.IsConnected());
        Assert.Equal("~/bin/line.sh", s.PreviousCommand());
        Assert.True(File.Exists(s.SettingsFile + ".before-clauntrol"));
        s.Connect("C:/x/Clauntrol.exe --statusline");
        Assert.Equal("~/bin/line.sh", s.PreviousCommand());
        s.Disconnect();
        Assert.Equal("~/bin/line.sh", (string?)JsonNode.Parse(File.ReadAllText(s.SettingsFile))!["statusLine"]!["command"]);
        Assert.False(s.IsConnected());
        Assert.Null(s.PreviousCommand());
    }

    [Fact]
    public void ConnectWithoutSettings_AndBrokenSettingsUntouched()
    {
        var dir = TempDir();
        var s = new ClaudeSettings(Path.Combine(dir, "settings.json"), Path.Combine(dir, "prev.json"));
        s.Connect("C:/x/Clauntrol.exe --statusline");
        Assert.True(s.IsConnected());
        s.Disconnect();
        Assert.Null(JsonNode.Parse(File.ReadAllText(s.SettingsFile))!["statusLine"]);
        File.WriteAllText(s.SettingsFile, "{ broken");
        Assert.Throws<InvalidDataException>(() => s.Connect("C:/x/Clauntrol.exe --statusline"));
        Assert.Equal("{ broken", File.ReadAllText(s.SettingsFile));
    }

    [Fact]
    public void RecognisesItsOwnEntryInShortPathForm()
    {
        var dir = TempDir();
        var s = new ClaudeSettings(Path.Combine(dir, "settings.json"), Path.Combine(dir, "prev.json"));
        s.Connect("C:/PROGRA~1/CLAUNT~1/CLAUNT~1.EXE --statusline --clauntrol");
        Assert.True(s.IsConnected());
        Assert.False(ClaudeSettings.IsOurs("C:/PROGRA~1/OTHER~1/OTHER.EXE --statusline"));
    }
}
