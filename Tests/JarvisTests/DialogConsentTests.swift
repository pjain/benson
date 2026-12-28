import Foundation
import XCTest
@testable import JarvisCore

/// "OK" is judged by what the dialog around it says: Benson asks before it agrees to something that can hardly be
/// taken back, unless the user just asked for exactly that.
final class DialogConsentTests: XCTestCase {

    private func press(_ label: String, in dialog: String?, command: String = "", title: String? = nil, op: String = "press",
                       app: String = "Notes", tainted: Bool = false) -> SafetyRisk? {
        SafetyGate.evaluateRisk(
            for: ActionStep(op: op, label: label),
            frontmostApp: app,
            targetElementTitle: title ?? label,
            webTainted: tainted,
            outbound: SafetyOutboundContext(dialog: dialog.map { DialogFacts(text: $0) }, userCommand: command)
        )
    }

    private func key(_ key: String, defaultButton: String, in dialog: String?, command: String = "") -> SafetyRisk? {
        SafetyGate.evaluateRisk(
            for: ActionStep(op: "key", key: key),
            frontmostApp: "Notes",
            outbound: SafetyOutboundContext(dialog: dialog.map { DialogFacts(text: $0, defaultButton: defaultButton) }, userCommand: command)
        )
    }

    private let bin = "Empty the bin?\n14 notes will be permanently deleted."

    func testAPlainYesToSomethingThatCannotBeTakenBackAsksFirst() throws {
        for label in ["OK", "Yes", "Continue", "Confirm", "Proceed", "I understand", "Got it", "OK button", "Yes, go ahead"] {
            for op in ["press", "click", "ax_press", "ocr_click"] {
                XCTAssertNotNil(press(label, in: bin, command: "tidy up my notes", op: op), "\(label) \(op)")
            }
        }
        for dialog in [
            "Are you sure you want to delete “Holiday plan”?",
            "This will erase all data on the disk.",
            "Your message will be sent to 240 people.",
            "You will be charged $49.99 today.",
            "An item named “Report.pdf” already exists. Do you want to replace it with the one you’re moving?",
            "Submit your application?\nYou can’t change it afterwards.",
            "Your computer will restart to finish installing.",
            "This action cannot be undone.",
        ] {
            XCTAssertNotNil(press("OK", in: dialog, command: "sort this out for me"), dialog)
            XCTAssertNotNil(press("OK", in: dialog, command: "", app: "Safari", tainted: true), dialog)
        }
        let asked = try XCTUnwrap(press("OK", in: bin))
        XCTAssertFalse(asked.canAlwaysAllow)
        XCTAssertFalse(asked.hardBlocked)
    }

    /// Closing an app is no question. Throwing away what was not saved is one, unless the user said so.
    func testWhatWouldBeLostIsAskedAbout() throws {
        for button in ["Don't Save", "Don\u{2019}t Save", "Close Without Saving", "Discard Changes", "Discard", "Terminate", "Terminate Processes"] {
            for op in ["press", "click", "ax_press"] {
                XCTAssertNotNil(press(button, in: nil, command: "close this and open the news", op: op, app: "TextEdit"), button)
                XCTAssertNotNil(press(button, in: nil, command: "", op: op, app: "TextEdit", tainted: true), button)
            }
        }
        XCTAssertFalse(try XCTUnwrap(press("Don't Save", in: nil, app: "TextEdit")).canAlwaysAllow)
        for (button, said) in [("Don't Save", "close it and don't save"), ("Don\u{2019}t Save", "close that without saving it"), ("Discard Changes", "discard the changes"), ("Terminate", "press Terminate"),
                               ("Don't Save", "throw the draft away"), ("Terminate", "close the terminal and kill what runs in it")] {
            XCTAssertNil(press(button, in: nil, command: said, app: "TextEdit"), said)
        }
        for (button, said) in [("Don't Save", "close this"), ("Don't Save", "cancel that and close it"), ("Don't Save", "delete the last line and close the document"), ("Don't Save", "close it but don't forget to save"),
                               ("Don't Save", "don't close it without saving"), ("Discard Changes", "don't discard anything, just close it"), ("Terminate", "close the terminal without saving")] {
            XCTAssertNotNil(press(button, in: nil, command: said, app: "TextEdit"), said)
        }
        for button in ["Save", "Cancel", "Save Changes", "Close", "Keep Editing"] { XCTAssertNil(press(button, in: nil, command: "close this", app: "TextEdit"), button) }
    }

    func testWithoutTheDialogNothingAsked() {
        // What the gate knew before: only the name of the button.
        XCTAssertNil(press("OK", in: nil))
        XCTAssertNil(press("Continue", in: nil, app: "Safari", tainted: true))
        XCTAssertNil(key("return", defaultButton: "", in: nil))
    }

    func testNoQuestionWhenTheUserJustAskedForExactlyThat() {
        for (dialog, command) in [
            (bin, "empty the bin"),
            (bin, "delete all the notes in the bin"),
            ("Are you sure you want to delete “Holiday plan”?", "delete the holiday plan note"),
            ("Are you sure you want to delete “Holiday plan”?", "delete this note"),
            ("Your message will be sent to 240 people.", "write to everyone and send it to all of them"),
            ("You will be charged $49.99 today.", "buy it"),
            ("Do you want to replace the existing file?", "save it and replace the old one"),
            ("Your computer will restart to finish installing.", "restart the computer"),
            (bin, "click OK"),
            (bin, "press the OK button please"),
        ] {
            XCTAssertNil(press("OK", in: dialog, command: command), "\(dialog) | \(command)")
        }
    }

    func testStillAsksWhenTheUserAskedForLessOrHeldItBack() {
        for (dialog, command) in [
            (bin, "delete this note"),
            (bin, "don’t delete anything yet, just show me the bin"),
            ("Are you sure you want to delete “Holiday plan”?", "delete the shopping list"),
            ("All your files will be erased.", "delete the old photo"),
            ("Your account will be deleted.", "delete this message"),
            ("You will be charged $49.99 today.", "buy it if it is under $20"),
            ("You will be charged $49.99 today.", "delete my basket"),
            ("Your message will be sent to 240 people.", "delete the draft"),
        ] {
            XCTAssertNotNil(press("OK", in: dialog, command: command), "\(dialog) | \(command)")
        }
    }

    func testOrdinaryDialogsStayQuick() {
        for dialog in [
            "The file was deleted.",
            "Your message has been sent.",
            "Settings saved.",
            "The photo could not be deleted because it is in use.",
            "“Maps” would like to send you notifications.",
            "We use cookies to make this site better. You can remove them at any time.",
            "Your changes will be saved.",
            "Are you sure you want to leave this page?",
            "Update available. Version 4.2 brings faster search.",
            "Deleting old notes is easy: swipe left on a note.",
            "Sending 3 files",
            "We will send you an email with a link.",
            "Nothing will be deleted.",
            "Welcome back, Sam!",
            "",
        ] {
            for label in ["OK", "Yes", "Continue", "Got it"] {
                XCTAssertNil(press(label, in: dialog), "\(label): \(dialog)")
            }
            XCTAssertNil(key("return", defaultButton: "OK", in: dialog), dialog)
        }
    }

    func testTheWayOutNeverAsks() {
        for label in ["Cancel", "No", "Not now", "Keep it", "Close", "Go back"] {
            XCTAssertNil(press(label, in: bin), label)
        }
        XCTAssertNil(press("OK", in: bin, title: "Cancel"), "the button that is really there decides")
        XCTAssertNotNil(press("the confirm button", in: bin, title: "OK"))
    }

    func testReturnCountsAsTheDefaultButton() {
        for combo in ["return", "enter", "cmd+return"] {
            XCTAssertNotNil(key(combo, defaultButton: "OK", in: bin), combo)
        }
        XCTAssertNotNil(key("return", defaultButton: "", in: bin), "nobody says which button it is")
        XCTAssertNil(key("return", defaultButton: "Cancel", in: bin), "Return would leave the dialog")
        XCTAssertNotNil(key("return", defaultButton: "Delete", in: bin), "the same as clicking Delete")
        XCTAssertNotNil(key("space", defaultButton: "OK", in: bin))
        for other in ["escape", "tab", "shift+return", "down"] {
            XCTAssertNil(key(other, defaultButton: "OK", in: bin), other)
        }
        XCTAssertNil(key("return", defaultButton: "OK", in: bin, command: "delete all of them"))
        let typed = SafetyGate.evaluateRisk(
            for: ActionStep(op: "type_text", text: "yes\n"), frontmostApp: "Notes",
            outbound: SafetyOutboundContext(dialog: DialogFacts(text: bin, defaultButton: "OK"))
        )
        XCTAssertNotNil(typed, "a line break in typed text presses Return")
    }

    func testTheCardSaysWhatTheWindowSays() throws {
        let asked = try XCTUnwrap(press("OK", in: "Empty the bin?\nAll 14 notes will be deleted. This can’t be undone."))
        let copy = ConfirmCopy(summary: asked.summary, reason: asked.reason, preview: asked.preview)
        XCTAssertEqual(copy.title, "Click “OK”?")
        XCTAssertEqual(copy.message, "That is what the window says. You may not be able to take it back.")
        XCTAssertEqual(asked.preview, "Empty the bin? All 14 notes will be deleted. This can’t be undone.")
        let byKey = try XCTUnwrap(key("return", defaultButton: "", in: bin))
        XCTAssertEqual(ConfirmCopy(summary: byKey.summary, reason: byKey.reason, preview: byKey.preview).title, "Press Return?")
    }

    /// Dialogs and commands written after the rule was done and not used to shape it.
    func testDialogsTheRuleWasNotWrittenFor() {
        for dialog in [
            "Remove Emma from this group?\nShe will lose access to all shared folders.",
            "Uninstalling this app will also remove its data.",
            "Your order total is €72.40. Place order now?",
            "3 older versions will be overwritten.",
            "By continuing you will cancel your subscription.",
            "Publish this page to the web?",
            "Log out of all devices?",
            "Resetting will wipe your saved passwords.",
            "This playlist will be gone forever. Delete it?",
            "The invoice is about to be emailed to your client.",
            "Unsaved changes will be lost.",
            "Transfer 500 dollars to Sam?",
        ] {
            XCTAssertNotNil(press("Continue", in: dialog, command: "carry on with the setup"), dialog)
        }
        for dialog in [
            "Your trial ends in 5 days.",
            "The backup is complete.",
            "Emma has shared a document with you.",
            "Turn on dark mode?",
            "You are now signed in.",
            "Payment received. Thank you!",
            "The page may have been moved or removed.",
            "Allow this site to use your camera?",
            "Your download will start shortly.",
            "No messages were deleted.",
            "Do you want to open the file?",
            "Choose a folder for your screenshots.",
        ] {
            XCTAssertNil(press("Continue", in: dialog, command: "carry on with the setup"), dialog)
        }
    }
}

/// Reading a dialog out of a tree of controls.
final class DialogReaderTests: XCTestCase {

    private final class Node {
        let traits: DialogReader<Node>.Traits
        var children: [Node]
        weak var parent: Node?
        var defaultButton: Node?

        init(_ role: String, subrole: String = "", title: String = "", value: String = "", modal: Bool = false, _ children: [Node] = []) {
            traits = .init(role: role, subrole: subrole, title: title, value: value, isModal: modal)
            self.children = children
            children.forEach { $0.parent = self }
        }
    }

    private let reader = DialogReader<Node>(
        traits: { $0.traits }, parent: { $0.parent }, children: { $0.children }, defaultButton: { $0.defaultButton }
    )
    private func text(_ value: String) -> Node { Node("AXStaticText", value: value) }

    func testAnAlertSheet() throws {
        let ok = Node("AXButton", title: "OK"), cancel = Node("AXButton", title: "Cancel")
        let sheet = Node("AXSheet", [text("Delete this album?"), text("The 30 photos in it will be deleted too."), cancel, ok])
        sheet.defaultButton = ok
        let window = Node("AXWindow", subrole: "AXStandardWindow", title: "Albums", [Node("AXGroup", [text("Holiday")]), sheet])
        let app = Node("AXApplication", [window])

        let facts = reader.read(try XCTUnwrap(reader.dialog(around: ok)))
        XCTAssertEqual(facts, DialogFacts(text: "Delete this album?\nThe 30 photos in it will be deleted too.", defaultButton: "OK"))
        XCTAssertNil(reader.dialog(around: window.children[0].children[0]), "the window behind it is no dialog")
        XCTAssertTrue(reader.frontDialog(focused: nil, window: window) === sheet, "the sheet has the keyboard even when the app names no focus")
        XCTAssertTrue(app.children[0] === window)
        XCTAssertNil(reader.frontDialog(focused: nil, window: Node("AXWindow", subrole: "AXStandardWindow", [text("Delete all?")])))
    }

    func testAWebDialogWithItsSentenceInPieces() throws {
        let yes = Node("AXButton", title: "Yes")
        let body = Node("AXGroup", [text("This will permanently delete"), text("invoice.pdf"), Node("AXLink", title: "and its copies"), text("from the server.")])
        let dialog = Node("AXGroup", subrole: "AXApplicationAlertDialog", [Node("AXHeading", title: "Are you sure?", [text("Are you sure?")]), body, Node("AXGroup", [yes])])
        let page = Node("AXWebArea", [text("Send your documents here"), dialog])
        XCTAssertTrue(page.children.last === dialog)

        let facts = reader.read(try XCTUnwrap(reader.dialog(around: yes)), focused: yes)
        XCTAssertEqual(facts.text, "Are you sure?\nThis will permanently delete invoice.pdf and its copies from the server.")
        XCTAssertEqual(facts.defaultButton, "Yes", "the focused button takes Return")
        XCTAssertEqual(DialogConsequencePolicy.announcement(in: facts.text)?.acts, [.remove])
    }

    func testNamesOfControlsAndListsAreNotWhatItSays() throws {
        let ok = Node("AXButton", title: "OK")
        let window = Node("AXWindow", subrole: "AXDialog", title: "Pick a rule", [
            text("Rules"), Node("AXCheckBox", title: "Delete the message"), Node("AXTable", [text("Delete all mail")]),
            Node("AXTextField", value: "erase everything"), ok
        ])
        let facts = reader.read(try XCTUnwrap(reader.dialog(around: ok)))
        XCTAssertEqual(facts.text, "Pick a rule\nRules")
        XCTAssertNil(DialogConsequencePolicy.announcement(in: facts.text))
        XCTAssertEqual(reader.read(window, focused: window.children[1]).defaultButton, "", "a checkbox is not what Return presses")
    }

    func testSpacePressesTheFocusedButton() {
        let ok = Node("AXButton", title: "OK"), cancel = Node("AXButton", title: "Cancel")
        let sheet = Node("AXSheet", [text("Erase the disk?"), cancel, ok])
        sheet.defaultButton = ok
        XCTAssertEqual(reader.read(sheet, focused: cancel).defaultButton, "OK")
        XCTAssertEqual(reader.read(sheet, focused: cancel, pressesFocused: true).defaultButton, "Cancel")
    }

    func testABrokenTreeEnds() {
        let a = Node("AXGroup"), b = Node("AXGroup", [a])
        a.children = [b]
        b.parent = a
        XCTAssertNil(reader.dialog(around: a))
        XCTAssertEqual(reader.read(a).text, "")
    }
}
