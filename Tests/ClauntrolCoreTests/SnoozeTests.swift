import Foundation
import Testing
@testable import ClauntrolCore

private func row(_ id: String, _ group: SessionGroup, _ detail: String = "Ship it?") -> SessionRow {
    SessionRow(id: id, title: "T \(id)", folder: "f", group: group, detail: detail, lastActivity: t0)
}

@Test func snoozedSessionMovesOutOfNeedsYou() {
    let rows = [row("a", .needsYou), row("b", .needsYou), row("c", .idle)]
    let s = ["a": Snooze(until: t0.addingTimeInterval(7200), question: "Ship it?")]
    let (out, kept) = Snoozing.apply(rows, snoozes: s, now: t0)
    #expect(out.map(\.id) == ["b", "c", "a"])
    #expect(out.last?.group == .snoozed)
    #expect(out.last?.snoozedUntil == t0.addingTimeInterval(7200))
    #expect(out.filter { $0.group == .needsYou }.count == 1)
    #expect(kept == s)
}

@Test func snoozeEndsWhenTimeIsUp() {
    let s = ["a": Snooze(until: t0, question: "Ship it?")]
    let (out, kept) = Snoozing.apply([row("a", .needsYou)], snoozes: s, now: t0)
    #expect(out[0].group == .needsYou)
    #expect(kept.isEmpty)
}

@Test func snoozeEndsOnANewQuestion() {
    let s = ["a": Snooze(until: t0.addingTimeInterval(7200), question: "Ship it?")]
    let (out, kept) = Snoozing.apply([row("a", .needsYou, "Also delete the branch?")], snoozes: s, now: t0)
    #expect(out[0].group == .needsYou)
    #expect(kept.isEmpty)
}

@Test func snoozeEndsWhenSessionStopsWaiting() {
    let s = ["a": Snooze(until: t0.addingTimeInterval(7200), question: "Ship it?")]
    let (out, kept) = Snoozing.apply([row("a", .working, "")], snoozes: s, now: t0)
    #expect(out[0].group == .working)
    #expect(kept.isEmpty)
}

@Test func snoozeOfAClosedSessionIsKeptUntilItExpires() {
    let s = ["gone": Snooze(until: t0.addingTimeInterval(7200), question: "x"),
             "old": Snooze(until: t0.addingTimeInterval(-1), question: "x")]
    let (_, kept) = Snoozing.apply([row("a", .idle)], snoozes: s, now: t0)
    #expect(Array(kept.keys) == ["gone"])
}

@Test func snoozesSurviveSavingAndLoading() throws {
    let s = ["a": Snooze(until: t0, question: "Ship it?")]
    #expect(try JSONDecoder().decode([String: Snooze].self, from: JSONEncoder().encode(s)) == s)
}
