using System.Text;
using System.Text.Json.Nodes;
using Clauntrol.Core;

namespace Clauntrol.Core.Tests;

public class UsageTests
{
    public static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Theory]
    [InlineData(null, "")]
    [InlineData(-5, "now")]
    [InlineData(59, "1m")]
    [InlineData(27 * 60, "27m")]
    [InlineData(87 * 60, "1h 27m")]
    [InlineData(62 * 3600, "2d 14h")]
    public void ResetText(int? seconds, string expected) =>
        Assert.Equal(expected, Format.ResetText(seconds is null ? null : T0.AddSeconds(seconds.Value), T0));

    [Fact]
    public void LevelsAndTitle()
    {
        Assert.Equal([Level.Normal, Level.Warn, Level.Warn, Level.Critical],
            new[] { 79.9, 80, 94.9, 95 }.Select(UsageParser.LevelFor).ToArray());
        var usage = new UsageSnapshot([new LimitWindow("five_hour", "5-hour", 63.6, null)], null, T0);
        var rows = new[]
        {
            new SessionRow { Id = "1", Group = Group.Working },
            new SessionRow { Id = "2", Group = Group.NeedsYou, BackgroundJobs = 1 },
            new SessionRow { Id = "3", Group = Group.NeedsYou },
            new SessionRow { Id = "4", Group = Group.Snoozed },
        };
        Assert.Equal("64% ▶2 ?2", Format.Title(rows, usage));
        Assert.Equal("–", Format.Title([], null));
    }
}

public class SnoozeTests
{
    private static readonly DateTimeOffset T0 = UsageTests.T0;
    private static SessionRow Waiting(string id, string q) => new() { Id = id, Title = "T " + id, Group = Group.NeedsYou, Detail = q };

    [Fact]
    public void SnoozedLeavesNeedsYouAndGoesLast()
    {
        var (rows, kept) = Snoozing.Apply([Waiting("a", "Ship?"), Waiting("b", "Push?"), new SessionRow { Id = "c", Group = Group.Idle }],
            new Dictionary<string, Snooze> { ["a"] = new(T0.AddHours(2), "Ship?") }, T0);
        Assert.Equal(["b", "c", "a"], rows.Select(r => r.Id).ToArray());
        Assert.Equal((Group.Snoozed, T0.AddHours(2)), (rows[2].Group, rows[2].SnoozedUntil!.Value));
        Assert.Single(kept);
    }

    [Theory]
    [InlineData("time up")]
    [InlineData("new question")]
    [InlineData("not waiting")]
    public void SnoozeEnds(string why)
    {
        var snoozes = new Dictionary<string, Snooze> { ["a"] = new(T0.AddHours(1), "Ship?") };
        SessionRow row = why switch
        {
            "new question" => Waiting("a", "Also tag it?"),
            "not waiting" => new SessionRow { Id = "a", Group = Group.Working },
            _ => Waiting("a", "Ship?"),
        };
        var (rows, kept) = Snoozing.Apply([row], snoozes, why == "time up" ? T0.AddHours(1) : T0);
        Assert.NotEqual(Group.Snoozed, rows[0].Group);
        Assert.Empty(kept);
    }

    [Fact]
    public void ClosedSessionSnoozeKeptUntilExpiry_AndStoreRoundTrip()
    {
        var (_, kept) = Snoozing.Apply([], new Dictionary<string, Snooze> { ["gone"] = new(T0.AddHours(1), ""), ["old"] = new(T0.AddSeconds(-1), "") }, T0);
        Assert.Equal(["gone"], kept.Keys.ToArray());

        var store = new SnoozeStore(Path.Combine(Path.GetTempPath(), "clauntrol-" + Guid.NewGuid().ToString("N"), "snoozes.json"));
        var a = Waiting("a", "Ship?");
        store.SnoozeRow(a, 6, T0);
        var applied = store.Apply([a], T0.AddHours(1));
        Assert.Equal((Group.Snoozed, T0.AddHours(6)), (applied[0].Group, applied[0].SnoozedUntil!.Value));
        store.Wake("a");
        Assert.Equal(Group.NeedsYou, store.Apply([a], T0)[0].Group);
        store.SnoozeRow(a, 2, T0);
        store.Apply([Waiting("a", "Different?")], T0);
        Assert.Empty(store.Load());
    }
}
