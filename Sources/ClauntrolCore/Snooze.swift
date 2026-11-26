import Foundation

/// A session the user chose to stop seeing under "Needs you" for a while.
public struct Snooze: Codable, Equatable {
    public let until: Date
    /// The question the session was waiting on when it was snoozed. A different question
    /// means something new happened, so the snooze ends early.
    public let question: String

    public init(until: Date, question: String) {
        self.until = until
        self.question = question
    }
}

public enum Snoozing {
    /// The lengths offered to the user, in hours.
    public static let choices = [2, 6, 24]

    /// Moves snoozed sessions from "Needs you" to "Snoozed" and drops every snooze that has
    /// ended: its time is up, the session stopped waiting, or it asks something new. A snooze
    /// for a session that isn't open right now (say the app was quit) is kept until it expires.
    public static func apply(_ rows: [SessionRow], snoozes: [String: Snooze], now: Date)
        -> (rows: [SessionRow], snoozes: [String: Snooze]) {
        let present = Set(rows.map(\.id))
        var kept = snoozes.filter { !present.contains($0.key) && $0.value.until > now }
        let result = rows.map { row -> SessionRow in
            guard let snooze = snoozes[row.id], row.group == .needsYou,
                  snooze.until > now, snooze.question == row.detail else { return row }
            kept[row.id] = snooze
            return SessionRow(id: row.id, title: row.title, folder: row.folder, group: .snoozed,
                              detail: row.detail, lastActivity: row.lastActivity,
                              backgroundJobs: row.backgroundJobs, snoozedUntil: snooze.until, etas: row.etas)
        }
        return (sorted(result), kept)
    }

    /// Same order as the reader: by group, then most recent first.
    static func sorted(_ rows: [SessionRow]) -> [SessionRow] {
        rows.enumerated().sorted { a, b in
            if a.element.group != b.element.group { return a.element.group < b.element.group }
            return a.offset < b.offset
        }.map(\.element)
    }
}
