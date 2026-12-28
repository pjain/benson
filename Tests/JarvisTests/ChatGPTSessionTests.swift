import Foundation
import os
import Security
import XCTest
@testable import JarvisCore

/// Keeping a ChatGPT sign-in alive: when the token is replaced, and what ends the sign-in.
final class ChatGPTSessionTests: XCTestCase {
    /// The Keychain of a test, with a clock and a count of what was asked.
    final class Desk: @unchecked Sendable {
        struct State {
            var credential: ChatGPTCredential?
            var registration: ChatGPTRegistration?
            var now = Date(timeIntervalSince1970: 1_800_000_000)
            var refreshes: [String] = []
            var revoked: [String] = []
            var changes = 0
            /// What the Keychain answers when something is saved or removed.
            var status = errSecSuccess
        }
        let state = OSAllocatedUnfairLock(initialState: State())

        var vault: ChatGPTVault {
            ChatGPTVault(
                credential: { self.state.withLock { $0.credential } },
                saveCredential: { new in
                    self.state.withLock { s in
                        if s.status == errSecSuccess { s.credential = new }
                        return s.status
                    }
                },
                registration: { self.state.withLock { $0.registration } },
                saveRegistration: { new in self.state.withLock { $0.registration = new }; return errSecSuccess }
            )
        }

        /// A sign-in whose access token has `secondsLeft` to go.
        init(secondsLeft: TimeInterval?, earliestRefreshIn: TimeInterval? = nil) {
            guard let secondsLeft else { return }
            state.withLock { s in
                s.credential = ChatGPTCredential(
                    clientID: "oaiapp_1", subject: "user-1", accessToken: "a1", refreshToken: "r1",
                    expiresAt: s.now.addingTimeInterval(secondsLeft), earliestRefreshAt: earliestRefreshIn.map(s.now.addingTimeInterval)
                )
                s.registration = ChatGPTRegistration(clientID: "oaiapp_1", subject: "user-1", email: "a@example.com")
            }
        }

        /// Answers refreshes with the next tokens (a2 and r2, a3 and r3), or with `refusal`.
        func session(refusal: (status: Int, body: String)? = nil, revokeStatus: Int = 200, whileRefreshing: @escaping @Sendable () -> Void = {}) -> ChatGPTSession {
            let urlSession = MockChatGPTServer.session { path, form, _ in
                if path.hasSuffix("/revoke") {
                    self.state.withLock { $0.revoked.append(form["token"] ?? "") }
                    return (revokeStatus, "")
                }
                let count = self.state.withLock { s -> Int in
                    s.refreshes.append(form["refresh_token"] ?? "")
                    return s.refreshes.count
                }
                Thread.sleep(forTimeInterval: 0.05)
                whileRefreshing()
                if let refusal { return refusal }
                return (200, #"{"access_token":"a\#(count + 1)","refresh_token":"r\#(count + 1)","token_type":"Bearer","expires_in":3600}"#)
            }
            return ChatGPTSession(
                vault: vault, urlSession: urlSession, now: { self.state.withLock { $0.now } },
                onChange: { self.state.withLock { $0.changes += 1 } }
            )
        }
    }

    private func failure(_ body: () async throws -> String) async -> Error? {
        do { _ = try await body() } catch { return error }
        return nil
    }

    func testAFreshTokenIsUsedAsItIs() async throws {
        let desk = Desk(secondsLeft: 3_000)
        let token = try await desk.session().accessToken()
        XCTAssertEqual(token, "a1")
        XCTAssertTrue(desk.state.withLock { $0.refreshes }.isEmpty)
    }

    func testATokenAboutToRunOutIsReplacedAndSaved() async throws {
        let desk = Desk(secondsLeft: 60)
        let session = desk.session()
        let token = try await session.accessToken()
        XCTAssertEqual(token, "a2")
        let saved = try XCTUnwrap(desk.state.withLock { $0.credential })
        XCTAssertEqual(saved.refreshToken, "r2", "Each refresh token works once")
        XCTAssertEqual(saved.expiresAt, desk.state.withLock { $0.now }.addingTimeInterval(3_600))
        desk.state.withLock { $0.now += 3_590 }
        _ = try await session.accessToken()
        XCTAssertEqual(desk.state.withLock { $0.refreshes }, ["r1", "r2"])
    }

    func testIdleRefreshRunsAheadOfTime() async throws {
        let desk = Desk(secondsLeft: 500)
        let session = desk.session()
        let forRequest = try await session.accessToken()
        XCTAssertEqual(forRequest, "a1")
        let idle = try await session.accessToken(margin: ChatGPTSession.idleMargin)
        XCTAssertEqual(idle, "a2")
    }

    func testRefreshWaitsUntilOpenAIAllowsIt() async throws {
        let early = Desk(secondsLeft: 60, earliestRefreshIn: 30)
        let token = try await early.session().accessToken()
        XCTAssertEqual(token, "a1", "It still works for a minute")
        let expired = Desk(secondsLeft: -10, earliestRefreshIn: 30)
        let replaced = try await expired.session().accessToken()
        XCTAssertEqual(replaced, "a2", "Nothing to lose by trying")
    }

    func testRequestsAtTheSameTimeShareOneRefresh() async throws {
        let desk = Desk(secondsLeft: -10)
        let session = desk.session()
        let tokens = try await withThrowingTaskGroup(of: String.self) { group in
            for _ in 0..<8 { group.addTask { try await session.accessToken() } }
            return try await group.reduce(into: []) { $0.append($1) }
        }
        XCTAssertEqual(Set(tokens), ["a2"])
        XCTAssertEqual(desk.state.withLock { $0.refreshes }, ["r1"])
    }

    func testStoppingACommandDoesNotLoseTheNewToken() async throws {
        let desk = Desk(secondsLeft: -10)
        let session = desk.session()
        let command = Task { try await session.accessToken() }
        try await Task.sleep(for: .milliseconds(20))
        command.cancel()
        _ = try? await command.value
        XCTAssertEqual(desk.state.withLock { $0.credential?.refreshToken }, "r2")
    }

    func testAPassingProblemKeepsTheSignIn() async throws {
        for refusal in [(status: 503, body: "<html>"), (status: 0, body: "")] {
            let usable = Desk(secondsLeft: 60)
            let token = try await usable.session(refusal: refusal).accessToken()
            XCTAssertEqual(token, "a1", "Good for another minute")
            let expired = Desk(secondsLeft: -10)
            let error = await failure { try await expired.session(refusal: refusal).accessToken() }
            XCTAssertNotNil(error)
            XCTAssertNotEqual(error as? ChatGPTPlanError, .signInNeeded)
            XCTAssertNotNil(expired.state.withLock { $0.credential }, "The next try may work")
            XCTAssertEqual(expired.state.withLock { $0.changes }, 0)
        }
    }

    func testARefusedRefreshTokenEndsTheSignInButKeepsTheRegistration() async {
        let desk = Desk(secondsLeft: 60)
        let error = await failure { try await desk.session(refusal: (400, #"{"error":"invalid_grant"}"#)).accessToken() }
        XCTAssertEqual(error as? ChatGPTPlanError, .signInNeeded)
        XCTAssertNil(desk.state.withLock { $0.credential })
        XCTAssertEqual(desk.state.withLock { $0.registration?.clientID }, "oaiapp_1", "Signing in again is one click, not a new registration")
        XCTAssertEqual(desk.state.withLock { $0.changes }, 1, "The menu bar shows it")
    }

    func testNobodySignedIn() async {
        let desk = Desk(secondsLeft: nil)
        let error = await failure { try await desk.session().accessToken() }
        XCTAssertEqual(error as? ChatGPTPlanError, .signInNeeded)
    }

    func testARejectedTokenIsReplacedOnce() async throws {
        let desk = Desk(secondsLeft: 3_000)
        let session = desk.session()
        let first = try await session.accessToken(insteadOf: "a1")
        XCTAssertEqual(first, "a2")
        let second = try await session.accessToken(insteadOf: "a1")
        XCTAssertEqual(second, "a2", "Another request has replaced it already")
        XCTAssertEqual(desk.state.withLock { $0.refreshes }.count, 1)
    }

    func testANewSignInWinsOverALateRefresh() async throws {
        let desk = Desk(secondsLeft: -10)
        let session = desk.session(whileRefreshing: {
            desk.state.withLock { s in
                s.credential = ChatGPTCredential(
                    clientID: "oaiapp_2", subject: "user-2", accessToken: "new", refreshToken: "new-r", expiresAt: s.now + 3_600
                )
            }
        })
        let token = try await session.accessToken()
        XCTAssertEqual(token, "new")
        XCTAssertEqual(desk.state.withLock { $0.credential?.refreshToken }, "new-r")
        XCTAssertEqual(desk.state.withLock { $0.revoked }, ["r2"], "Nobody uses the late ones")
    }

    func testALateRefreshDoesNotSignInAgain() async {
        let desk = Desk(secondsLeft: -10)
        let error = await failure { try await desk.session(whileRefreshing: { desk.state.withLock { $0.credential = nil } }).accessToken() }
        XCTAssertEqual(error as? ChatGPTPlanError, .signInNeeded)
        XCTAssertNil(desk.state.withLock { $0.credential })
        XCTAssertEqual(desk.state.withLock { $0.revoked }, ["r2"])
    }

    /// Each refresh token works once, so new ones that could not be saved must not be lost.
    func testTokensTheKeychainDoesNotTakeAreKeptAndSavedLater() async throws {
        let desk = Desk(secondsLeft: -10)
        desk.state.withLock { $0.status = errSecInteractionNotAllowed }
        let session = desk.session()
        let token = try await session.accessToken()
        XCTAssertEqual(token, "a2")
        XCTAssertEqual(desk.state.withLock { $0.credential?.refreshToken }, "r1")
        desk.state.withLock { $0.now += 3_600 }
        let next = try await session.accessToken()
        XCTAssertEqual(next, "a3")
        XCTAssertEqual(desk.state.withLock { $0.refreshes }, ["r1", "r2"], "Never the used one again")
        desk.state.withLock { $0.status = errSecSuccess }
        let last = try await session.accessToken()
        XCTAssertEqual(last, "a3")
        XCTAssertEqual(desk.state.withLock { $0.credential?.refreshToken }, "r3")
    }

    func testSigningOutSaysSoWhenTheKeychainKeepsIt() async {
        let desk = Desk(secondsLeft: 3_000)
        desk.state.withLock { $0.status = errSecInteractionNotAllowed }
        let error = await failure { try await desk.session().signOut() ? "" : "" }
        XCTAssertTrue(error is ChatGPTSession.KeychainFailure)
        XCTAssertEqual(desk.state.withLock { $0.revoked }, ["r1"], "OpenAI ended it all the same")
        // Something is saved that Benson cannot read: it goes too.
        let unreadable = Desk(secondsLeft: nil)
        let gone = try? await unreadable.session().signOut()
        XCTAssertEqual(gone, true)
        XCTAssertEqual(unreadable.state.withLock { $0.changes }, 1)
    }

    func testSigningOut() async throws {
        let desk = Desk(secondsLeft: 3_000)
        let confirmed = try await desk.session().signOut()
        XCTAssertTrue(confirmed)
        XCTAssertNil(desk.state.withLock { $0.credential })
        XCTAssertEqual(desk.state.withLock { $0.revoked }, ["r1"])
        XCTAssertNotNil(desk.state.withLock { $0.registration })

        let offline = Desk(secondsLeft: 3_000)
        let unconfirmed = try await offline.session(revokeStatus: 503).signOut()
        XCTAssertFalse(unconfirmed)
        XCTAssertNil(offline.state.withLock { $0.credential }, "Signed out on this Mac all the same")
        XCTAssertEqual(offline.state.withLock { $0.revoked.count }, 2)
    }

    func testHostIDStaysTheSame() throws {
        let name = "benson-host-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        let id = ChatGPTSession.hostID(in: defaults)
        XCTAssertTrue(id.hasPrefix("urn:uuid:"))
        XCTAssertNotNil(UUID(uuidString: String(id.dropFirst(9))))
        XCTAssertEqual(ChatGPTSession.hostID(in: defaults), id)
    }
}
