import Foundation

/// When Benson last asked the user something. What they say next is the answer, and it still is with its second half joined
/// to it.
struct OpenQuestion {
    /// How long after its question the next words are the answer.
    static let answerWindowSeconds: TimeInterval = 45

    private(set) var askedAt: Date?
    /// The command that took the question, as its answer.
    private var taken: (by: UUID, askedAt: Date?)?

    mutating func ask(at now: Date) { askedAt = now }

    mutating func take(by task: UUID) {
        taken = (task, askedAt)
        askedAt = nil
    }

    /// The command is about to start over with more words. It may not have taken the question yet.
    mutating func giveBack(from task: UUID) {
        guard let taken, taken.by == task else { return }
        askedAt = taken.askedAt
    }

    mutating func close() { (askedAt, taken) = (nil, nil) }

    func isAnswered(at now: Date) -> Bool {
        askedAt.map { (0...Self.answerWindowSeconds).contains(now.timeIntervalSince($0)) } ?? false
    }
}
