#pragma once
#include <stddef.h>
#include <stdint.h>

// The inner loops of the wake-word recognizer: its packed weights and its attention. They are the largest part of its work,
// and in C they need about half the instructions of the same loops in Swift.
//
// The results are the same bits with NEON and without: every step is rounded in the order written here.

/// Packed weights, `rows` x `cols`. Every `group` columns of a row share one scale and one zero, `groups` of them a row,
/// and a weight is `code * scale + zero`. 4-bit codes lie two in a byte, the lower half first; each row starts with a new
/// byte, and `group` is even.
typedef struct {
    const uint8_t *_Nonnull codes;
    const float *_Nonnull scales;
    const float *_Nonnull zeros;
    size_t rows, cols, groups, group;
} earlybird_weights;

/// Unpacks all rows into `out`, `rows` x `cols`: `code * scale`, rounded, plus `zero`, rounded again.
void earlybird_unpack4(earlybird_weights weights, float *_Nonnull out);
void earlybird_unpack8(earlybird_weights weights, float *_Nonnull out);

/// Multiplies `inputs` rows of `cols` numbers (1 to 4 rows) by the packed weights: `out[m * rows + r]` is input `m` times
/// weight row `r`. An input gets the same result alone as together with others.
///
/// Within a group the codes are multiplied without their scale, in eight lanes of fused multiply-adds, and the lanes are
/// added from the first to the last. The group then counts `lanes * scale + zero * sum`, where `sums[g * 4 + m]` is the sum
/// of group `g` of input `m`.
///
/// `scratch` has room for `inputs` x `cols` numbers. For 4 bits `cols` is even. The inputs are far below 2^100, or the
/// vectors would run over.
void earlybird_multiply4(earlybird_weights weights, const float *_Nonnull input, const float *_Nonnull sums, size_t inputs, float *_Nonnull scratch, float *_Nonnull out);
void earlybird_multiply8(earlybird_weights weights, const float *_Nonnull input, const float *_Nonnull sums, size_t inputs, float *_Nonnull scratch, float *_Nonnull out);

/// Attention for one head of 40 numbers a frame, in the places of two calls of `cblas_sgemv`, in about half its time. The
/// order of the additions is the one Accelerate was found to use on an M3 with macOS 26. It is written down nowhere, so
/// compare before use (`EarlybirdMath.attentionFrames`). Without NEON both do nothing.
///
/// `scores[m * frames + f]` becomes `scale` times query `m` times the key of frame `f`. The queries are `stride` numbers
/// apart, and `count` is 1 or 4. A query gets the same result alone as together with others.
void earlybird_scores(const float *_Nonnull keys, size_t frames, const float *_Nonnull queries, size_t stride, size_t count, float scale, float *_Nonnull scores);
/// The values of all frames times their weights, added up: 40 numbers for each of `count` rows of `frames` weights, `stride`
/// apart in `out`.
void earlybird_mix(const float *_Nonnull values, size_t frames, const float *_Nonnull weights, size_t count, float *_Nonnull out, size_t stride);
