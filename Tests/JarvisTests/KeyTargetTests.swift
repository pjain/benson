import XCTest
@testable import JarvisCore

/// Keys that would go to another app than the one the step is for.
final class KeyTargetTests: XCTestCase {
    private let finder = KeyTargetPolicy.finder

    func testNothingIsTypedOverTheNameOfAChosenFolder() {
        for field in [nil, false] as [Bool?] {
            let why = KeyTargetPolicy.typingRefusal(app: "Finder", bundleID: finder, field: field, cameByPress: "Calculator")
            XCTAssertEqual(why?.contains("open Calculator again"), true, "\(String(describing: why))")
            XCTAssertNotNil(KeyTargetPolicy.enterRefusal(bundleID: finder, field: field, answersDialog: false))
        }
        XCTAssertNotNil(KeyTargetPolicy.typingRefusal(app: "Finder", bundleID: finder, field: nil, cameByPress: nil), "also when no press led there")
    }

    func testAFieldOrADialogInTheFinderTakesKeys() {
        XCTAssertNil(KeyTargetPolicy.typingRefusal(app: "Finder", bundleID: finder, field: true, cameByPress: nil), "its search, or a name being changed")
        XCTAssertNil(KeyTargetPolicy.enterRefusal(bundleID: finder, field: true, answersDialog: false), "a new name is confirmed with Return")
        XCTAssertNil(KeyTargetPolicy.enterRefusal(bundleID: finder, field: nil, answersDialog: true), "a question that Return answers")
    }

    /// "Rename the file": the model presses the file, then Return, and types the new name. When this was refused, it took five
    /// replies and a script in place of two.
    func testReturnOpensTheNameOfAFileThatWasJustChosenInTheFinder() {
        for field in [nil, false] as [Bool?] {
            XCTAssertNil(KeyTargetPolicy.enterRefusal(bundleID: finder, field: field, answersDialog: false, chosenHere: true))
            XCTAssertNotNil(KeyTargetPolicy.enterRefusal(bundleID: finder, field: field, answersDialog: false, chosenHere: false), "a click beside a small window led there")
        }
        XCTAssertNotNil(KeyTargetPolicy.typingRefusal(app: "Finder", bundleID: finder, field: false, cameByPress: nil), "without a name that is being changed, nothing is typed")
    }

    func testOtherAppsTakeKeysUnlessAPressWentThereByMistake() {
        XCTAssertNil(KeyTargetPolicy.typingRefusal(app: "Pages", bundleID: "com.apple.iWork.Pages", field: nil, cameByPress: nil))
        XCTAssertNil(KeyTargetPolicy.typingRefusal(app: "Notes", bundleID: "com.apple.Notes", field: true, cameByPress: "Calculator"), "the press was into its text")
        XCTAssertEqual(KeyTargetPolicy.typingRefusal(app: "Preview", bundleID: "com.apple.Preview", field: nil, cameByPress: "Calculator")?.contains("went to Preview and not to Calculator"), true)
        XCTAssertNil(KeyTargetPolicy.enterRefusal(bundleID: "com.apple.calculator", field: nil, answersDialog: false))
    }
}
