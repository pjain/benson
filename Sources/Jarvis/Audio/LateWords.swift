import Foundation

/// Live words that came in while the last command was being written down.
struct LateWords {
    let update: EarlybirdUpdate
    /// Which start of the recognizer they come from.
    let generation: UInt64

    init?(_ update: EarlybirdUpdate, generation: UInt64) {
        guard !update.text.isEmpty else { return nil }
        (self.update, self.generation) = (update, generation)
    }

    /// Whether they were said after the command. Without speech since then they are its own end. When the recognizer has
    /// started over since, they repeat what the command has already, and with the name in front it would be carried out twice.
    func wereSaidAfterCommand(heardSpeechSince: Bool, generationNow: UInt64) -> Bool {
        heardSpeechSince && generation == generationNow
    }
}
