import XCTest
@testable import JarvisCore

final class FeedbackTests: XCTestCase {
    func testTheFormIsFilledInWithNothingPersonal() throws {
        let system = Feedback.system(version: "1.1.1", macOS: OperatingSystemVersion(majorVersion: 26, minorVersion: 5, patchVersion: 0), model: Feedback.modelName(.custom, openRouterModelID: "x"))
        XCTAssertEqual(system, "Benson 1.1.1, macOS 26.5, local or custom model")
        let url = Feedback.bug.url(system: system)
        XCTAssertEqual(url.absoluteString, "https://github.com/kenveroworks/benson/issues/new?template=bug.yml&system=Benson%201.1.1,%20macOS%2026.5,%20local%20or%20custom%20model")
        XCTAssertEqual(Feedback.modelName(.openRouter, openRouterModelID: OpenRouterCatalog.haikuModel), "Claude Haiku 5.5 on OpenRouter")
    }
}
