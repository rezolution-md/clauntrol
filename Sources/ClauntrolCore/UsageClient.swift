import Foundation

public protocol CredentialStore: Sendable {
    func read() throws -> Data
    func write(_ data: Data) throws
}

public protocol HTTP: Sendable {
    /// Returns the body and status code. Throws only when no response arrived.
    func send(_ request: URLRequest) async throws -> (Data, Int)
}

/// Deliberately carries no strings, so a login can never leak through an error.
public enum UsageError: Error, Equatable {
    case noLogin, loginExpired, renewalFailed(Int), http(Int), offline, unreadable
}

public actor UsageClient {
    static let usageURL = URL(string: "https://api.anthropic.com/api/oauth/usage")!
    static let tokenURL = URL(string: "https://platform.claude.com/v1/oauth/token")!
    static let clientID = "9d1c250a-e61b-44d9-88ed-5944d1962f5e"
    static let expiryMargin: TimeInterval = 60

    private let store: CredentialStore
    private let http: HTTP
    private let now: @Sendable () -> Date
    /// A renewed login the Keychain has not accepted yet. It replaces the stored one,
    /// whose refresh token is no longer valid, until a save succeeds.
    private var unsavedItem: Data?
    private var inFlight: Task<UsageSnapshot, Error>?
    /// Whether an expired login may be renewed and written back to the Keychain.
    /// Off by default: renewing replaces the login the `claude` command uses.
    private var allowRenewal: Bool

    /// True while a renewed login could not be saved back to the Keychain.
    public var saveWarning: Bool { unsavedItem != nil }

    public init(store: CredentialStore, http: HTTP, allowRenewal: Bool = false,
                now: @escaping @Sendable () -> Date = { Date() }) {
        self.store = store
        self.http = http
        self.allowRenewal = allowRenewal
        self.now = now
    }

    public func setAllowRenewal(_ allowed: Bool) { allowRenewal = allowed }

    public func fetch() async throws -> UsageSnapshot {
        if let inFlight { return try await inFlight.value }
        let task = Task { try await self.fetchOnce() }
        inFlight = task
        defer { inFlight = nil }
        return try await task.value
    }

    private func fetchOnce() async throws -> UsageSnapshot {
        var item = try currentItem()
        var login = try Login(item: item)
        var renewed = false
        if login.expiresAt.timeIntervalSince(now()) <= Self.expiryMargin {
            (item, login) = try await renew(item: item, login: login)
            renewed = true
        }
        var (body, status) = try await getUsage(login)
        if status == 401 && !renewed {
            (item, login) = try await renew(item: item, login: login)
            (body, status) = try await getUsage(login)
        }
        guard status == 200 else { throw UsageError.http(status) }
        do { return try UsageParser.parse(body, now: now()) } catch { throw UsageError.unreadable }
    }

    private func currentItem() throws -> Data {
        if let pending = unsavedItem {
            if save(pending) { unsavedItem = nil }
            return pending
        }
        do { return try store.read() } catch { throw UsageError.noLogin }
    }

    private func getUsage(_ login: Login) async throws -> (Data, Int) {
        var request = URLRequest(url: Self.usageURL)
        request.setValue("Bearer \(login.accessToken)", forHTTPHeaderField: "Authorization")
        request.setValue("oauth-2025-04-20", forHTTPHeaderField: "anthropic-beta")
        do { return try await http.send(request) } catch { throw UsageError.offline }
    }

    private func renew(item: Data, login: Login) async throws -> (Data, Login) {
        // Another program (the command-line tool) may have renewed in the meantime.
        // This check is read-only, so it runs whether or not renewal is allowed.
        if unsavedItem == nil, let fresh = try? store.read(), let other = try? Login(item: fresh),
           other.accessToken != login.accessToken,
           other.expiresAt.timeIntervalSince(now()) > Self.expiryMargin {
            return (fresh, other)
        }
        guard allowRenewal else { throw UsageError.loginExpired }
        guard let refreshToken = login.refreshToken else { throw UsageError.noLogin }

        var request = URLRequest(url: Self.tokenURL)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        var payload: [String: Any] = ["grant_type": "refresh_token", "refresh_token": refreshToken,
                                      "client_id": Self.clientID]
        if !login.scopes.isEmpty { payload["scope"] = login.scopes.joined(separator: " ") }
        request.httpBody = try? JSONSerialization.data(withJSONObject: payload)

        let (body, status): (Data, Int)
        do { (body, status) = try await http.send(request) } catch { throw UsageError.offline }
        guard status == 200,
              let reply = (try? JSONSerialization.jsonObject(with: body)) as? [String: Any],
              let access = reply["access_token"] as? String, !access.isEmpty else {
            throw UsageError.renewalFailed(status)
        }
        let lifetime = (reply["expires_in"] as? NSNumber)?.doubleValue ?? 3600
        let updated = Login(accessToken: access,
                            refreshToken: (reply["refresh_token"] as? String) ?? refreshToken,
                            expiresAt: now().addingTimeInterval(lifetime), scopes: login.scopes)
        let newItem = try updated.merged(into: item)
        if !save(newItem) { unsavedItem = newItem }
        return (newItem, updated)
    }

    /// Writes the item and confirms the Keychain now returns the same login.
    private func save(_ item: Data) -> Bool {
        guard (try? store.write(item)) != nil, let back = try? store.read(),
              let a = try? Login(item: back), let b = try? Login(item: item) else { return false }
        return a.accessToken == b.accessToken && a.refreshToken == b.refreshToken
    }
}

struct Login {
    var accessToken: String
    var refreshToken: String?
    var expiresAt: Date
    var scopes: [String]

    init(accessToken: String, refreshToken: String?, expiresAt: Date, scopes: [String]) {
        self.accessToken = accessToken
        self.refreshToken = refreshToken
        self.expiresAt = expiresAt
        self.scopes = scopes
    }

    init(item: Data) throws {
        guard let root = (try? JSONSerialization.jsonObject(with: item)) as? [String: Any],
              let oauth = root["claudeAiOauth"] as? [String: Any],
              let access = oauth["accessToken"] as? String, !access.isEmpty else { throw UsageError.noLogin }
        accessToken = access
        refreshToken = oauth["refreshToken"] as? String
        expiresAt = Date(timeIntervalSince1970: ((oauth["expiresAt"] as? NSNumber)?.doubleValue ?? 0) / 1000)
        scopes = oauth["scopes"] as? [String] ?? []
    }

    /// The stored item with only the three login fields replaced; everything else is kept.
    func merged(into item: Data) throws -> Data {
        guard var root = (try? JSONSerialization.jsonObject(with: item)) as? [String: Any],
              var oauth = root["claudeAiOauth"] as? [String: Any] else { throw UsageError.noLogin }
        oauth["accessToken"] = accessToken
        if let refreshToken { oauth["refreshToken"] = refreshToken }
        oauth["expiresAt"] = NSNumber(value: Int64(expiresAt.timeIntervalSince1970 * 1000))
        root["claudeAiOauth"] = oauth
        return try JSONSerialization.data(withJSONObject: root, options: [.withoutEscapingSlashes])
    }
}
