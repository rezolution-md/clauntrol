import Foundation

/// Decides when the limits may be fetched, so the app never hammers the usage service.
/// Automatic fetches keep a minimum gap and back off after a "too many requests" reply;
/// a manual refresh skips the back-off but still cannot fire more than once every few seconds.
public struct FetchPacer {
    public enum Outcome { case success, rateLimited, failed }

    let minGap: TimeInterval
    let manualGap: TimeInterval
    let baseBackoff: TimeInterval
    let maxBackoff: TimeInterval
    private var lastAttempt: Date?
    private var backoff: TimeInterval = 0
    /// Automatic fetches are held until this time after a rate-limit reply.
    public private(set) var heldUntil: Date?

    public init(minGap: TimeInterval = 60, manualGap: TimeInterval = 10,
                baseBackoff: TimeInterval = 300, maxBackoff: TimeInterval = 1800) {
        self.minGap = minGap
        self.manualGap = manualGap
        self.baseBackoff = baseBackoff
        self.maxBackoff = maxBackoff
    }

    /// Returns true and notes the attempt if a fetch may start now.
    public mutating func begin(now: Date, manual: Bool) -> Bool {
        if let last = lastAttempt, now.timeIntervalSince(last) < (manual ? manualGap : minGap) { return false }
        if !manual, let heldUntil, now < heldUntil { return false }
        lastAttempt = now
        return true
    }

    public mutating func finish(_ outcome: Outcome, now: Date) {
        switch outcome {
        case .success:
            backoff = 0
            heldUntil = nil
        case .rateLimited:
            backoff = backoff == 0 ? baseBackoff : min(backoff * 2, maxBackoff)
            heldUntil = now.addingTimeInterval(backoff)
        case .failed:
            break
        }
    }
}
