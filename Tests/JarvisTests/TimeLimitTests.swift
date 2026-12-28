import XCTest
@testable import JarvisCore

/// Looking for a text in the picture once held a step up for 26 seconds on a newly set up Mac.
final class TimeLimitTests: XCTestCase {
    func testWorkInTimeGivesItsAnswer() async throws {
        let limit = TimeLimit(seconds: 5), answer = try await limit.within { "Save" }
        XCTAssertEqual(answer, "Save")
        let nothing: String? = try await limit.within { nil }
        XCTAssertNil(nothing)
        XCTAssertFalse(limit.isBehind)
    }

    func testAnErrorIsPassedOn() async {
        struct Broken: Error {}
        do {
            let _: String? = try await TimeLimit(seconds: 5).within { throw Broken() }
            XCTFail("no error")
        } catch { XCTAssertTrue(error is Broken) }
    }

    func testNobodyWaitsLongerThanTheLimitAndTheWorkIsStillFinished() async throws {
        let limit = TimeLimit(seconds: 0.1), began = ProcessInfo.processInfo.systemUptime
        let answer: String? = try await limit.within {
            usleep(700_000)
            return "Save"
        }
        XCTAssertNil(answer)
        XCTAssertLessThan(ProcessInfo.processInfo.systemUptime - began, 0.6)
        XCTAssertTrue(limit.isBehind, "it goes on")
        for _ in 0..<60 where limit.isBehind { try await Task.sleep(nanoseconds: 50_000_000) }
        XCTAssertFalse(limit.isBehind)
    }
}
