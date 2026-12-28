import Foundation
import os
import Security
import XCTest
@testable import JarvisCore

/// Stands in for auth.openai.com and api.openai.com.
final class MockChatGPTServer: URLProtocol, @unchecked Sendable {
    typealias Handler = @Sendable (_ path: String, _ form: [String: String], _ request: URLRequest) -> (status: Int, body: String)
    private static let handler = OSAllocatedUnfairLock<Handler?>(initialState: nil)

    static func session(_ newHandler: @escaping Handler) -> URLSession {
        handler.withLock { $0 = newHandler }
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [MockChatGPTServer.self]
        return URLSession(configuration: config)
    }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        guard let handle = Self.handler.withLock({ $0 }), let url = request.url else {
            client?.urlProtocol(self, didFailWithError: URLError(.badServerResponse))
            return
        }
        let (status, body) = handle(url.path, Self.form(String(decoding: Self.body(of: request), as: UTF8.self)), request)
        if status == 0 {
            client?.urlProtocol(self, didFailWithError: URLError(.notConnectedToInternet))
            return
        }
        let response = HTTPURLResponse(url: url, statusCode: status, httpVersion: "HTTP/1.1", headerFields: ["Content-Type": "application/json"])!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data(body.utf8))
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}

    static func form(_ text: String) -> [String: String] {
        let items = URLComponents(string: "http://x/?" + text)?.queryItems ?? []
        return Dictionary(items.map { ($0.name, $0.value ?? "") }) { first, _ in first }
    }

    private static func body(of request: URLRequest) -> Data {
        if let body = request.httpBody { return body }
        guard let stream = request.httpBodyStream else { return Data() }
        stream.open()
        defer { stream.close() }
        var data = Data()
        var buffer = [UInt8](repeating: 0, count: 4096)
        while stream.hasBytesAvailable {
            let read = stream.read(&buffer, maxLength: buffer.count)
            if read <= 0 { break }
            data.append(buffer, count: read)
        }
        return data
    }
}

/// Writes ID tokens the way OpenAI does, with a key of its own.
struct FakeTokenIssuer: @unchecked Sendable {
    let key: SecKey
    let keyID = "test-key"

    init() {
        let attributes: [CFString: Any] = [kSecAttrKeyType: kSecAttrKeyTypeRSA, kSecAttrKeySizeInBits: 2048]
        key = SecKeyCreateRandomKey(attributes as CFDictionary, nil)!
    }

    /// The public key as OpenAI's JWKS would list it.
    var signingKeys: String {
        let der = SecKeyCopyExternalRepresentation(SecKeyCopyPublicKey(key)!, nil)! as Data
        var rest = der[...]
        func open() -> Data {
            rest = rest.dropFirst()
            var length = Int(rest.removeFirst())
            if length >= 0x80 {
                let count = length & 0x7F
                length = rest.prefix(count).reduce(0) { $0 << 8 | Int($1) }
                rest = rest.dropFirst(count)
            }
            return Data(rest.prefix(length))
        }
        _ = open()
        let modulus = open()
        rest = rest.dropFirst(modulus.count)
        let exponent = open()
        return #"{"keys":[{"kty":"RSA","kid":"\#(keyID)","alg":"RS256","n":"\#(OpenRouterOAuth.base64URL(Data(modulus.drop { $0 == 0 })))","e":"\#(OpenRouterOAuth.base64URL(exponent))"}]}"#
    }

    func idToken(_ claims: [String: Any], alg: String = "RS256") -> String {
        func part(_ json: [String: Any]) -> String {
            OpenRouterOAuth.base64URL(try! JSONSerialization.data(withJSONObject: json, options: [.sortedKeys]))
        }
        let signed = part(["alg": alg, "kid": keyID]) + "." + part(claims)
        let signature = SecKeyCreateSignature(key, .rsaSignatureMessagePKCS1v15SHA256, Data(signed.utf8) as CFData, nil)! as Data
        return signed + "." + OpenRouterOAuth.base64URL(signature)
    }

    func claims(clientID: String = "oaiapp_1", nonce: String, subject: String = "user-1") -> [String: Any] {
        [
            "iss": ChatGPTOAuth.issuer, "aud": clientID, "sub": subject, "email": "a@example.com", "nonce": nonce,
            "exp": Date().timeIntervalSince1970 + 600
        ]
    }
}

final class ChatGPTOAuthTests: XCTestCase {
    private static let issuer = FakeTokenIssuer()
    private let hostID = "urn:uuid:00000000-0000-4000-8000-000000000000"

    private func query(_ url: URL) -> [String: String] {
        Dictionary(uniqueKeysWithValues: (URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems ?? []).map { ($0.name, $0.value ?? "") })
    }

    // MARK: - Authorization page

    func testTheFirstSignInRegistersBenson() {
        let attempt = ChatGPTOAuth.Attempt(pkce: .init(verifier: "v3rifier", challenge: "ch", state: "st"), nonce: "no")
        let url = ChatGPTOAuth.authorizationURL(
            callbackURL: ChatGPTOAuth.callbackURL(port: 51423), attempt: attempt, registration: nil, hostID: hostID
        )
        XCTAssertTrue(url.absoluteString.hasPrefix("https://auth.openai.com/api/accounts/authorize?"))
        XCTAssertEqual(query(url), [
            "client_id": "dynamic_agent_client",
            "agent_name_hint": "Benson",
            "ext_agent_host_id": hostID,
            "response_type": "code",
            "redirect_uri": "http://127.0.0.1:51423/auth/callback",
            "scope": "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct",
            "resource": "https://api.openai.com/v1",
            "state": "st", "nonce": "no", "code_challenge": "ch", "code_challenge_method": "S256"
        ])
        XCTAssertFalse(url.absoluteString.contains("v3rifier"), "The verifier never goes in a URL")
        XCTAssertFalse(url.absoluteString.contains("+"), "Spaces are written as %20")
    }

    func testALaterSignInUsesTheSavedRegistration() {
        let url = ChatGPTOAuth.authorizationURL(
            callbackURL: ChatGPTOAuth.callbackURL(port: 1), attempt: .init(),
            registration: .init(clientID: "oaiapp_1", subject: "user-1", email: "a+b@example.com"), hostID: hostID
        )
        XCTAssertEqual(query(url)["client_id"], "oaiapp_1")
        XCTAssertEqual(query(url)["login_hint"], "a+b@example.com")
        XCTAssertNil(query(url)["agent_name_hint"], "The name belongs to a new registration only")
        XCTAssertTrue(url.absoluteString.contains("a%2Bb%40example.com"), "A plus would be read as a space")
    }

    func testEachSignInHasItsOwnValues() {
        let (a, b) = (ChatGPTOAuth.Attempt(), ChatGPTOAuth.Attempt())
        XCTAssertNotEqual(a.nonce, b.nonce)
        XCTAssertNotEqual(a.pkce.state, b.pkce.state)
    }

    // MARK: - Callback

    func testCallbackOutcomes() {
        func outcome(_ target: String) -> OAuthCallbackOutcome<ChatGPTOAuth.Grant> {
            ChatGPTOAuth.callbackOutcome(requestTarget: target, expectedState: "good")
        }
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&client_id=oaiapp_1&scope=a+b"), .code(.init(code: "c", clientID: "oaiapp_1")))
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good"), .code(.init(code: "c", clientID: nil)))
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&iss=https%3A%2F%2Fauth.openai.com"), .code(.init(code: "c", clientID: nil)))
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&iss=https%3A%2F%2Fevil.example"), .foreign)
        XCTAssertEqual(outcome("/auth/callback?code=c&state=evil"), .foreign)
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&state=evil"), .foreign, "Two states are none")
        XCTAssertEqual(outcome("/auth/callback?error=access_denied&state=good"), .denied)
        XCTAssertEqual(outcome("/auth/callback?error=access_denied"), .foreign, "Any page could send this")
        XCTAssertEqual(outcome("/callback?code=c&state=good"), .notFound)
        XCTAssertEqual(outcome("/favicon.ico"), .notFound)
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&client_id=dynamic_agent_client"), .code(.init(code: "c", clientID: nil)),
                       "That is no client ID of ours")
    }

    // MARK: - Tokens

    func testTokenRequests() throws {
        func form(_ request: URLRequest) -> [String: String] { MockChatGPTServer.form(String(decoding: request.httpBody ?? Data(), as: UTF8.self)) }
        let exchange = ChatGPTOAuth.exchangeRequest(
            grant: .init(code: "c", clientID: nil), clientID: "oaiapp_1", verifier: "v", callbackURL: ChatGPTOAuth.callbackURL(port: 7)
        )
        XCTAssertEqual(exchange.url, ChatGPTOAuth.tokenURL)
        XCTAssertEqual(exchange.value(forHTTPHeaderField: "Content-Type"), "application/x-www-form-urlencoded")
        XCTAssertEqual(form(exchange), [
            "grant_type": "authorization_code", "client_id": "oaiapp_1", "code": "c", "code_verifier": "v",
            "redirect_uri": "http://127.0.0.1:7/auth/callback", "resource": "https://api.openai.com/v1"
        ])
        XCTAssertEqual(form(ChatGPTOAuth.refreshRequest(refreshToken: "r+/=", clientID: "oaiapp_1")), [
            "grant_type": "refresh_token", "client_id": "oaiapp_1", "refresh_token": "r+/=", "resource": "https://api.openai.com/v1"
        ])
        let revoke = ChatGPTOAuth.revokeRequest(refreshToken: "r", clientID: "oaiapp_1")
        XCTAssertEqual(revoke.url, ChatGPTOAuth.revokeURL)
        XCTAssertEqual(form(revoke), ["token": "r", "token_type_hint": "refresh_token", "client_id": "oaiapp_1"])
    }

    func testTokenReplies() throws {
        let reply = try ChatGPTOAuth.parseTokenReply(status: 200, data: Data(#"""
        {"access_token":"a","refresh_token":"r","id_token":"i","token_type":"Bearer","expires_in":3600,
         "scope":"openid chatgpt.tokens.use.direct","earliest_refresh_at":"2026-12-26T10:00:00Z"}
        """#.utf8))
        XCTAssertEqual(reply.accessToken, "a")
        XCTAssertEqual(reply.expiresIn, 3600)
        XCTAssertEqual(reply.scopes, ["openid", "chatgpt.tokens.use.direct"])
        XCTAssertEqual(reply.earliestRefreshAt, Date(timeIntervalSince1970: 1_798_279_200))
        let numeric = try ChatGPTOAuth.parseTokenReply(status: 200, data: Data(#"{"access_token":"a","expires_in":1,"earliest_refresh_at":1798279200}"#.utf8))
        XCTAssertEqual(numeric.earliestRefreshAt, reply.earliestRefreshAt)
        XCTAssertNil(numeric.scopes)

        for bad in ["{}", "nonsense", #"{"access_token":"a"}"#, #"{"access_token":"a","expires_in":0}"#, #"{"access_token":"a","expires_in":1,"token_type":"mac"}"#] {
            XCTAssertThrowsError(try ChatGPTOAuth.parseTokenReply(status: 200, data: Data(bad.utf8)), bad) {
                XCTAssertEqual($0 as? ChatGPTOAuth.SignInError, .invalidResponse)
            }
        }
    }

    func testOnlyAUsedUpRefreshTokenEndsTheSignIn() {
        func refusal(_ status: Int, _ body: String) -> ChatGPTOAuth.TokenError? {
            do { _ = try ChatGPTOAuth.parseTokenReply(status: status, data: Data(body.utf8)) } catch { return error as? ChatGPTOAuth.TokenError }
            return nil
        }
        XCTAssertEqual(refusal(400, #"{"error":"invalid_grant"}"#)?.endsSignIn, true)
        XCTAssertEqual(refusal(401, #"{"error":{"code":"refresh_token_reused"}}"#)?.endsSignIn, true)
        XCTAssertEqual(refusal(503, "<html>")?.endsSignIn, false)
        XCTAssertEqual(refusal(400, #"{"error":"invalid_client"}"#)?.endsSignIn, false)
    }

    // MARK: - Identity

    func testIdentityNeedsEveryCheckToHold() throws {
        let issuer = Self.issuer
        let keys = ChatGPTOAuth.parseSigningKeys(Data(issuer.signingKeys.utf8))
        XCTAssertEqual(keys.count, 1)
        func identity(_ token: String, clientID: String = "oaiapp_1") throws -> ChatGPTOAuth.Identity {
            try ChatGPTOAuth.verifiedIdentity(idToken: token, clientID: clientID, nonce: "n", keys: keys)
        }
        let good = issuer.claims(nonce: "n")
        XCTAssertEqual(try identity(issuer.idToken(good)), .init(subject: "user-1", email: "a@example.com"))

        func refused(_ token: String, _ why: String, clientID: String = "oaiapp_1") {
            XCTAssertThrowsError(try identity(token, clientID: clientID), why) {
                XCTAssertEqual($0 as? ChatGPTOAuth.SignInError, .unverifiedIdentity, why)
            }
        }
        func changed(_ key: String, _ value: Any?) -> String {
            var claims = good
            claims[key] = value
            return issuer.idToken(claims)
        }
        refused(changed("iss", "https://evil.example"), "another issuer")
        refused(changed("aud", "oaiapp_2"), "another app")
        refused(changed("aud", ["oaiapp_1", "oaiapp_2"]), "two apps, and it does not say it is for us")
        refused(changed("nonce", "old"), "another sign-in")
        refused(changed("nonce", nil), "no sign-in at all")
        refused(changed("exp", Date().timeIntervalSince1970 - 3_600), "expired")
        refused(changed("sub", ""), "nobody")
        refused(issuer.idToken(good, alg: "none"), "an unsigned token")
        refused(FakeTokenIssuer().idToken(good), "somebody else's signature")
        refused("a.b", "not a token")
        let parts = issuer.idToken(good).split(separator: ".")
        let other = issuer.idToken(issuer.claims(nonce: "n", subject: "user-2")).split(separator: ".")
        refused("\(parts[0]).\(other[1]).\(parts[2])", "changed after signing")
    }

    // MARK: - Whole flow

    /// Plays the browser: reads the page's address and comes back the way OpenAI does.
    private func browser(_ items: @escaping @Sendable (_ page: [String: String]) -> String) -> @Sendable (URL) async -> Bool {
        { url in
            let page = MockChatGPTServer.form(url.query(percentEncoded: true) ?? "")
            guard let callback = page["redirect_uri"].flatMap(URL.init(string:)) else { return false }
            let session = URLSession(configuration: .ephemeral)
            _ = try? await session.data(from: URL(string: "/favicon.ico", relativeTo: callback)!)
            _ = try? await session.data(from: URL(string: "/auth/callback?code=forged&state=wrong", relativeTo: callback)!)
            _ = try? await session.data(from: URL(string: "/auth/callback?" + items(page), relativeTo: callback)!)
            return true
        }
    }

    private func server(
        nonce: OSAllocatedUnfairLock<String>,
        challenge: OSAllocatedUnfairLock<String>,
        subject: String = "user-1",
        scope: String = "openid chatgpt.tokens.use.direct",
        revoked: OSAllocatedUnfairLock<[String]>,
        refusal: String = "invalid_grant"
    ) -> URLSession {
        let issuer = Self.issuer
        return MockChatGPTServer.session { path, form, _ in
            if path == "/api/accounts/oauth/revoke" {
                revoked.withLock { $0.append(form["token"] ?? "") }
                return (200, "")
            }
            if path == "/.well-known/jwks.json" { return (200, issuer.signingKeys) }
            guard path == "/api/accounts/oauth/token", form["code"] == "real",
                  OpenRouterOAuth.codeChallenge(for: form["code_verifier"] ?? "") == challenge.withLock({ $0 }) else {
                return (400, #"{"error":"\#(refusal)"}"#)
            }
            let token = issuer.idToken(issuer.claims(clientID: form["client_id"] ?? "", nonce: nonce.withLock { $0 }, subject: subject))
            return (200, #"{"access_token":"a1","refresh_token":"r1","id_token":"\#(token)","token_type":"Bearer","expires_in":3600,"scope":"\#(scope)"}"#)
        }
    }

    private func signIn(
        registration: ChatGPTRegistration? = nil,
        subject: String = "user-1",
        scope: String = "openid chatgpt.tokens.use.direct",
        returnedClientID: String? = "oaiapp_1",
        code: String = "real",
        secondCode: String? = nil,
        refusal: String = "invalid_grant",
        registered: OSAllocatedUnfairLock<[ChatGPTRegistration]> = .init(initialState: []),
        revoked: OSAllocatedUnfairLock<[String]> = .init(initialState: []),
        pages: OSAllocatedUnfairLock<[[String: String]]> = .init(initialState: []),
        secondTries: OSAllocatedUnfairLock<Int> = .init(initialState: 0)
    ) async throws -> ChatGPTOAuth.SignIn {
        let (nonce, challenge) = (OSAllocatedUnfairLock(initialState: ""), OSAllocatedUnfairLock(initialState: ""))
        return try await ChatGPTOAuth.signIn(
            registration: registration, hostID: hostID,
            session: server(nonce: nonce, challenge: challenge, subject: subject, scope: scope, revoked: revoked, refusal: refusal), timeout: 20,
            onRegistered: { new in registered.withLock { if let new { $0.append(new) } else { $0.removeAll() } } },
            onSecondTry: { _ in secondTries.withLock { $0 += 1 } },
            openURL: browser { page in
                nonce.withLock { $0 = page["nonce"] ?? "" }
                challenge.withLock { $0 = page["code_challenge"] ?? "" }
                let isSecond = pages.withLock { $0.append(page); return $0.count > 1 }
                return "code=\(isSecond ? secondCode ?? code : code)&state=\(page["state"] ?? "")" + (returnedClientID.map { "&client_id=\($0)" } ?? "")
            }
        )
    }

    private func failure(_ body: () async throws -> ChatGPTOAuth.SignIn) async -> ChatGPTOAuth.SignInError? {
        do { _ = try await body() } catch { return error as? ChatGPTOAuth.SignInError }
        return nil
    }

    func testAFirstSignIn() async throws {
        let registered = OSAllocatedUnfairLock<[ChatGPTRegistration]>(initialState: [])
        let revoked = OSAllocatedUnfairLock<[String]>(initialState: [])
        let result = try await signIn(registered: registered, revoked: revoked)
        XCTAssertTrue(revoked.withLock { $0 }.isEmpty)
        XCTAssertEqual(result.registration, .init(clientID: "oaiapp_1", subject: "user-1", email: "a@example.com"))
        XCTAssertEqual(result.credential.accessToken, "a1")
        XCTAssertEqual(result.credential.refreshToken, "r1")
        XCTAssertEqual(result.credential.clientID, "oaiapp_1")
        XCTAssertEqual(result.credential.expiresAt.timeIntervalSinceNow, 3_600, accuracy: 30)
        XCTAssertEqual(registered.withLock { $0 }, [result.registration], "Kept with the account it belongs to")
    }

    func testSigningInAgainKeepsTheAccount() async throws {
        let saved = ChatGPTRegistration(clientID: "oaiapp_1", subject: "user-1", email: "a@example.com")
        let registered = OSAllocatedUnfairLock<[ChatGPTRegistration]>(initialState: [])
        let again = try await signIn(registration: saved, returnedClientID: nil, registered: registered)
        XCTAssertEqual(again.registration, saved)
        XCTAssertTrue(registered.withLock { $0 }.isEmpty, "Nothing new was registered")
        let revoked = OSAllocatedUnfairLock<[String]>(initialState: [])
        let otherSubject = await failure { try await self.signIn(registration: saved, subject: "user-2", returnedClientID: nil, revoked: revoked) }
        XCTAssertEqual(otherSubject, .differentAccount)
        XCTAssertEqual(revoked.withLock { $0 }, ["r1"], "Nobody is going to use them")
        let otherClient = await failure { try await self.signIn(registration: saved, returnedClientID: "oaiapp_9") }
        XCTAssertEqual(otherClient, .differentAccount)
    }

    func testSignInWithoutThePlanOrWithoutARegistrationFails() async {
        let registered = OSAllocatedUnfairLock<[ChatGPTRegistration]>(initialState: []), revoked = OSAllocatedUnfairLock<[String]>(initialState: [])
        let noPlan = await failure { try await self.signIn(scope: "openid email", registered: registered, revoked: revoked) }
        XCTAssertEqual(noPlan, .planNotShared)
        XCTAssertEqual(revoked.withLock { $0 }, ["r1"])
        XCTAssertEqual(registered.withLock { $0.first?.subject }, "user-1", "It is certain who that was")
        let nobody = OSAllocatedUnfairLock<[ChatGPTRegistration]>(initialState: [])
        let unknown = await failure { try await self.signIn(subject: "", registered: nobody, revoked: revoked) }
        XCTAssertEqual(unknown, .unverifiedIdentity)
        XCTAssertTrue(nobody.withLock { $0 }.isEmpty, "Nothing is kept of an account that was not verified")
        XCTAssertEqual(revoked.withLock { $0 }, ["r1", "r1"])
        let unregistered = await failure { try await self.signIn(returnedClientID: nil) }
        XCTAssertEqual(unregistered, .invalidResponse)
    }

    /// The way to a new account in December 2026: the first code is turned down, the next one with the same registration works.
    func testATurnedDownCodeOpensThePageOnceMore() async throws {
        let registered = OSAllocatedUnfairLock<[ChatGPTRegistration]>(initialState: [])
        let pages = OSAllocatedUnfairLock<[[String: String]]>(initialState: []), secondTries = OSAllocatedUnfairLock(initialState: 0)
        let result = try await signIn(code: "used", secondCode: "real", registered: registered, pages: pages, secondTries: secondTries)
        XCTAssertEqual(result.credential.accessToken, "a1")
        XCTAssertEqual(result.registration, .init(clientID: "oaiapp_1", subject: "user-1", email: "a@example.com"))
        XCTAssertEqual(secondTries.withLock { $0 }, 1, "The user is told")
        XCTAssertEqual(registered.withLock { $0 }, [.init(clientID: "oaiapp_1"), result.registration])
        let opened = pages.withLock { $0 }
        XCTAssertEqual(opened.map { $0["client_id"] }, [ChatGPTOAuth.newRegistrationClientID, "oaiapp_1"], "Benson is registered once")
        XCTAssertNil(opened.last?["agent_name_hint"])
        XCTAssertEqual(Set(opened.map { $0["state"] }).count, 2)
        XCTAssertEqual(Set(opened.map { $0["code_challenge"] }).count, 2)
    }

    func testARegistrationThatNeverWorkedIsReplaced() async throws {
        let registered = OSAllocatedUnfairLock<[ChatGPTRegistration]>(initialState: [.init(clientID: "oaiapp_1")])
        let pages = OSAllocatedUnfairLock<[[String: String]]>(initialState: [])
        let result = try await signIn(registration: .init(clientID: "oaiapp_1"), code: "used", secondCode: "real", registered: registered, pages: pages)
        XCTAssertEqual(pages.withLock { $0.map { $0["client_id"] } }, ["oaiapp_1", ChatGPTOAuth.newRegistrationClientID])
        XCTAssertEqual(registered.withLock { $0 }, [result.registration])
    }

    func testTwoTurnedDownCodesAreEnough() async {
        let registered = OSAllocatedUnfairLock<[ChatGPTRegistration]>(initialState: [])
        let pages = OSAllocatedUnfairLock<[[String: String]]>(initialState: [])
        func opened() -> Int { pages.withLock { let count = $0.count; $0 = []; return count } }
        let never = await failure { try await self.signIn(code: "used", registered: registered, pages: pages) }
        XCTAssertEqual(never, .exchangeFailed(.init(status: 400, code: "invalid_grant")))
        XCTAssertEqual(opened(), 2)
        XCTAssertTrue(registered.withLock { $0 }.isEmpty, "It never worked, so the next sign-in starts over")
        let unknown = await failure { try await self.signIn(code: "used", refusal: "invalid_client", registered: registered, pages: pages) }
        XCTAssertEqual(unknown, .exchangeFailed(.init(status: 400, code: "invalid_client")))
        XCTAssertEqual(opened(), 1, "Another code would not help")
        XCTAssertTrue(registered.withLock { $0 }.isEmpty)
        let known = ChatGPTRegistration(clientID: "oaiapp_1", subject: "user-1", email: "a@example.com")
        registered.withLock { $0 = [known] }
        _ = await failure { try await self.signIn(registration: known, returnedClientID: nil, code: "used", registered: registered, pages: pages) }
        XCTAssertEqual(opened(), 2)
        XCTAssertEqual(registered.withLock { $0 }, [known], "One that worked before is kept")
    }

    func testWhyItWasTurnedDownIsKeptWithoutWhatWasSent() async throws {
        func refusal(_ body: String) async -> ChatGPTOAuth.TokenError? {
            let session = MockChatGPTServer.session { _, _, _ in (400, body) }
            let request = ChatGPTOAuth.exchangeRequest(
                grant: .init(code: "ac_secret/code", clientID: nil), clientID: "oaiapp_1", verifier: "verifier-secret",
                callbackURL: ChatGPTOAuth.callbackURL(port: 5000)
            )
            do { _ = try await ChatGPTOAuth.requestTokens(request, session: session) } catch { return error as? ChatGPTOAuth.TokenError }
            return nil
        }
        let told = await refusal(#"{"error":"invalid_grant","error_reason":"code_expired","error_description":"The code\nhas expired."}"#)
        XCTAssertEqual(told?.summary, "HTTP 400 invalid_grant (code_expired) \u{201C}The code has expired.\u{201D}")
        for quoted in ["ac_secret/code", "verifier-secret"] {
            let quoting = await refusal(#"{"error":"invalid_grant","error_description":"Bad value \#(quoted)."}"#)
            XCTAssertEqual(quoting?.summary, "HTTP 400 invalid_grant")
        }
        // Where the explanation is cut, the first half of a token must not stay.
        let long = await refusal(#"{"error":"invalid_grant","error_description":"\#(String(repeating: "x", count: 190)) ac_secret/code"}"#)
        XCTAssertEqual(long?.summary, "HTTP 400 invalid_grant")
        let wordy = await refusal(#"{"error":"invalid_grant","error_description":"\#(String(repeating: "y", count: 500))"}"#)
        XCTAssertEqual(wordy?.explanation?.count, 200)
        let odd = await refusal(#"{"error":"not a code <b>"}"#)
        XCTAssertEqual(odd?.summary, "HTTP 400")
    }

    func testDenyingTimingOutAndNoBrowser() async {
        let session = MockChatGPTServer.session { _, _, _ in (500, "") }
        let denied = await failure {
            try await ChatGPTOAuth.signIn(registration: nil, hostID: self.hostID, session: session, timeout: 20,
                                          openURL: self.browser { "error=access_denied&state=\($0["state"] ?? "")" })
        }
        XCTAssertEqual(denied, .denied)
        let late = await failure {
            try await ChatGPTOAuth.signIn(registration: nil, hostID: self.hostID, session: session, timeout: 0.3) { _ in true }
        }
        XCTAssertEqual(late, .timedOut)
        let noBrowser = await failure {
            try await ChatGPTOAuth.signIn(registration: nil, hostID: self.hostID, session: session, timeout: 5) { _ in false }
        }
        XCTAssertEqual(noBrowser, .browserUnavailable)
    }

    func testMessagesAreInPlainWords() throws {
        let errors: [ChatGPTOAuth.SignInError] = [
            .denied, .timedOut, .cancelled, .browserUnavailable, .listenerFailed, .planNotShared, .differentAccount,
            .unverifiedIdentity, .exchangeFailed(.init(status: 500, code: "x")), .exchangeFailed(.init(status: 502, code: nil)), .invalidResponse,
            .exchangeFailed(.init(status: 400, code: "invalid_grant"))
        ]
        for error in errors {
            let text = try XCTUnwrap(error.errorDescription)
            XCTAssertFalse(text.contains("\u{2014}"), "No em dashes in UI text")
            XCTAssertFalse(text.lowercased().contains("key"), "A plan has no key: \(text)")
        }
        let unpaid = try XCTUnwrap(errors.last?.errorDescription)
        XCTAssertTrue(unpaid.contains("Plus or Pro"), unpaid)
        XCTAssertFalse(unpaid.contains("invalid_grant"), "That says nothing to the user")
    }
}
