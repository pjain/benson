import AppKit
import XCTest
@testable import JarvisCore

/// Pictures of a real window. It needs the permission for screen recording and a window on the screen, so it only runs when
/// asked for: `BENSON_CAMERA_TEST=1`. The window stands behind all others and takes no focus.
@MainActor
final class WindowCameraTests: XCTestCase {
    private final class Board: NSView {
        var marks = ["X"] { didSet { needsDisplay = true } }
        override var isFlipped: Bool { true }
        override func draw(_ dirtyRect: NSRect) {
            NSColor.white.setFill()
            bounds.fill()
            NSColor.black.setFill()
            NSRect(x: 0, y: 0, width: 40, height: 40).fill()
            for (i, mark) in marks.enumerated() { NSAttributedString(string: mark, attributes: [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: NSColor.black]).draw(at: NSPoint(x: 200 + i * 30, y: 150)) }
        }
    }

    func testItSeesAWindowBehindAllOthersAsItIs() async throws {
        try XCTSkipUnless(ProcessInfo.processInfo.environment["BENSON_CAMERA_TEST"] == "1" && CGPreflightScreenCaptureAccess(), "on request only")
        NSApplication.shared.setActivationPolicy(.accessory)
        let screen = try XCTUnwrap(NSScreen.main).frame
        let board = Board(frame: NSRect(x: 0, y: 0, width: 600, height: 400))
        let window = NSWindow(contentRect: NSRect(x: screen.midX - 300, y: screen.midY - 200, width: 600, height: 400), styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.contentView = board
        window.orderBack(nil)
        defer { window.close() }
        try await Task.sleep(for: .milliseconds(400))

        let known = NativeOSTools.WindowSummary(windowID: CGWindowID(window.windowNumber), pid: getpid(), appName: "Board", bundleID: "org.example.board", title: "", bounds: .zero)
        let camera = WindowCamera()
        func look() async throws -> CGImage {
            let look = await camera.look(at: known)
            guard case .seen(let picture) = look else {
                XCTFail("\(look)")
                throw CancellationError()
            }
            return picture
        }
        func glimpse() async throws -> Glimpse {
            let picture = try await look()
            return try XCTUnwrap(Glimpse(picture))
        }
        let first = try await look(), rep = NSBitmapImageRep(cgImage: first)
        XCTAssertEqual([first.width, first.height], [1_200, 800], "twice its size, as it is small")
        XCTAssertLessThan(try XCTUnwrap(rep.colorAt(x: 30, y: 30)).brightnessComponent, 0.1, "the black square is at the top left")
        for (x, y) in [(1_170, 30), (30, 770), (1_170, 770)] { XCTAssertGreaterThan(try XCTUnwrap(rep.colorAt(x: x, y: y)).brightnessComponent, 0.9, "\(x) \(y)") }

        // Nothing at all differs while it stands still, and one small letter does.
        let still = try XCTUnwrap(Glimpse(first))
        for _ in 0..<5 {
            try await Task.sleep(for: .milliseconds(200))
            let next = try await glimpse()
            XCTAssertEqual(next, still)
        }
        board.marks = ["X", "O"]
        try await Task.sleep(for: .milliseconds(300))
        let moved = try await glimpse()
        XCTAssertFalse(moved.isLike(still))

        // What a look costs.
        var before = rusage(), after = rusage()
        getrusage(RUSAGE_SELF, &before)
        let began = Date(), looks = 20
        for _ in 0..<looks { _ = try await glimpse() }
        getrusage(RUSAGE_SELF, &after)
        func ms(_ t: timeval) -> Double { Double(t.tv_sec) * 1_000 + Double(t.tv_usec) / 1_000 }
        let used = ms(after.ru_utime) + ms(after.ru_stime) - ms(before.ru_utime) - ms(before.ru_stime)
        print(String(format: "CAMERA: %.1f ms per look, %.1f ms of processor", Date().timeIntervalSince(began) * 1_000 / Double(looks), used / Double(looks)))

        window.close()
        try await Task.sleep(for: .milliseconds(300))
        if case .closed = await camera.look(at: known) {} else { XCTFail("a closed window is closed") }
    }
}
