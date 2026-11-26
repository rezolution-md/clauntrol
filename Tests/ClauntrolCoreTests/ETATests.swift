import Foundation
import Testing
@testable import ClauntrolCore

private let base = Date(timeIntervalSince1970: 1_800_000_000)
private func ms(_ d: Date) -> Double { d.timeIntervalSince1970 * 1000 }

private func task(label: String = "Import", startedAt: Date? = nil, etaAt: Date? = nil, done: Double? = nil,
                  total: Double? = nil, pid: Int32? = nil, file: String? = nil, pattern: String? = nil) -> ETATask {
    ETATask(label: label, startedAt: startedAt, etaAt: etaAt, done: done, total: total, pid: pid,
            watchFile: file, watchPattern: pattern)
}

@Test func rateFromReportedProgress() {
    // 250 of 1000 in 100 s → 300 s left.
    let e = ETAReader.estimate(task(startedAt: base, done: 250, total: 1000), now: base.addingTimeInterval(100))
    #expect(e.state == .finishesAt(base.addingTimeInterval(400)))
    #expect(e.fraction == 0.25)
}

@Test func watchedOutputWinsOverReportedProgress() {
    let output = "row 10/200\rrow 50/200\rrow 100/200"
    let e = ETAReader.estimate(task(startedAt: base, done: 10, total: 200, file: "/x"),
                               now: base.addingTimeInterval(60), readTail: { _ in output.replacingOccurrences(of: "\r", with: "\n") })
    #expect(e.state == .finishesAt(base.addingTimeInterval(120)))
    #expect(e.fraction == 0.5)
}

@Test func customPatternWithOneGroupKeepsTotal() {
    let e = ETAReader.estimate(task(startedAt: base, total: 1000, file: "/x", pattern: #"imported (\d+)"#),
                               now: base.addingTimeInterval(10), readTail: { _ in "imported 1,000\nimported 500" })
    #expect(e.state == .finishesAt(base.addingTimeInterval(20)))
}

@Test func fallsBackToReportedFinishTime() {
    let e = ETAReader.estimate(task(etaAt: base.addingTimeInterval(90)), now: base)
    #expect(e.state == .finishesAt(base.addingTimeInterval(90)))
    #expect(e.fraction == nil)
}

@Test func exitedProcessIsFinished() {
    let e = ETAReader.estimate(task(etaAt: base, pid: 42), now: base, isAlive: { _ in false })
    #expect(e.state == .finished)
}

@Test func nothingToGoOnIsUnknown() {
    #expect(ETAReader.estimate(task(), now: base).state == .unknown)
}

@Test func descriptions() {
    #expect(ETAReader.describe(.finishesAt(base.addingTimeInterval(240)), now: base) == "~4 min")
    #expect(ETAReader.describe(.finishesAt(base.addingTimeInterval(80 * 60)), now: base) == "~1 h 20 min")
    #expect(ETAReader.describe(.finishesAt(base.addingTimeInterval(20)), now: base) == "any moment")
    #expect(ETAReader.describe(.finishesAt(base.addingTimeInterval(-180)), now: base) == "overdue 3 min")
}

@Test func readsFileAndDropsStaleUnwatchedTasks() throws {
    let dir = FileManager.default.temporaryDirectory.appendingPathComponent("eta-\(UUID().uuidString)")
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let body: [String: Any] = ["version": 1, "updatedAt": ms(base), "tasks": [
        ["label": "Build", "etaAt": ms(base.addingTimeInterval(60))],
        ["label": "Watched", "watch": ["file": "/tmp/x.log"]],
        ["label": ""],
    ]]
    try JSONSerialization.data(withJSONObject: body).write(to: dir.appendingPathComponent("s1.json"))
    #expect(ETAReader.tasks(sessionId: "s1", in: dir, now: base).map(\.label) == ["Build", "Watched"])
    #expect(ETAReader.tasks(sessionId: "s1", in: dir, now: base.addingTimeInterval(7 * 3600)).map(\.label) == ["Watched"])
    #expect(ETAReader.tasks(sessionId: "missing", in: dir).isEmpty)
}

@Test func sessionRowsCarryEstimates() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a", status: "busy")
    let etaDir = s.live.deletingLastPathComponent().appendingPathComponent("eta")
    try FileManager.default.createDirectory(at: etaDir, withIntermediateDirectories: true)
    let body: [String: Any] = ["updatedAt": ms(Date()), "tasks": [["label": "Tests", "etaAt": ms(Date().addingTimeInterval(300))]]]
    try JSONSerialization.data(withJSONObject: body).write(to: etaDir.appendingPathComponent("cli-1.json"))
    let reader = SessionReader(liveDir: s.live, desktopDir: s.desktop, isAlive: { _ in true },
                               shellJobs: { [:] }, etaDir: etaDir)
    let row = try #require(reader.load().first)
    #expect(row.etas.map(\.label) == ["Tests"])
}
