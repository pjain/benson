import AppKit

/// What shows of each window, going by where the windows are. A window with something else all over it can't be in a
/// picture of the screen.
enum WindowsInView {
    struct Window: Equatable {
        let id: CGWindowID, pid: pid_t, frame: CGRect
        /// Whether it hides what is behind it.
        var covers = true
        /// The parts with no other window over them.
        var parts: [CGRect] = []
    }

    /// The windows of apps of which something shows. (0.2 ms)
    /// - Parameter isLeftOut: whether an app is left out of pictures: what is behind its windows shows in them.
    static func onScreen(isLeftOut: (pid_t) -> Bool) -> [Window] {
        let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
        var leftOut: [pid_t: Bool] = [:]
        return showing(list.compactMap { entry in
            // Ordinary windows only: what floats over them, such as an overlay for the whole screen, can be see-through.
            guard entry[kCGWindowLayer as String] as? Int == 0, let id = entry[kCGWindowNumber as String] as? CGWindowID,
                  let pid = entry[kCGWindowOwnerPID as String] as? pid_t, let bounds = entry[kCGWindowBounds as String] as? NSDictionary,
                  let frame = CGRect(dictionaryRepresentation: bounds) else { return nil }
            let isLeftOut = leftOut[pid] ?? isLeftOut(pid)
            leftOut[pid] = isLeftOut
            return Window(id: id, pid: pid, frame: frame, covers: !isLeftOut && (entry[kCGWindowAlpha as String] as? Double ?? 1) > 0.99)
        })
    }

    /// - Parameter windows: front to back, as macOS lists them.
    static func showing(_ windows: [Window]) -> [Window] {
        windows.indices.compactMap { place in
            var window = windows[place]
            window.parts = [window.frame]
            for above in windows[..<place] where above.covers {
                window.parts = window.parts.flatMap { rest(of: $0, without: above.frame) }
                if window.parts.isEmpty { return nil }
            }
            return window
        }
    }

    private static func rest(of part: CGRect, without other: CGRect) -> [CGRect] {
        let covered = part.intersection(other)
        guard covered.width > 0, covered.height > 0 else { return [part] }
        return [
            CGRect(x: part.minX, y: part.minY, width: part.width, height: covered.minY - part.minY),
            CGRect(x: part.minX, y: covered.maxY, width: part.width, height: part.maxY - covered.maxY),
            CGRect(x: part.minX, y: covered.minY, width: covered.minX - part.minX, height: covered.height),
            CGRect(x: covered.maxX, y: covered.minY, width: part.maxX - covered.maxX, height: covered.height)
        ].filter { $0.width > 0 && $0.height > 0 }
    }
}
