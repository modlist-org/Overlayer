//! Operators and Math functions on plain numbers, shared by constant folding and the interpreter.
const std = @import("std");
const math = @import("math.zig");

pub const Unary = enum { neg, plus, not, bnot };
pub const Binary = enum { add, sub, mul, div, mod, pow, band, bor, bxor, shl, sar, shr, lt, le, gt, ge, eq, ne, seq, sne };
pub const Logical = enum { land, lor, nullish };
pub const Func1 = enum(u8) {
    abs,
    acos,
    acosh,
    asin,
    asinh,
    atan,
    atanh,
    cbrt,
    ceil,
    clz32,
    cos,
    cosh,
    exp,
    expm1,
    floor,
    fround,
    log,
    log10,
    log1p,
    log2,
    round,
    sign,
    sin,
    sinh,
    sqrt,
    tan,
    tanh,
    trunc,
};
pub const Func2 = enum(u8) { atan2, imul, pow };
pub const FuncN = enum(u8) { hypot, max, min };

fn signed(x: u32) f64 {
    return @floatFromInt(@as(i32, @bitCast(x)));
}

pub fn call1(f: Func1, x: f64) f64 {
    return switch (f) {
        .abs => @abs(x),
        .acos => math.acos(x),
        .acosh => math.acosh(x),
        .asin => math.asin(x),
        .asinh => math.asinh(x),
        .atan => math.atan(x),
        .atanh => math.atanh(x),
        .cbrt => math.cbrt(x),
        .ceil => @ceil(x),
        .clz32 => @floatFromInt(@clz(math.toUint32(x))),
        .cos => math.cos(x),
        .cosh => math.cosh(x),
        .exp => math.exp(x),
        .expm1 => math.expm1(x),
        .floor => @floor(x),
        .fround => @as(f32, @floatCast(x)),
        .log => math.log(x),
        .log10 => math.log10(x),
        .log1p => math.log1p(x),
        .log2 => math.log2(x),
        .round => math.round(x),
        .sign => math.sign(x),
        .sin => math.sin(x),
        .sinh => math.sinh(x),
        .sqrt => @sqrt(x),
        .tan => math.tan(x),
        .tanh => math.tanh(x),
        .trunc => @trunc(x),
    };
}

pub fn call2(f: Func2, a: f64, b: f64) f64 {
    return switch (f) {
        .atan2 => math.atan2(a, b),
        .imul => signed(math.toUint32(a) *% math.toUint32(b)),
        .pow => math.pow(a, b),
    };
}

/// Everything but the comparisons.
pub fn arithmetic(op: Binary, a: f64, b: f64) f64 {
    return switch (op) {
        .add => a + b,
        .sub => a - b,
        .mul => a * b,
        .div => a / b,
        .mod => math.mod(a, b),
        .pow => math.pow(a, b),
        .band => signed(math.toUint32(a) & math.toUint32(b)),
        .bor => signed(math.toUint32(a) | math.toUint32(b)),
        .bxor => signed(math.toUint32(a) ^ math.toUint32(b)),
        .shl => signed(math.toUint32(a) << @truncate(math.toUint32(b))),
        .sar => @floatFromInt(@as(i32, @bitCast(math.toUint32(a))) >> @truncate(math.toUint32(b))),
        .shr => @floatFromInt(math.toUint32(a) >> @truncate(math.toUint32(b))),
        else => unreachable,
    };
}

pub fn isComparison(op: Binary) bool {
    return switch (op) {
        .lt, .le, .gt, .ge, .eq, .ne, .seq, .sne => true,
        else => false,
    };
}

pub fn compare(op: Binary, a: f64, b: f64) bool {
    return switch (op) {
        .lt => a < b,
        .le => a <= b,
        .gt => a > b,
        .ge => a >= b,
        .eq, .seq => a == b,
        .ne, .sne => a != b,
        else => unreachable,
    };
}

pub fn bitNot(x: f64) f64 {
    return signed(~math.toUint32(x));
}
