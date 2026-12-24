//! Conversions between JS numbers and UTF-16 text, exact per ECMA-262.
const std = @import("std");

pub const Error = error{Unsupported};

/// Longest text of `format` and of `toFixed` with up to `max_fixed_digits` digits.
pub const max_length = 48;
pub const max_fixed_digits = 22;

const digit_pairs = blk: {
    var pairs: [200]u16 = undefined;
    for (0..100) |i| {
        pairs[i * 2] = '0' + i / 10;
        pairs[i * 2 + 1] = '0' + i % 10;
    }
    break :blk pairs;
};

fn copyAscii(out: []u16, text: []const u8) usize {
    for (text, 0..) |c, i| out[i] = c;
    return text.len;
}

/// Writes `value` so that it ends at `end` and returns where it starts.
fn writeBackwards(out: []u16, end: usize, value: u64) usize {
    var at = end;
    var rest = value;
    while (rest >= 100) {
        const pair: usize = @intCast(rest % 100);
        rest /= 100;
        at -= 2;
        out[at] = digit_pairs[pair * 2];
        out[at + 1] = digit_pairs[pair * 2 + 1];
    }
    if (rest >= 10) {
        at -= 2;
        out[at] = digit_pairs[@intCast(rest * 2)];
        out[at + 1] = digit_pairs[@intCast(rest * 2 + 1)];
    } else {
        at -= 1;
        out[at] = '0' + @as(u16, @intCast(rest));
    }
    return at;
}

fn writeInteger(out: []u16, value: u64) usize {
    var digits: [20]u16 = undefined;
    const start = writeBackwards(&digits, digits.len, value);
    const len = digits.len - start;
    @memcpy(out[0..len], digits[start..]);
    return len;
}

/// Number::toString. `out` holds at least `max_length` units.
pub fn format(x: f64, out: []u16) usize {
    if (x != x) return copyAscii(out, "NaN");
    var n: usize = 0;
    const ax = @abs(x);
    if (x < 0) {
        out[0] = '-';
        n = 1;
    }
    if (ax == std.math.inf(f64)) return n + copyAscii(out[n..], "Infinity");
    if (ax < 0x1p53 and ax == @trunc(ax)) return n + writeInteger(out[n..], @intFromFloat(ax));
    const d = std.fmt.float.binaryToDecimal(u64, @bitCast(ax), 52, 11, false, &std.fmt.float.Backend64_TablesFull);
    var digits: [20]u16 = undefined;
    const start = writeBackwards(&digits, digits.len, d.mantissa);
    const s = digits[start..];
    const k: i32 = @intCast(s.len);
    const point = k + d.exponent;
    if (point > 0 and point <= 21) {
        if (point >= k) {
            @memcpy(out[n..][0..s.len], s);
            n += s.len;
            @memset(out[n..][0..@intCast(point - k)], '0');
            return n + @as(usize, @intCast(point - k));
        }
        const whole: usize = @intCast(point);
        @memcpy(out[n..][0..whole], s[0..whole]);
        out[n + whole] = '.';
        @memcpy(out[n + whole + 1 ..][0 .. s.len - whole], s[whole..]);
        return n + s.len + 1;
    }
    if (point <= 0 and point > -6) {
        const zeros: usize = @intCast(-point);
        out[n] = '0';
        out[n + 1] = '.';
        @memset(out[n + 2 ..][0..zeros], '0');
        n += 2 + zeros;
        @memcpy(out[n..][0..s.len], s);
        return n + s.len;
    }
    out[n] = s[0];
    n += 1;
    if (s.len > 1) {
        out[n] = '.';
        @memcpy(out[n + 1 ..][0 .. s.len - 1], s[1..]);
        n += s.len;
    }
    out[n] = 'e';
    out[n + 1] = if (point > 0) '+' else '-';
    n += 2;
    return n + writeInteger(out[n..], @abs(point - 1));
}

const powers_of_ten = blk: {
    var p: [max_fixed_digits + 1]u128 = undefined;
    p[0] = 1;
    for (1..p.len) |i| p[i] = p[i - 1] * 10;
    break :blk p;
};

/// Number.prototype.toFixed: rounds the exact binary value, ties away from zero. `digits` <= `max_fixed_digits`.
pub fn toFixed(x: f64, digits: u32, out: []u16) usize {
    const ax = @abs(x);
    if (!(ax < 1e21)) return format(x, out);
    var n: usize = 0;
    if (x < 0) {
        out[0] = '-';
        n = 1;
    }
    const bits: u64 = @bitCast(ax);
    const field: i32 = @intCast(bits >> 52);
    const m: u128 = (bits & 0xFFFFFFFFFFFFF) | @as(u64, if (field == 0) 0 else 0x10000000000000);
    const shift = 1075 - @as(i32, @max(field, 1));
    var scaled: u128 = undefined;
    var fraction = digits;
    if (shift <= 0) {
        scaled = m << @intCast(-shift);
        fraction = 0;
    } else if (shift >= 128) {
        scaled = 0;
    } else {
        const s: u7 = @intCast(shift);
        scaled = (m * powers_of_ten[digits] + (@as(u128, 1) << (s - 1))) >> s;
    }
    var text: [40]u16 = undefined;
    var at: usize = text.len;
    while (scaled > std.math.maxInt(u64)) {
        const low: u64 = @intCast(scaled % 100);
        scaled /= 100;
        at -= 2;
        text[at] = digit_pairs[@intCast(low * 2)];
        text[at + 1] = digit_pairs[@intCast(low * 2 + 1)];
    }
    at = writeBackwards(&text, at, @intCast(scaled));
    while (text.len - at <= fraction) {
        at -= 1;
        text[at] = '0';
    }
    const whole = text.len - at - fraction;
    @memcpy(out[n..][0..whole], text[at..][0..whole]);
    n += whole;
    if (digits > 0) {
        out[n] = '.';
        n += 1;
        if (fraction > 0) @memcpy(out[n..][0..fraction], text[at + whole ..]) else @memset(out[n..][0..digits], '0');
        n += digits;
    }
    return n;
}

pub fn isSpace(c: u16) bool {
    return switch (c) {
        '\t', 0x0B, 0x0C, ' ', 0xA0, 0xFEFF, 0x1680, 0x2000...0x200A, 0x202F, 0x205F, 0x3000 => true,
        else => isLineBreak(c),
    };
}

pub fn isLineBreak(c: u16) bool {
    return c == '\n' or c == '\r' or c == 0x2028 or c == 0x2029;
}

pub fn digitValue(c: u16) u32 {
    return switch (c) {
        '0'...'9' => c - '0',
        'a'...'z' => c - 'a' + 10,
        'A'...'Z' => c - 'A' + 10,
        else => 255,
    };
}

/// Digits of a base 2, 8 or 16 number. More than 53 significant bits are not supported.
pub fn parseRadix(text: []const u16, radix: u32) Error!?f64 {
    if (text.len == 0) return null;
    var v: u64 = 0;
    for (text) |c| {
        const d = digitValue(c);
        if (d >= radix) return null;
        v = v * radix + d;
        if (v >= 1 << 53) return error.Unsupported;
    }
    return @floatFromInt(v);
}

/// An unsigned decimal without separators: digits, fraction and exponent.
pub fn parseDecimal(text: []const u16) Error!?f64 {
    var buffer: [320]u8 = undefined;
    if (text.len + 2 > buffer.len) return error.Unsupported;
    var n: usize = 0;
    var i: usize = 0;
    var small: u64 = 0;
    while (i < text.len and text[i] >= '0' and text[i] <= '9') : (i += 1) {
        buffer[n] = @intCast(text[i]);
        n += 1;
        if (n < 16) small = small * 10 + (text[i] - '0');
    }
    if (i == text.len and n > 0 and n < 16) return @floatFromInt(small);
    var any = n > 0;
    if (!any) {
        buffer[0] = '0';
        n = 1;
    }
    if (i < text.len and text[i] == '.') {
        i += 1;
        const from = n;
        buffer[n] = '.';
        n += 1;
        while (i < text.len and text[i] >= '0' and text[i] <= '9') : (i += 1) {
            buffer[n] = @intCast(text[i]);
            n += 1;
        }
        if (n == from + 1) n = from else any = true;
    }
    if (!any) return null;
    if (i < text.len and (text[i] == 'e' or text[i] == 'E')) {
        buffer[n] = 'e';
        n += 1;
        i += 1;
        if (i < text.len and (text[i] == '+' or text[i] == '-')) {
            buffer[n] = @intCast(text[i]);
            n += 1;
            i += 1;
        }
        const from = i;
        while (i < text.len and text[i] >= '0' and text[i] <= '9') : (i += 1) {
            buffer[n] = @intCast(text[i]);
            n += 1;
        }
        // Longer exponents would only be zeros or an overflow.
        if (i == from) return null;
        if (i - from > 8) return error.Unsupported;
    }
    if (i != text.len) return null;
    return std.fmt.parseFloat(f64, buffer[0..n]) catch error.Unsupported;
}

fn startsWith(text: []const u16, comptime prefix: []const u8) bool {
    if (text.len < prefix.len) return false;
    for (prefix, 0..) |c, i| if (text[i] != c) return false;
    return true;
}

/// StringToNumber.
pub fn parse(source: []const u16) Error!f64 {
    var text = source;
    while (text.len > 0 and isSpace(text[0])) text = text[1..];
    while (text.len > 0 and isSpace(text[text.len - 1])) text = text[0 .. text.len - 1];
    if (text.len == 0) return 0;
    const nan = std.math.nan(f64);
    if (text.len > 2 and text[0] == '0') {
        const radix: u32 = switch (text[1]) {
            'x', 'X' => 16,
            'o', 'O' => 8,
            'b', 'B' => 2,
            else => 0,
        };
        if (radix != 0) return (try parseRadix(text[2..], radix)) orelse nan;
    }
    var negative = false;
    if (text[0] == '+' or text[0] == '-') {
        negative = text[0] == '-';
        text = text[1..];
    }
    const v = if (text.len == 8 and startsWith(text, "Infinity")) std.math.inf(f64) else (try parseDecimal(text)) orelse return nan;
    return if (negative) -v else v;
}

fn expectFormat(expected: []const u8, x: f64) !void {
    var out: [max_length]u16 = undefined;
    try expectAscii(expected, out[0..format(x, &out)]);
}

fn expectFixed(expected: []const u8, x: f64, digits: u32) !void {
    var out: [max_length]u16 = undefined;
    try expectAscii(expected, out[0..toFixed(x, digits, &out)]);
}

fn expectAscii(expected: []const u8, actual: []const u16) !void {
    var ascii: [max_length]u8 = undefined;
    for (actual, 0..) |c, i| ascii[i] = @intCast(c);
    try std.testing.expectEqualStrings(expected, ascii[0..actual.len]);
}

test "format" {
    const inf = std.math.inf(f64);
    try expectFormat("0", 0);
    try expectFormat("0", -0.0);
    try expectFormat("-1", -1);
    try expectFormat("100", 100);
    try expectFormat("99", 99);
    try expectFormat("12345", 12345);
    try expectFormat("NaN", -std.math.nan(f64));
    try expectFormat("-Infinity", -inf);
    try expectFormat("0.1", 0.1);
    try expectFormat("0.30000000000000004", 0.30000000000000004);
    try expectFormat("-123.456", -123.456);
    try expectFormat("9007199254740991", 9007199254740991);
    try expectFormat("9007199254740992", 9007199254740992);
    try expectFormat("123456789012345680000", 123456789012345680000.0);
    try expectFormat("1e+21", 1e21);
    try expectFormat("1.7976931348623157e+308", 1.7976931348623157e308);
    try expectFormat("5e-324", 5e-324);
    try expectFormat("0.000001", 1e-6);
    try expectFormat("1e-7", 1e-7);
    try expectFormat("-1.5e-9", -1.5e-9);
    try expectFormat("0.00001234", 1.234e-5);
    try expectFormat("1e+100", 1e100);
}

test "toFixed" {
    try expectFixed("0", 0, 0);
    try expectFixed("0.00", -0.0, 2);
    try expectFixed("-0.00", -0.001, 2);
    try expectFixed("1.00", 1, 2);
    try expectFixed("1.00", 1.005, 2);
    try expectFixed("2.67", 2.675, 2);
    try expectFixed("3", 2.5, 0);
    try expectFixed("-3", -2.5, 0);
    try expectFixed("0.5", 0.5, 1);
    try expectFixed("0.1000000000000000055511", 0.1, 22);
    try expectFixed("123456789.13", 123456789.125, 2);
    try expectFixed("1000000000000000128.00", 1000000000000000128, 2);
    try expectFixed("1e+21", 1e21, 2);
    try expectFixed("NaN", std.math.nan(f64), 2);
    try expectFixed("0.000", 5e-324, 3);
    try expectFixed("999999999999999868928.0", 999999999999999868928, 1);
    try expectFixed("0.0000000000000000000001", 1e-22, 22);
}

fn expectParse(expected: f64, text: []const u8) !void {
    var units: [64]u16 = undefined;
    for (text, 0..) |c, i| units[i] = c;
    const actual = try parse(units[0..text.len]);
    if (expected != expected) return std.testing.expect(actual != actual);
    try std.testing.expectEqual(@as(u64, @bitCast(expected)), @as(u64, @bitCast(actual)));
}

test "parse" {
    const nan = std.math.nan(f64);
    try expectParse(0, "");
    try expectParse(0, " \t\n ");
    try expectParse(12, " 12 ");
    try expectParse(-0.0, "-0");
    try expectParse(0.5, ".5");
    try expectParse(5, "5.");
    try expectParse(-5e3, "-5.e3");
    try expectParse(1e-7, "+1e-7");
    try expectParse(std.math.inf(f64), "Infinity");
    try expectParse(-std.math.inf(f64), "-Infinity");
    try expectParse(std.math.inf(f64), "1e999");
    try expectParse(255, "0xFf");
    try expectParse(5, "0b101");
    try expectParse(8, "0o10");
    try expectParse(10, "010");
    try expectParse(1234567890123456789.0, "1234567890123456789");
    for ([_][]const u8{ ".", "e5", "1e", "1e+", "-0x10", "0x", "0xg", "1 2", "infinity", "1_000", "--1", "1px", "+", "NaN" }) |bad| try expectParse(nan, bad);
}
