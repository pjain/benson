import Foundation
import UniformTypeIdentifiers

/// Terminal commands that open one of the user's own documents, or search their files for what they spoke of, and do nothing
/// else. Nobody has to be asked about them.
enum OwnFilesCommand {
    /// A program and what it is given, as the shell would start it.
    struct Part: Equatable {
        var words: [String] = []
        /// It reads what the part before it says.
        var isPiped = false
    }

    // MARK: - Opening

    /// `open` with a document or a folder of the user's. It comes up in plain sight, and nothing runs by it.
    static func opensADocument(_ command: String, home: String = NSHomeDirectory()) -> Bool {
        guard let parts = parts(of: command), parts.count == 1, parts[0].words.count == 2, parts[0].words[0] == "open",
              !parts[0].words[1].hasPrefix("-"), let path = ownPath(parts[0].words[1], home: home) else { return false }
        let facts = try? URL(fileURLWithPath: path).resourceValues(forKeys: [.contentTypeKey, .isDirectoryKey, .isPackageKey])
        guard let facts, let type = facts.contentType else { return false }
        if facts.isDirectory == true, facts.isPackage != true { return true }
        // A page can hold a script. One the user made is theirs; macOS marks what came from the internet.
        if type.conforms(to: .html) { return getxattr(path, "com.apple.quarantine", nil, 0, 0, 0) < 0 }
        return isShownOnly(type)
    }

    /// Text, pictures, sound, films and office documents: what an app shows and does not run.
    static func isShownOnly(_ type: UTType) -> Bool {
        let shown: [UTType] = [.pdf, .image, .audiovisualContent, .plainText, .rtf, .json, .compositeContent, .spreadsheet, .presentation]
        let runs: [UTType] = [.executable, .script, .sourceCode, .application, .webArchive, .svg, .html]
        return shown.contains(where: type.conforms) && !runs.contains(where: type.conforms)
    }

    // MARK: - Searching

    /// `grep` through folders of the user's for something they spoke of. Reading a file they spoke of is no question either.
    /// - Parameter said: the user's own words, never those of a page.
    static func searches(_ command: String, forWhatWasSaid said: String, home: String = NSHomeDirectory()) -> Bool {
        guard let parts = parts(of: command), let search = parts.first?.words, let program = search.first, ["grep", "egrep", "fgrep"].contains(program),
              parts.dropFirst().allSatisfy({ $0.isPiped && SafetyGate.onlyPicks($0.words) }) else { return false }
        var pattern: String?, places: [String] = [], rest = search.dropFirst()
        while let word = rest.popFirst() {
            if word.hasPrefix("--") {
                guard ["--include=", "--exclude=", "--exclude-dir="].contains(where: word.hasPrefix) else { return false }
            } else if word.hasPrefix("-") {
                // How to look and what to show of it: `-rniE`, `-m 5`, `-C2`. `-f` would read the words from a file.
                let letters = word.dropFirst().prefix { !$0.isNumber }, number = word.dropFirst(letters.count + 1)
                let takesNumber = letters.last.map("mABC".contains) == true
                guard !letters.isEmpty, (takesNumber ? letters.dropLast() : letters).allSatisfy("rRniIElLcowFHhsqa".contains) else { return false }
                if takesNumber { guard Int(number.isEmpty ? rest.popFirst() ?? "" : String(number)) != nil else { return false } } else if !number.isEmpty { return false }
            } else if pattern == nil {
                pattern = word
            } else {
                places.append(word)
            }
        }
        guard let pattern, !places.isEmpty, places.allSatisfy({ ownPath($0, home: home) != nil }) else { return false }
        return speaksOf(pattern, said)
    }

    /// Everything the pattern would find has something of what was said in it: "phone.track|track.*phone" for "phone tracking".
    static func speaksOf(_ pattern: String, _ said: String) -> Bool {
        func words(_ text: Substring) -> [Substring] { text.lowercased()[...].split { !$0.isLetter }.filter { $0.count > 2 } }
        let spoken = words(said[...])
        return pattern.split(separator: "|", omittingEmptySubsequences: false).allSatisfy { way in
            words(way).contains { wanted in spoken.contains { $0 == wanted || min($0.count, wanted.count) > 3 && ($0.hasPrefix(wanted) || wanted.hasPrefix($0)) } }
        }
    }

    // MARK: - The files

    /// The full path of something that is there and belongs to the user, or nil: not outside their folder, not hidden, not where
    /// keys, mails or settings are kept.
    private static func ownPath(_ raw: String, home: String) -> String? {
        guard raw.hasPrefix("/") || raw.hasPrefix("~"), let path = FileTools.normalizedPath(raw), FileManager.default.fileExists(atPath: path),
              FileTools.readBlockReason(forResolvedPath: path) == nil else { return nil }
        let home = FileTools.normalizedPath(home) ?? home
        guard path.hasPrefix(home + "/") else { return nil }
        let inside = path.dropFirst(home.count + 1), folders = inside.split(separator: "/")
        guard !folders.contains(where: { $0.hasPrefix(".") }) else { return nil }
        return folders.first?.lowercased() != "library" || inside.hasPrefix("Library/Mobile Documents/com~apple~CloudDocs/") ? path : nil
    }

    // MARK: - What the shell makes of it

    /// The programs a command line starts, each with its words. Nil when the shell would do anything besides: write a file, run
    /// a second command, fill in a star or a name. Output that is thrown away is left out.
    static func parts(of command: String) -> [Part]? {
        let kept = command.trimmingCharacters(in: .whitespaces)
            .replacingOccurrences(of: #"(?<=\s)(?:[12&]?>\s?/dev/null|2>&1)(?=\s|$)"#, with: " ", options: .regularExpression)
        var parts = [Part()], word: String?, quote: Character?, isLiteral = false
        func end() {
            if let done = word { parts[parts.count - 1].words.append(done) }
            word = nil
        }
        for sign in kept {
            if sign.isNewline || sign == "\0" { return nil }
            // In quotes and behind a backslash the shell leaves a tilde as it is, so it would not mean the home folder.
            if isLiteral || quote != nil, sign == "~", word?.isEmpty != false { return nil }
            if isLiteral {
                word = (word ?? "") + String(sign)
                isLiteral = false
            } else if let open = quote {
                if sign == open { quote = nil } else if open == "\"", "$`\\!".contains(sign) { return nil } else { word?.append(sign) }
            } else {
                switch sign {
                case " ", "\t": end()
                case "'", "\"": (quote, word) = (sign, word ?? "")
                case "\\": isLiteral = true
                case "|":
                    end()
                    guard parts.last?.words.isEmpty == false else { return nil }
                    parts.append(Part(isPiped: true))
                case "~" where word == nil: word = "~"
                case "=" where word == nil, "~", "&", ";", ">", "<", "$", "`", "*", "?", "(", ")", "{", "}", "[", "]", "!", "#", "^", "%": return nil
                default: word = (word ?? "") + String(sign)
                }
            }
        }
        end()
        guard quote == nil, !isLiteral, parts.allSatisfy({ !$0.words.isEmpty }) else { return nil }
        // Only `~/…` is the user's own folder, `~name` is another one's.
        return parts.contains { $0.words.contains { $0.hasPrefix("~") && $0 != "~" && !$0.hasPrefix("~/") } } ? nil : parts
    }
}
