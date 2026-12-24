//! Math.* as V8 computes it. Nothing here calls the C library, whose results differ between systems.
//! Ports of fdlibm and of the glibc and Arm sin, cos and pow; the polynomial forms must stay as they are.
const std = @import("std");
const tables = @import("math_tables.zig");

const nan = std.math.nan(f64);
const inf = std.math.inf(f64);

pub const asin = std.math.asin;
pub const acos = std.math.acos;
pub const atan = std.math.atan;
pub const expm1 = std.math.expm1;
pub const cbrt = std.math.cbrt;

pub fn atan2(y: f64, x: f64) f64 {
    return std.math.atan2(y, x);
}

inline fn bitsOf(x: f64) u64 {
    return @bitCast(x);
}

inline fn fromBits(x: u64) f64 {
    return @bitCast(x);
}

inline fn high(x: f64) i32 {
    return @bitCast(@as(u32, @truncate(bitsOf(x) >> 32)));
}

inline fn low(x: f64) u32 {
    return @truncate(bitsOf(x));
}

inline fn withHigh(x: f64, h: i32) f64 {
    return fromBits((@as(u64, @as(u32, @bitCast(h))) << 32) | low(x));
}

/// x mod pi/2 as a high and a low part, and the quadrant.
const Reduced = struct { a: f64, da: f64, n: u32 };

/// Payne-Hanek reduction. Valid for finite |x| >= 2^20.
fn reduceLarge(x: f64) Reduced {
    const bits = bitsOf(x);
    const m = (bits & 0xFFFFFFFFFFFFF) | 0x10000000000000;
    const e = @as(i32, @intCast((bits >> 52) & 0x7FF)) - 1075;
    // Bits of 2/pi that only add multiples of 4 to the quotient are skipped.
    const skip: u32 = @intCast(@max(e - 2, 0));
    var window: u256 = 0;
    for (0..4) |i| window = (window << 64) | tables.two_over_pi[skip / 64 + i];
    window <<= @intCast(skip % 64);
    window >>= 64;
    const frac_bits: u32 = @intCast(@as(i32, @intCast(skip)) + 192 - e);
    const product = window * m;
    var n: u32 = @truncate(@as(u256, product >> @intCast(frac_bits)));
    var frac = product & ((@as(u256, 1) << @intCast(frac_bits)) - 1);
    var negative = false;
    if (frac >> @intCast(frac_bits - 1) != 0) {
        n +%= 1;
        negative = true;
        frac = (@as(u256, 1) << @intCast(frac_bits)) - frac;
    }
    if (frac == 0) return .{ .a = 0, .da = 0, .n = n & 3 };
    const lead: u32 = @clz(frac);
    const frac128: u128 = @truncate((frac << @intCast(lead)) >> 128);
    const half_pi: u256 = 0xC90FDAA22168C234C4C6628B80DC1CD1; // pi/2 * 2^127
    const r: u128 = @truncate((frac128 * half_pi) >> 128);
    // y = r * 2^(256 - lead - frac_bits - 127)
    const scale = 129 - @as(i32, @intCast(lead)) - @as(i32, @intCast(frac_bits));
    const hi: f64 = @floatFromInt(r);
    const rest: i128 = @bitCast(r -% @as(u128, @intFromFloat(hi)));
    const lo: f64 = @floatFromInt(rest);
    var a = std.math.scalbn(hi, scale);
    var da = std.math.scalbn(lo, scale);
    if (negative) {
        a = -a;
        da = -da;
    }
    if (bits >> 63 != 0) return .{ .a = -a, .da = -da, .n = (0 -% n) & 3 };
    return .{ .a = a, .da = da, .n = n & 3 };
}

const half_pi_hi: f64 = 0x1.921FB54442D18p0;
const half_pi_lo: f64 = 0x1.1A62633145C07p-54;

fn reduceMedium(x: f64) Reduced {
    const t = x * 0x1.45F306DC9C883p-1 + 0x1.8p52;
    const xn = t - 0x1.8p52;
    const y = (x - xn * 0x1.921FB58p0) + xn * 0x1.DDE973Cp-27;
    var t1 = xn * -0x1.CB3B398p-55;
    const t2 = y - t1;
    var db = (y - t2) - t1;
    t1 = xn * -0x1.D747F23E32ED7p-83;
    const b = t2 - t1;
    db += (t2 - b) - t1;
    return .{ .a = b, .da = db, .n = @truncate(bitsOf(t) & 3) };
}

fn sinTaylor(xx: f64, a: f64, da: f64) f64 {
    const poly = ((((-0x1.ADDFFC2FCDF59p-26 * xx + 0x1.71DE27B9A7ED9p-19) * xx - 0x1.A01A019DB08B8p-13) * xx + 0x1.1111111110ECEp-7) * xx) - 0x1.5555555555555p-3;
    return a + ((poly * a - 0.5 * da) * xx + da);
}

const Node = struct { sn: f64, ssn: f64, cs: f64, ccs: f64 };

inline fn sincosNode(u: f64) Node {
    const r = &tables.sincos[low(u)];
    return .{ .sn = fromBits(r[0]), .ssn = fromBits(r[1]), .cs = fromBits(r[2]), .ccs = fromBits(r[3]) };
}

const sn3 = -1.66666666666664880952546298448555E-01;
const sn5 = 8.33333214285722277379541354343671E-03;
const cs2 = 4.99999999999999999999950396842453E-01;
const cs4 = -4.16666666666664434524222570944589E-02;
const cs6 = 1.38888874937886182943E-03;

fn cosCore(a: f64, da: f64) f64 {
    const dx = if (a < 0) -da else da;
    const u = 0x1.8p45 + @abs(a);
    const x = @abs(a) - (u - 0x1.8p45) + dx;
    const xx = x * x;
    const s = x + x * xx * (sn3 + xx * sn5);
    const c = xx * (cs2 + xx * (cs4 + xx * cs6));
    const r = sincosNode(u);
    return r.cs + ((r.ccs - s * r.ssn - r.cs * c) - r.sn * s);
}

fn sinCore(a: f64, da: f64) f64 {
    if (@abs(a) < 0.126) return sinTaylor(a * a, a, da);
    const dx = if (a <= 0) -da else da;
    const u = 0x1.8p45 + @abs(a);
    const x = @abs(a) - (u - 0x1.8p45);
    const xx = x * x;
    const s = x + (dx + x * xx * (sn3 + xx * sn5));
    const c = x * dx + xx * (cs2 + xx * (cs4 + xx * cs6));
    const r = sincosNode(u);
    return std.math.copysign(r.sn + ((r.ssn + s * r.ccs - r.sn * c) + r.cs * s), a);
}

fn sinQuadrant(r: Reduced, n: u32) f64 {
    const v = if (n & 1 != 0) cosCore(r.a, r.da) else sinCore(r.a, r.da);
    return if (n & 2 != 0) -v else v;
}

pub fn sin(x: f64) f64 {
    const k = high(x) & 0x7FFFFFFF;
    if (k < 0x3E500000) return x;
    if (k < 0x3FEB6000) return sinCore(x, 0);
    if (k < 0x400368FD) return std.math.copysign(cosCore(half_pi_hi - @abs(x), half_pi_lo), x);
    if (k >= 0x7FF00000) return nan;
    const r = if (k < 0x419921FB) reduceMedium(x) else reduceLarge(x);
    return sinQuadrant(r, r.n);
}

pub fn cos(x: f64) f64 {
    const k = high(x) & 0x7FFFFFFF;
    if (k < 0x3E400000) return 1;
    if (k < 0x3FEB6000) return cosCore(x, 0);
    if (k < 0x400368FD) {
        const y = half_pi_hi - @abs(x);
        const a = y + half_pi_lo;
        return sinCore(a, (y - a) + half_pi_lo);
    }
    if (k >= 0x7FF00000) return nan;
    const r = if (k < 0x419921FB) reduceMedium(x) else reduceLarge(x);
    return sinQuadrant(r, r.n + 1);
}

fn tanCore(x_: f64, y_: f64, odd: bool) f64 {
    const T = [_]f64{
        3.33333333333334091986e-01, 1.33333333333201242699e-01, 5.39682539762260521377e-02,
        2.18694882948595424599e-02, 8.86323982359930005737e-03, 3.59207910759131235356e-03,
        1.45620945432529025516e-03, 5.88041240820264096874e-04, 2.46463134818469906812e-04,
        7.81794442939557092300e-05, 7.14072491382608190305e-05, -1.85586374855275456654e-05,
        2.59073051863633712884e-05,
    };
    var x = x_;
    var y = y_;
    const negative = high(x) < 0;
    const big = (high(x) & 0x7FFFFFFF) >= 0x3FE59428;
    if (big) {
        if (negative) {
            x = -x;
            y = -y;
        }
        x = (0x1.921FB54442D18p-1 - x) + (0x1.1A62633145C07p-55 - y);
        y = 0;
    }
    const z = x * x;
    var w = z * z;
    var r = T[1] + w * (T[3] + w * (T[5] + w * (T[7] + w * (T[9] + w * T[11]))));
    var v = z * (T[2] + w * (T[4] + w * (T[6] + w * (T[8] + w * (T[10] + w * T[12])))));
    const s = z * x;
    r = y + z * (s * (r + v) + y) + s * T[0];
    w = x + r;
    if (big) {
        const one: f64 = if (odd) -1 else 1;
        v = one - 2 * (x + (r - w * w / (w + one)));
        return if (negative) -v else v;
    }
    if (!odd) return w;
    const w0 = fromBits(bitsOf(w) & 0xFFFFFFFF00000000);
    v = r - (w0 - x);
    const a = -1.0 / w;
    const a0 = fromBits(bitsOf(a) & 0xFFFFFFFF00000000);
    return a0 + a * (1.0 + a0 * w0 + a0 * v);
}

fn reduceTan(x: f64) Reduced {
    const ix = high(x) & 0x7FFFFFFF;
    if (ix >= 0x413921FB) return reduceLarge(x);
    const pio2_1 = 1.57079632673412561417e+00;
    const pio2_1t = 6.07710050650619224932e-11;
    var f = x * 6.36619772367581382433e-01 + 0x1.8p52 - 0x1.8p52;
    var n: i32 = @intFromFloat(f);
    var r = x - f * pio2_1;
    var w = f * pio2_1t;
    if (@abs(r - w) > 0x1.921FB54442D18p-1) {
        const step: f64 = if (r - w < 0) -1 else 1;
        f += step;
        n += @intFromFloat(step);
        r = x - f * pio2_1;
        w = f * pio2_1t;
    }
    var a = r - w;
    const ex = ix >> 20;
    // Up to 9pi/4 one round is enough unless x is next to a multiple of pi/2.
    const single = ix <= 0x401C463B and ix & 0xFFFFF != 0x921FB and ix != 0x4012D97C;
    if (!single and ex - ((high(a) >> 20) & 0x7FF) > 16) {
        var t = r;
        w = f * 6.07710050630396597660e-11;
        r = t - w;
        w = f * 2.02226624879595063154e-21 - ((t - r) - w);
        a = r - w;
        if (ex - ((high(a) >> 20) & 0x7FF) > 49) {
            t = r;
            w = f * 2.02226624871116645580e-21;
            r = t - w;
            w = f * 8.47842766036889956997e-32 - ((t - r) - w);
            a = r - w;
        }
    }
    return .{ .a = a, .da = (r - a) - w, .n = @bitCast(n) };
}

pub fn tan(x: f64) f64 {
    const ix = high(x) & 0x7FFFFFFF;
    if (ix <= 0x3FE921FB) return if (ix < 0x3E400000) x else tanCore(x, 0, false);
    if (ix >= 0x7FF00000) return nan;
    const r = reduceTan(x);
    return tanCore(r.a, r.da, r.n & 1 != 0);
}

pub fn exp(x_: f64) f64 {
    const ln2hi = 6.93147180369123816490e-01;
    const ln2lo = 1.90821492927058770002e-10;
    const P1 = 1.66666666666666019037e-01;
    const P2 = -2.77777777770155933842e-03;
    const P3 = 6.61375632143793436117e-05;
    const P4 = -1.65339022054652515390e-06;
    const P5 = 4.13813679705723846039e-08;
    var x = x_;
    if (x != x) return nan;
    if (x > 709.782712893383973096) return inf;
    if (x < -745.13321910194110842) return 0;
    // V8 does the same: the last bit would be wrong.
    if (x == 1) return 2.718281828459045235360;
    const hx = high(x) & 0x7FFFFFFF;
    var k: i32 = 0;
    var hi = x;
    var lo: f64 = 0;
    if (hx > 0x3FD62E42) {
        const half: f64 = if (x < 0) -0.5 else 0.5;
        k = if (hx > 0x3FF0A2B2) @intFromFloat(1.44269504088896338700e+00 * x + half) else if (x < 0) -1 else 1;
        const dk: f64 = @floatFromInt(k);
        hi = x - dk * ln2hi;
        lo = dk * ln2lo;
        x = hi - lo;
    } else if (hx <= 0x3E300000) {
        return 1 + x;
    }
    const xx = x * x;
    const c = x - xx * (P1 + xx * (P2 + xx * (P3 + xx * (P4 + xx * P5))));
    const y = 1 + (x * c / (2 - c) - lo + hi);
    if (k == 0) return y;
    if (k > -1022 and k < 1023) return y * fromBits(@as(u64, @intCast(k + 1023)) << 52);
    return std.math.scalbn(y, k);
}

const Lg = [_]f64{
    6.666666666666735130e-01, 3.999999999940941908e-01, 2.857142874366239149e-01, 2.222219843214978396e-01,
    1.818357216161805012e-01, 1.531383769920937332e-01, 1.479819860511658591e-01,
};
const ln2_hi = 6.93147180369123816490e-01;
const ln2_lo = 1.90821492927058770002e-10;

inline fn logPoly(z: f64) f64 {
    const w = z * z;
    const t1 = w * (Lg[1] + w * (Lg[3] + w * Lg[5]));
    const t2 = z * (Lg[0] + w * (Lg[2] + w * (Lg[4] + w * Lg[6])));
    return t2 + t1;
}

pub fn log(x_: f64) f64 {
    var x = x_;
    if (!(x > 0)) return if (x == 0) -inf else nan;
    if (x == inf) return inf;
    var k: i32 = 0;
    if (high(x) < 0x00100000) {
        k = -54;
        x *= 0x1p54;
    }
    var hx = high(x);
    k += (hx >> 20) - 1023;
    hx &= 0x000FFFFF;
    var i: i32 = (hx + 0x95F64) & 0x100000;
    x = withHigh(x, hx | (i ^ 0x3FF00000));
    k += i >> 20;
    const f = x - 1.0;
    const dk: f64 = @floatFromInt(k);
    if ((0x000FFFFF & (2 + hx)) < 3) {
        if (f == 0) return if (k == 0) 0 else dk * ln2_hi + dk * ln2_lo;
        const R = f * f * (0.5 - 0.33333333333333333 * f);
        return if (k == 0) f - R else dk * ln2_hi - ((R - dk * ln2_lo) - f);
    }
    const s = f / (2.0 + f);
    const R = logPoly(s * s);
    i = (hx - 0x6147A) | (0x6B851 - hx);
    if (i > 0) {
        const hfsq = 0.5 * f * f;
        if (k == 0) return f - (hfsq - s * (hfsq + R));
        return dk * ln2_hi - ((hfsq - (s * (hfsq + R) + dk * ln2_lo)) - f);
    }
    if (k == 0) return f - s * (f - R);
    return dk * ln2_hi - ((s * (f - R) - dk * ln2_lo) - f);
}

pub fn log2(x_: f64) f64 {
    const ivln2hi = 1.44269504072144627571e+00;
    const ivln2lo = 1.67517131648865118353e-10;
    var x = x_;
    if (!(x > 0)) return if (x == 0) -inf else nan;
    if (x == inf) return inf;
    if (x == 1) return 0;
    var k: i32 = 0;
    if (high(x) < 0x00100000) {
        k = -54;
        x *= 0x1p54;
    }
    var hx = high(x) + (0x3FF00000 - 0x3FE6A09E);
    k += (hx >> 20) - 0x3FF;
    hx = (hx & 0x000FFFFF) + 0x3FE6A09E;
    x = withHigh(x, hx);
    const f = x - 1.0;
    const hfsq = 0.5 * f * f;
    const s = f / (2.0 + f);
    const R = logPoly(s * s);
    const hi = fromBits(bitsOf(f - hfsq) & 0xFFFFFFFF00000000);
    const lo = f - hi - hfsq + s * (hfsq + R);
    const val_hi = hi * ivln2hi;
    const val_lo = (lo + hi) * ivln2lo + lo * ivln2hi;
    const y: f64 = @floatFromInt(k);
    const w = y + val_hi;
    return val_lo + ((y - w) + val_hi) + w;
}

pub fn log10(x_: f64) f64 {
    var x = x_;
    if (!(x > 0)) return if (x == 0) -inf else nan;
    if (x == inf) return inf;
    if (x == 1) return 0;
    var k: i32 = 0;
    if (high(x) < 0x00100000) {
        k = -54;
        x *= 0x1p54;
    }
    k += (high(x) >> 20) - 1023;
    const i: i32 = if (k < 0) 1 else 0;
    const y: f64 = @floatFromInt(k + i);
    x = withHigh(x, (high(x) & 0x000FFFFF) | ((0x3FF - i) << 20));
    const z = y * 3.69423907715893078616e-13 + 4.34294481903251816668e-01 * log(x);
    return z + y * 3.01029995663611771306e-01;
}

pub fn log1p(x: f64) f64 {
    const hx = high(x);
    const ax = hx & 0x7FFFFFFF;
    var k: i32 = 1;
    var f: f64 = 0;
    var hu: i32 = 1;
    var c: f64 = 0;
    if (x != x or x < -1) return nan;
    if (x == -1) return -inf;
    if (hx < 0x3FDA827A) {
        if (ax < 0x3E200000) return if (ax < 0x3C900000) x else x - x * x * 0.5;
        if (hx > 0 or hx <= @as(i32, @bitCast(@as(u32, 0xBFD2BEC4)))) {
            k = 0;
            f = x;
        }
    }
    if (hx >= 0x7FF00000) return x;
    if (k != 0) {
        var u = x;
        if (hx < 0x43400000) {
            u = 1.0 + x;
            hu = high(u);
            k = (hu >> 20) - 1023;
            c = if (k > 0) 1.0 - (u - x) else x - (u - 1.0);
            c /= u;
        } else {
            hu = high(u);
            k = (hu >> 20) - 1023;
        }
        hu &= 0x000FFFFF;
        if (hu < 0x6A09E) {
            u = withHigh(u, hu | 0x3FF00000);
        } else {
            k += 1;
            u = withHigh(u, hu | 0x3FE00000);
            hu = (0x00100000 - hu) >> 2;
        }
        f = u - 1.0;
    }
    const hfsq = 0.5 * f * f;
    const fk: f64 = @floatFromInt(k);
    if (hu == 0) {
        if (f == 0) return if (k == 0) 0 else fk * ln2_hi + (c + fk * ln2_lo);
        const R = hfsq * (1.0 - 0.66666666666666666 * f);
        if (k == 0) return f - R;
        return fk * ln2_hi - ((R - (fk * ln2_lo + c)) - f);
    }
    const s = f / (2.0 + f);
    const z = s * s;
    const R = z * (Lg[0] + z * (Lg[1] + z * (Lg[2] + z * (Lg[3] + z * (Lg[4] + z * (Lg[5] + z * Lg[6]))))));
    if (k == 0) return f - (hfsq - s * (hfsq + R));
    return fk * ln2_hi - ((hfsq - (s * (hfsq + R) + (fk * ln2_lo + c))) - f);
}

pub fn sinh(x: f64) f64 {
    const ax = @abs(x);
    const h: f64 = if (x < 0) -0.5 else 0.5;
    if (ax < 22) {
        if (ax < 0x1p-28) return x;
        const t = expm1(ax);
        return if (ax < 1) h * (2 * t - t * t / (t + 1)) else h * (t + t / (t + 1));
    }
    if (ax < 709.7822265625) return h * exp(ax);
    if (ax <= 710.4758600739439) {
        const w = exp(0.5 * ax);
        return (h * w) * w;
    }
    return x * 1.0e307;
}

pub fn cosh(x: f64) f64 {
    const ix = high(x) & 0x7FFFFFFF;
    const ax = @abs(x);
    if (ix < 0x3FD62E43) {
        const t = expm1(ax);
        const w = 1 + t;
        return if (ix < 0x3C800000) w else 1 + (t * t) / (w + w);
    }
    if (ix < 0x40360000) {
        const t = exp(ax);
        return 0.5 * t + 0.5 / t;
    }
    if (ix < 0x40862E42) return 0.5 * exp(ax);
    if (ax <= 710.4758600739439) {
        const w = exp(0.5 * ax);
        return (0.5 * w) * w;
    }
    return if (x != x) nan else inf;
}

pub fn tanh(x: f64) f64 {
    const ix = high(x) & 0x7FFFFFFF;
    if (x != x) return nan;
    var z: f64 = 1;
    if (ix < 0x40360000) {
        if (ix < 0x3E300000) return x;
        if (ix >= 0x3FF00000) {
            z = 1.0 - 2.0 / (expm1(2 * @abs(x)) + 2.0);
        } else {
            const t = expm1(-2 * @abs(x));
            z = -t / (t + 2.0);
        }
    }
    return std.math.copysign(z, x);
}

pub fn asinh(x: f64) f64 {
    const ix = high(x) & 0x7FFFFFFF;
    if (ix >= 0x7FF00000 or ix < 0x3E300000) return if (x != x) nan else x;
    const ax = @abs(x);
    var w: f64 = undefined;
    if (ix > 0x41B00000) {
        w = log(ax) + 6.93147180559945286227e-01;
    } else if (ix > 0x40000000) {
        w = log(2.0 * ax + 1.0 / (@sqrt(x * x + 1.0) + ax));
    } else {
        const t = x * x;
        w = log1p(ax + t / (1.0 + @sqrt(1.0 + t)));
    }
    return if (x > 0) w else -w;
}

pub fn acosh(x: f64) f64 {
    if (!(x >= 1)) return nan;
    if (x == 1) return 0;
    const hx = high(x);
    if (hx >= 0x41B00000) return if (x == inf) inf else log(x) + 6.93147180559945286227e-01;
    if (hx > 0x40000000) {
        const t = x * x;
        return log(2.0 * x - 1.0 / (x + @sqrt(t - 1.0)));
    }
    const t = x - 1.0;
    return log1p(t + @sqrt(2.0 * t + t * t));
}

pub fn atanh(x_: f64) f64 {
    const x = @abs(x_);
    if (!(x <= 1)) return nan;
    if (x == 1) return std.math.copysign(inf, x_);
    const ix = high(x);
    if (ix < 0x3E300000) return x_;
    var t = x + x;
    t = if (ix < 0x3FE00000) 0.5 * log1p(t + t * x / (1.0 - x)) else 0.5 * log1p(t / (1.0 - x));
    return if (x_ > 0) t else -t;
}

/// 0 when the finite value is not an integer, 1 when it is odd, 2 when it is even.
fn integerKind(y: f64) u2 {
    const iy = bitsOf(y);
    const e: i32 = @intCast(iy >> 52 & 0x7FF);
    if (e < 0x3FF) return 0;
    if (e > 0x3FF + 52) return 2;
    const unit = @as(u64, 1) << @intCast(0x3FF + 52 - e);
    if (iy & (unit - 1) != 0) return 0;
    return if (iy & unit != 0) 1 else 2;
}

/// Math.pow and `**`.
pub fn pow(x: f64, y: f64) f64 {
    if (y == 0) return 1;
    if (x != x or y != y) return nan;
    if (y == 1) return x;
    if (y == 2) return x * x;
    const ax = @abs(x);
    if (@abs(y) == inf) {
        if (ax == 1) return nan;
        return if ((ax > 1) == (y > 0)) inf else 0;
    }
    const negative = std.math.signbit(x);
    const parity = integerKind(y);
    const minus = negative and parity == 1;
    if (ax == 0 or ax == inf) {
        const r: f64 = if ((ax == 0) == (y > 0)) 0 else inf;
        return if (minus) -r else r;
    }
    if (negative and parity == 0) return nan;
    if (ax == 1) return if (minus) -1 else 1;
    const r = powPositive(ax, y);
    return if (minus) -r else r;
}

fn powPositive(x: f64, y: f64) f64 {
    const top_y: u32 = @intCast(bitsOf(y) >> 52 & 0x7FF);
    if (top_y >= 0x43E) return if ((x > 1) == (y > 0)) inf else 0;
    if (top_y < 0x3BE) return if (x > 1) 1.0 + y else 1.0 - y;
    var ix = bitsOf(x);
    if (ix >> 52 == 0) ix = bitsOf(x * 0x1p52) -% (52 << 52);

    // log(x) = hi + lo
    const A = [_]f64{
        -0x1p-1,                   0x1.555555555556p-2 * -2,  -0x1.0000000000006p-2 * -2, 0x1.999999959554ep-3 * 4,
        -0x1.555555529a47ap-3 * 4, 0x1.2495b9b4845e9p-3 * -8, -0x1.0002b8b263fc3p-3 * -8,
    };
    const tmp = ix -% 0x3FE6955500000000;
    const entry = &tables.pow_log[@as(u7, @truncate(tmp >> 45))];
    const k = @as(i64, @bitCast(tmp)) >> 52;
    const iz = ix -% (tmp & (0xFFF << 52));
    const z = fromBits(iz);
    const kd: f64 = @floatFromInt(k);
    const invc = fromBits(entry[0]);
    const zhi = fromBits((iz + (1 << 31)) & 0xFFFFFFFF00000000);
    const rhi = zhi * invc - 1.0;
    const rlo = (z - zhi) * invc;
    const r = rhi + rlo;
    const t1 = kd * 0x1.62e42fefa3800p-1 + fromBits(entry[1]);
    const t2 = t1 + r;
    const lo1 = kd * 0x1.ef35793c76730p-45 + fromBits(entry[2]);
    const lo2 = t1 - t2 + r;
    const ar = A[0] * r;
    const ar2 = r * ar;
    const ar3 = r * ar2;
    const arhi = A[0] * rhi;
    const arhi2 = rhi * arhi;
    const h = t2 + arhi2;
    const lo3 = rlo * (ar + arhi);
    const lo4 = t2 - h + arhi2;
    const p = ar3 * (A[1] + r * A[2] + ar2 * (A[3] + r * A[4] + ar2 * (A[5] + r * A[6])));
    const l = lo1 + lo2 + lo3 + lo4 + p;
    const hi = h + l;
    const lo = h - hi + l;

    // y * log(x) = ehi + elo
    const split = ~@as(u64, 0) << 27;
    const yhi = fromBits(bitsOf(y) & split);
    const lhi = fromBits(bitsOf(hi) & split);
    const llo = hi - lhi + lo;
    const ehi = yhi * lhi;
    const elo = (y - yhi) * lhi + y * llo;
    return expSum(ehi, elo);
}

/// exp(x + tail)
fn expSum(x: f64, tail: f64) f64 {
    var top: u32 = @intCast(bitsOf(x) >> 52 & 0x7FF);
    if (top < 0x3C9) return 1.0 + x;
    if (top >= 0x409) return if (x < 0) 0 else inf;
    if (top >= 0x408) top = 0;
    const z = 0x1.71547652b82fep0 * 128.0 * x;
    const shifted = z + 0x1.8p52;
    const ki = bitsOf(shifted);
    const kd = shifted - 0x1.8p52;
    const r = x + kd * -0x1.62e42fefa0000p-8 + kd * -0x1.cf79abc9e3b3ap-47 + tail;
    const entry = &tables.exp2[@as(u7, @truncate(ki))];
    const sbits = entry[1] +% (ki << 45);
    const r2 = r * r;
    const tmp = fromBits(entry[0]) + r + r2 * (0x1.ffffffffffdbdp-2 + r * 0x1.555555555543cp-3) + r2 * r2 * (0x1.55555cf172b91p-5 + r * 0x1.1111167a4d017p-7);
    if (top != 0) {
        const scale = fromBits(sbits);
        return scale + scale * tmp;
    }
    if (ki & 0x80000000 == 0) {
        const scale = fromBits(sbits -% (1009 << 52));
        return 0x1p1009 * (scale + scale * tmp);
    }
    const scale = fromBits(sbits +% (1022 << 52));
    var v = scale + scale * tmp;
    if (v < 1.0) {
        var lo = scale - v + scale * tmp;
        const hi = 1.0 + v;
        lo = 1.0 - hi + v + lo;
        v = (hi + lo) - 1.0;
    }
    return 0x1p-1022 * v;
}

/// The `%` operator.
pub fn mod(x: f64, y: f64) f64 {
    if (y == 0 or y != y or x != x or @abs(x) == inf) return nan;
    const ax = @abs(x);
    const ay = @abs(y);
    if (ax < ay) return x;
    var r: f64 = undefined;
    if (ax < 0x1p53 and ay == @trunc(ay) and ax == @trunc(ax)) {
        r = @floatFromInt(@as(u64, @intFromFloat(ax)) % @as(u64, @intFromFloat(ay)));
    } else {
        r = @rem(ax, ay);
    }
    return if (std.math.signbit(x)) -r else r;
}

pub fn round(x: f64) f64 {
    const up = @ceil(x);
    return if (up - 0.5 > x) up - 1 else up;
}

pub fn sign(x: f64) f64 {
    return if (x > 0) 1 else if (x < 0) -1 else x;
}

/// JS ToInt32 as its bit pattern.
pub fn toUint32(x: f64) u32 {
    if (@abs(x) < 0x1p63) return @truncate(@as(u64, @bitCast(@as(i64, @intFromFloat(x)))));
    if (x != x or @abs(x) == inf) return 0;
    const bits = bitsOf(x);
    const shift = (bits >> 52 & 0x7FF) - 1075;
    if (shift >= 32) return 0;
    const m: u32 = @truncate(((bits & 0xFFFFFFFFFFFFF) | 0x10000000000000) << @intCast(shift));
    return if (bits >> 63 != 0) 0 -% m else m;
}

pub fn max(a: f64, b: f64) f64 {
    if (a != a or b != b) return nan;
    if (a == b) return if (std.math.signbit(a)) b else a;
    return if (a > b) a else b;
}

pub fn min(a: f64, b: f64) f64 {
    if (a != a or b != b) return nan;
    if (a == b) return if (std.math.signbit(a)) a else b;
    return if (a < b) a else b;
}

pub fn hypot(values: []const f64) f64 {
    var largest: f64 = 0;
    var has_nan = false;
    for (values) |v| {
        if (v != v) has_nan = true else largest = @max(largest, @abs(v));
    }
    if (largest == inf) return inf;
    if (has_nan) return nan;
    if (largest == 0) return 0;
    var sum: f64 = 0;
    var compensation: f64 = 0;
    for (values) |v| {
        const n = @abs(v) / largest;
        const summand = n * n - compensation;
        const preliminary = sum + summand;
        compensation = (preliminary - sum) - summand;
        sum = preliminary;
    }
    return @sqrt(sum) * largest;
}

test "special values" {
    const expectEqual = std.testing.expectEqual;
    const neg_zero: f64 = -0.0;
    for ([_]*const fn (f64) f64{ sin, cos, tan }) |f| {
        try std.testing.expect(std.math.isNan(f(inf)));
        try std.testing.expect(std.math.isNan(f(nan)));
    }
    try expectEqual(@as(u64, @bitCast(neg_zero)), @as(u64, @bitCast(sin(neg_zero))));
    try expectEqual(@as(u64, @bitCast(neg_zero)), @as(u64, @bitCast(round(-0.3))));
    try expectEqual(@as(f64, -2), round(-2.5));
    try expectEqual(@as(f64, 3), round(2.5));
    try expectEqual(@as(f64, 0), round(0.49999999999999994));
    try expectEqual(@as(f64, 0x1.fffffffffffffp52), round(0x1.fffffffffffffp52));
    try std.testing.expect(std.math.isNan(pow(1, inf)));
    try std.testing.expect(std.math.isNan(pow(-8, 1.0 / 3.0)));
    try expectEqual(@as(f64, 1), pow(nan, 0));
    try expectEqual(@as(f64, -inf), pow(neg_zero, -3));
    try expectEqual(@as(f64, 0x1p-1074), pow(2, -1074));
    try expectEqual(@as(f64, 0), pow(2, -1076));
    try expectEqual(@as(f64, inf), pow(2, 1024));
    try expectEqual(@as(f64, 1024), pow(2, 10));
    try expectEqual(@as(f64, 1e22), pow(10, 22));
    try expectEqual(@as(f64, 0.5), mod(5.5, 1));
    try expectEqual(@as(f64, -2), mod(-5, 3));
    try expectEqual(@as(f64, 3), mod(3, inf));
    try std.testing.expect(std.math.isNan(mod(1, 0)));
    try expectEqual(@as(u32, 0xFFFFFFFF), toUint32(-1));
    try expectEqual(@as(u32, 0), toUint32(0x1p32));
    try expectEqual(@as(u32, 0x80000000), toUint32(0x1p31));
    try expectEqual(@as(u32, 0x80000000), toUint32(-0x1.0000001p80 * 0x1p-21));
    try expectEqual(@as(f64, 5), hypot(&.{ 3, 4 }));
    try expectEqual(@as(f64, 5), hypot(&.{ -3, 4, 0 }));
}

test "large arguments keep their precision" {
    // Correctly rounded references.
    try std.testing.expectEqual(@as(f64, -0.8522008497671888), sin(1e22));
    try std.testing.expectEqual(@as(f64, 0.523214785395139), cos(1e22));
    try std.testing.expectEqual(@as(f64, -0.8178819121159085), sin(1e300));
    try std.testing.expectEqual(@as(f64, -0.5753861119575491), cos(1e300));
    try std.testing.expectEqual(-sin(1e22), sin(-1e22));
    try std.testing.expectEqual(cos(1e22), cos(-1e22));
    var x: f64 = 0x1p20;
    while (x < 1e300) : (x *= 1.7e3) {
        const s = sin(x);
        const c = cos(x);
        try std.testing.expectApproxEqAbs(@as(f64, 1), s * s + c * c, 4e-16);
        try std.testing.expectApproxEqRel(s / c, tan(x), 1e-15);
    }
    // Both reductions agree where they overlap.
    x = 1.7e6;
    while (x < 1.0e8) : (x *= 1.01) {
        const a = reduceMedium(x);
        const b = reduceLarge(x);
        try std.testing.expectEqual(a.n, b.n);
        try std.testing.expectApproxEqRel(a.a, b.a, 1e-15);
    }
}
