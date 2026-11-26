import Foundation
import Testing
@testable import ClauntrolCore

private func tempDir() throws -> URL {
    let dir = FileManager.default.temporaryDirectory.appendingPathComponent("sl-\(UUID().uuidString)")
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    return dir
}

private let input = """
{"session_id":"s","model":{"id":"m"},"rate_limits":{"five_hour":{"used_percentage":39,"resets_at":1800003600},
 "seven_day":{"used_percentage":60.5,"resets_at":1800300000}}}
"""

@Test func recordsAndReadsLimitsFromStatusLineInput() throws {
    let file = try tempDir().appendingPathComponent("limits.json")
    #expect(StatusLineLimits.record(statusLineInput: Data(input.utf8), now: t0, to: file))
    let snap = try #require(StatusLineLimits.read(from: file, now: t0))
    #expect(snap.windows.map(\.label) == ["5-hour", "Weekly"])
    #expect(snap.windows.map(\.percent) == [39, 60.5])
    #expect(snap.windows[0].resetsAt == Date(timeIntervalSince1970: 1_800_003_600))
    #expect(snap.fetchedAt == t0)
    #expect(snap.headline?.id == "five_hour")
}

@Test func inputWithoutLimitsKeepsTheSavedOnes() throws {
    let file = try tempDir().appendingPathComponent("limits.json")
    StatusLineLimits.record(statusLineInput: Data(input.utf8), now: t0, to: file)
    #expect(!StatusLineLimits.record(statusLineInput: Data(#"{"session_id":"s"}"#.utf8), now: t0, to: file))
    #expect(!StatusLineLimits.record(statusLineInput: Data("not json".utf8), now: t0, to: file))
    #expect(StatusLineLimits.read(from: file, now: t0)?.windows.count == 2)
}

@Test func windowsPastTheirResetAreDropped() throws {
    let file = try tempDir().appendingPathComponent("limits.json")
    StatusLineLimits.record(statusLineInput: Data(input.utf8), now: t0, to: file)
    let later = Date(timeIntervalSince1970: 1_800_003_600)
    #expect(StatusLineLimits.read(from: file, now: later)?.windows.map(\.id) == ["seven_day"])
    #expect(StatusLineLimits.read(from: file, now: Date(timeIntervalSince1970: 1_900_000_000)) == nil)
    #expect(StatusLineLimits.read(from: file.deletingLastPathComponent().appendingPathComponent("missing.json"), now: t0) == nil)
}

@Test func connectKeepsOtherSettingsAndThePreviousStatusLine() throws {
    let dir = try tempDir()
    let settingsFile = dir.appendingPathComponent("settings.json")
    let original = #"{"model":"opus","statusLine":{"type":"command","command":"~/bin/my-line.sh","padding":1},"hooks":{"x":[1]}}"#
    try Data(original.utf8).write(to: settingsFile)
    let s = ClaudeSettings(settingsFile: settingsFile, previousFile: dir.appendingPathComponent("prev.json"))
    #expect(!s.isConnected())

    try s.connect(executable: "/Applications/Clauntrol.app/Contents/MacOS/Clauntrol")
    #expect(s.isConnected())
    #expect(s.previousCommand() == "~/bin/my-line.sh")
    let after = try #require(try JSONSerialization.jsonObject(with: Data(contentsOf: settingsFile)) as? [String: Any])
    let line = try #require(after["statusLine"] as? [String: Any])
    #expect(line["command"] as? String == #""/Applications/Clauntrol.app/Contents/MacOS/Clauntrol" --statusline"#)
    #expect(line["padding"] as? Int == 1)
    #expect(after["model"] as? String == "opus")
    #expect(after["hooks"] != nil)
    #expect(FileManager.default.fileExists(atPath: dir.appendingPathComponent("settings.json.before-clauntrol").path))

    // Connecting again must not record Clauntrol itself as "previous".
    try s.connect(executable: "/Applications/Clauntrol.app/Contents/MacOS/Clauntrol")
    #expect(s.previousCommand() == "~/bin/my-line.sh")

    try s.disconnect()
    #expect(!s.isConnected())
    let restored = try #require(try JSONSerialization.jsonObject(with: Data(contentsOf: settingsFile)) as? [String: Any])
    #expect((restored["statusLine"] as? [String: Any])?["command"] as? String == "~/bin/my-line.sh")
    #expect(s.previousCommand() == nil)
}

@Test func connectWithoutSettingsFileOrStatusLine() throws {
    let dir = try tempDir()
    let s = ClaudeSettings(settingsFile: dir.appendingPathComponent("settings.json"), previousFile: dir.appendingPathComponent("prev.json"))
    try s.connect(executable: "/x/Clauntrol")
    #expect(s.isConnected())
    #expect(s.previousCommand() == nil)
    try s.disconnect()
    let after = try #require(try JSONSerialization.jsonObject(with: Data(contentsOf: s.settingsFile)) as? [String: Any])
    #expect(after["statusLine"] == nil)
}

@Test func unreadableSettingsAreNotOverwritten() throws {
    let dir = try tempDir()
    let settingsFile = dir.appendingPathComponent("settings.json")
    try Data("{ broken".utf8).write(to: settingsFile)
    let s = ClaudeSettings(settingsFile: settingsFile, previousFile: dir.appendingPathComponent("prev.json"))
    #expect(throws: ClaudeSettings.Failure.unreadableSettings) { try s.connect(executable: "/x/Clauntrol") }
    #expect(try String(contentsOf: settingsFile, encoding: .utf8) == "{ broken")
}
