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
