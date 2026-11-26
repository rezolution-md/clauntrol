import Foundation
import Testing
@testable import ClauntrolCore

let t0 = Date(timeIntervalSince1970: 1_800_000_000)

@Test func parsesKnownWindowsInOrder() throws {
    let json = """
    {"seven_day_opus":{"utilization":20,"resets_at":"2027-01-15T10:00:00+00:00"},
     "seven_day":{"utilization":52.5,"resets_at":"2027-01-15T10:00:00+00:00"},
     "five_hour":{"utilization":70,"resets_at":"2027-01-15T09:27:00+00:00"}}
    """
    let snap = try UsageParser.parse(Data(json.utf8), now: t0)
    #expect(snap.windows.map(\.label) == ["5-hour", "Weekly", "Weekly · Opus"])
    #expect(snap.windows.map(\.percent) == [70, 52.5, 20])
    #expect(snap.headline?.id == "five_hour")
    #expect(snap.fetchedAt == t0)
    #expect(snap.extraUsage == nil)
}

@Test func nullAndForeignValuesIgnored() throws {
    let json = #"{"five_hour":{"utilization":1,"resets_at":null},"seven_day_opus":null,"note":"hi","flag":true,"iguana":{"x":1}}"#
    let snap = try UsageParser.parse(Data(json.utf8), now: t0)
    #expect(snap.windows.map(\.id) == ["five_hour"])
    #expect(snap.windows[0].resetsAt == nil)
}

@Test func unknownWindowGetsReadableLabel() throws {
    let json = #"{"monthly_team_pool":{"utilization":5},"seven_day_oauth_apps":{"utilization":3}}"#
    let snap = try UsageParser.parse(Data(json.utf8), now: t0)
    #expect(snap.windows.map(\.label) == ["Weekly · Oauth Apps", "Monthly Team Pool"])
}

@Test func extraUsageOnlyWhenEnabled() throws {
    let off = #"{"five_hour":{"utilization":1},"extra_usage":{"is_enabled":false,"utilization":40}}"#
    let on = #"{"five_hour":{"utilization":1},"extra_usage":{"is_enabled":true,"utilization":40}}"#
    #expect(try UsageParser.parse(Data(off.utf8), now: t0).extraUsage == nil)
    #expect(try UsageParser.parse(Data(on.utf8), now: t0).extraUsage?.percent == 40)
}

@Test func datesWithFractionalSecondsParse() throws {
    for stamp in ["2027-01-15T09:27:00.285Z", "2027-01-15T09:27:00.285123+00:00", "2027-01-15T09:27:00Z"] {
        let json = #"{"five_hour":{"utilization":1,"resets_at":"\#(stamp)"}}"#
        let date = try #require(try UsageParser.parse(Data(json.utf8), now: t0).windows[0].resetsAt)
        #expect(abs(date.timeIntervalSince1970 - 1_800_005_220) < 1, "\(stamp)")
    }
}

@Test func garbageThrows() {
    #expect(throws: UsageParser.NotUsage.self) { try UsageParser.parse(Data("<html>".utf8), now: t0) }
    #expect(throws: UsageParser.NotUsage.self) { try UsageParser.parse(Data(#"{"error":"nope"}"#.utf8), now: t0) }
}

@Test func limitsListWinsAndCarriesPerModelLimit() throws {
    let json = """
    {"five_hour":{"utilization":78.0,"resets_at":"2027-01-15T09:27:00+00:00"},
     "seven_day":{"utilization":53.0},"seven_day_opus":null,
     "extra_usage":{"is_enabled":false,"utilization":0.0},
     "limits":[
      {"kind":"session","percent":78,"resets_at":"2027-01-15T09:27:00.455739+00:00","scope":null},
      {"kind":"weekly_all","percent":53,"resets_at":null,"scope":null},
      {"kind":"weekly_scoped","percent":22,"resets_at":null,
       "scope":{"model":{"id":null,"display_name":"Fable"},"surface":null}},
      {"kind":"monthly_pool","percent":4,"scope":null},
      {"kind":"broken"}]}
    """
    let snap = try UsageParser.parse(Data(json.utf8), now: t0)
    #expect(snap.windows.map(\.label) == ["5-hour", "Weekly", "Weekly · Fable", "Monthly Pool"])
    #expect(snap.windows.map(\.percent) == [78, 53, 22, 4])
    #expect(snap.headline?.label == "5-hour")
    #expect(snap.windows[0].resetsAt != nil)
}

@Test func resetTextBoundaries() {
    #expect(resetText(nil, now: t0) == "")
    #expect(resetText(t0.addingTimeInterval(-5), now: t0) == "now")
    #expect(resetText(t0.addingTimeInterval(59), now: t0) == "1m")
    #expect(resetText(t0.addingTimeInterval(27 * 60), now: t0) == "27m")
    #expect(resetText(t0.addingTimeInterval(87 * 60), now: t0) == "1h 27m")
    #expect(resetText(t0.addingTimeInterval(62 * 3600), now: t0) == "2d 14h")
}

@Test func levelThresholds() {
    #expect(Level(percent: 79.9) == .normal)
    #expect(Level(percent: 80) == .warn)
    #expect(Level(percent: 94.9) == .warn)
    #expect(Level(percent: 95) == .critical)
}
