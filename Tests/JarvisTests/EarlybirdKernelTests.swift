import Accelerate
import EarlybirdKernels
import XCTest
@testable import JarvisCore

/// The wake word's loops in C against the same arithmetic written out in Swift. Every bit has to be the same, for sizes the
/// vectors do not fit and for pointers that are not aligned. All weights and inputs are random.
final class EarlybirdKernelTests: XCTestCase {

    func testUnpackingIsPlainArithmetic() {
        var dice = Dice(state: 1)
        for _ in 0..<150 {
            for bits in [4, 8] {
                let w = PackedSample(bits: bits, evenCols: false, dice: &dice)
                let shift = Int.random(in: 0..<4, using: &dice)
                var out = [Float](repeating: -7, count: shift + w.rows * w.cols + 4)
                w.withWeights { weights in
                    out.withUnsafeMutableBufferPointer { buf in
                        (bits == 4 ? earlybird_unpack4 : earlybird_unpack8)(weights, buf.baseAddress! + shift)
                    }
                }
                var plain = [Float](repeating: -7, count: shift)
                for r in 0..<w.rows {
                    for c in 0..<w.cols {
                        let scaled = w.code(r, c) * w.scale(r, c / w.group)
                        plain.append(scaled + w.zero(r, c / w.group))
                    }
                }
                plain += [-7, -7, -7, -7] // Nothing is written past the end.
                assertSameBits(out, plain, "\(w)")
            }
        }
    }

    func testMultiplyingIsPlainArithmetic() {
        var dice = Dice(state: 2)
        for _ in 0..<150 {
            for bits in [4, 8] {
                let w = PackedSample(bits: bits, evenCols: bits == 4, dice: &dice)
                for inputs in 1...4 {
                    let shift = Int.random(in: 0..<4, using: &dice)
                    let x = dice.floats(shift + inputs * w.cols, upTo: 9)
                    var sums = [Float](repeating: .nan, count: 4 * w.groups) // The places of missing inputs do not count.
                    for g in 0..<w.groups {
                        for m in 0..<inputs { sums[4 * g + m] = Float.random(in: -9...9, using: &dice) }
                    }
                    var scratch = [Float](repeating: .nan, count: inputs * w.cols + 1)
                    var out = [Float](repeating: -7, count: shift + inputs * w.rows + 4)
                    w.withWeights { weights in
                        x.withUnsafeBufferPointer { xBuf in
                            out.withUnsafeMutableBufferPointer { buf in
                                (bits == 4 ? earlybird_multiply4 : earlybird_multiply8)(
                                    weights, xBuf.baseAddress! + shift, sums, inputs, &scratch, buf.baseAddress! + shift
                                )
                            }
                        }
                    }
                    var plain = [Float](repeating: -7, count: shift)
                    for m in 0..<inputs {
                        let input = Array(x[(shift + m * w.cols)...].prefix(w.cols))
                        for r in 0..<w.rows {
                            plain.append(plainProduct(w, row: r, input: input, sums: (0..<w.groups).map { sums[4 * $0 + m] }))
                        }
                    }
                    plain += [-7, -7, -7, -7]
                    assertSameBits(out, plain, "\(inputs) inputs, \(w)")
                    XCTAssertTrue(scratch.last!.isNaN, "\(inputs) inputs, \(w)")
                }
            }
        }
    }

    func testAttentionIsPlainArithmetic() {
        var dice = Dice(state: 3)
        let hd = EarlybirdModel.headDim, stride = 53
        for frames in Array(1...37) + [96, 409, 410, 411, 1_229, 1_230] {
            for count in [1, 4] {
                let past = dice.floats(frames * hd, upTo: 3), queries = dice.floats(count * stride, upTo: 3), weights = dice.floats(count * frames, upTo: 1)
                var scores = [Float](repeating: .nan, count: count * frames)
                earlybird_scores(past, frames, queries, stride, count, 0.158, &scores)
                var mixed = [Float](repeating: -7, count: count * stride)
                earlybird_mix(past, frames, weights, count, &mixed, stride)

                var plainScores: [Float] = [], plainMix = [Float](repeating: -7, count: count * stride)
                for m in 0..<count {
                    for f in 0..<frames {
                        plainScores.append(plainScore(past[(f * hd)...], queries[(m * stride)...], oddLast: frames % 2 == 1 && f == frames - 1) * 0.158)
                    }
                    for c in 0..<hd {
                        var chains: [Float] = [0, 0]
                        let two = frames > 409 && c < 32
                        for f in 0..<frames {
                            chains[two ? f % 2 : 0].addProduct(past[f * hd + c], weights[m * frames + f])
                        }
                        plainMix[m * stride + c] = two ? chains[0] + chains[1] : chains[0]
                    }
                }
                assertSameBits(scores, plainScores, "\(frames) frames, \(count) queries")
                assertSameBits(mixed, plainMix, "\(frames) frames, \(count) rows of weights")
            }
        }
    }

    /// On every Mac, whatever order its Accelerate adds in: the loops in C are only used as far as they agree with it.
    func testAttentionIsTheSameAsAccelerate() {
        var dice = Dice(state: 4)
        let hd = EarlybirdModel.headDim, d = EarlybirdModel.hiddenSize, most = 1_300
        let scale = 1.0 / sqrtf(Float(hd))
        let past = dice.floats(most * hd, upTo: 3), queries = dice.floats(4 * d, upTo: 3)
        for frames in 1...most {
            let weights = dice.floats(4 * frames, upTo: 1)
            var scores = [Float](repeating: .nan, count: 4 * frames), otherScores = scores
            var mixed = [Float](repeating: .nan, count: 4 * hd), otherMix = mixed
            EarlybirdMath.attentionScores(past, frames: frames, queries: queries, stride: d, count: 4, into: &scores)
            EarlybirdMath.attentionMix(past, frames: frames, weights: weights, count: 4, into: &mixed, stride: hd)
            for m in 0..<4 {
                queries.withUnsafeBufferPointer { q in
                    otherScores.withUnsafeMutableBufferPointer { out in
                        cblas_sgemv(CblasRowMajor, CblasNoTrans, Int32(frames), Int32(hd), scale, past, Int32(hd), q.baseAddress! + m * d, 1, 0, out.baseAddress! + m * frames, 1)
                    }
                }
                weights.withUnsafeBufferPointer { w in
                    otherMix.withUnsafeMutableBufferPointer { out in
                        cblas_sgemv(CblasRowMajor, CblasTrans, Int32(frames), Int32(hd), 1, past, Int32(hd), w.baseAddress! + m * frames, 1, 0, out.baseAddress! + m * hd, 1)
                    }
                }
            }
            guard memcmp(scores, otherScores, 16 * frames) == 0, memcmp(mixed, otherMix, 16 * hd) == 0 else {
                return XCTFail("Other bits than Accelerate with \(frames) frames; the loops are used up to \(EarlybirdMath.attentionFrames)")
            }
        }
    }

    // MARK: - The same arithmetic, one number at a time

    /// What the header says the multiplications do. Swift never makes one rounding of a product and a sum by itself.
    private func plainProduct(_ w: PackedSample, row: Int, input: [Float], sums: [Float]) -> Float {
        let perLane = w.bits == 4 ? 2 : 1 // A lane takes a whole byte.
        var total: Float = 0
        for g in 0..<w.groups {
            var c = g * w.group
            let end = min(c + w.group, w.cols)
            var parts = [Float](repeating: 0, count: 8 * perLane)
            while c + parts.count <= end {
                for i in parts.indices { parts[i].addProduct(w.code(row, c + i), input[c + i]) }
                c += parts.count
            }
            var dot: Float = 0
            for lane in 0..<8 {
                let sum = perLane == 2 ? parts[2 * lane] + parts[2 * lane + 1] : parts[lane]
                dot = lane == 0 ? sum : dot + sum
            }
            while c < end {
                let first = w.code(row, c) * input[c]
                dot += perLane == 2 ? first + w.code(row, c + 1) * input[c + 1] : first
                c += perLane
            }
            let scaled = dot * w.scale(row, g), shifted = w.zero(row, g) * sums[g]
            total += scaled + shifted
        }
        return total
    }

    private func plainScore(_ key: ArraySlice<Float>, _ query: ArraySlice<Float>, oddLast: Bool) -> Float {
        let k = key.startIndex, q = query.startIndex
        var lanes: [Float] = []
        for c in 0..<4 { lanes.append(key[k + c] * query[q + c]) }
        for c in 4..<36 { lanes[c % 4].addProduct(key[k + c], query[q + c]) }
        for c in 36..<40 { lanes[c % 4] += key[k + c] * query[q + c] }
        let first = lanes[0] + lanes[oddLast ? 2 : 1], second = lanes[oddLast ? 1 : 2] + lanes[3]
        return first + second
    }
}

/// The wake word reuses its memory from step to step and gives it back after long speech. Nothing of an earlier step may show.
final class EarlybirdMemoryTests: XCTestCase {

    func testResultsDoNotDependOnWhatWasInTheMemory() {
        var dice = Dice(state: 5)
        let used = EarlybirdWorkspace()
        for cols in [64, 320, 50] {
            for storage in ["q4", "q8", "fp32"] {
                let outDim = 150
                let weight = matrix(storage, rows: outDim, cols: cols, dice: &dice)
                let bias = dice.floats(outDim, upTo: 1)
                // From many rows to few, so that more than the next step writes is left from the one before.
                for rows in [23, 9, 5, 4, 3, 2, 1, 6] {
                    let x = dice.floats(rows * cols, upTo: 5)
                    let fresh = EarlybirdMath.linearPacked(x, rows: rows, inDim: cols, weight: weight, bias: bias, workspace: EarlybirdWorkspace())
                    let logits = used.logitsMemory(rows: rows, vocabSize: outDim)
                    for i in 0..<rows * outDim { logits[i] = i % 2 == 0 ? .nan : 1e30 }
                    EarlybirdMath.linearPacked(x, rows: rows, inDim: cols, weight: weight, bias: bias, workspace: used, into: logits)
                    assertSameBits(Array(UnsafeBufferPointer(start: logits, count: rows * outDim)), fresh, "\(storage), \(rows) x \(cols)")
                    XCTAssertEqual(fresh.count, rows * outDim)
                    XCTAssertTrue(fresh.allSatisfy(\.isFinite))
                }
            }
        }
    }

    func testLogitsMemoryIsReusedGrowsAndIsGivenBack() {
        let workspace = EarlybirdWorkspace(), vocabulary = 1_000
        let first = workspace.logitsMemory(rows: 3, vocabSize: vocabulary)
        first[0] = 5
        XCTAssertEqual(workspace.logitsMemory(rows: 100, vocabSize: vocabulary), first, "There is room for 100 rows from the start")

        let more = workspace.logitsMemory(rows: 200, vocabSize: vocabulary)
        for i in 0..<200 * vocabulary { more[i] = 5 }
        workspace.releaseLogits(above: 200)
        XCTAssertEqual(workspace.logitsMemory(rows: 1, vocabSize: vocabulary)[0], 5, "Kept, because it never took more than 200 rows")
        workspace.releaseLogits(above: 199)
        let new = workspace.logitsMemory(rows: 100, vocabSize: vocabulary)
        XCTAssertTrue((0..<100 * vocabulary).allSatisfy { new[$0] == 0 }, "Given back, so that the next ones are new and empty")
    }

    func testKeysAndValuesSurviveGrowingAndTrimming() {
        var dice = Dice(state: 6)
        let heads = 2, headDim = 40, d = heads * headDim
        var kv = EarlybirdStream.HeadKV.empty(numHeads: heads)
        var keys: [Float] = [], values: [Float] = [] // [frames, heads * headDim]

        func check(_ what: String) {
            XCTAssertEqual(kv.len, keys.count / d, what)
            for h in 0..<heads {
                for (head, all) in [(kv.k[h], keys), (kv.v[h], values)] {
                    let same = (0..<kv.len).allSatisfy { frame in
                        all.withUnsafeBufferPointer { memcmp(head.start! + frame * headDim, $0.baseAddress! + frame * d + h * headDim, 4 * headDim) == 0 }
                    }
                    XCTAssertTrue(same, what)
                    XCTAssertEqual(UInt(bitPattern: head.start!) % 256, 32, "Accelerate gives other bits for long speech anywhere else")
                }
            }
        }
        func append(_ frames: Int) {
            let k = dice.floats(frames * d, upTo: 1), v = dice.floats(frames * d, upTo: 1)
            kv.appendFlatProjected(kFlat: k, vFlat: v, frames: frames, numHeads: heads, headDim: headDim)
            keys += k
            values += v
        }

        for frames in [1, 4, 300, 799, 1, 1_500, 4] { // Past the first room of 1,104 frames, and then past the second.
            append(frames)
            check("After \(kv.len) frames")
        }
        kv.trim(to: 700)
        keys.removeLast(keys.count - 700 * d)
        values.removeLast(values.count - 700 * d)
        append(9)
        check("After trimming")

        kv.reset(maxRetainedElementsPerHead: 256 * headDim)
        XCTAssertNil(kv.k[0].start, "Long speech gives its memory back")
        keys = []
        values = []
        append(3)
        check("After a new start")
    }

    /// The whole recognizer: after other sound and a new start, a stream gives the same bits as one that has heard nothing yet.
    func testAStreamRemembersNothingAfterReset() throws {
        guard let directory = EarlybirdModel.resolveModelDirectory() else { throw XCTSkip("The model is not here") }
        let model = try EarlybirdModel(directory: directory)
        let sound = babble(seconds: 1, pitch: 110)

        func listen(_ stream: EarlybirdStream) -> [EarlybirdUpdate] {
            stride(from: 0, to: sound.count, by: 1_280).flatMap { stream.feed(Array(sound[$0..<min($0 + 1_280, sound.count)])) }
        }
        let expected = listen(EarlybirdStream(model: model))
        let used = EarlybirdStream(model: model)
        let before = used.feed(babble(seconds: 0.67, pitch: 120)) // It ends in the middle of a word and of a step.
        used.reset()
        let updates = listen(used)

        XCTAssertFalse(before.last?.words.isEmpty ?? true)
        XCTAssertFalse(expected.allSatisfy(\.words.isEmpty))
        XCTAssertEqual(updates, expected)
        let confidences = { (updates: [EarlybirdUpdate]) in updates.flatMap { ($0.words + $0.guess).map(\.confidence.bitPattern) } }
        XCTAssertEqual(confidences(updates), confidences(expected))
    }

    /// A little like speech, but from a formula: a voice with two moving resonances, four syllables a second.
    private func babble(seconds: Double, pitch: Double) -> [Float] {
        let vowels: [(Double, Double)] = [(550, 1_900), (400, 800), (300, 2_300), (700, 1_200), (350, 1_000), (650, 1_700)]
        return (0..<Int(seconds * 16_000)).map { n in
            let t = Double(n) / 16_000, syllable = Int(4 * t)
            let (low, high) = vowels[syllable % vowels.count]
            let loudness = sin(.pi * (4 * t - Double(syllable)))
            var sample = 0.0
            for harmonic in 1...24 {
                let f = Double(harmonic) * pitch
                let gain = exp(-pow((f - low) / 120, 2)) + 0.6 * exp(-pow((f - high) / 180, 2)) + 0.02
                sample += gain * sin(2 * .pi * f * t)
            }
            return Float(0.1 * loudness * sample)
        }
    }

    private func matrix(_ storage: String, rows: Int, cols: Int, dice: inout Dice) -> EarlybirdPackedMatrix {
        let group = 32, groups = (cols + group - 1) / group
        let scales = dice.floats(rows * groups, upTo: 0.02), zeros = dice.floats(rows * groups, upTo: 0.2)
        switch storage {
        case "q4":
            let codes = dice.bytes(rows * cols / 2)
            return EarlybirdPackedMatrix(rows: rows, cols: cols, storage: .q4(qBytes: codes, scales: scales, zeros: zeros, qRows: rows, qN: cols, numGroups: groups, groupSize: group, totalCodes: rows * cols))
        case "q8":
            let codes = dice.bytes(rows * cols)
            return EarlybirdPackedMatrix(rows: rows, cols: cols, storage: .q8(qBytes: codes, scales: scales, zeros: zeros, qRows: rows, qN: cols, numGroups: groups, groupSize: group, totalCodes: rows * cols))
        default:
            return EarlybirdPackedMatrix(rows: rows, cols: cols, storage: .fp32(dice.floats(rows * cols, upTo: 0.2)))
        }
    }
}

// MARK: - Random numbers that are the same in every run

private struct Dice: RandomNumberGenerator {
    var state: UInt64

    mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }

    mutating func floats(_ count: Int, upTo most: Float) -> [Float] {
        (0..<count).map { _ in Float.random(in: -most...most, using: &self) }
    }

    mutating func bytes(_ count: Int) -> [UInt8] {
        (0..<count).map { _ in UInt8.random(in: 0...255, using: &self) }
    }
}

/// Packed weights of a random size. The codes start at any byte and the scales and zeros at any number.
private struct PackedSample: CustomStringConvertible {
    let bits, rows, cols, group, groups: Int
    private let stride, shift: Int
    private let codes: [UInt8]
    private let scales, zeros: [Float]

    init(bits: Int, evenCols: Bool, dice: inout Dice) {
        self.bits = bits
        rows = Int.random(in: 1...9, using: &dice)
        // Half the time a size that the vectors can do.
        let fits = Bool.random(using: &dice)
        let any = Int.random(in: 1...300, using: &dice)
        cols = fits ? (any + 31) / 32 * 32 : evenCols ? (any + 1) / 2 * 2 : any
        group = fits ? 32 * Int.random(in: 1...4, using: &dice) : 2 * Int.random(in: 1...70, using: &dice)
        groups = (cols + group - 1) / group
        stride = bits == 4 ? (cols + 1) / 2 : cols
        shift = Int.random(in: 0..<16, using: &dice)
        codes = dice.bytes(shift + rows * stride)
        scales = dice.floats(shift + rows * groups, upTo: 0.02)
        zeros = dice.floats(shift + rows * groups, upTo: 0.2)
    }

    var description: String { "\(bits) bits, \(rows) x \(cols) in groups of \(group)" }

    func code(_ row: Int, _ col: Int) -> Float {
        guard bits == 4 else { return Float(codes[shift + row * stride + col]) }
        let both = codes[shift + row * stride + col / 2]
        return Float(col % 2 == 0 ? both & 15 : both >> 4)
    }

    func scale(_ row: Int, _ g: Int) -> Float { scales[shift + row * groups + g] }
    func zero(_ row: Int, _ g: Int) -> Float { zeros[shift + row * groups + g] }

    func withWeights(_ body: (earlybird_weights) -> Void) {
        codes.withUnsafeBufferPointer { c in
            scales.withUnsafeBufferPointer { s in
                zeros.withUnsafeBufferPointer { z in
                    body(earlybird_weights(
                        codes: c.baseAddress! + shift, scales: s.baseAddress! + shift, zeros: z.baseAddress! + shift,
                        rows: rows, cols: cols, groups: groups, group: group
                    ))
                }
            }
        }
    }
}

/// Says where the first other bit is, not all the numbers.
private func assertSameBits(_ a: [Float], _ b: [Float], _ what: String, file: StaticString = #filePath, line: UInt = #line) {
    XCTAssertEqual(a.count, b.count, what, file: file, line: line)
    let other = zip(a, b).enumerated().first { $0.element.0.bitPattern != $0.element.1.bitPattern }
    XCTAssertNil(other, what, file: file, line: line)
}
