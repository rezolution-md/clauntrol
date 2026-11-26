import Foundation

public struct LimitWindow: Identifiable, Equatable, Codable {
    public let id: String
    public let label: String
    public let percent: Double
    public let resetsAt: Date?

    public init(id: String, label: String, percent: Double, resetsAt: Date?) {
        self.id = id
        self.label = label
        self.percent = percent
        self.resetsAt = resetsAt
    }
}

public struct UsageSnapshot: Equatable, Codable {
    public let windows: [LimitWindow]
    public let extraUsage: LimitWindow?
    public let fetchedAt: Date

    public init(windows: [LimitWindow], extraUsage: LimitWindow?, fetchedAt: Date) {
        self.windows = windows
        self.extraUsage = extraUsage
        self.fetchedAt = fetchedAt
    }
    /// The 5-hour window if present, otherwise the first one.
    public var headline: LimitWindow? { windows.first { $0.id == "five_hour" } ?? windows.first }
}

public enum Level: Equatable {
    case normal, warn, critical
    public init(percent: Double) {
        self = percent >= 95 ? .critical : percent >= 80 ? .warn : .normal
    }
}

public enum UsageParser {
    public struct NotUsage: Error {}

    public static func parse(_ data: Data, now: Date) throws -> UsageSnapshot {
        guard let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { throw NotUsage() }
        var windows = limitsList(root["limits"])
        // Older replies have no `limits` list, only one object per window.
        let useKeyedWindows = windows.isEmpty
        for (key, value) in root where useKeyedWindows && key != "extra_usage" {
            guard let obj = value as? [String: Any], let pct = number(obj["utilization"]) else { continue }
            windows.append(LimitWindow(id: key, label: label(for: key), percent: pct,
                                       resetsAt: date(obj["resets_at"])))
        }
        windows.sort { rank($0.id) != rank($1.id) ? rank($0.id) < rank($1.id) : $0.id < $1.id }
        if windows.isEmpty { throw NotUsage() }

        var extra: LimitWindow?
        if let obj = root["extra_usage"] as? [String: Any], obj["is_enabled"] as? Bool == true {
            extra = LimitWindow(id: "extra_usage", label: "Extra usage",
                                percent: number(obj["utilization"]) ?? 0, resetsAt: nil)
        }
        return UsageSnapshot(windows: windows, extraUsage: extra, fetchedAt: now)
    }

    /// The `limits` list is what Claude's own usage card is drawn from, including per-model limits.
    private static func limitsList(_ value: Any?) -> [LimitWindow] {
        guard let list = value as? [[String: Any]] else { return [] }
        return list.compactMap { entry in
            guard let kind = entry["kind"] as? String, let pct = number(entry["percent"]) else { return nil }
            let scope = entry["scope"] as? [String: Any]
            let scopeName = ((scope?["model"] as? [String: Any])?["display_name"] as? String)
                ?? ((scope?["surface"] as? [String: Any])?["display_name"] as? String)
                ?? (scope?["surface"] as? String)
            let id: String, label: String
            switch kind {
            case "session": (id, label) = ("five_hour", "5-hour")
            case "weekly_all": (id, label) = ("seven_day", "Weekly")
            case "weekly_scoped":
                let name = scopeName ?? "Other"
                (id, label) = ("seven_day_" + name.lowercased(), "Weekly · \(name)")
            default:
                (id, label) = (kind, Self.label(for: kind) + (scopeName.map { " · \($0)" } ?? ""))
            }
            return LimitWindow(id: id, label: label, percent: pct, resetsAt: date(entry["resets_at"]))
        }
    }

    static func label(for key: String) -> String {
        switch key {
        case "five_hour": return "5-hour"
        case "seven_day": return "Weekly"
        default:
            let weekly = key.hasPrefix("seven_day_")
            let rest = weekly ? String(key.dropFirst("seven_day_".count)) : key
            let words = rest.split(separator: "_").map { $0.prefix(1).uppercased() + $0.dropFirst() }.joined(separator: " ")
            return weekly ? "Weekly · \(words)" : words
        }
    }

    private static func rank(_ key: String) -> Int {
        key == "five_hour" ? 0 : key == "seven_day" ? 1 : key.hasPrefix("seven_day_") ? 2 : 3
    }

    private static func number(_ value: Any?) -> Double? {
        // JSON true/false also arrive as NSNumber; only real numbers count.
        guard let n = value as? NSNumber, CFGetTypeID(n) != CFBooleanGetTypeID() else { return nil }
        return n.doubleValue
    }

    private static func date(_ value: Any?) -> Date? {
        guard let s = value as? String else { return nil }
        let withFraction = ISO8601DateFormatter()
        withFraction.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let d = withFraction.date(from: s) { return d }
        // Drop a fractional part the formatter could not digest and try again.
        let trimmed = s.replacingOccurrences(of: #"\.\d+"#, with: "", options: .regularExpression)
        return ISO8601DateFormatter().date(from: trimmed)
    }
}

/// Time left until `date`, as "27m", "1h 27m" or "2d 14h". "now" once it has passed.
public func resetText(_ date: Date?, now: Date) -> String {
    guard let date else { return "" }
    let seconds = date.timeIntervalSince(now)
    if seconds <= 0 { return "now" }
    let minutes = max(1, Int(seconds / 60))
    if minutes < 60 { return "\(minutes)m" }
    let hours = minutes / 60
    if hours < 24 { return "\(hours)h \(minutes % 60)m" }
    return "\(hours / 24)d \(hours % 24)h"
}
