import Foundation
import Testing
@testable import ClauntrolCore

@Test func automaticFetchesKeepAMinimumGap() {
    var pacer = FetchPacer()
    let r1 = pacer.begin(now: t0, manual: false)
    #expect(r1)
    let r2 = pacer.begin(now: t0.addingTimeInterval(59), manual: false)
    #expect(!r2)
    let r3 = pacer.begin(now: t0.addingTimeInterval(60), manual: false)
    #expect(r3)
}

@Test func rateLimitBacksOffAndDoubles() {
    var pacer = FetchPacer()
    let r4 = pacer.begin(now: t0, manual: false)
    #expect(r4)
    pacer.finish(.rateLimited, now: t0)
    #expect(pacer.heldUntil == t0.addingTimeInterval(300))
    let r5 = pacer.begin(now: t0.addingTimeInterval(299), manual: false)
    #expect(!r5)
    let r6 = pacer.begin(now: t0.addingTimeInterval(300), manual: false)
    #expect(r6)
    pacer.finish(.rateLimited, now: t0.addingTimeInterval(300))
    #expect(pacer.heldUntil == t0.addingTimeInterval(900))
    for _ in 0..<5 { pacer.finish(.rateLimited, now: t0) }
    #expect(pacer.heldUntil == t0.addingTimeInterval(1800))      // capped at 30 minutes
}

@Test func successClearsTheBackOff() {
    var pacer = FetchPacer()
    _ = pacer.begin(now: t0, manual: false)
    pacer.finish(.rateLimited, now: t0)
    pacer.finish(.success, now: t0)
    #expect(pacer.heldUntil == nil)
    let r7 = pacer.begin(now: t0.addingTimeInterval(60), manual: false)
    #expect(r7)
}

@Test func manualRefreshSkipsBackOffButNotTheShortGap() {
    var pacer = FetchPacer()
    _ = pacer.begin(now: t0, manual: false)
    pacer.finish(.rateLimited, now: t0)
    let r8 = pacer.begin(now: t0.addingTimeInterval(5), manual: true)
    #expect(!r8)
    let r9 = pacer.begin(now: t0.addingTimeInterval(10), manual: true)
    #expect(r9)
}

@Test func otherFailuresDoNotHoldFetches() {
    var pacer = FetchPacer()
    _ = pacer.begin(now: t0, manual: false)
    pacer.finish(.failed, now: t0)
    #expect(pacer.heldUntil == nil)
}

@Test func snapshotSurvivesSavingAndLoading() throws {
    let snap = UsageSnapshot(windows: [LimitWindow(id: "five_hour", label: "5-hour", percent: 88, resetsAt: t0)],
                             extraUsage: nil, fetchedAt: t0)
    let back = try JSONDecoder().decode(UsageSnapshot.self, from: JSONEncoder().encode(snap))
    #expect(back == snap)
}
