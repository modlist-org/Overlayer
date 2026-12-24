//! A JS primitive in 64 bits. Every value that is not a number is a NaN pattern that arithmetic never produces.
const std = @import("std");

pub const Value = u64;

const tag_shift = 48;
const first_tag: u64 = 0xFFF9 << tag_shift;

pub const null_value: Value = 0xFFF9 << tag_shift;
pub const false_value: Value = 0xFFFA << tag_shift;
pub const true_value: Value = false_value | 1;
const const_string_tag: u64 = 0xFFFB << tag_shift;
const heap_string_tag: u64 = 0xFFFC << tag_shift;

pub const max_string = (1 << 24) - 1;

/// A range of the program's string pool, or of the evaluation's arena.
pub const StringRef = struct { start: u32, len: u32, heap: bool };

pub inline fn number(x: f64) Value {
    return @bitCast(x);
}

/// For numbers from outside, whose NaN payload is not known.
pub inline fn foreignNumber(x: f64) Value {
    return if (x == x) @bitCast(x) else @bitCast(std.math.nan(f64));
}

pub inline fn boolean(x: bool) Value {
    return if (x) true_value else false_value;
}

pub inline fn string(ref: StringRef) Value {
    const tag = if (ref.heap) heap_string_tag else const_string_tag;
    return tag | @as(u64, ref.start) << 24 | ref.len;
}

pub inline fn isNumber(v: Value) bool {
    return v < first_tag;
}

pub inline fn asNumber(v: Value) f64 {
    return @bitCast(v);
}

pub inline fn isBoolean(v: Value) bool {
    return v >> 1 == false_value >> 1;
}

pub inline fn isString(v: Value) bool {
    return v >= const_string_tag;
}

pub inline fn asString(v: Value) StringRef {
    return .{ .start = @truncate(v >> 24 & max_string), .len = @truncate(v & max_string), .heap = v >= heap_string_tag };
}

test "values keep apart" {
    const expect = std.testing.expect;
    for ([_]f64{ 0, -0.0, 1, -1, std.math.inf(f64), -std.math.inf(f64), std.math.nan(f64), -std.math.nan(f64), 0x1p-1074 }) |x| {
        try expect(isNumber(number(x)) and !isBoolean(number(x)) and !isString(number(x)));
    }
    for ([_]Value{ null_value, false_value, true_value, string(.{ .start = 0, .len = 0, .heap = false }), string(.{ .start = max_string, .len = max_string, .heap = true }) }) |v| {
        try expect(!isNumber(v));
        try expect(asNumber(v) != asNumber(v));
        try expect(asNumber(v) + 1 != asNumber(v) + 1);
    }
    try expect(isBoolean(true_value) and isBoolean(false_value) and !isBoolean(null_value) and !isString(true_value));
    const ref = asString(string(.{ .start = 77, .len = max_string, .heap = true }));
    try expect(ref.start == 77 and ref.len == max_string and ref.heap);
    try expect(isNumber(foreignNumber(@bitCast(@as(u64, 0xFFFF_FFFF_FFFF_FFFF)))));
}
