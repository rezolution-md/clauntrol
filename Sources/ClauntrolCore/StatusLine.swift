import Foundation

/// Plan limits as Claude Code hands them to status line scripts. Claude Code includes
/// `rate_limits` in the JSON it sends a status line command (for claude.ai subscribers, after
/// the session's first reply), so Clauntrol reads limits without touching any login:
///
///     "rate_limits": {"five_hour": {"used_percentage": 23.5, "resets_at": 1738425600},
///                     "seven_day": {"used_percentage": 41.2, "resets_at": 1738857600}}
///
/// Clauntrol runs as the status line command, saves these to a small file, and the app reads it.
/// The home folder, honouring `$HOME` like Claude Code does (Foundation's own lookup ignores it).
public var homeFolder: URL {
    if let home = ProcessInfo.processInfo.environment["HOME"], !home.isEmpty { return URL(fileURLWithPath: home) }
    return FileManager.default.homeDirectoryForCurrentUser
}

public enum StatusLineLimits {
    /// `~/.claude/clauntrol`: where the saved limits and the previous status line live.
    public static var directory: URL { homeFolder.appendingPathComponent(".claude/clauntrol") }
    public static var limitsFile: URL { directory.appendingPathComponent("limits.json") }

    static let labels = ["five_hour": "5-hour", "seven_day": "Weekly"]

    /// Saves the limits from one status line update. Input without limits (before the first
    /// reply, or an API-key login) leaves the saved ones alone. Returns whether it saved.
    @discardableResult
    public static func record(statusLineInput data: Data, now: Date = Date(), to file: URL = limitsFile) -> Bool {
        guard let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let limits = root["rate_limits"] as? [String: Any] else { return false }
        var windows: [String: Any] = [:]
        for (key, value) in limits {
            guard let w = value as? [String: Any], let pct = number(w["used_percentage"]) else { continue }
            var entry: [String: Any] = ["used_percentage": pct]
            if let reset = number(w["resets_at"]) { entry["resets_at"] = reset }
            windows[key] = entry
        }
        guard !windows.isEmpty else { return false }
        let saved: [String: Any] = ["version": 1, "updatedAt": Int64(now.timeIntervalSince1970 * 1000), "windows": windows]
        guard let out = try? JSONSerialization.data(withJSONObject: saved, options: [.sortedKeys]) else { return false }
        try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        return (try? out.write(to: file, options: .atomic)) != nil
    }

    /// The saved limits, without windows whose reset time has passed (their number is no
    /// longer true). Nil when nothing was saved yet or nothing current is left.
    public static func read(from file: URL = limitsFile, now: Date = Date()) -> UsageSnapshot? {
        guard let data = try? Data(contentsOf: file),
              let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let windows = root["windows"] as? [String: Any],
              let updated = number(root["updatedAt"]) else { return nil }
        var result: [LimitWindow] = []
        for (key, value) in windows {
            guard let w = value as? [String: Any], let pct = number(w["used_percentage"]) else { continue }
            let reset = number(w["resets_at"]).map { Date(timeIntervalSince1970: $0) }
            if let reset, reset <= now { continue }
            result.append(LimitWindow(id: key, label: labels[key] ?? readable(key), percent: pct, resetsAt: reset))
        }
        result.sort { rank($0.id) != rank($1.id) ? rank($0.id) < rank($1.id) : $0.id < $1.id }
        guard !result.isEmpty else { return nil }
        return UsageSnapshot(windows: result, extraUsage: nil, fetchedAt: Date(timeIntervalSince1970: updated / 1000))
    }

    private static func rank(_ id: String) -> Int { id == "five_hour" ? 0 : id == "seven_day" ? 1 : 2 }

    private static func readable(_ key: String) -> String {
        key.split(separator: "_").map { $0.prefix(1).uppercased() + $0.dropFirst() }.joined(separator: " ")
    }

    private static func number(_ value: Any?) -> Double? {
        guard let n = value as? NSNumber, CFGetTypeID(n) != CFBooleanGetTypeID() else { return nil }
        return n.doubleValue
    }
}

/// Connects Clauntrol to Claude Code by making it the status line command in Claude Code's
/// `settings.json`. Whatever status line was there before is kept and still run by Clauntrol,
/// and put back on disconnect. Only ever done when the user asks for it.
public struct ClaudeSettings {
    public let settingsFile: URL
    public let previousFile: URL

    public init(settingsFile: URL = homeFolder.appendingPathComponent(".claude/settings.json"),
                previousFile: URL = StatusLineLimits.directory.appendingPathComponent("previous-statusline.json")) {
        self.settingsFile = settingsFile
        self.previousFile = previousFile
    }

    public enum Failure: Error, Equatable { case unreadableSettings, writeFailed }

    /// The status line command that makes Clauntrol record limits.
    public static func command(executable: String) -> String { "\"\(executable)\" --statusline" }

    public func isConnected() -> Bool {
        guard let command = statusLine(in: (try? load()) ?? [:])?["command"] as? String else { return false }
        return command.contains("--statusline") && command.lowercased().contains("clauntrol")
    }

    /// The status line command that was set before Clauntrol, which it keeps running.
    public func previousCommand() -> String? {
        guard let data = try? Data(contentsOf: previousFile),
              let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return nil }
        return obj["command"] as? String
    }

    public func connect(executable: String) throws {
        var settings = try load()
        let current = statusLine(in: settings)
        let alreadyOurs = (current?["command"] as? String).map { $0.contains("--statusline") && $0.lowercased().contains("clauntrol") } ?? false
        if let current, !alreadyOurs {
            try write(current, to: previousFile)
        }
        var line: [String: Any] = ["type": "command", "command": Self.command(executable: executable)]
        if let padding = current?["padding"] { line["padding"] = padding }
        settings["statusLine"] = line
        try backupOnce()
        try write(settings, to: settingsFile)
    }

    public func disconnect() throws {
        guard isConnected() else { return }
        var settings = try load()
        if let data = try? Data(contentsOf: previousFile),
           let previous = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] {
            settings["statusLine"] = previous
        } else {
            settings.removeValue(forKey: "statusLine")
        }
        try write(settings, to: settingsFile)
        try? FileManager.default.removeItem(at: previousFile)
    }

    private func statusLine(in settings: [String: Any]) -> [String: Any]? { settings["statusLine"] as? [String: Any] }

    private func load() throws -> [String: Any] {
        guard FileManager.default.fileExists(atPath: settingsFile.path) else { return [:] }
        guard let data = try? Data(contentsOf: settingsFile),
              let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { throw Failure.unreadableSettings }
        return obj
    }

    /// A copy of settings.json from before Clauntrol first touched it.
    private func backupOnce() throws {
        let backup = settingsFile.appendingPathExtension("before-clauntrol")
        guard FileManager.default.fileExists(atPath: settingsFile.path),
              !FileManager.default.fileExists(atPath: backup.path) else { return }
        do { try FileManager.default.copyItem(at: settingsFile, to: backup) } catch { throw Failure.writeFailed }
    }

    private func write(_ object: [String: Any], to url: URL) throws {
        guard let data = try? JSONSerialization.data(withJSONObject: object, options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]) else {
            throw Failure.writeFailed
        }
        do {
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try data.write(to: url, options: .atomic)
        } catch { throw Failure.writeFailed }
    }
}
