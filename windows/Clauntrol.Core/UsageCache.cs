using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clauntrol.Core;

public enum Outcome { Success, RateLimited, Failed }

/// <summary>
/// Decides when limits may be fetched: a minimum gap between automatic fetches, back-off after
/// "too many requests", and a short gap for manual refreshes, which skip the back-off.
/// </summary>
public sealed class Pacer
{
    public static readonly TimeSpan MinGap = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan ManualGap = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(300);
    public static readonly TimeSpan BaseBackoff = TimeSpan.FromSeconds(300);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(1800);

    public DateTimeOffset? LastAttempt { get; set; }
    public DateTimeOffset? HeldUntil { get; set; }
    public TimeSpan Backoff { get; set; }

    public bool Begin(DateTimeOffset now, bool manual)
    {
        if (LastAttempt is { } last && now - last < (manual ? ManualGap : MinGap)) return false;
        if (!manual && HeldUntil is { } held && now < held) return false;
        LastAttempt = now;
        return true;
    }

    public void Finish(Outcome outcome, DateTimeOffset now)
    {
        switch (outcome)
        {
            case Outcome.Success:
                Backoff = TimeSpan.Zero;
                HeldUntil = null;
                break;
            case Outcome.RateLimited:
                Backoff = Backoff == TimeSpan.Zero ? BaseBackoff : Backoff * 2 > MaxBackoff ? MaxBackoff : Backoff * 2;
                HeldUntil = now + Backoff;
                break;
        }
    }
}

/// <summary>What every copy of Clauntrol shares: last numbers, pace, and the last problem.</summary>
public sealed class UsageState
{
    public UsageSnapshot? Snapshot { get; set; }
    public Pacer Pacer { get; set; } = new();
    public Problem Problem { get; set; }
    public string ProblemText { get; set; } = "";
    public bool SaveWarning { get; set; }
}

public static class UsageCache
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static UsageState Load(string dir)
    {
        try { return JsonSerializer.Deserialize<UsageState>(File.ReadAllText(Path.Combine(dir, "usage.json")), Json) ?? new(); }
        catch { return new(); }
    }

    /// <summary>
    /// Fetches the limits if the shared pace allows, and returns the shared state. It runs
    /// under an exclusive lock file, so however many callers ask at once, at most one request
    /// and one login renewal happen.
    /// </summary>
    public static async Task<UsageState> RefreshAsync(string dir, UsageClient client, bool manual, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dir);
        using var lockFile = await AcquireLockAsync(Path.Combine(dir, "lock"), ct).ConfigureAwait(false);
        var state = Load(dir);
        if (!state.Pacer.Begin(client.Now(), manual)) return state;

        var pendingPath = Path.Combine(dir, "pending-login.json");
        if (File.Exists(pendingPath)) client.Pending = File.ReadAllBytes(pendingPath);
        try
        {
            state.Snapshot = await client.FetchAsync(ct).ConfigureAwait(false);
            state.Problem = Problem.None;
            state.ProblemText = "";
            state.Pacer.Finish(Outcome.Success, client.Now());
        }
        catch (UsageException e)
        {
            state.Problem = e.Kind;
            state.Pacer.Finish(e.Kind == Problem.RateLimited ? Outcome.RateLimited : Outcome.Failed, client.Now());
            state.ProblemText = Describe(e, state, client.Now());
        }
        if (client.Pending is not null) AtomicFile.Write(pendingPath, client.Pending);
        else File.Delete(pendingPath);
        state.SaveWarning = client.Pending is not null;
        AtomicFile.Write(Path.Combine(dir, "usage.json"), JsonSerializer.SerializeToUtf8Bytes(state, Json));
        return state;
    }

    private static async Task<FileStream> AcquireLockAsync(string path, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 600) { await Task.Delay(50, ct).ConfigureAwait(false); }
        }
    }

    public static string Describe(UsageException e, UsageState state, DateTimeOffset now) => e.Kind switch
    {
        Problem.NoLogin => "No Claude Code login found. Run claude and log in.",
        Problem.LoginExpired => "Your Claude Code login has expired. Run claude to renew it, or turn on \"Renew login automatically\" in the … menu.",
        Problem.Offline => "Offline. Will try again.",
        Problem.RateLimited =>
            "Anthropic is limiting how often usage can be checked." +
            (state.Snapshot is null ? "" : " Showing the last known numbers.") +
            $" Trying again in {Math.Max(1, (int)Math.Ceiling(((state.Pacer.HeldUntil ?? now) - now).TotalMinutes))} min.",
        Problem.RenewalFailed => $"Couldn't renew the login ({e.Code}). Run claude to log in again.",
        Problem.ServiceError => $"Anthropic returned an error ({e.Code}). Will try again.",
        _ => "Couldn't read the usage reply.",
    };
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
