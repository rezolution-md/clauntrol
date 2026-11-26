using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clauntrol.Core;

/// <summary>Why the limits couldn't be read. Carries no text from the login, so a token can't leak.</summary>
public enum Problem { None, NoLogin, LoginExpired, Offline, RateLimited, RenewalFailed, ServiceError, Unreadable }

public sealed class UsageException(Problem kind, int code = 0) : Exception($"{kind} {code}")
{
    public Problem Kind { get; } = kind;
    public int Code { get; } = code;
}

/// <summary>Holds the whole Claude Code credentials file.</summary>
public interface ICredentialStore
{
    byte[] Read();
    void Write(byte[] data);
}

/// <summary>Sends one request; throws only when no reply came.</summary>
public interface IHttp
{
    Task<(string Body, int Status)> SendAsync(HttpRequestMessage request, CancellationToken ct);
}

public sealed class RealHttp : IHttp
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };

    public async Task<(string Body, int Status)> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
        return (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), (int)response.StatusCode);
    }
}

/// <summary>Claude Code's credentials file, %USERPROFILE%\.claude\.credentials.json on Windows.</summary>
public sealed class FileCredentialStore(string path) : ICredentialStore
{
    public string Path { get; } = path;
    public byte[] Read() => File.ReadAllBytes(Path);

    public void Write(byte[] data)
    {
        AtomicFile.Write(Path, data);
        if (!File.ReadAllBytes(Path).AsSpan().SequenceEqual(data))
            throw new IOException("credentials file did not read back as written");
    }
}

/// <summary>Fetches the limits with the stored login, renewing it only when allowed.</summary>
public sealed class UsageClient
{
    public const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";
    public const string TokenUrl = "https://platform.claude.com/v1/oauth/token";
    public const string ClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromSeconds(60);

    public required ICredentialStore Store { get; init; }
    public required IHttp Http { get; init; }
    public bool AllowRenewal { get; init; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>
    /// A renewed login the store has not accepted yet. The login it replaced is no longer
    /// valid, so it is used instead and saved again on every fetch until a save succeeds.
    /// </summary>
    public byte[]? Pending { get; set; }

    public async Task<UsageSnapshot> FetchAsync(CancellationToken ct = default)
    {
        byte[] item;
        if (Pending is not null)
        {
            item = Pending;
            try { Store.Write(item); Pending = null; } catch { }
        }
        else
        {
            try { item = Store.Read(); } catch { throw new UsageException(Problem.NoLogin); }
        }
        var login = Login.Parse(item);
        var renewed = false;
        if (login.ExpiresAt - Now() <= ExpiryMargin)
        {
            (item, login) = await RenewAsync(item, login, ct).ConfigureAwait(false);
            renewed = true;
        }
        var (body, status) = await GetUsageAsync(login, ct).ConfigureAwait(false);
        if (status == 401 && !renewed)
        {
            (_, login) = await RenewAsync(item, login, ct).ConfigureAwait(false);
            (body, status) = await GetUsageAsync(login, ct).ConfigureAwait(false);
        }
        if (status == 429) throw new UsageException(Problem.RateLimited, 429);
        if (status == 401 && !AllowRenewal) throw new UsageException(Problem.LoginExpired, 401);
        if (status != 200) throw new UsageException(Problem.ServiceError, status);
        try { return UsageParser.Parse(body, Now()); }
        catch (FormatException) { throw new UsageException(Problem.Unreadable); }
    }

    private async Task<(string, int)> GetUsageAsync(Login login, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, UsageUrl);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + login.AccessToken);
        req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        try { return await Http.SendAsync(req, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw new UsageException(Problem.Offline); }
    }

    private async Task<(byte[], Login)> RenewAsync(byte[] item, Login login, CancellationToken ct)
    {
        // `claude` may have renewed in the meantime; this check is read-only, so it always runs.
        if (Pending is null)
        {
            try
            {
                var fresh = Store.Read();
                var other = Login.Parse(fresh);
                if (other.AccessToken != login.AccessToken && other.ExpiresAt - Now() > ExpiryMargin) return (fresh, other);
            }
            catch { }
        }
        if (!AllowRenewal) throw new UsageException(Problem.LoginExpired);
        if (string.IsNullOrEmpty(login.RefreshToken)) throw new UsageException(Problem.NoLogin);

        var payload = new JsonObject
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = login.RefreshToken,
            ["client_id"] = ClientId,
        };
        if (login.Scopes.Count > 0) payload["scope"] = string.Join(" ", login.Scopes);
        using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        string body; int status;
        try { (body, status) = await Http.SendAsync(req, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw new UsageException(Problem.Offline); }

        string? access = null, refresh = null;
        double expiresIn = 0;
        if (status == 200)
        {
            try
            {
                var reply = JsonNode.Parse(body)!.AsObject();
                access = (string?)reply["access_token"];
                refresh = (string?)reply["refresh_token"];
                expiresIn = reply["expires_in"]?.GetValue<double>() ?? 0;
            }
            catch { access = null; }
        }
        if (string.IsNullOrEmpty(access)) throw new UsageException(Problem.RenewalFailed, status);
        var updated = login with
        {
            AccessToken = access,
            RefreshToken = string.IsNullOrEmpty(refresh) ? login.RefreshToken : refresh,
            ExpiresAt = Now().AddSeconds(expiresIn > 0 ? expiresIn : 3600),
        };
        var newItem = updated.MergeInto(item);
        try { Store.Write(newItem); } catch { Pending = newItem; }
        return (newItem, updated);
    }

    internal sealed record Login(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, IReadOnlyList<string> Scopes)
    {
        public static Login Parse(byte[] item)
        {
            try
            {
                var o = JsonNode.Parse(item)!["claudeAiOauth"]!.AsObject();
                var access = (string?)o["accessToken"];
                if (string.IsNullOrEmpty(access)) throw new UsageException(Problem.NoLogin);
                var scopes = o["scopes"] is JsonArray a ? a.Select(s => (string?)s ?? "").Where(s => s.Length > 0).ToList() : [];
                var ms = o["expiresAt"]?.GetValue<double>() ?? 0;
                return new Login(access, (string?)o["refreshToken"] ?? "", DateTimeOffset.FromUnixTimeMilliseconds((long)ms), scopes);
            }
            catch (UsageException) { throw; }
            catch { throw new UsageException(Problem.NoLogin); }
        }

        /// <summary>The stored item with only the three login fields replaced.</summary>
        public byte[] MergeInto(byte[] item)
        {
            var root = JsonNode.Parse(item)!.AsObject();
            var o = root["claudeAiOauth"]!.AsObject();
            o["accessToken"] = AccessToken;
            o["refreshToken"] = RefreshToken;
            o["expiresAt"] = ExpiresAt.ToUnixTimeMilliseconds();
            return Encoding.UTF8.GetBytes(root.ToJsonString());
        }
    }
}
