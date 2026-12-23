import AppKit
import Vision
import XCTest
@testable import JarvisCore

/// Placing a press by its label on a screen known only from a picture: the button must win over the same word in
/// the text that explains it.
final class OnScreenLabelTests: XCTestCase {

    // MARK: - Rules, on lines as they were read

    /// A line of text at a place, with 7 points per character and 16 points of height. Two or more spaces in a row
    /// are a gap between two controls that were read as one line.
    private func line(_ text: String, x: CGFloat = 40, y: CGFloat, height: CGFloat = 16) -> ScreenTextLine {
        let step = height * 7 / 16
        var words: [ScreenTextLine.Word] = []
        for word in text.split(separator: " ") {
            let from = text.distance(from: text.startIndex, to: word.startIndex)
            words.append(.init(
                range: word.startIndex..<word.endIndex,
                frame: CGRect(x: x + CGFloat(from) * step, y: y, width: CGFloat(word.count) * step, height: height)
            ))
        }
        return ScreenTextLine(
            text: text, frame: CGRect(x: x, y: y, width: CGFloat(text.count) * step, height: height), confidence: 0.9, words: words
        )
    }

    private func pick(_ query: String, _ lines: [ScreenTextLine], near: CGPoint? = nil) -> OCRHit? {
        OnScreenLabelSearch.best(OnScreenLabelSearch.matches(query, in: lines), nearPoint: near)
    }

    func testAControlsLabelWinsOverTheSameWordInText() throws {
        // (label asked for, the text, the control as it was read)
        let screens: [(String, String, String)] = [
            ("Save", "Do you want to save the changes you made?", "Save"),
            ("Delete", "If you delete this list, everyone loses access to it.", "Delete…"),
            ("Reply", "Your reply will be sent to all 14 people", "↩ Reply"),
            ("Export", "Choose where the export should be stored.", "Export as PDF"),
            ("Continue", "To continue, accept the terms.", "[Continue]"),
            ("Sign in", "You need to sign in before you can post a comment", "Sign in >"),
            ("Speichern", "Möchtest du die Änderungen speichern, bevor du das Fenster schließt?", "Speichern"),
            ("削除", "この写真を削除しますか？", "削除"),
            ("Turn Off", "When you turn off sync, new photos stay on this device.", "Turn Off"),
        ]
        for (label, text, control) in screens {
            // The pointer rests on the sentence, so the nearest match is the wrong one.
            let hit = try XCTUnwrap(pick(label, [line(text, y: 100), line(control, x: 300, y: 160)], near: CGPoint(x: 120, y: 105)), label)
            XCTAssertEqual(hit.center.y, 168, label)
            XCTAssertFalse(hit.isInsideLongerText, label)
        }
    }

    func testARowOfButtonsReadAsOneLineIsTakenApart() throws {
        let row = line("Don't Save      Cancel      Save", x: 200, y: 200)
        let text = line("Save your work before the meeting starts, or it is lost.", x: 200, y: 100)
        let save = try XCTUnwrap(pick("Save", [text, row], near: CGPoint(x: 210, y: 105)))
        XCTAssertEqual(save.center, CGPoint(x: 200 + 28 * 7 + 14, y: 208), "the last button, not \"Don't Save\"")
        XCTAssertEqual(try XCTUnwrap(pick("Cancel", [text, row])).standing, .alone)
    }

    func testALastWordWrappedOntoItsOwnLineIsStillText() throws {
        // Left-aligned and centred text, both with the wrapped word right under the line it belongs to.
        for x: CGFloat in [40, 40 + (38 * 7 - 7 * 7) / 2] {
            let lines = [line("Are you sure that you really want to  ", y: 100), line("archive", x: x, y: 120), line("Archive", x: 300, y: 180)]
            XCTAssertEqual(try XCTUnwrap(pick("Archive", lines, near: CGPoint(x: x, y: 125))).center.y, 188)
        }
        // A menu row has room around it, whatever the row above says.
        let menu = [line("Save all of the open documents", y: 100), line("Save", y: 128)]
        XCTAssertEqual(try XCTUnwrap(pick("Save", menu)).standing, .alone)
    }

    func testTheQuestionIsNotItsButton() throws {
        let lines = [line("Empty trash?", y: 100), line("Empty trash", x: 300, y: 160)]
        XCTAssertEqual(try XCTUnwrap(pick("Empty Trash", lines, near: CGPoint(x: 60, y: 105))).center.y, 168)
    }

    func testLettersInsideAnotherWordComeLast() throws {
        let lines = [line("Book", y: 100), line("Is that ok for you?", y: 140)]
        XCTAssertEqual(try XCTUnwrap(pick("OK", lines, near: CGPoint(x: 50, y: 105))).center.y, 148)
        XCTAssertEqual(try XCTUnwrap(pick("OK", [line("Book", y: 100)])).standing, .partOfWord)
    }

    func testBetweenEqualsTheNearestWinsAsBefore() throws {
        let lines = [line("Edit", y: 100), line("Edit", y: 400), line("You can edit both entries.", y: 340)]
        XCTAssertEqual(try XCTUnwrap(pick("Edit", lines, near: CGPoint(x: 40, y: 390))).center.y, 408)
        XCTAssertEqual(try XCTUnwrap(pick("Edit", lines, near: CGPoint(x: 40, y: 90))).center.y, 108)
    }

    func testAWordOnlyFoundInTextIsReportedAsSuch() throws {
        let hit = try XCTUnwrap(pick("terms of service", [line("By going on you accept the Terms of Service and the rules.", y: 100)]))
        XCTAssertTrue(hit.isInsideLongerText)
        XCTAssertEqual(hit.text, "Terms of Service")
        let button = try XCTUnwrap(pick("account", [line("Delete account", y: 100)]))
        XCTAssertEqual(button.label, "Delete account", "the safety check needs the whole label")
    }

    // MARK: - Real pictures, read by Vision

    /// Draws text and buttons into a picture that is never shown.
    private func picture(text: String, buttons: [(title: String, x: CGFloat)], scale: CGFloat = 2) throws -> CGImage {
        let size = CGSize(width: 640, height: 260)
        let context = try XCTUnwrap(CGContext(
            data: nil, width: Int(size.width * scale), height: Int(size.height * scale), bitsPerComponent: 8, bytesPerRow: 0,
            space: try XCTUnwrap(CGColorSpace(name: CGColorSpace.sRGB)), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ))
        context.scaleBy(x: scale, y: scale)
        context.setFillColor(CGColor(gray: 0.96, alpha: 1))
        context.fill(CGRect(origin: .zero, size: size))
        NSGraphicsContext.saveGraphicsState()
        defer { NSGraphicsContext.restoreGraphicsState() }
        NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
        (text as NSString).draw(
            in: CGRect(x: 40, y: 150, width: 560, height: 70),
            withAttributes: [.font: NSFont.systemFont(ofSize: 14), .foregroundColor: NSColor.black]
        )
        for button in buttons {
            let box = CGRect(x: button.x, y: 40, width: 120, height: 32)
            context.setFillColor(CGColor(red: 0.1, green: 0.4, blue: 0.9, alpha: 1))
            context.addPath(CGPath(roundedRect: box, cornerWidth: 7, cornerHeight: 7, transform: nil))
            context.fillPath()
            let attributes: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 14, weight: .medium), .foregroundColor: NSColor.white]
            let width = (button.title as NSString).size(withAttributes: attributes).width
            (button.title as NSString).draw(at: CGPoint(x: box.midX - width / 2, y: 47), withAttributes: attributes)
        }
        return try XCTUnwrap(context.makeImage())
    }

    func testTheButtonIsFoundInARealPicture() throws {
        let bounds = CGRect(x: 0, y: 0, width: 640, height: 260)
        let screens: [(label: String, text: String, buttons: [(title: String, x: CGFloat)])] = [
            ("Save", "Do you want to save the changes you made to this document?", [("Don't Save", 180), ("Cancel", 320), ("Save", 460)]),
            ("Leave", "If you leave now, your answers are gone and you have to start over.", [("Stay", 320), ("Leave", 460)]),
            ("Archive", "Old chats move to the archive after a month. You can also archive them yourself.", [("Not Now", 320), ("Archive…", 460)]),
            ("Install", "The new version is ready. It takes a few minutes to install and restarts the app.", [("Later", 320), ("Install Update", 460)]),
        ]
        for screen in screens {
            let image = try picture(text: screen.text, buttons: screen.buttons)
            for level in [VNRequestTextRecognitionLevel.fast, .accurate] {
                let hit = try XCTUnwrap(ScreenVisionEngine.shared.findText(
                    screen.label, in: image, logicalBounds: bounds, nearPoint: CGPoint(x: 100, y: 50), recognitionLevel: level, asLabel: true
                ), screen.label)
                XCTAssertTrue(CGRect(x: 460, y: 180, width: 120, height: 50).contains(hit.center), "\(screen.label) \(level): \(hit)")
            }
        }
    }
}
