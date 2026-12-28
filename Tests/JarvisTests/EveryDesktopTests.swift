import AppKit
import XCTest
@testable import JarvisCore

/// macOS now and then loses a window that belongs on every desktop on one of them. The loss is made on purpose here, with a
/// window of the test's own. Opt-in, because it puts a small window on the screen:
///
///     BENSON_DESKTOP_TEST=1 swift test --filter EveryDesktopTests
@MainActor
final class EveryDesktopTests: XCTestCase {
    private typealias Connection = @convention(c) () -> Int32
    private typealias Active = @convention(c) (Int32) -> UInt64
    private typealias Remove = @convention(c) (Int32, CFArray, CFArray) -> Void

    private func window() -> NSWindow {
        let window = NSPanel(contentRect: NSRect(x: 4, y: 4, width: 3, height: 3), styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        return window
    }

    func testAWindowThatWasLostComesBack() async throws {
        guard ProcessInfo.processInfo.environment["BENSON_DESKTOP_TEST"] == "1" else { throw XCTSkip("Set BENSON_DESKTOP_TEST=1") }
        _ = NSApplication.shared
        let handle = try XCTUnwrap(dlopen("/System/Library/PrivateFrameworks/SkyLight.framework/SkyLight", RTLD_LAZY))
        func call<T>(_ name: String, _ type: T.Type) throws -> T { unsafeBitCast(try XCTUnwrap(dlsym(handle, name), name), to: type) }
        let connection = try call("CGSMainConnectionID", Connection.self)(), active = try call("CGSGetActiveSpace", Active.self), remove = try call("CGSRemoveWindowsFromSpaces", Remove.self)
        for isShown in [true, false] {
            let lost = window(), healthy = window(), onlyHere = window()
            onlyHere.collectionBehavior = []
            defer { [lost, healthy, onlyHere].forEach { $0.close() } }
            [lost, healthy, onlyHere].forEach { $0.orderFrontRegardless() }
            try await Task.sleep(for: .milliseconds(150))
            if !isShown { lost.orderOut(nil) }
            remove(connection, [lost.windowNumber] as CFArray, [active(connection)] as CFArray)
            try await Task.sleep(for: .milliseconds(150))
            XCTAssertEqual(EveryDesktop.missing([lost, healthy, onlyHere]), [lost], "shown: \(isShown)")

            let isBack = await EveryDesktop.bringBack([lost, healthy, onlyHere])
            XCTAssertTrue(isBack)
            XCTAssertTrue(lost.isOnActiveSpace)
            XCTAssertTrue(lost.collectionBehavior.contains(.canJoinAllSpaces))
            XCTAssertEqual(lost.isVisible, isShown, "it does not show what was hidden")
            XCTAssertEqual(onlyHere.collectionBehavior, [], "windows of one desktop are left alone")
        }
    }

    func testNothingIsTouchedWhenNothingIsMissing() async {
        let never = window()
        defer { never.close() }
        XCTAssertEqual(EveryDesktop.missing([never]), [], "a window that was never shown is not lost")
        let isThere = await EveryDesktop.bringBack([never])
        XCTAssertTrue(isThere)
        XCTAssertFalse(never.isVisible)
    }
}
