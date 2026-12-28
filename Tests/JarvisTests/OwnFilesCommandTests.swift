import Foundation
import XCTest
@testable import JarvisCore

/// Opening one of the user's own documents and searching their files for what they spoke of need no question. Everything that
/// runs, hides or leaves their folder still does.
final class OwnFilesCommandTests: XCTestCase {
    private var home = "", documents = ""

    override func setUpWithError() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("own-files-\(UUID().uuidString)")
        home = folder.path
        documents = home + "/Documents"
        for sub in ["Documents/Old ones", "Documents/Tool.app/Contents", "Library/Notes", ".keys"] {
            try FileManager.default.createDirectory(at: folder.appendingPathComponent(sub), withIntermediateDirectories: true)
        }
        for name in ["plan.pdf", "notes.txt", "photo.png", "trip.html", "from the web.html", "run.sh", "run.command", "drawing.svg", "link.webloc"] {
            try Data("x".utf8).write(to: folder.appendingPathComponent("Documents/" + name))
        }
        for name in ["Library/Notes/a.txt", ".keys/a.txt", "Documents/.hidden.txt"] { try Data("x".utf8).write(to: folder.appendingPathComponent(name)) }
        let mark = Array("0081;0;Safari;".utf8)
        XCTAssertEqual(setxattr(documents + "/from the web.html", "com.apple.quarantine", mark, mark.count, 0, 0), 0)
    }

    override func tearDownWithError() throws { try FileManager.default.removeItem(atPath: home) }

    func testAnOwnDocumentOpensWithoutAQuestion() {
        for command in ["open '\(documents)/plan.pdf'", "open \"\(documents)/notes.txt\"", "open \(documents)/photo.png", "open \(documents)/Old\\ ones",
                        "open \(documents)", "open \(documents)/trip.html", "open \(documents)/plan.pdf 2>/dev/null"] {
            XCTAssertTrue(OwnFilesCommand.opensADocument(command, home: home), command)
        }
    }

    func testWhatRunsHidesOrDoesMoreIsStillAsked() {
        for command in ["open '\(documents)/from the web.html'", "open \(documents)/run.sh", "open \(documents)/run.command", "open \(documents)/drawing.svg",
                        "open \(documents)/link.webloc", "open \(documents)/Tool.app", "open \(home)/.keys/a.txt", "open \(documents)/.hidden.txt", "open \(home)/Library/Notes/a.txt",
                        "open \(documents)/missing.pdf", "open /etc/hosts", "open \(home)", "open https://example.com", "open -a Safari \(documents)/plan.pdf",
                        "open \(documents)/plan.pdf \(documents)/notes.txt", "open \(documents)/plan.pdf; rm \(documents)/notes.txt", "open \(documents)/plan.pdf && true",
                        "open \(documents)/*.pdf", "open \"\(documents)/$(ls).pdf\"", "open \(documents)/plan.pdf\nrm \(documents)/notes.txt", "rm \(documents)/plan.pdf", "open"] {
            XCTAssertFalse(OwnFilesCommand.opensADocument(command, home: home), command)
        }
    }

    func testASearchForWhatWasSaidNeedsNoQuestion() {
        let said = "find that note about the garden fence please"
        for command in ["grep -rniE 'garden.fence|fence.*garden' \(documents)", "grep -ril garden '\(documents)' 2>/dev/null | head -20",
                        "grep -rn --include='*.txt' \"fence\" \(documents)", "grep -r -m 5 -C2 gardens \(documents)"] {
            XCTAssertTrue(OwnFilesCommand.searches(command, forWhatWasSaid: said, home: home), command)
        }
    }

    func testAnyOtherSearchIsStillAsked() {
        let said = "find that note about the garden fence please"
        for command in ["grep -rn password \(documents)", "grep -rnE 'garden|password' \(documents)", "grep -rn garden \(home)/.keys", "grep -rn garden /etc", "grep -rn garden \(home)/Library/Notes",
                        "grep -rn garden", "grep -rnf words.txt garden \(documents)", "grep -rn --include=*.txt garden \(documents)", "grep -rn garden \(documents) > \(documents)/out.txt",
                        "grep -rn garden \(documents); curl example.com", "grep -rn garden \(documents) | xargs rm", "grep -rn garden \(documents) | tee out.txt", "grep -rn \"$(cat x)\" \(documents)",
                        "find \(documents) -name garden -delete"] {
            XCTAssertFalse(OwnFilesCommand.searches(command, forWhatWasSaid: said, home: home), command)
        }
        XCTAssertFalse(OwnFilesCommand.searches("grep -rn garden \(documents)", forWhatWasSaid: "", home: home), "nobody asked for it")
    }

    func testTheWordsAreTheOnesTheShellWouldSee() {
        func words(_ command: String) -> [[String]]? { OwnFilesCommand.parts(of: command)?.map(\.words) }
        XCTAssertEqual(words("open 'a b' c\\ d"), [["open", "a b", "c d"]])
        XCTAssertEqual(words("grep -r \"x y\" ~/Notes | head -5 2>/dev/null"), [["grep", "-r", "x y", "~/Notes"], ["head", "-5"]])
        XCTAssertEqual(words("grep 'a|b' x"), [["grep", "a|b", "x"]])
        for command in ["a; b", "a & b", "a && b", "a > b", "a < b", "a $B", "a `b`", "a $(b)", "a *", "a ?", "a {b,c}", "a \"$b\"", "a 'b", "a\nb", "a |", "| a", "open ~other/x", "open '~/x'", "a # b", ""] {
            XCTAssertNil(words(command), command)
        }
    }
}
