using System.Text.Json;
using Clauntrol.Core;

namespace Clauntrol.Core.Tests;

public class EtaTests
{
    private static readonly DateTimeOffset T0 = UsageTests.T0;

    [Fact]
    public void RateFromReportedProgress()
    {
        // 250 of 1000 in 100 s → 300 s left.
        var e = Eta.Estimate(new EtaTask("Import", StartedAt: T0, Done: 250, Total: 1000), T0.AddSeconds(100), _ => true);
        Assert.Equal((EtaState.FinishesAt, T0.AddSeconds(400), 0.25), (e.State, e.FinishesAt!.Value, e.Fraction!.Value));
    }

    [Fact]
    public void WatchedOutputWins_AndCustomPatternKeepsTotal()
    {
        var e = Eta.Estimate(new EtaTask("x", StartedAt: T0, Done: 10, Total: 200, WatchFile: "/x"), T0.AddSeconds(60), _ => true,
            _ => "row 10/200\nrow 50/200\nrow 100/200");
        Assert.Equal((T0.AddSeconds(120), 0.5), (e.FinishesAt!.Value, e.Fraction!.Value));
        e = Eta.Estimate(new EtaTask("x", StartedAt: T0, Total: 1000, WatchFile: "/x", WatchPattern: @"imported (\d+)"), T0.AddSeconds(10), _ => true,
            _ => "imported 1,000\nimported 500");
        Assert.Equal(T0.AddSeconds(20), e.FinishesAt!.Value);
    }

    [Fact]
    public void Fallbacks()
    {
        var e = Eta.Estimate(new EtaTask("x", EtaAt: T0.AddSeconds(90)), T0, _ => true);
        Assert.Equal((T0.AddSeconds(90), (double?)null), (e.FinishesAt!.Value, e.Fraction));
        Assert.Equal(EtaState.Finished, Eta.Estimate(new EtaTask("x", EtaAt: T0, Pid: 42), T0, _ => false).State);
        Assert.Equal(EtaState.Unknown, Eta.Estimate(new EtaTask("x"), T0, _ => true).State);
    }

    [Theory]
    [InlineData(240, "~4 min")]
    [InlineData(80 * 60, "~1 h 20 min")]
    [InlineData(120 * 60, "~2 h")]
    [InlineData(20, "any moment")]
    [InlineData(-180, "overdue 3 min")]
    public void Describe(int seconds, string expected) =>
        Assert.Equal(expected, new EtaEstimate("x", EtaState.FinishesAt, T0.AddSeconds(seconds), null).Describe(T0));

    [Fact]
    public void ReadsFileAndDropsStaleUnwatchedTasks()
    {
        var dir = Path.Combine(Path.GetTempPath(), "eta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "s1.json"), JsonSerializer.Serialize(new
        {
            version = 1, updatedAt = T0.ToUnixTimeMilliseconds(),
            tasks = new object[]
            {
                new { label = "Build", etaAt = T0.AddMinutes(1).ToUnixTimeMilliseconds() },
                new { label = "Watched", watch = new { file = "/tmp/x.log" } },
                new { label = "" },
            },
        }));
        Assert.Equal(["Build", "Watched"], Eta.Tasks(dir, "s1", T0).Select(t => t.Label).ToArray());
        Assert.Equal(["Watched"], Eta.Tasks(dir, "s1", T0.AddHours(7)).Select(t => t.Label).ToArray());
        Assert.Empty(Eta.Tasks(dir, "missing", T0));
    }

    [Fact]
    public void SessionRowsCarryEstimates_AndSnoozingKeepsThem()
    {
        using var s = new Sandbox();
        s.Live(1, new() { ["status"] = "busy" });
        var etaDir = Path.Combine(s.Root, "eta");
        Directory.CreateDirectory(etaDir);
        File.WriteAllText(Path.Combine(etaDir, "sess-1.json"), JsonSerializer.Serialize(new
        {
            updatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            tasks = new[] { new { label = "Tests", etaAt = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds() } },
        }));
        var row = Assert.Single(new SessionReader { ConfigDir = s.Config, EtaDir = etaDir, IsAlive = _ => true }.Load());
        Assert.Equal(["Tests"], row.Etas.Select(e => e.Label).ToArray());
        var waiting = row with { Group = Group.NeedsYou };
        var (rows, _) = Snoozing.Apply([waiting], new Dictionary<string, Snooze> { [row.Id] = new(DateTimeOffset.UtcNow.AddHours(1), row.Detail) }, DateTimeOffset.UtcNow);
        Assert.Equal((Group.Snoozed, 1), (rows[0].Group, rows[0].Etas.Count));
    }
}
