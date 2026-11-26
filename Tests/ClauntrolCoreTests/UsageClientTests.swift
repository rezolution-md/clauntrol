import Foundation
import Testing
@testable import ClauntrolCore

final class FakeStore: CredentialStore, @unchecked Sendable {
    var item: Data?
    var failWrites = false
    var reads = 0, writes = 0
    /// Items handed out by successive reads before falling back to `item`.
    var queued: [Data] = []
    init(_ item: Data?) { self.item = item }
    func read() throws -> Data {
        reads += 1
        if !queued.isEmpty { return queued.removeFirst() }
        guard let item else { throw UsageError.noLogin }
        return item
    }
    func write(_ data: Data) throws {
        writes += 1
        if failWrites { throw UsageError.noLogin }
        item = data
    }
}

final class FakeHTTP: HTTP, @unchecked Sendable {
    var usageStatus: [String: Int] = [:]          // access token -> status
    var tokenStatus = 200
    var tokenCalls = 0, usageCalls = 0
    var lastTokenBody: [String: Any] = [:]
    var offline = false
    var counter = 0
    func send(_ request: URLRequest) async throws -> (Data, Int) {
        if offline { throw URLError(.notConnectedToInternet) }
        if request.url == UsageClient.tokenURL {
            tokenCalls += 1
            lastTokenBody = (try? JSONSerialization.jsonObject(with: request.httpBody ?? Data())) as? [String: Any] ?? [:]
            guard tokenStatus == 200 else { return (Data(#"{"error":"invalid_grant"}"#.utf8), tokenStatus) }
            counter += 1
            return (Data(#"{"access_token":"new-access-\#(counter)","refresh_token":"new-refresh-\#(counter)","expires_in":28800}"#.utf8), 200)
        }
        usageCalls += 1
        let token = request.value(forHTTPHeaderField: "Authorization")?.replacingOccurrences(of: "Bearer ", with: "") ?? ""
        let status = usageStatus[token] ?? 200
        return (Data(#"{"five_hour":{"utilization":70}}"#.utf8), status)
    }
}

func item(access: String, refresh: String = "old-refresh", expiresIn: TimeInterval) -> Data {
    let ms = Int64((t0.timeIntervalSince1970 + expiresIn) * 1000)
    return Data("""
    {"mcpOAuth":{"server|abc":{"accessToken":"mcp-secret","n":7}},
     "claudeAiOauth":{"accessToken":"\(access)","refreshToken":"\(refresh)","expiresAt":\(ms),
                      "scopes":["user:inference","user:profile"],"subscriptionType":"max","rateLimitTier":"tier_x"}}
    """.utf8)
}

func object(_ data: Data?) -> [String: Any] {
    (try? JSONSerialization.jsonObject(with: data ?? Data())) as? [String: Any] ?? [:]
}

func client(_ store: FakeStore, _ http: FakeHTTP, allowRenewal: Bool = true) -> UsageClient {
    UsageClient(store: store, http: http, allowRenewal: allowRenewal, now: { t0 })
}

@Test func usesStoredLoginWhenFresh() async throws {
    let store = FakeStore(item(access: "good", expiresIn: 3600)), http = FakeHTTP()
    let snap = try await client(store, http).fetch()
    #expect(snap.headline?.percent == 70)
    #expect(http.tokenCalls == 0)
    #expect(store.writes == 0)
}

@Test func renewsWhenExpiredAndSavesWithoutTouchingOtherKeys() async throws {
    let store = FakeStore(item(access: "stale", expiresIn: -1800)), http = FakeHTTP()
    let c = client(store, http)
    _ = try await c.fetch()
    #expect(http.tokenCalls == 1)
    #expect(http.lastTokenBody["grant_type"] as? String == "refresh_token")
    #expect(http.lastTokenBody["refresh_token"] as? String == "old-refresh")
    #expect(http.lastTokenBody["client_id"] as? String == "9d1c250a-e61b-44d9-88ed-5944d1962f5e")
    #expect(http.lastTokenBody["scope"] as? String == "user:inference user:profile")

    let saved = object(store.item), oauth = saved["claudeAiOauth"] as? [String: Any] ?? [:]
    #expect(oauth["accessToken"] as? String == "new-access-1")
    #expect(oauth["refreshToken"] as? String == "new-refresh-1")
    #expect((oauth["expiresAt"] as? NSNumber)?.int64Value == Int64((t0.timeIntervalSince1970 + 28800) * 1000))
    #expect(oauth["subscriptionType"] as? String == "max")
    #expect(oauth["rateLimitTier"] as? String == "tier_x")
    #expect(oauth["scopes"] as? [String] == ["user:inference", "user:profile"])
    #expect(NSDictionary(dictionary: saved["mcpOAuth"] as? [String: Any] ?? [:])
        == NSDictionary(dictionary: object(item(access: "x", expiresIn: 0))["mcpOAuth"] as? [String: Any] ?? [:]))
    #expect(await c.saveWarning == false)

    _ = try await c.fetch()                      // now fresh: no second renewal
    #expect(http.tokenCalls == 1)
}

@Test func expiryMarginCountsAsExpired() async throws {
    let store = FakeStore(item(access: "almost", expiresIn: 30)), http = FakeHTTP()
    _ = try await client(store, http).fetch()
    #expect(http.tokenCalls == 1)
}

@Test func rereadSkipsRenewalIfSomeoneElseRenewed() async throws {
    let store = FakeStore(item(access: "theirs", expiresIn: 3600)), http = FakeHTTP()
    store.queued = [item(access: "revoked", expiresIn: 3600)]
    http.usageStatus = ["revoked": 401]
    _ = try await client(store, http).fetch()
    #expect(http.tokenCalls == 0)
    #expect(http.usageCalls == 2)
    #expect(store.writes == 0)
}

@Test func single401RenewsAndRetriesOnce() async throws {
    let store = FakeStore(item(access: "revoked", expiresIn: 3600)), http = FakeHTTP()
    http.usageStatus = ["revoked": 401]
    _ = try await client(store, http).fetch()
    #expect(http.tokenCalls == 1)
    #expect(http.usageCalls == 2)
}

@Test func persistent401DoesNotLoop() async {
    let store = FakeStore(item(access: "revoked", expiresIn: 3600)), http = FakeHTTP()
    http.usageStatus = ["revoked": 401, "new-access-1": 401]
    await #expect(throws: UsageError.http(401)) { try await client(store, http).fetch() }
    #expect(http.tokenCalls == 1)
    #expect(http.usageCalls == 2)
}

@Test func saveFailureStillReturnsSnapshotAndDoesNotRenewTwice() async throws {
    let store = FakeStore(item(access: "stale", expiresIn: -10)), http = FakeHTTP()
    store.failWrites = true
    let c = client(store, http)
    #expect(try await c.fetch().headline?.percent == 70)
    #expect(await c.saveWarning)
    _ = try await c.fetch()                      // Keychain still holds the dead login
    #expect(http.tokenCalls == 1)
    #expect(await c.saveWarning)

    store.failWrites = false
    _ = try await c.fetch()                      // the save is retried, not the renewal
    #expect(http.tokenCalls == 1)
    #expect(await c.saveWarning == false)
    #expect((object(store.item)["claudeAiOauth"] as? [String: Any])?["refreshToken"] as? String == "new-refresh-1")
}

@Test func renewalRejectedThrowsAndLeavesKeychainAlone() async {
    let store = FakeStore(item(access: "stale", expiresIn: -10)), http = FakeHTTP()
    http.tokenStatus = 400
    await #expect(throws: UsageError.renewalFailed(400)) { try await client(store, http).fetch() }
    #expect(store.writes == 0)
}

@Test func missingItemThrowsNoLogin() async {
    await #expect(throws: UsageError.noLogin) { try await client(FakeStore(nil), FakeHTTP()).fetch() }
    await #expect(throws: UsageError.noLogin) {
        try await client(FakeStore(Data(#"{"mcpOAuth":{}}"#.utf8)), FakeHTTP()).fetch()
    }
}

@Test func offlineIsReported() async {
    let http = FakeHTTP(); http.offline = true
    await #expect(throws: UsageError.offline) {
        try await client(FakeStore(item(access: "good", expiresIn: 3600)), http).fetch()
    }
}

@Test func concurrentFetchesShareOneRenewal() async throws {
    let store = FakeStore(item(access: "stale", expiresIn: -10)), http = FakeHTTP()
    let c = client(store, http)
    async let a = c.fetch(); async let b = c.fetch()
    _ = try await (a, b)
    #expect(http.tokenCalls == 1)
}

@Test func errorsNeverContainTokens() async {
    let store = FakeStore(item(access: "SECRET-ACCESS", refresh: "SECRET-REFRESH", expiresIn: -10)), http = FakeHTTP()
    http.tokenStatus = 401
    do { _ = try await client(store, http).fetch(); Issue.record("expected failure") } catch {
        let text = "\(error) \(String(reflecting: error)) \(error.localizedDescription)"
        #expect(!text.contains("SECRET"))
    }
}

@Test func renewalIsOffByDefault() async {
    let store = FakeStore(item(access: "stale", expiresIn: -10)), http = FakeHTTP()
    let c = UsageClient(store: store, http: http, now: { t0 })
    await #expect(throws: UsageError.loginExpired) { try await c.fetch() }
    #expect(http.tokenCalls == 0)
    #expect(http.usageCalls == 0)
    #expect(store.writes == 0)
}

@Test func withoutRenewalA401ReportsExpiredAndWritesNothing() async {
    let store = FakeStore(item(access: "revoked", expiresIn: 3600)), http = FakeHTTP()
    http.usageStatus = ["revoked": 401]
    await #expect(throws: UsageError.loginExpired) { try await client(store, http, allowRenewal: false).fetch() }
    #expect(http.tokenCalls == 0)
    #expect(store.writes == 0)
}

@Test func withoutRenewalALoginRenewedByClaudeIsStillPickedUp() async throws {
    let store = FakeStore(item(access: "theirs", expiresIn: 3600)), http = FakeHTTP()
    store.queued = [item(access: "stale", expiresIn: -10)]
    _ = try await client(store, http, allowRenewal: false).fetch()
    #expect(http.tokenCalls == 0)
    #expect(store.writes == 0)
}

@Test func renewalCanBeSwitchedOnLater() async throws {
    let store = FakeStore(item(access: "stale", expiresIn: -10)), http = FakeHTTP()
    let c = UsageClient(store: store, http: http, now: { t0 })
    await c.setAllowRenewal(true)
    _ = try await c.fetch()
    #expect(http.tokenCalls == 1)
}
