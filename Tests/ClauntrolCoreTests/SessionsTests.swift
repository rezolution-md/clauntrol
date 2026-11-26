import Foundation
import Testing
@testable import ClauntrolCore

struct Sandbox {
    let live: URL
    let desktop: URL
    init() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("clauntrol-\(UUID().uuidString)")
        live = root.appendingPathComponent("live")
        desktop = root.appendingPathComponent("desktop/a/b")
        try FileManager.default.createDirectory(at: live, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: desktop, withIntermediateDirectories: true)
    }
    func addLive(pid: Int, host: String?, status: String = "idle", name: String = "live name") throws {
        var d: [String: Any] = ["pid": pid, "sessionId": "cli-\(pid)", "cwd": "/Users/x/proj\(pid)",
                                "status": status, "name": name, "updatedAt": 1_000_000 + pid]
        if let host { d["hostSessionId"] = host }
        try JSONSerialization.data(withJSONObject: d).write(to: live.appendingPathComponent("\(pid).json"))
    }
    func addDesktop(_ id: String, _ extra: [String: Any] = [:]) throws {
        var d: [String: Any] = ["sessionId": id, "title": "Title \(id)", "cwd": "/Users/x/work",
                                "isArchived": false, "lastFocusedAt": 2000, "lastTurnEdgeAt": 1000,
                                "lastActivityAt": 1000]
        d.merge(extra) { _, new in new }
        try JSONSerialization.data(withJSONObject: d).write(to: desktop.appendingPathComponent("\(id).json"))
    }
    func reader(dead: Set<Int32> = [], jobs: [Int32: Int] = [:]) -> SessionReader {
        SessionReader(liveDir: live, desktopDir: desktop.deletingLastPathComponent().deletingLastPathComponent(),
                      isAlive: { !dead.contains($0) }, shellJobs: { jobs })
    }
}

let blocked: [String: Any] = ["status_category": "blocked", "status_detail": "detail", "needs_action": "Ship it?"]

@Test func busyWins() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a", status: "busy")
    try s.addDesktop("local_a", ["postTurnSummary": blocked])
    let rows = s.reader().load()
    #expect(rows.map(\.group) == [.working])
    #expect(rows[0].detail == "")
}

@Test func blockedIsNeedsYou() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a")
    try s.addDesktop("local_a", ["postTurnSummary": blocked])
    let row = try #require(s.reader().load().first)
    #expect(row.group == .needsYou)
    #expect(row.detail == "Ship it?")
    #expect(row.title == "Title local_a")
    #expect(row.folder == "work")
    #expect(row.link?.absoluteString == "claude://claude.ai/epitaxy/local_a")
}

@Test func staleSummaryIgnoredButWrapUpQuestionCounts() throws {
    let s = try Sandbox()
    var old = blocked; old["summarizes_uuid"] = "old"
    try s.addLive(pid: 1, host: "local_a")
    try s.addDesktop("local_a", ["postTurnSummary": old, "lastAssistantUuid": "new"])
    try s.addLive(pid: 2, host: "local_b")
    try s.addDesktop("local_b", ["postTurnSummary": old, "lastAssistantUuid": "new",
                                 "turnWrapUp": ["description": "d", "needsUser": "Go ahead?"]])
    let rows = Dictionary(uniqueKeysWithValues: s.reader().load().map { ($0.id, $0) })
    #expect(rows["local_a"]?.group == .idle)
    #expect(rows["local_b"]?.group == .needsYou)
    #expect(rows["local_b"]?.detail == "Go ahead?")
}

@Test func unseenWhenTurnEndedAfterFocus() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a")
    try s.addDesktop("local_a", ["lastFocusedAt": 1000, "lastTurnEdgeAt": 5000,
                                 "postTurnSummary": ["status_category": "completed", "status_detail": "all done"]])
    let row = try #require(s.reader().load().first)
    #expect(row.group == .unseen)
    #expect(row.detail == "all done")
}

@Test func deadPidDropped() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a"); try s.addDesktop("local_a")
    try s.addLive(pid: 2, host: "local_b"); try s.addDesktop("local_b")
    #expect(s.reader(dead: [2]).load().map(\.id) == ["local_a"])
}

@Test func malformedFileSkipped() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a"); try s.addDesktop("local_a")
    try Data("{\"pid\": 2, \"hostSess".utf8).write(to: s.live.appendingPathComponent("2.json"))
    try s.addLive(pid: 3, host: "local_c")
    try Data("not json".utf8).write(to: s.desktop.appendingPathComponent("local_c.json"))
    let rows = s.reader().load()
    #expect(Set(rows.map(\.id)) == ["local_a", "local_c"])
    #expect(rows.first { $0.id == "local_c" }?.title == "live name")
}

@Test func archivedDropped() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a")
    try s.addDesktop("local_a", ["isArchived": true])
    #expect(s.reader().load().isEmpty)
}

@Test func liveWithoutDesktopRecordListed() throws {
    let s = try Sandbox()
    try s.addLive(pid: 7, host: nil, name: "terminal session")
    let row = try #require(s.reader().load().first)
    #expect(row.title == "terminal session")
    #expect(row.folder == "proj7")
    #expect(row.group == .idle)
    #expect(row.link == nil)
}

@Test func sortedByGroupThenRecency() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_idle_old"); try s.addDesktop("local_idle_old", ["lastActivityAt": 10])
    try s.addLive(pid: 2, host: "local_idle_new"); try s.addDesktop("local_idle_new", ["lastActivityAt": 99])
    try s.addLive(pid: 3, host: "local_busy", status: "busy"); try s.addDesktop("local_busy")
    try s.addLive(pid: 4, host: "local_need"); try s.addDesktop("local_need", ["postTurnSummary": blocked])
    try s.addLive(pid: 5, host: "local_job"); try s.addDesktop("local_job")
    #expect(s.reader(jobs: [5: 1]).load().map(\.id)
        == ["local_busy", "local_job", "local_need", "local_idle_new", "local_idle_old"])
}

@Test func newDesktopRecordFoundAfterFirstLoad() throws {
    let s = try Sandbox()
    let reader = s.reader()
    try s.addLive(pid: 1, host: "local_a"); try s.addDesktop("local_a")
    _ = reader.load()
    try s.addLive(pid: 2, host: "local_b"); try s.addDesktop("local_b")
    #expect(Set(reader.load().map(\.title)) == ["Title local_a", "Title local_b"])
}

@Test func idleSessionWithShellJobIsBackground() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a")
    try s.addDesktop("local_a", ["postTurnSummary": ["status_category": "review_ready", "status_detail": "download 25%"]])
    let row = try #require(s.reader(jobs: [1: 2]).load().first)
    #expect(row.group == .background)
    #expect(row.backgroundJobs == 2)
    #expect(row.detail == "download 25%")
}

@Test func blockedSessionWithShellJobStaysNeedsYouButKeepsTheCount() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a"); try s.addDesktop("local_a", ["postTurnSummary": blocked])
    try s.addLive(pid: 2, host: "local_b", status: "busy"); try s.addDesktop("local_b")
    let rows = Dictionary(uniqueKeysWithValues: s.reader(jobs: [1: 1, 2: 1]).load().map { ($0.id, $0) })
    #expect(rows["local_a"]?.group == .needsYou)
    #expect(rows["local_a"]?.backgroundJobs == 1)
    #expect(rows["local_b"]?.group == .working)
    #expect(rows["local_b"]?.backgroundJobs == 0)      // a busy session's shell is its current step
}

@Test func wrapUpQuestionPreferredOverSummaryParaphrase() throws {
    let s = try Sandbox()
    try s.addLive(pid: 1, host: "local_a")
    try s.addDesktop("local_a", ["postTurnSummary": blocked, "turnWrapUp": ["needsUser": "Go ahead with A–C?"]])
    #expect(s.reader().load().first?.detail == "Go ahead with A–C?")
}

@Test func shellJobsParsedFromProcessList() {
    let ps = """
      501 npm exec n8n-mcp
      501 /bin/zsh -c source /Users/x/.claude/shell-snapshots/snapshot-zsh-1-a.sh 2>/dev/null || true && sleep 9
      777 /bin/zsh -c source /Users/x/.claude/shell-snapshots/snapshot-zsh-2-b.sh && make
      777 /bin/zsh -c source /Users/x/.claude/shell-snapshots/snapshot-zsh-3-c.sh && make test
        1 /sbin/launchd
    garbage line
    """
    #expect(SessionReader.parseShellJobs(ps) == [501: 1, 777: 2])
}
