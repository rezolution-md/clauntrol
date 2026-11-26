import Foundation

/// One piece of background work a session reported an estimate for, through the `eta` skill.
/// The skill writes `~/.claude/eta/<sessionId>.json`:
///
///     {"version": 1, "sessionId": "…", "updatedAt": <ms>,
///      "tasks": [{"label": "Import rows", "startedAt": <ms>, "etaAt": <ms>,
///                 "done": 412, "total": 1000, "pid": 12345,
///                 "watch": {"file": "/path/out.log", "pattern": "(\\d+)/(\\d+)"}}]}
///
/// Everything except `label` is optional. With `watch`, the progress is re-read from the
/// command's output, so the estimate stays current without the session doing anything.
public struct ETATask: Equatable {
    public let label: String
    public let startedAt: Date?
    public let etaAt: Date?
    public let done: Double?
    public let total: Double?
    public let pid: Int32?
    public let watchFile: String?
    public let watchPattern: String?
}

public enum ETAState: Equatable {
    /// Expected to finish at this time.
    case finishesAt(Date)
    /// Running, with no basis for an estimate.
    case unknown
    /// Its process has exited.
    case finished
}

public struct ETAEstimate: Equatable {
    public let label: String
    public let state: ETAState
    /// 0…1 when the progress is known.
    public let fraction: Double?

    public init(label: String, state: ETAState, fraction: Double?) {
        self.label = label
        self.state = state
        self.fraction = fraction
    }
}

public enum ETAReader {
    public static let directory = FileManager.default.homeDirectoryForCurrentUser
        .appendingPathComponent(".claude/eta")

    /// A file nobody updated for this long, with nothing to re-read, is left out.
    static let staleAfter: TimeInterval = 6 * 3600

    public static func tasks(sessionId: String, in dir: URL = directory, now: Date = Date()) -> [ETATask] {
        let url = dir.appendingPathComponent("\(sessionId).json")
        guard let data = try? Data(contentsOf: url),
              let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let raw = obj["tasks"] as? [[String: Any]] else { return [] }
        let updated = millis(obj["updatedAt"])
        return raw.compactMap { t in
            guard let label = t["label"] as? String, !label.isEmpty else { return nil }
            let watch = t["watch"] as? [String: Any]
            let task = ETATask(label: label, startedAt: millis(t["startedAt"]), etaAt: millis(t["etaAt"]),
                               done: number(t["done"]), total: number(t["total"]),
                               pid: (t["pid"] as? NSNumber)?.int32Value,
                               watchFile: watch?["file"] as? String, watchPattern: watch?["pattern"] as? String)
            if task.watchFile == nil, task.pid == nil, let updated, now.timeIntervalSince(updated) > staleAfter {
                return nil
            }
            return task
        }
    }

    /// Works out when a task will finish: from fresh progress in its output if it has any,
    /// otherwise from the progress or finish time the session last reported.
    public static func estimate(_ task: ETATask, now: Date = Date(),
                                isAlive: (Int32) -> Bool = SessionReader.processIsAlive,
                                readTail: (String) -> String? = ETAReader.tail) -> ETAEstimate {
        if let pid = task.pid, !isAlive(pid) {
            return ETAEstimate(label: task.label, state: .finished, fraction: 1)
        }
        var done = task.done, total = task.total
        if let file = task.watchFile, let text = readTail(file),
           let found = lastProgress(in: text, pattern: task.watchPattern) {
            done = found.done
            total = found.total ?? total
        }
        var fraction: Double?
        if let done, let total, total > 0 { fraction = min(max(done / total, 0), 1) }

        // Average rate since the start: steady enough for a countdown, and needs no history.
        if let done, let total, let start = task.startedAt, done > 0, total > done {
            let elapsed = now.timeIntervalSince(start)
            if elapsed > 0 {
                let remaining = (total - done) / (done / elapsed)
                return ETAEstimate(label: task.label, state: .finishesAt(now.addingTimeInterval(remaining)),
                                   fraction: fraction)
            }
        }
        if let eta = task.etaAt { return ETAEstimate(label: task.label, state: .finishesAt(eta), fraction: fraction) }
        return ETAEstimate(label: task.label, state: .unknown, fraction: fraction)
    }

    /// The last "done/total" (or a single number, with a one-group pattern) in some output.
    static func lastProgress(in text: String, pattern: String?) -> (done: Double, total: Double?)? {
        let pattern = pattern ?? #"(\d[\d,]*)\s*/\s*(\d[\d,]*)"#
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return nil }
        let ns = text as NSString
        guard let match = regex.matches(in: text, range: NSRange(location: 0, length: ns.length)).last,
              match.numberOfRanges >= 2 else { return nil }
        func group(_ i: Int) -> Double? {
            guard i < match.numberOfRanges, match.range(at: i).location != NSNotFound else { return nil }
            return Double(ns.substring(with: match.range(at: i)).replacingOccurrences(of: ",", with: ""))
        }
        guard let done = group(1) else { return nil }
        return (done, group(2))
    }

    /// The last 64 KB of a file, where the latest progress line is.
    public static func tail(_ path: String) -> String? {
        guard let handle = FileHandle(forReadingAtPath: path) else { return nil }
        defer { try? handle.close() }
        let size = (try? handle.seekToEnd()) ?? 0
        try? handle.seek(toOffset: size > 65_536 ? size - 65_536 : 0)
        guard let data = try? handle.readToEnd() else { return nil }
        // Progress bars redraw with carriage returns; treat each redraw as its own line.
        return String(decoding: data, as: UTF8.self).replacingOccurrences(of: "\r", with: "\n")
    }

    /// "~4 min", "~1 h 20 min", "any moment" or "overdue 3 min".
    public static func describe(_ state: ETAState, now: Date) -> String {
        switch state {
        case .finished: return "done"
        case .unknown: return "no estimate"
        case .finishesAt(let date):
            let seconds = date.timeIntervalSince(now)
            if seconds < -60 { return "overdue \(duration(-seconds))" }
            if seconds < 45 { return "any moment" }
            return "~\(duration(seconds))"
        }
    }

    static func duration(_ seconds: TimeInterval) -> String {
        let minutes = max(1, Int((seconds / 60).rounded()))
        if minutes < 60 { return "\(minutes) min" }
        let h = minutes / 60, m = minutes % 60
        return m == 0 ? "\(h) h" : "\(h) h \(m) min"
    }

    private static func millis(_ value: Any?) -> Date? {
        guard let n = value as? NSNumber else { return nil }
        return Date(timeIntervalSince1970: n.doubleValue / 1000)
    }

    private static func number(_ value: Any?) -> Double? { (value as? NSNumber)?.doubleValue }
}
