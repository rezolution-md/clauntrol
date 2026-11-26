using System.Text;
using System.Text.Json.Nodes;
using Clauntrol.Core;

namespace Clauntrol.Core.Tests;

public class UsageTests
{
    public static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static string[] Labels(UsageSnapshot s) => s.Windows.Select(w => w.Label).ToArray();

    [Fact]
    public void ParsesKnownWindowsInOrder()
    {
        var s = UsageParser.Parse("""{"seven_day_opus":{"utilization":20},"seven_day":{"utilization":52.5},"five_hour":{"utilization":70,"resets_at":"2027-01-15T09:27:00+00:00"}}""", T0);
        Assert.Equal(["5-hour", "Weekly", "Weekly · Opus"], Labels(s));
        Assert.Equal("five_hour", s.Headline!.Id);
        Assert.Null(s.Extra);
    }

    [Fact]
    public void IgnoresNullsBooleansAndForeignValues()
    {
        var s = UsageParser.Parse("""{"five_hour":{"utilization":1,"resets_at":null},"seven_day_opus":null,"flag":true,"odd":{"utilization":true}}""", T0);
        Assert.Single(s.Windows);
        Assert.Null(s.Windows[0].ResetsAt);
    }

    [Fact]
    public void LimitsListWinsAndCarriesPerModelLimit()
    {
        var s = UsageParser.Parse("""
            {"five_hour":{"utilization":78.0},"limits":[
              {"kind":"session","percent":78,"resets_at":"2027-01-15T09:27:00.455739+00:00","scope":null},
              {"kind":"weekly_all","percent":53,"scope":null},
              {"kind":"weekly_scoped","percent":22,"scope":{"model":{"id":null,"display_name":"Fable"},"surface":null}},
              {"kind":"monthly_pool","percent":4,"scope":null},{"kind":"broken"}]}
            """, T0);
        Assert.Equal(["5-hour", "Weekly", "Weekly · Fable", "Monthly Pool"], Labels(s));
        Assert.Equal(new DateTimeOffset(2027, 1, 15, 9, 27, 0, TimeSpan.Zero), s.Windows[0].ResetsAt!.Value.AddTicks(-(s.Windows[0].ResetsAt!.Value.Ticks % TimeSpan.TicksPerSecond)));
        Assert.Equal(22, s.Windows[2].Percent);
    }

    [Fact]
    public void ExtraUsageOnlyWhenEnabled_AndGarbageThrows()
    {
        Assert.Null(UsageParser.Parse("""{"five_hour":{"utilization":1},"extra_usage":{"is_enabled":false,"utilization":40}}""", T0).Extra);
        Assert.Equal(40, UsageParser.Parse("""{"five_hour":{"utilization":1},"extra_usage":{"is_enabled":true,"utilization":40}}""", T0).Extra!.Percent);
        Assert.Throws<FormatException>(() => UsageParser.Parse("<html>", T0));
        Assert.Throws<FormatException>(() => UsageParser.Parse("""{"error":"nope"}""", T0));
    }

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

    [Fact]
    public void Pacer()
    {
        var p = new Pacer();
        Assert.True(p.Begin(T0, false));
        Assert.False(p.Begin(T0.AddSeconds(59), false));
        Assert.True(p.Begin(T0.AddSeconds(60), false));
        p = new Pacer();
        p.Begin(T0, false);
        p.Finish(Outcome.RateLimited, T0);
        Assert.Equal(T0.AddSeconds(300), p.HeldUntil);
        Assert.False(p.Begin(T0.AddSeconds(299), false));
        Assert.False(p.Begin(T0.AddSeconds(5), true));
        Assert.True(p.Begin(T0.AddSeconds(10), true));
        p.Finish(Outcome.RateLimited, T0);
        Assert.Equal(T0.AddSeconds(600), p.HeldUntil);
        for (var i = 0; i < 5; i++) p.Finish(Outcome.RateLimited, T0);
        Assert.Equal(T0.AddSeconds(1800), p.HeldUntil);
        p.Finish(Outcome.Success, T0);
        Assert.Null(p.HeldUntil);
    }
}

public sealed class FakeStore : ICredentialStore
{
    private readonly Lock gate = new();
    public byte[]? Item;
    public Queue<byte[]> Queued = new();
    public bool FailWrites;
    public int Writes;

    public byte[] Read()
    {
        lock (gate)
        {
            if (Queued.Count > 0) return Queued.Dequeue();
            return Item ?? throw new FileNotFoundException();
        }
    }

    public void Write(byte[] data)
    {
        lock (gate)
        {
            Writes++;
            if (FailWrites) throw new IOException("disk full");
            Item = data;
        }
    }
}

public sealed class FakeHttp : IHttp
{
    private readonly Lock gate = new();
    public Dictionary<string, int> UsageStatus = new();
    public int TokenStatus = 200;
    public bool Offline;
    public int TokenCalls, UsageCalls, Counter;
    public JsonObject? LastToken;

    public async Task<(string Body, int Status)> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        lock (gate)
        {
            if (Offline) throw new HttpRequestException("no network");
            if (request.RequestUri!.ToString() == UsageClient.TokenUrl)
            {
                TokenCalls++;
                LastToken = JsonNode.Parse(body!)!.AsObject();
                if (TokenStatus != 200) return ("""{"error":"invalid_grant"}""", TokenStatus);
                Counter++;
                return ($$"""{"access_token":"new-access-{{Counter}}","refresh_token":"new-refresh-{{Counter}}","expires_in":28800}""", 200);
            }
            UsageCalls++;
            var token = request.Headers.GetValues("Authorization").Single()["Bearer ".Length..];
            Assert.Equal("oauth-2025-04-20", request.Headers.GetValues("anthropic-beta").Single());
            return ("""{"five_hour":{"utilization":70}}""", UsageStatus.GetValueOrDefault(token, 200));
        }
    }
}

public class UsageClientTests
{
    private static readonly DateTimeOffset T0 = UsageTests.T0;

    public static byte[] Item(string access, string refresh, TimeSpan expiresIn) => Encoding.UTF8.GetBytes($$$"""
        {"mcpOAuth":{"server|abc":{"accessToken":"mcp-secret","n":7}},
         "claudeAiOauth":{"accessToken":"{{{access}}}","refreshToken":"{{{refresh}}}","expiresAt":{{{(T0 + expiresIn).ToUnixTimeMilliseconds()}}},
          "scopes":["user:inference","user:profile"],"subscriptionType":"max","rateLimitTier":"tier_x"} }
        """);

    private static UsageClient Client(FakeStore s, FakeHttp h, bool renew) =>
        new() { Store = s, Http = h, AllowRenewal = renew, Now = () => T0 };

    [Fact]
    public async Task UsesStoredLoginWhenFresh()
    {
        var (s, h) = (new FakeStore { Item = Item("good", "r", TimeSpan.FromHours(1)) }, new FakeHttp());
        Assert.Equal(70, (await Client(s, h, true).FetchAsync()).Headline!.Percent);
        Assert.Equal((0, 0), (h.TokenCalls, s.Writes));
    }

    [Fact]
    public async Task RenewalOffByDefault()
    {
        var (s, h) = (new FakeStore { Item = Item("stale", "r", TimeSpan.FromMinutes(-1)) }, new FakeHttp());
        var e = await Assert.ThrowsAsync<UsageException>(() => new UsageClient { Store = s, Http = h, Now = () => T0 }.FetchAsync());
        Assert.Equal(Problem.LoginExpired, e.Kind);
        Assert.Equal((0, 0, 0), (h.TokenCalls, h.UsageCalls, s.Writes));
    }

    [Fact]
    public async Task RenewsAndKeepsOtherKeys()
    {
        var (s, h) = (new FakeStore { Item = Item("stale", "old-refresh", TimeSpan.FromMinutes(-30)) }, new FakeHttp());
        await Client(s, h, true).FetchAsync();
        Assert.Equal(1, h.TokenCalls);
        Assert.Equal(("refresh_token", "old-refresh", UsageClient.ClientId, "user:inference user:profile"),
            ((string?)h.LastToken!["grant_type"], (string?)h.LastToken["refresh_token"], (string?)h.LastToken["client_id"], (string?)h.LastToken["scope"]));
        var saved = JsonNode.Parse(s.Item!)!.AsObject();
        var o = saved["claudeAiOauth"]!;
        Assert.Equal(("new-access-1", "new-refresh-1", "max", "tier_x"),
            ((string?)o["accessToken"], (string?)o["refreshToken"], (string?)o["subscriptionType"], (string?)o["rateLimitTier"]));
        Assert.Equal((T0 + TimeSpan.FromHours(8)).ToUnixTimeMilliseconds(), o["expiresAt"]!.GetValue<long>());
        Assert.Equal("mcp-secret", (string?)saved["mcpOAuth"]!["server|abc"]!["accessToken"]);
    }

    [Fact]
    public async Task RereadSkipsRenewalIfClaudeRenewed()
    {
        var s = new FakeStore { Item = Item("theirs", "r", TimeSpan.FromHours(1)) };
        s.Queued.Enqueue(Item("stale", "r", TimeSpan.FromMinutes(-1)));
        var h = new FakeHttp();
        await Client(s, h, false).FetchAsync();
        Assert.Equal((0, 0), (h.TokenCalls, s.Writes));
    }

    [Fact]
    public async Task Single401RenewsOnce_Persistent401DoesNotLoop()
    {
        var (s, h) = (new FakeStore { Item = Item("revoked", "r", TimeSpan.FromHours(1)) }, new FakeHttp { UsageStatus = { ["revoked"] = 401 } });
        await Client(s, h, true).FetchAsync();
        Assert.Equal((1, 2), (h.TokenCalls, h.UsageCalls));
        (s, h) = (new FakeStore { Item = Item("revoked", "r", TimeSpan.FromHours(1)) }, new FakeHttp { UsageStatus = { ["revoked"] = 401, ["new-access-1"] = 401 } });
        var e = await Assert.ThrowsAsync<UsageException>(() => Client(s, h, true).FetchAsync());
        Assert.Equal((Problem.ServiceError, 401, 1, 2), (e.Kind, e.Code, h.TokenCalls, h.UsageCalls));
    }

    [Fact]
    public async Task SaveFailureKeepsPendingAndRetriesSaveNotRenewal()
    {
        var (s, h) = (new FakeStore { Item = Item("stale", "r", TimeSpan.FromMinutes(-1)), FailWrites = true }, new FakeHttp());
        var c = Client(s, h, true);
        await c.FetchAsync();
        Assert.NotNull(c.Pending);
        await c.FetchAsync();
        Assert.Equal(1, h.TokenCalls);
        s.FailWrites = false;
        await c.FetchAsync();
        Assert.Null(c.Pending);
        Assert.Equal(1, h.TokenCalls);
        Assert.Contains("new-refresh-1", Encoding.UTF8.GetString(s.Item!));
    }

    [Fact]
    public async Task ErrorsForRenewalRejected_MissingLogin_Offline_AndNoTokensInErrors()
    {
        var e = await Assert.ThrowsAsync<UsageException>(() =>
            Client(new FakeStore { Item = Item("SECRET-ACCESS", "SECRET-REFRESH", TimeSpan.FromMinutes(-1)) }, new FakeHttp { TokenStatus = 400 }, true).FetchAsync());
        Assert.Equal((Problem.RenewalFailed, 400), (e.Kind, e.Code));
        Assert.DoesNotContain("SECRET", e.ToString());
        foreach (var store in new[] { new FakeStore(), new FakeStore { Item = Encoding.UTF8.GetBytes("""{"mcpOAuth":{}}""") } })
            Assert.Equal(Problem.NoLogin, (await Assert.ThrowsAsync<UsageException>(() => Client(store, new FakeHttp(), true).FetchAsync())).Kind);
        Assert.Equal(Problem.Offline, (await Assert.ThrowsAsync<UsageException>(() =>
            Client(new FakeStore { Item = Item("good", "r", TimeSpan.FromHours(1)) }, new FakeHttp { Offline = true }, true).FetchAsync())).Kind);
    }

    [Fact]
    public async Task CacheSharesOneFetchAcrossCallers()
    {
        var dir = Path.Combine(Path.GetTempPath(), "clauntrol-cache-" + Guid.NewGuid().ToString("N"));
        var h = new FakeHttp();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            UsageCache.RefreshAsync(dir, Client(new FakeStore { Item = Item("good", "r", TimeSpan.FromHours(1)) }, h, false), false))));
        Assert.Equal(1, h.UsageCalls);
        Assert.Equal(70, UsageCache.Load(dir).Snapshot!.Headline!.Percent);
    }

    [Fact]
    public async Task CacheKeepsLastNumbersOnErrorAndBacksOff()
    {
        var dir = Path.Combine(Path.GetTempPath(), "clauntrol-cache-" + Guid.NewGuid().ToString("N"));
        var now = T0;
        var h = new FakeHttp();
        var c = new UsageClient { Store = new FakeStore { Item = Item("good", "r", TimeSpan.FromHours(100)) }, Http = h, Now = () => now };
        await UsageCache.RefreshAsync(dir, c, false);
        h.UsageStatus["good"] = 429;
        now += TimeSpan.FromMinutes(2);
        var st = await UsageCache.RefreshAsync(dir, c, false);
        Assert.NotNull(st.Snapshot);
        Assert.Equal(Problem.RateLimited, st.Problem);
        Assert.Contains("Trying again in 5 min", st.ProblemText);
        now += TimeSpan.FromMinutes(2);
        var calls = h.UsageCalls;
        await UsageCache.RefreshAsync(dir, c, false);
        Assert.Equal(calls, h.UsageCalls);
    }

    [Fact]
    public async Task CacheKeepsPendingLoginBetweenRuns()
    {
        var dir = Path.Combine(Path.GetTempPath(), "clauntrol-cache-" + Guid.NewGuid().ToString("N"));
        var now = T0;
        var s = new FakeStore { Item = Item("stale", "r", TimeSpan.FromMinutes(-1)), FailWrites = true };
        var h = new FakeHttp();
        UsageClient Fresh() => new() { Store = s, Http = h, AllowRenewal = true, Now = () => now };
        Assert.True((await UsageCache.RefreshAsync(dir, Fresh(), false)).SaveWarning);
        Assert.True(File.Exists(Path.Combine(dir, "pending-login.json")));
        s.FailWrites = false;
        now += TimeSpan.FromMinutes(2);
        Assert.False((await UsageCache.RefreshAsync(dir, Fresh(), false)).SaveWarning);
        Assert.Equal(1, h.TokenCalls);
        Assert.False(File.Exists(Path.Combine(dir, "pending-login.json")));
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
