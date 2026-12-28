import AppKit
import ApplicationServices

/// Keys go to whatever has the keyboard, and not to the window that the step was meant for. A click that lands beside a small
/// window gives the keyboard to the Desktop behind it, and there Return and some letters give the chosen folder a new name.
enum KeyTargetPolicy {
    static let finder = "com.apple.finder"

    /// `field`: whether what has the keyboard takes text, nil when the app does not say.
    /// `cameByPress`: the last press of this reply went to another app than the one it was working in.
    static func typingRefusal(app: String, bundleID: String, field: Bool?, cameByPress from: String?) -> String? {
        guard field != true else { return nil }
        if bundleID == finder {
            return "the Finder has the keyboard and no text field in it, so nothing was typed. "
                + (from.map { "The last press went there and not to \($0): open \($0) again. " } ?? "") + "To choose a file, press its name."
        }
        guard let from else { return nil }
        return "the last press went to \(app) and not to \(from), and no text field has the keyboard there, so nothing was typed. "
            + "Open the app that the text is for, then type."
    }

    /// `answersDialog`: Return stands for a button there.
    /// `chosenHere`: the step before pressed something in the Finder while it was in front. Then the model knows where the key
    /// goes, and what it wants is the name: in the practice runs a new one followed every time.
    static func enterRefusal(bundleID: String, field: Bool?, answersDialog: Bool, chosenHere: Bool = false) -> String? {
        guard bundleID == finder, field != true, !answersDialog, !chosenHere else { return nil }
        return "the Finder has the keyboard, where Return gives the chosen file a new name and does not open it, so it was not pressed. "
            + "To open the file use hotkey cmd+down, to rename it ax_menu File > Rename. If Return was for another app, open that first."
    }
}

extension AccessibilityEngine {
    /// Whether a panel that floats over the app in front takes the keys, as the search of Spotlight does. The app behind it
    /// stays "in front" meanwhile.
    func panelTakesKeys() -> Bool {
        let own = getpid(), front = NSWorkspace.shared.frontmostApplication?.processIdentifier
        let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
        var asked = Set<pid_t>()
        return list.contains { window in
            guard let pid = (window[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value, pid != own, pid != front,
                  ((window[kCGWindowLayer as String] as? NSNumber)?.intValue ?? 0) > 0, ((window[kCGWindowAlpha as String] as? NSNumber)?.doubleValue ?? 1) > 0,
                  let bounds = (window[kCGWindowBounds as String] as? NSDictionary).flatMap({ CGRect(dictionaryRepresentation: $0) }),
                  bounds.width > 200, bounds.height > 30, asked.insert(pid).inserted else { return false }
            let app = AXUIElementCreateApplication(pid)
            AXUIElementSetMessagingTimeout(app, 0.1)
            var field: CFTypeRef?, role: CFTypeRef?
            guard AXUIElementCopyAttributeValue(app, kAXFocusedUIElementAttribute as CFString, &field) == .success, let field, CFGetTypeID(field) == AXUIElementGetTypeID(),
                  AXUIElementCopyAttributeValue(field as! AXUIElement, kAXRoleAttribute as CFString, &role) == .success, let role = role as? String else { return false }
            return TargetResolver.isTextField(role: role.replacingOccurrences(of: "AX", with: "")) || role == kAXComboBoxRole
        }
    }

    /// Why text or Return must not be sent now, or nil when it may.
    func keysRefusal(forEnter: Bool, cameByPress from: String?, chosenHere: Bool) -> String? {
        let front = NSWorkspace.shared.frontmostApplication, bundle = front?.bundleIdentifier ?? ""
        guard bundle == KeyTargetPolicy.finder || !forEnter && from != nil else { return nil }
        let field = keyboardTakesText()
        let why = forEnter ? KeyTargetPolicy.enterRefusal(bundleID: bundle, field: field, answersDialog: enterButton() != nil, chosenHere: chosenHere)
            : KeyTargetPolicy.typingRefusal(app: front?.localizedName ?? "another app", bundleID: bundle, field: field, cameByPress: from)
        return why == nil || panelTakesKeys() ? nil : why
    }
}
