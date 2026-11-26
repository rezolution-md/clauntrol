import Foundation
import Testing
@testable import ClauntrolCore

let t0 = Date(timeIntervalSince1970: 1_800_000_000)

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
