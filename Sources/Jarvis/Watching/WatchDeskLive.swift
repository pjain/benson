import AppKit

extension WatchDesk {
    /// The ✕ in the bar, the menu, or "stop watching".
    static func stopNow() {
        guard !shared.end().isEmpty else { return }
        SoundCuePlayer.shared.play(.abort)
        AppState.shared.appendLog("Stopped watching")
        AppState.shared.showBarNote("Stopped watching")
    }

    /// How long nobody, and no program either, has touched the keyboard or the mouse.
    static func secondsSinceAnyInput() -> Double {
        let kinds: [CGEventType] = [.keyDown, .leftMouseDown, .leftMouseUp, .rightMouseDown, .otherMouseDown, .leftMouseDragged, .mouseMoved, .scrollWheel]
        return kinds.map { CGEventSource.secondsSinceLastEventType(.combinedSessionState, eventType: $0) }.min() ?? 0
    }

    static func isInFront(_ window: NativeOSTools.WindowSummary) -> Bool {
        let own = getpid()
        return NSWorkspace.shared.frontmostApplication?.processIdentifier == window.pid && WindowsInView.onScreen { $0 == own }.first { $0.pid != own }?.id == window.windowID
    }

    /// While Benson watches, macOS must not put it to sleep in the background. The Mac itself may sleep.
    private static var keepsAwake: (any NSObjectProtocol)?

    fileprivate static func show(_ summary: String?) {
        AppState.shared.activeWatcherSummary = summary
        if summary != nil, keepsAwake == nil {
            keepsAwake = ProcessInfo.processInfo.beginActivity(options: .userInitiatedAllowingIdleSystemSleep, reason: "Keeping an eye on a window")
        } else if summary == nil, let token = keepsAwake {
            ProcessInfo.processInfo.endActivity(token)
            keepsAwake = nil
        }
    }

    fileprivate static func isCovered(_ window: NativeOSTools.WindowSummary) -> Bool {
        guard SystemToolsEngine.canonicalSupportedBrowserName(appName: window.appName, bundleID: window.bundleID) != nil else { return false }
        let own = getpid()
        return !WindowsInView.onScreen { $0 == own }.contains { $0.id == window.windowID }
    }

    fileprivate static var isLimitReached: Bool {
        SpendingGuard.isOverDailyLimit(todaySpendUSD: AppState.shared.todaySpendUSD, dailyLimitUSD: AppState.shared.spendLimitTodayUSD)
    }
}

extension WatchDesk.Means {
    @MainActor static var live: WatchDesk.Means {
        let camera = WindowCamera()
        return WatchDesk.Means(
            look: { window in await camera.look(at: window) },
            show: { picture, window in await WindowCamera.forAI(picture, of: window) },
            ask: { words, pictures in try await JarvisOrchestrator.shared.ask(words, about: pictures) },
            isLimitReached: { WatchDesk.isLimitReached },
            mayGoOn: { order in await JarvisOrchestrator.shared.mayGoOnWatching(order) },
            mustWait: { JarvisOrchestrator.shared.cannotWatchNow },
            isCovered: { order in WatchDesk.isCovered(order.window) },
            mayTakeOver: { order in JarvisOrchestrator.shared.mayTakeOver(for: order) },
            bringForward: { order in await JarvisOrchestrator.shared.bringForward(order) },
            takeOver: { order, front in JarvisOrchestrator.shared.takeOver(for: order, from: front) },
            tell: { order, news in JarvisOrchestrator.shared.tell(news, of: order) },
            changed: { summary in WatchDesk.show(summary) },
            log: { line in AppState.shared.appendLog(line) },
            now: { Int(ProcessInfo.processInfo.systemUptime * 1_000) },
            sleep: { ms in try? await Task.sleep(for: .milliseconds(ms)) }
        )
    }
}
