import AppKit
import Foundation
import ClauntrolCore
import ServiceManagement

enum Paths {
    static let home = FileManager.default.homeDirectoryForCurrentUser
    static let live = home.appendingPathComponent(".claude/sessions")
    static let desktop = home.appendingPathComponent("Library/Application Support/Claude/claude-code-sessions")
}

@MainActor
final class AppModel: ObservableObject {
    @Published var rows: [SessionRow] = []
    @Published var usage: UsageSnapshot?
    @Published var usageProblem: String?
    @Published var saveWarning = false
    @Published var now = Date()
    @Published var launchAtLogin = SMAppService.mainApp.status == .enabled
    @Published var renewLogin = UserDefaults.standard.bool(forKey: AppModel.renewLoginKey)
    static let renewLoginKey = "renewLogin"

    private let reader = SessionReader(liveDir: Paths.live, desktopDir: Paths.desktop, etaDir: ETAReader.directory)
    private let client = UsageClient(store: SecurityCLIStore(), http: URLSessionHTTP(),
                                     allowRenewal: UserDefaults.standard.bool(forKey: AppModel.renewLoginKey))
    /// Set after a failure that repeating would not fix, so the app never hammers the login.
    private var limitsPaused = false
    private var pacer = FetchPacer()
    private static let savedUsageKey = "lastUsageSnapshot"
    private static let snoozesKey = "snoozes"
    /// Snoozed "Needs you" sessions, by session id.
    private var snoozes: [String: Snooze] = AppModel.loadSnoozes()
    /// The rows as read, before snoozes are applied.
    private var readRows: [SessionRow] = []
    private var timers: [Timer] = []
    /// Demo mode shows made-up data only and never reads sessions, the Keychain or the network.
    private let demo: Bool

    init(demo: Bool = false) {
        self.demo = demo
        if demo {
            loadDemoData()
            return
        }
        // Show the last known limits straight away; they are replaced as soon as a fetch succeeds.
        if let data = UserDefaults.standard.data(forKey: Self.savedUsageKey) {
            usage = try? JSONDecoder().decode(UsageSnapshot.self, from: data)
        }
        refreshSessions()
        // A relaunch right after a fetch reuses the saved numbers instead of asking again.
        if (usage?.fetchedAt.timeIntervalSinceNow ?? -.infinity) < -60 { refreshLimits(manual: false) }
        schedule(every: 5) { [weak self] in self?.refreshSessions() }
        schedule(every: 300) { [weak self] in self?.refreshLimits(manual: false) }
    }

    private func schedule(every seconds: TimeInterval, _ work: @escaping @MainActor () -> Void) {
        let timer = Timer(timeInterval: seconds, repeats: true) { _ in Task { @MainActor in work() } }
        RunLoop.main.add(timer, forMode: .common)
        timers.append(timer)
    }

    var needsYouCount: Int { rows.filter { $0.group == .needsYou }.count }

    var runningCount: Int { rows.filter { $0.group == .working || $0.backgroundJobs > 0 }.count }

    /// "83% ▶4": limit used and sessions running something. The waiting count is drawn
    /// separately, in Claude's orange.
    var menuBaseTitle: String {
        var parts = [usage?.headline.map { "\(Int($0.percent.rounded()))%" } ?? "–"]
        if runningCount > 0 { parts.append("▶\(runningCount)") }
        return parts.joined(separator: " ")
    }

    /// "83% ▶4 ?5": the whole summary as plain text.
    var menuTitle: String {
        needsYouCount > 0 ? "\(menuBaseTitle) ?\(needsYouCount)" : menuBaseTitle
    }

    func refreshSessions() {
        now = Date()
        if !demo { readRows = reader.load() }
        applySnoozes()
    }

    private func applySnoozes() {
        let (fresh, kept) = Snoozing.apply(readRows, snoozes: snoozes, now: Date())
        if kept != snoozes {
            snoozes = kept
            saveSnoozes()
        }
        if fresh != rows { rows = fresh }
    }

    /// Hides a waiting session from "Needs you" and the menu bar count for some hours.
    func snooze(_ row: SessionRow, hours: Int) {
        snoozes[row.id] = Snooze(until: Date().addingTimeInterval(TimeInterval(hours) * 3600), question: row.detail)
        saveSnoozes()
        applySnoozes()
    }

    func wake(_ row: SessionRow) {
        snoozes[row.id] = nil
        saveSnoozes()
        applySnoozes()
    }

    private func saveSnoozes() {
        guard !demo else { return }
        UserDefaults.standard.set(try? JSONEncoder().encode(snoozes), forKey: Self.snoozesKey)
    }

    private static func loadSnoozes() -> [String: Snooze] {
        guard let data = UserDefaults.standard.data(forKey: snoozesKey) else { return [:] }
        return (try? JSONDecoder().decode([String: Snooze].self, from: data)) ?? [:]
    }

    func refreshLimits(manual: Bool) {
        guard !demo else { return }
        if manual { limitsPaused = false }
        guard !limitsPaused, pacer.begin(now: Date(), manual: manual) else { return }
        Task {
            do {
                let fresh = try await client.fetch()
                usage = fresh
                usageProblem = nil
                pacer.finish(.success, now: Date())
                UserDefaults.standard.set(try? JSONEncoder().encode(fresh), forKey: Self.savedUsageKey)
            } catch let error as UsageError {
                pacer.finish(error == .http(429) ? .rateLimited : .failed, now: Date())
                usageProblem = describe(error)
                if case .renewalFailed = error { limitsPaused = true }
                if error == .noLogin { limitsPaused = true }
            } catch {
                pacer.finish(.failed, now: Date())
                usageProblem = "Couldn't load limits."
            }
            saveWarning = await client.saveWarning
        }
    }

    func describe(_ error: UsageError) -> String {
        switch error {
        case .http(429):
            let wait = pacer.heldUntil.map { max(1, Int(($0.timeIntervalSinceNow / 60).rounded(.up))) } ?? 5
            let shown = usage == nil ? "" : " Showing the last known numbers."
            return "Anthropic is limiting how often usage can be checked.\(shown) Trying again in \(wait) min."
        case .loginExpired:
            return "Your Claude Code login has expired. Run claude in a terminal to renew it, or turn on \"Renew login automatically\" in the … menu."
        case .noLogin: return "No Claude Code login found. Run claude in a terminal and log in, then press Refresh."
        case .renewalFailed(let code): return "Couldn't renew the login (\(code)). Run claude in a terminal to log in again, then press Refresh."
        case .http(let code): return "Anthropic returned an error (\(code)). Will try again."
        case .offline: return "Offline. Will try again."
        case .unreadable: return "Couldn't read the usage reply."
        }
    }

    func open(_ row: SessionRow) {
        if let link = row.link, NSWorkspace.shared.open(link) { return }
        if let app = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.anthropic.claudefordesktop") {
            NSWorkspace.shared.openApplication(at: app, configuration: .init())
        }
    }

    func setRenewLogin(_ on: Bool) {
        UserDefaults.standard.set(on, forKey: Self.renewLoginKey)
        renewLogin = on
        Task {
            await client.setAllowRenewal(on)
            if on { refreshLimits(manual: true) }
        }
    }

    /// Made-up sessions and limits, for screenshots that show nobody's real work.
    private func loadDemoData() {
        let t = Date()
        func ago(_ minutes: Double) -> Date { t.addingTimeInterval(-minutes * 60) }
        usage = UsageSnapshot(windows: [
            LimitWindow(id: "five_hour", label: "5-hour", percent: 64, resetsAt: t.addingTimeInterval(102 * 60)),
            LimitWindow(id: "seven_day", label: "Weekly", percent: 41, resetsAt: t.addingTimeInterval(3 * 86400 + 5 * 3600)),
            LimitWindow(id: "seven_day_opus", label: "Weekly · Opus", percent: 18, resetsAt: t.addingTimeInterval(3 * 86400 + 5 * 3600)),
        ], extraUsage: nil, fetchedAt: t)
        readRows = [
            SessionRow(id: "demo1", title: "Refactor payment webhooks", folder: "shop-api", group: .working, detail: "", lastActivity: t,
                       etas: [ETAEstimate(label: "Running the test suite", state: .finishesAt(t.addingTimeInterval(130)), fraction: 0.7)]),
            SessionRow(id: "demo2", title: "Migrate blog to Astro", folder: "blog", group: .background,
                       detail: "building 1,240 pages; will check the output when done", lastActivity: ago(6), backgroundJobs: 1,
                       etas: [ETAEstimate(label: "Building pages", state: .finishesAt(t.addingTimeInterval(4 * 60)), fraction: 0.42)]),
            SessionRow(id: "demo3", title: "Fix flaky login test", folder: "web-app", group: .needsYou,
                       detail: "Should I remove the retry, or keep it and raise the timeout?", lastActivity: ago(12)),
            SessionRow(id: "demo4", title: "Weekly analytics report", folder: "reports", group: .needsYou,
                       detail: "Send the draft to the team channel now?", lastActivity: ago(48)),
            SessionRow(id: "demo5", title: "Dark mode for settings", folder: "web-app", group: .unseen,
                       detail: "dark mode done; screenshots in docs/", lastActivity: ago(25)),
            SessionRow(id: "demo6", title: "Dependency upgrades", folder: "shop-api", group: .idle,
                       detail: "all packages current; tests pass", lastActivity: ago(180)),
            SessionRow(id: "demo7", title: "Pricing page copy", folder: "marketing", group: .needsYou,
                       detail: "Go with the shorter headline?", lastActivity: ago(95)),
        ]
        snoozes = ["demo7": Snooze(until: t.addingTimeInterval(5.5 * 3600), question: "Go with the shorter headline?")]
        applySnoozes()
    }

    func setLaunchAtLogin(_ on: Bool) {
        do {
            if on { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
        } catch {}
        launchAtLogin = SMAppService.mainApp.status == .enabled
    }
}
