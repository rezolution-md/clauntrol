import Foundation

public enum SessionGroup: Int, Comparable, CaseIterable {
    /// Order is the order the groups are shown in: what is running first, then what waits on the user.
    case working, background, needsYou, unseen, idle, snoozed
    public static func < (a: SessionGroup, b: SessionGroup) -> Bool { a.rawValue < b.rawValue }
}

public struct SessionRow: Identifiable, Equatable {
    public let id: String
    public let title: String
    public let folder: String
    public let group: SessionGroup
    public let detail: String
    public let lastActivity: Date?
    /// Shell commands the session left running in the background.
    public let backgroundJobs: Int
    /// When a snoozed session comes back. Set only for rows in the `.snoozed` group.
    public let snoozedUntil: Date?
    /// Finish estimates the session reported for its background work (the `eta` skill).
    public let etas: [ETAEstimate]

    public init(id: String, title: String, folder: String, group: SessionGroup, detail: String,
                lastActivity: Date?, backgroundJobs: Int = 0, snoozedUntil: Date? = nil,
                etas: [ETAEstimate] = []) {
        self.id = id
        self.title = title
        self.folder = folder
        self.group = group
        self.detail = detail
        self.lastActivity = lastActivity
        self.backgroundJobs = backgroundJobs
        self.snoozedUntil = snoozedUntil
        self.etas = etas
    }
    public var link: URL? {
        guard id.hasPrefix("local_") else { return nil }
        return URL(string: "claude://claude.ai/epitaxy/\(id)")
    }
}

/// Reads the Claude Code live-session files and joins them with the desktop app's
/// per-session records. Anything unreadable is skipped rather than failing the load.
public final class SessionReader {
    private let liveDir: URL
    private let desktopDir: URL
    private let isAlive: (Int32) -> Bool
    private let shellJobs: () -> [Int32: Int]
    private let etaDir: URL?
    private var desktopPaths: [String: URL] = [:]

    public init(liveDir: URL, desktopDir: URL,
                isAlive: @escaping (Int32) -> Bool = SessionReader.processIsAlive,
                shellJobs: @escaping () -> [Int32: Int] = SessionReader.runningShellJobs,
                etaDir: URL? = nil) {
        self.liveDir = liveDir
        self.desktopDir = desktopDir
        self.isAlive = isAlive
        self.shellJobs = shellJobs
        self.etaDir = etaDir
    }

    /// Shell commands started by Claude Code sessions, counted per session process.
    public static func runningShellJobs() -> [Int32: Int] {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/ps")
        process.arguments = ["-axo", "ppid=,command="]
        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = FileHandle.nullDevice
        guard (try? process.run()) != nil else { return [:] }
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        return parseShellJobs(String(decoding: data, as: UTF8.self))
    }

    /// Claude Code runs every shell command through a shell that first loads a file from
    /// `.claude/shell-snapshots/`, which is what marks a process as one of its commands.
    static func parseShellJobs(_ psOutput: String) -> [Int32: Int] {
        var jobs: [Int32: Int] = [:]
        for line in psOutput.split(separator: "\n") where line.contains("/.claude/shell-snapshots/") {
            let parts = line.split(separator: " ", maxSplits: 1, omittingEmptySubsequences: true)
            if let parent = parts.first.flatMap({ Int32($0) }) { jobs[parent, default: 0] += 1 }
        }
        return jobs
    }

    public static func processIsAlive(_ pid: Int32) -> Bool {
        kill(pid, 0) == 0 || errno == EPERM
    }

    public func load() -> [SessionRow] {
        let fm = FileManager.default
        let liveFiles = ((try? fm.contentsOfDirectory(at: liveDir, includingPropertiesForKeys: nil)) ?? [])
            .filter { $0.pathExtension == "json" }
        let jobs = shellJobs()
        var rows: [SessionRow] = []
        var seen = Set<String>()
        for file in liveFiles {
            guard let live = Self.readObject(file),
                  let pid = (live["pid"] as? NSNumber)?.int32Value, isAlive(pid) else { continue }
            let hostID = live["hostSessionId"] as? String
            let desktop = hostID.flatMap { desktopRecord(for: $0) }
            if desktop?["isArchived"] as? Bool == true { continue }
            let id = hostID ?? (live["sessionId"] as? String) ?? file.lastPathComponent
            guard seen.insert(id).inserted else { continue }
            var etas: [ETAEstimate] = []
            if let etaDir, let cli = live["sessionId"] as? String {
                let now = Date()
                etas = ETAReader.tasks(sessionId: cli, in: etaDir, now: now)
                    .map { ETAReader.estimate($0, now: now, isAlive: isAlive) }
            }
            rows.append(Self.makeRow(id: id, live: live, desktop: desktop ?? [:], jobs: jobs[pid] ?? 0, etas: etas))
        }
        return rows.sorted {
            if $0.group != $1.group { return $0.group < $1.group }
            return ($0.lastActivity ?? .distantPast) > ($1.lastActivity ?? .distantPast)
        }
    }

    static func makeRow(id: String, live: [String: Any], desktop: [String: Any], jobs: Int = 0,
                        etas: [ETAEstimate] = []) -> SessionRow {
        let cwd = (desktop["cwd"] as? String) ?? (live["cwd"] as? String) ?? ""
        let title = nonEmpty(desktop["title"]) ?? nonEmpty(live["name"]) ?? "Untitled session"
        let summary = desktop["postTurnSummary"] as? [String: Any]
        let wrap = desktop["turnWrapUp"] as? [String: Any]
        // A summary only counts if it describes the latest assistant message.
        let lastUUID = desktop["lastAssistantUuid"] as? String
        let summaryIsCurrent = summary != nil
            && (lastUUID == nil || summary?["summarizes_uuid"] == nil
                || summary?["summarizes_uuid"] as? String == lastUUID)
        let current = summaryIsCurrent ? summary : nil

        // The wrap-up question is the one the Claude app shows; the summary is a paraphrase of it.
        let question = nonEmpty(wrap?["needsUser"]) ?? nonEmpty(current?["needs_action"])
        let blocked = (current?["status_category"] as? String) == "blocked"
            || (current == nil && nonEmpty(wrap?["needsUser"]) != nil)
        let turnEnd = millis(desktop["lastTurnEdgeAt"])
        let focused = millis(desktop["lastFocusedAt"])

        let group: SessionGroup
        if (live["status"] as? String) == "busy" {
            group = .working
        } else if blocked {
            group = .needsYou
        } else if jobs > 0 {
            group = .background
        } else if let turnEnd, let focused, turnEnd > focused {
            group = .unseen
        } else {
            group = .idle
        }

        let detail: String
        switch group {
        case .working: detail = ""
        case .needsYou: detail = question ?? nonEmpty(current?["status_detail"]) ?? ""
        default: detail = nonEmpty(current?["status_detail"]) ?? nonEmpty(wrap?["description"]) ?? ""
        }
        let activity = millis(desktop["lastActivityAt"]) ?? millis(live["updatedAt"])
        return SessionRow(id: id, title: title, folder: (cwd as NSString).lastPathComponent,
                          group: group, detail: detail, lastActivity: activity,
                          backgroundJobs: (live["status"] as? String) == "busy" ? 0 : jobs, etas: etas)
    }

    private func desktopRecord(for id: String) -> [String: Any]? {
        if let url = desktopPaths[id], let obj = Self.readObject(url) { return obj }
        indexDesktop()
        return desktopPaths[id].flatMap(Self.readObject)
    }

    private func indexDesktop() {
        desktopPaths.removeAll()
        guard let walker = FileManager.default.enumerator(at: desktopDir, includingPropertiesForKeys: nil) else { return }
        for case let url as URL in walker where url.pathExtension == "json" {
            let name = url.deletingPathExtension().lastPathComponent
            if name.hasPrefix("local_") { desktopPaths[name] = url }
        }
    }

    static func readObject(_ url: URL) -> [String: Any]? {
        guard let data = try? Data(contentsOf: url) else { return nil }
        return (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
    }

    private static func nonEmpty(_ value: Any?) -> String? {
        guard let s = (value as? String)?.trimmingCharacters(in: .whitespacesAndNewlines), !s.isEmpty else { return nil }
        return s
    }

    private static func millis(_ value: Any?) -> Date? {
        guard let n = value as? NSNumber else { return nil }
        return Date(timeIntervalSince1970: n.doubleValue / 1000)
    }
}
