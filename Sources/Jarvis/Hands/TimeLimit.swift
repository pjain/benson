import Foundation
import os

/// For work that macOS sometimes takes very long over and that cannot be broken off.
final class TimeLimit: Sendable {
    let seconds: Double
    private let behind = OSAllocatedUnfairLock(initialState: 0)

    init(seconds: Double) { self.seconds = seconds }

    /// Something that nobody waits for any more is still going on.
    var isBehind: Bool { behind.withLock { $0 > 0 } }

    /// What `work` gives, or nil when it takes longer. It goes on then.
    func within<T: Sendable>(_ work: @escaping @Sendable () async throws -> T?) async throws -> T? {
        let isOver = OSAllocatedUnfairLock(initialState: false), behind = behind, seconds = seconds
        return try await withCheckedThrowingContinuation { answer in
            /// True for the first of the two.
            @Sendable func isFirst() -> Bool {
                isOver.withLock { was in
                    defer { was = true }
                    return !was
                }
            }
            Task.detached(priority: .high) {
                let result: Result<T?, Error>
                do { result = .success(try await work()) } catch { result = .failure(error) }
                if isFirst() { answer.resume(with: result) } else { behind.withLock { $0 -= 1 } }
            }
            Task.detached(priority: .high) {
                try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
                guard isFirst() else { return }
                behind.withLock { $0 += 1 }
                answer.resume(returning: nil)
            }
        }
    }
}
