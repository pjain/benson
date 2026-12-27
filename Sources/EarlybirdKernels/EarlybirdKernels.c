#include "EarlybirdKernels.h"
#include <math.h>
#if defined(__ARM_NEON) && defined(__aarch64__)
#include <arm_neon.h>
#define VECTORS 1
#endif

// Never one rounding where the plain version has two: the last bit of a word's confidence would change.
#pragma clang fp contract(off)

static size_t smaller(size_t a, size_t b) { return a < b ? a : b; }

// MARK: - Unpacking

#if VECTORS
// The 16 weights a group of 4-bit codes can stand for, as four tables: the first byte of each, the second, and so on.
static inline uint8x16x4_t possible_weights(float scale, float zero) {
    static const float code[16] = {0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15};
    uint8x16_t v[4];
    for (int i = 0; i < 4; i++) v[i] = vreinterpretq_u8_f32(vaddq_f32(vmulq_n_f32(vld1q_f32(code + 4 * i), scale), vdupq_n_f32(zero)));
    const uint8x16_t a = vuzp1q_u8(v[0], v[1]), b = vuzp2q_u8(v[0], v[1]), c = vuzp1q_u8(v[2], v[3]), d = vuzp2q_u8(v[2], v[3]);
    return (uint8x16x4_t){{vuzp1q_u8(a, c), vuzp1q_u8(b, d), vuzp2q_u8(a, c), vuzp2q_u8(b, d)}};
}
#endif

void earlybird_unpack4(earlybird_weights w, float *restrict out) {
    const size_t stride = (w.cols + 1) / 2;
    for (size_t r = 0; r < w.rows; r++, out += w.cols) {
        const uint8_t *codes = w.codes + r * stride;
        for (size_t g = 0; g < w.groups && g * w.group < w.cols; g++) {
            const float scale = w.scales[r * w.groups + g], zero = w.zeros[r * w.groups + g];
            size_t c = g * w.group;
            const size_t end = smaller(c + w.group, w.cols);
#if VECTORS
            if (c + 32 <= end) {
                const uint8x16x4_t table = possible_weights(scale, zero);
                for (; c + 32 <= end; c += 32) {
                    const uint8x16_t both = vld1q_u8(codes + c / 2), low = vandq_u8(both, vdupq_n_u8(15)), high = vshrq_n_u8(both, 4);
                    const uint8x16_t code[2] = {vzip1q_u8(low, high), vzip2q_u8(low, high)};
                    for (int half = 0; half < 2; half++) {
                        uint8x16x4_t bytes;
                        for (int k = 0; k < 4; k++) bytes.val[k] = vqtbl1q_u8(table.val[k], code[half]);
                        vst4q_u8((uint8_t *)(out + c + 16 * half), bytes);
                    }
                }
            }
#endif
            for (; c < end; c++) {
                const float scaled = (float)(c % 2 ? codes[c / 2] >> 4 : codes[c / 2] & 15) * scale;
                out[c] = scaled + zero;
            }
        }
    }
}

void earlybird_unpack8(earlybird_weights w, float *restrict out) {
    for (size_t r = 0; r < w.rows; r++, out += w.cols) {
        const uint8_t *codes = w.codes + r * w.cols;
        for (size_t g = 0; g < w.groups && g * w.group < w.cols; g++) {
            const float scale = w.scales[r * w.groups + g], zero = w.zeros[r * w.groups + g];
            // The compiler makes good vectors of this one by itself.
            for (size_t c = g * w.group, end = smaller(c + w.group, w.cols); c < end; c++) {
                const float scaled = (float)codes[c] * scale;
                out[c] = scaled + zero;
            }
        }
    }
}

// MARK: - Multiplying, the plain way (also for sizes the vectors cannot do)

static float dot4(const uint8_t *codes, const float *x, size_t count) {
    float even[8] = {0}, odd[8] = {0};
    size_t c = 0;
    for (; c + 16 <= count; c += 16)
        for (int i = 0; i < 8; i++) {
            even[i] = fmaf((float)(codes[c / 2 + i] & 15), x[c + 2 * i], even[i]);
            odd[i] = fmaf((float)(codes[c / 2 + i] >> 4), x[c + 2 * i + 1], odd[i]);
        }
    float sum = even[0] + odd[0];
    for (int i = 1; i < 8; i++) sum += even[i] + odd[i];
    for (; c < count; c += 2) sum += (float)(codes[c / 2] & 15) * x[c] + (float)(codes[c / 2] >> 4) * x[c + 1];
    return sum;
}

static float dot8(const uint8_t *codes, const float *x, size_t count) {
    float lane[8] = {0};
    size_t c = 0;
    for (; c + 8 <= count; c += 8)
        for (int i = 0; i < 8; i++) lane[i] = fmaf((float)codes[c + i], x[c + i], lane[i]);
    float sum = lane[0];
    for (int i = 1; i < 8; i++) sum += lane[i];
    for (; c < count; c++) sum += (float)codes[c] * x[c];
    return sum;
}

// The weight rows from `first` on.
static void plain_rows(earlybird_weights w, size_t first, const float *input, const float *sums, size_t inputs, int bits, float *out) {
    for (size_t r = first; r < w.rows; r++)
        for (size_t m = 0; m < inputs; m++) {
            float total = 0;
            for (size_t g = 0; g < w.groups && g * w.group < w.cols; g++) {
                const size_t from = g * w.group, count = smaller(w.group, w.cols - from);
                const uint8_t *codes = w.codes + (r * w.cols + from) * bits / 8;
                const float *x = input + m * w.cols + from;
                const float dot = bits == 4 ? dot4(codes, x, count) : dot8(codes, x, count);
                total += dot * w.scales[r * w.groups + g] + w.zeros[r * w.groups + g] * sums[4 * g + m];
            }
            out[m * w.rows + r] = total;
        }
}

// MARK: - Multiplying, with NEON

#if VECTORS
// Where a function has parameters that are constants for each caller, so that the compiler lays out a loop for each.
#define INLINE static inline __attribute__((always_inline))

// Eight codes in lanes of 16 bits are also eight tiny half-precision numbers: the code times 2^-24, or 2^-20 for the upper
// half of a byte. Read like that they become floats in one step instead of two. The inputs get the opposite factor here,
// which rounds nothing, and the order in which the codes come out of their bytes.
INLINE void arrange(const float *x, size_t count, const int bits, float *y) {
    const float32x4_t low = vdupq_n_f32(0x1p24f), high = vdupq_n_f32(0x1p20f);
    if (bits == 4) {
        for (size_t c = 0; c < count; c += 32)
            for (int half = 0; half < 2; half++) {
                const float32x4x4_t v = vld4q_f32(x + c + 16 * half);
                for (int k = 0; k < 4; k++) vst1q_f32(y + c + 8 * k + 4 * half, vmulq_f32(v.val[k], k % 2 ? high : low));
            }
    } else {
        for (size_t c = 0; c < count; c += 16)
            for (int half = 0; half < 2; half++) {
                const float32x4x2_t v = vld2q_f32(x + c + 8 * half);
                for (int k = 0; k < 2; k++) vst1q_f32(y + c + 8 * k + 4 * half, vmulq_f32(v.val[k], low));
            }
    }
}

INLINE void turn(float32x4_t v[4]) {
    const float32x4_t a = vtrn1q_f32(v[0], v[1]), b = vtrn2q_f32(v[0], v[1]), c = vtrn1q_f32(v[2], v[3]), d = vtrn2q_f32(v[2], v[3]);
    v[0] = vreinterpretq_f32_f64(vtrn1q_f64(vreinterpretq_f64_f32(a), vreinterpretq_f64_f32(c)));
    v[1] = vreinterpretq_f32_f64(vtrn1q_f64(vreinterpretq_f64_f32(b), vreinterpretq_f64_f32(d)));
    v[2] = vreinterpretq_f32_f64(vtrn2q_f64(vreinterpretq_f64_f32(a), vreinterpretq_f64_f32(c)));
    v[3] = vreinterpretq_f32_f64(vtrn2q_f64(vreinterpretq_f64_f32(b), vreinterpretq_f64_f32(d)));
}

// One group: four weight rows times one input, or one row times up to four inputs, for which it is unpacked once.
INLINE float32x4_t dots(const uint8_t *codes, size_t stride, const float *x, size_t cols, size_t count, const int rows, const int inputs, const int bits) {
    const int parts = 16 / bits;
    float32x4_t sum[4][4], even[4], odd[4];
    for (int i = 0; i < 4; i++)
        for (int k = 0; k < parts; k++) sum[i][k] = vdupq_n_f32(0);
    for (size_t c = 0; c < count; c += 8 * parts, codes += 16)
        for (int r = 0; r < rows; r++) {
            const uint16x8_t first = vreinterpretq_u16_u8(vld1q_u8(codes + r * stride)), second = vshrq_n_u16(first, 8);
            const uint16x8_t low = vdupq_n_u16(0x0F), high = vdupq_n_u16(0xF0);
            const uint16x8_t four[4] = {vandq_u16(first, low), vandq_u16(first, high), vandq_u16(second, low), vandq_u16(second, high)};
            const uint16x8_t eight[2] = {vandq_u16(first, vdupq_n_u16(0xFF)), second};
            for (int k = 0; k < parts; k++) {
                const float16x8_t code = vreinterpretq_f16_u16(bits == 4 ? four[k] : eight[k % 2]);
                const float32x4_t a = vcvt_f32_f16(vget_low_f16(code)), b = vcvt_high_f32_f16(code);
                for (int m = 0; m < inputs; m++) {
                    const float *y = x + m * cols + c + 8 * k;
                    sum[r + m][k] = vfmaq_f32(vfmaq_f32(sum[r + m][k], a, vld1q_f32(y)), b, vld1q_f32(y + 4));
                }
            }
        }
    for (int i = 0; i < 4; i++) {
        even[i] = bits == 4 ? vaddq_f32(sum[i][0], sum[i][1]) : sum[i][0];
        odd[i] = bits == 4 ? vaddq_f32(sum[i][2], sum[i][3]) : sum[i][1];
    }
    // Now `even` has the lanes 0, 2, 4 and 6 of all four products and `odd` the others. They are added from the first to the last.
    turn(even);
    turn(odd);
    float32x4_t total = vaddq_f32(even[0], odd[0]);
    for (int i = 1; i < 4; i++) total = vaddq_f32(vaddq_f32(total, even[i]), odd[i]);
    return total;
}

INLINE void vector_rows(earlybird_weights w, const float *x, const float *sums, const int rows, const int inputs, const int bits, float *out) {
    const size_t stride = w.cols * bits / 8, n = w.groups;
    for (size_t r = 0; r + rows <= w.rows; r += rows) {
        float32x4_t total = vdupq_n_f32(0);
        for (size_t g = 0; g < n && g * w.group < w.cols; g++) {
            const size_t from = g * w.group, count = smaller(w.group, w.cols - from);
            const float32x4_t dot = dots(w.codes + r * stride + from * bits / 8, stride, x + from, w.cols, count, rows, inputs, bits);
            const float *s = w.scales + r * n + g, *z = w.zeros + r * n + g;
            const float32x4_t scaled = rows == 4 ? vmulq_f32(dot, (float32x4_t){s[0], s[n], s[2 * n], s[3 * n]}) : vmulq_n_f32(dot, s[0]);
            const float32x4_t shift = rows == 4 ? vmulq_n_f32((float32x4_t){z[0], z[n], z[2 * n], z[3 * n]}, sums[4 * g]) : vmulq_n_f32(vld1q_f32(sums + 4 * g), z[0]);
            total = vaddq_f32(total, vaddq_f32(scaled, shift));
        }
        float result[4];
        vst1q_f32(result, total);
        for (int i = 0; i < 4; i++)
            if (rows == 4) out[r + i] = result[i];
            else if (i < inputs) out[i * w.rows + r] = result[i];
    }
}

// Does as many weight rows as it can and says how many that were.
INLINE size_t with_vectors(earlybird_weights w, const float *input, const float *sums, size_t inputs, const int bits, float *scratch, float *out) {
    const size_t block = 128 / bits;
    if (w.cols % block || w.group % block || inputs < 1 || inputs > 4) return 0;
    arrange(input, inputs * w.cols, bits, scratch);
    switch (inputs) {
        case 1: vector_rows(w, scratch, sums, 4, 1, bits, out); return w.rows / 4 * 4;
        case 2: vector_rows(w, scratch, sums, 1, 2, bits, out); break;
        case 3: vector_rows(w, scratch, sums, 1, 3, bits, out); break;
        case 4: vector_rows(w, scratch, sums, 1, 4, bits, out); break;
    }
    return w.rows;
}
#endif

// MARK: - Multiplying

void earlybird_multiply4(earlybird_weights w, const float *restrict input, const float *restrict sums, size_t inputs, float *restrict scratch, float *restrict out) {
    size_t done = 0;
#if VECTORS
    done = with_vectors(w, input, sums, inputs, 4, scratch, out);
#endif
    plain_rows(w, done, input, sums, inputs, 4, out);
}

void earlybird_multiply8(earlybird_weights w, const float *restrict input, const float *restrict sums, size_t inputs, float *restrict scratch, float *restrict out) {
    size_t done = 0;
#if VECTORS
    done = with_vectors(w, input, sums, inputs, 8, scratch, out);
#endif
    plain_rows(w, done, input, sums, inputs, 8, out);
}

// MARK: - Attention

#if VECTORS
// `rows` keys, a multiple of four, times `count` queries. The lanes of a product are added as pairs: (0 + 1) + (2 + 3).
INLINE void score(const float *keys, size_t frames, const float *queries, size_t stride, const int rows, const int count, float scale, float *out) {
    float32x4_t sum[4][16];
    // Products of the first four columns, then fused, but the last four are rounded before they are added.
    for (int m = 0; m < count; m++)
        for (int r = 0; r < rows; r++) sum[m][r] = vmulq_f32(vld1q_f32(queries + m * stride), vld1q_f32(keys + 40 * r));
    for (int c = 4; c < 36; c += 4)
        for (int m = 0; m < count; m++)
            for (int r = 0; r < rows; r++) sum[m][r] = vfmaq_f32(sum[m][r], vld1q_f32(queries + m * stride + c), vld1q_f32(keys + 40 * r + c));
    for (int m = 0; m < count; m++)
        for (int r = 0; r < rows; r++) sum[m][r] = vaddq_f32(sum[m][r], vmulq_f32(vld1q_f32(queries + m * stride + 36), vld1q_f32(keys + 40 * r + 36)));
    for (int m = 0; m < count; m++)
        for (int r = 0; r < rows; r += 4) {
            const float32x4_t *s = sum[m] + r;
            vst1q_f32(out + m * frames + r, vmulq_n_f32(vpaddq_f32(vpaddq_f32(s[0], s[1]), vpaddq_f32(s[2], s[3])), scale));
        }
}

// A frame that is left over. If their number is odd, the last one adds its lanes as (0 + 2) + (1 + 3).
static float score_one(const float *key, const float *query, float scale, int odd) {
    float32x4_t sum = vmulq_f32(vld1q_f32(key), vld1q_f32(query));
    for (int c = 4; c < 36; c += 4) sum = vfmaq_f32(sum, vld1q_f32(key + c), vld1q_f32(query + c));
    sum = vaddq_f32(sum, vmulq_f32(vld1q_f32(key + 36), vld1q_f32(query + 36)));
    const float32x4_t half = odd ? vaddq_f32(sum, vextq_f32(sum, sum, 2)) : vpaddq_f32(sum, sum);
    return (vgetq_lane_f32(half, 0) + vgetq_lane_f32(half, 1)) * scale;
}

void earlybird_scores(const float *restrict keys, size_t frames, const float *restrict queries, size_t stride, size_t count, float scale, float *restrict scores) {
    size_t f = 0;
    if (count == 4) {
        for (; f + 4 <= frames; f += 4) score(keys + 40 * f, frames, queries, stride, 4, 4, scale, scores + f);
    } else {
        for (; f + 16 <= frames; f += 16) score(keys + 40 * f, frames, queries, stride, 16, 1, scale, scores + f);
        for (; f + 4 <= frames; f += 4) score(keys + 40 * f, frames, queries, stride, 4, 1, scale, scores + f);
    }
    for (; f < frames; f++)
        for (size_t m = 0; m < count; m++) scores[m * frames + f] = score_one(keys + 40 * f, queries + m * stride, scale, frames % 2 && f + 1 == frames);
}

// `vectors` times four columns. The first `split` of the vectors are added up in two chains, the even and the odd frames.
INLINE void mix(const float *values, size_t frames, const float *weights, const int count, const int vectors, const int split, float *out, size_t stride) {
    float32x4_t sum[2][4][10];
    for (int m = 0; m < count; m++)
        for (int i = 0; i < vectors; i++) sum[0][m][i] = sum[1][m][i] = vdupq_n_f32(0);
    size_t f = 0;
    for (; f + 2 <= frames; f += 2)
        for (int k = 0; k < 2; k++)
            for (int i = 0; i < vectors; i++) {
                const float32x4_t v = vld1q_f32(values + 40 * (f + k) + 4 * i);
                for (int m = 0; m < count; m++) {
                    float32x4_t *s = &sum[i < split ? k : 0][m][i];
                    *s = vfmaq_n_f32(*s, v, weights[m * frames + f + k]);
                }
            }
    for (int m = 0; m < count; m++)
        for (int i = 0; i < vectors; i++) {
            if (f < frames) sum[0][m][i] = vfmaq_n_f32(sum[0][m][i], vld1q_f32(values + 40 * f + 4 * i), weights[m * frames + f]);
            vst1q_f32(out + m * stride + 4 * i, i < split ? vaddq_f32(sum[0][m][i], sum[1][m][i]) : sum[0][m][i]);
        }
}

void earlybird_mix(const float *restrict values, size_t frames, const float *restrict weights, size_t count, float *restrict out, size_t stride) {
    const int two = frames > 409; // From here on Accelerate has two chains, but not for the last eight columns.
    if (count == 4) {
        // As many columns at a time as there are registers for four sums.
        if (two) for (int c = 0; c < 32; c += 8) mix(values + c, frames, weights, 4, 2, 2, out + c, stride);
        else for (int c = 0; c < 32; c += 16) mix(values + c, frames, weights, 4, 4, 0, out + c, stride);
        mix(values + 32, frames, weights, 4, 2, 0, out + 32, stride);
    } else if (two) {
        mix(values, frames, weights, 1, 10, 8, out, stride);
    } else {
        mix(values, frames, weights, 1, 10, 0, out, stride);
    }
}
#else
void earlybird_scores(const float *keys, size_t frames, const float *queries, size_t stride, size_t count, float scale, float *scores) {}
void earlybird_mix(const float *values, size_t frames, const float *weights, size_t count, float *out, size_t stride) {}
#endif
