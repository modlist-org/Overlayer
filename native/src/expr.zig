//! The C interface of the expression engine, and its tests.
const std = @import("std");
const emit = @import("emit.zig");
const parse = @import("parse.zig");
const value = @import("value.zig");
const vm = @import("vm.zig");

const allocator = @import("memory.zig").allocator;

/// Flags of `ov_expr_compile`.
const flag_statements = 1;
const flag_bare_values = 2;

pub const Info = extern struct {
    state_size: u32,
    /// Of the value stack, where the numbers of an array result are.
    values_offset: u32,
    site_count: u32,
    /// `scalar` and `array` bits: the kinds of result the expression can have.
    results: u32,

    const scalar = 1;
    const array = 2;
};

pub fn compile(source: []const u16, flags: u32) ?*vm.Program {
    var scratch = std.heap.ArenaAllocator.init(allocator);
    defer scratch.deinit();
    const parsed = parse.parse(scratch.allocator(), source, .{ .statements = flags & flag_statements != 0 }) catch return null;
    return emit.build(allocator, &parsed, if (flags & flag_bare_values != 0) .values else .functions) catch null;
}

pub export fn ov_expr_compile(source: [*]const u16, len: usize, flags: u32) ?*vm.Program {
    return compile(source[0..len], flags);
}

pub export fn ov_expr_free(program: *vm.Program) void {
    emit.destroy(allocator, program);
}

pub export fn ov_expr_info(program: *const vm.Program, info: *Info) void {
    info.* = .{
        .state_size = @sizeOf(vm.State) + program.slots * @sizeOf(value.Value),
        .values_offset = @sizeOf(vm.State),
        .site_count = @intCast(program.sites.len),
        .results = (if (program.returns_scalar) @as(u32, Info.scalar) else 0) | (if (program.returns_array) @as(u32, Info.array) else 0),
    };
}

pub export fn ov_expr_site(program: *const vm.Program, index: u32, site: *vm.Site) void {
    site.* = program.sites[index];
}

/// Writes a literal argument of a site to the first four fields of the state.
pub export fn ov_expr_literal(program: *const vm.Program, site: u32, index: u32, state: *vm.State) void {
    vm.describe(state, program.pool, program.literals[program.sites[site].first_literal + index]);
}

/// Returns the site whose tag has to be read, or one of `done`, `done_text` and `failed`.
pub export fn ov_expr_run(program: *const vm.Program, state: *vm.State) i32 {
    return vm.run(program, state);
}

pub export fn ov_expr_resume_number(state: *vm.State, x: f64) i32 {
    return vm.@"resume"(state, value.foreignNumber(x));
}

pub export fn ov_expr_resume_boolean(state: *vm.State, x: u32) i32 {
    return vm.@"resume"(state, value.boolean(x != 0));
}

pub export fn ov_expr_resume_null(state: *vm.State) i32 {
    return vm.@"resume"(state, value.null_value);
}

pub export fn ov_expr_resume_text(state: *vm.State, text: ?[*]const u16, len: u32) i32 {
    return vm.resumeText(state, if (text) |t| t[0..len] else &.{});
}

/// Writes a computed argument of the site the evaluation stopped at to the first four fields of the state.
pub export fn ov_expr_argument(state: *vm.State, index: u32) void {
    vm.describe(state, state.program.pool, vm.argument(state, index));
}

/// After `done_text`, or to give up a stopped evaluation.
pub export fn ov_expr_end(state: *vm.State) void {
    vm.end(state);
}

const testing = std.testing;

const Result = union(enum) { number: f64, boolean: bool, null, text: []const u8, array: []const f64, rejected, failed };
const Tag = struct { []const u8, Result };

/// Evaluates like the C# side does. `log` receives the names of the tags in the order they were read.
fn evaluate(source: []const u8, flags: u32, tags: []const Tag, log: ?*std.ArrayList(u8)) !Result {
    const a = std.heap.page_allocator;
    const units = try std.unicode.utf8ToUtf16LeAlloc(a, source);
    defer a.free(units);
    const p = compile(units, flags) orelse return .rejected;
    defer ov_expr_free(p);
    var info: Info = undefined;
    ov_expr_info(p, &info);
    const memory = try a.alignedAlloc(u8, .@"8", info.state_size);
    defer a.free(memory);
    @memset(memory, 0xAA);
    const s: *vm.State = @ptrCast(memory.ptr);
    var next = ov_expr_run(p, s);
    while (next >= 0) {
        var site: vm.Site = undefined;
        ov_expr_site(p, @intCast(next), &site);
        const name = try std.unicode.utf16LeToUtf8Alloc(a, site.name[0..site.name_len]);
        defer a.free(name);
        if (log) |l| {
            try l.appendSlice(a, name);
            for (0..site.argc) |i| {
                if (site.flags & vm.Site.literal != 0) {
                    var literal: vm.State = undefined;
                    ov_expr_literal(p, @intCast(next), @intCast(i), &literal);
                    try appendValue(l, &literal);
                } else {
                    ov_expr_argument(s, @intCast(i));
                    try appendValue(l, s);
                }
            }
            try l.append(a, ' ');
        }
        const found = for (tags) |tag| {
            if (std.mem.eql(u8, tag[0], name)) break tag[1];
        } else return error.UnknownTag;
        next = switch (found) {
            .number => |x| ov_expr_resume_number(s, x),
            .boolean => |x| ov_expr_resume_boolean(s, @intFromBool(x)),
            .null => ov_expr_resume_null(s),
            .text => |t| blk: {
                const wide = try std.unicode.utf8ToUtf16LeAlloc(a, t);
                defer a.free(wide);
                break :blk ov_expr_resume_text(s, wide.ptr, @intCast(wide.len));
            },
            else => unreachable,
        };
    }
    if (next == vm.failed) return .failed;
    try testing.expectEqual(next == vm.done_text, s.arena != null);
    return switch (s.kind) {
        .number => .{ .number = s.num },
        .boolean => .{ .boolean = s.num != 0 },
        .null => .null,
        .string => blk: {
            const text = try std.unicode.utf16LeToUtf8Alloc(a, s.str.?[0..s.len]);
            if (next == vm.done_text) ov_expr_end(s);
            break :blk .{ .text = text };
        },
        .array => blk: {
            const slots: [*]const f64 = @ptrCast(@alignCast(memory.ptr + info.values_offset));
            break :blk .{ .array = try a.dupe(f64, slots[0..s.len]) };
        },
    };
}

fn appendValue(log: *std.ArrayList(u8), s: *const vm.State) !void {
    const a = std.heap.page_allocator;
    switch (s.kind) {
        .number => try log.print(a, ",{d}", .{s.num}),
        .boolean => try log.print(a, ",{}", .{s.num != 0}),
        .null => try log.appendSlice(a, ",null"),
        .string => for (s.str.?[0..s.len], 0..) |c, i| {
            if (i == 0) try log.append(a, ',');
            try log.append(a, @intCast(c));
        },
        .array => unreachable,
    }
}

const test_tags = [_]Tag{
    .{ "Five", .{ .number = 5 } },                 .{ "Half", .{ .number = 0.5 } },  .{ "Zero", .{ .number = 0 } },
    .{ "NaNs", .{ .number = std.math.nan(f64) } }, .{ "On", .{ .boolean = true } },  .{ "Off", .{ .boolean = false } },
    .{ "Name", .{ .text = "abc" } },               .{ "Digits", .{ .text = "12" } }, .{ "Empty", .{ .text = "" } },
    .{ "None", .null },
    .{ "점수", .{ .number = 98.5 } },
};

fn expect(expected: Result, source: []const u8) !void {
    try expectWith(expected, source, flag_statements);
}

fn expectWith(expected: Result, source: []const u8, flags: u32) !void {
    const actual = try evaluate(source, flags, &test_tags, null);
    const same = std.meta.activeTag(expected) == std.meta.activeTag(actual) and switch (expected) {
        .number => |x| @as(u64, @bitCast(x)) == @as(u64, @bitCast(actual.number)) or x != x and actual.number != actual.number,
        .boolean => |x| x == actual.boolean,
        .text => |x| std.mem.eql(u8, x, actual.text),
        .array => |x| std.mem.eql(f64, x, actual.array),
        .null, .rejected, .failed => true,
    };
    if (!same) {
        std.debug.print("\n{s}\n", .{source});
        printResult(expected);
        printResult(actual);
        return error.TestUnexpectedResult;
    }
}

fn printResult(r: Result) void {
    switch (r) {
        .number => |x| std.debug.print("  number {d}\n", .{x}),
        .boolean => |x| std.debug.print("  boolean {}\n", .{x}),
        .text => |x| std.debug.print("  text \"{s}\"\n", .{x}),
        .array => |x| std.debug.print("  array {any}\n", .{x}),
        else => std.debug.print("  {s}\n", .{@tagName(r)}),
    }
}

fn expectNumber(expected: f64, source: []const u8) !void {
    try expect(.{ .number = expected }, source);
}

fn expectText(expected: []const u8, source: []const u8) !void {
    try expect(.{ .text = expected }, source);
}

fn expectBoolean(expected: bool, source: []const u8) !void {
    try expect(.{ .boolean = expected }, source);
}

fn expectReads(expected: []const u8, source: []const u8, flags: u32) !void {
    var log: std.ArrayList(u8) = .empty;
    defer log.deinit(std.heap.page_allocator);
    _ = try evaluate(source, flags, &test_tags, &log);
    try testing.expectEqualStrings(expected, log.items);
}

test "arithmetic and precedence" {
    try expectNumber(7, "1 + 2 * 3");
    try expectNumber(9, "(1 + 2) * 3");
    try expectNumber(512, "2 ** 3 ** 2");
    try expectNumber(64, "(2 ** 3) ** 2");
    try expectNumber(-4, "-(2 ** 2)");
    try expectNumber(0.25, "2 ** -2");
    try expectNumber(-1, "-7 % 3");
    try expectNumber(2.5, "Tag.Five() / 2");
    try expectNumber(0.4, "2 / Tag.Five()");
    try expectNumber(-3, "2 - Tag.Five()");
    try expectNumber(-0.0, "-Tag.Zero()");
    try expectNumber(std.math.inf(f64), "1 / Tag.Zero()");
    try expectNumber(std.math.nan(f64), "Tag.Zero() / 0");
    try expectNumber(6, "1 + Five");
    try expectNumber(6, "Five + 1");
    try expectNumber(50, "Five * Five * 2");
    try expectNumber(3, "Tag.Five() - 5 + 3");
    try expectNumber(1, "Tag.Five() % 2");
    try expectNumber(25, "Tag.Five() ** 2");
    try expectNumber(-1.5, "((((-1.5))))");
    try expectNumber(5, "+Tag.Five()");
    try expectNumber(3, "1+/* comment */2 // rest");
}

test "numbers" {
    try expectNumber(255, "0xff");
    try expectNumber(5, "0b101");
    try expectNumber(8, "0o10");
    try expectNumber(1000000, "1_000_000");
    try expectNumber(0.5, ".5");
    try expectNumber(5, "5.");
    try expectNumber(1500, "1.5e+3");
    try expectText("5.0", "5..toFixed(1)");
    for ([_][]const u8{ "010", "08", "1_", "1__0", "0x", "1px", "1n", "1.2.3", "5.toFixed(1)", "0x1.8", "1e", "0_1" }) |bad| try expect(.rejected, bad);
}

test "bitwise operators use int32" {
    try expectNumber(-1, "~0");
    try expectNumber(-6, "~Tag.Five()");
    try expectNumber(-2147483648, "1 << 31");
    try expectNumber(4294967295, "-1 >>> 0");
    try expectNumber(-1, "-1 >> 5");
    try expectNumber(1, "Tag.Five() & 3");
    try expectNumber(7, "Tag.Five() | 2");
    try expectNumber(6, "Tag.Five() ^ 3");
    try expectNumber(10, "Tag.Five() << 33");
    try expectNumber(0, "4294967296 | 0");
    try expectNumber(12, "Tag.Digits() | 0");
}

test "comparison and logic" {
    try expectBoolean(true, "Tag.Five() > 4");
    try expectBoolean(true, "4 < Tag.Five()");
    try expectBoolean(false, "Tag.NaNs() == Tag.NaNs()");
    try expectBoolean(true, "Tag.NaNs() != Tag.NaNs()");
    try expectBoolean(false, "Tag.NaNs() >= 0");
    try expectBoolean(true, "Tag.None() >= 0");
    try expectBoolean(false, "Tag.None() == 0");
    try expectBoolean(true, "Tag.None() == null");
    try expectBoolean(true, "Tag.On() == 1");
    try expectBoolean(false, "Tag.On() === 1");
    try expectBoolean(true, "Tag.On() === true");
    try expectBoolean(true, "Tag.Digits() == 12");
    try expectBoolean(false, "Tag.Digits() === 12");
    try expectBoolean(true, "Tag.Digits() > 9");
    try expectBoolean(false, "Tag.Digits() > '9'");
    try expectBoolean(true, "Tag.Name() === 'abc'");
    try expectBoolean(true, "'ab' + 'c' === Tag.Name()");
    try expectBoolean(true, "Tag.Name() < 'abd'");
    try expectBoolean(true, "Tag.Name() !== 'ab'");
    try expectNumber(1, "Tag.Five() > 3 && Tag.On() ? 1 : 2");
    try expectNumber(0, "Tag.Zero() && Tag.Five()");
    try expectNumber(5, "Tag.Zero() || Tag.Five()");
    try expectNumber(0, "Tag.Zero() ?? Tag.Five()");
    try expectNumber(5, "Tag.None() ?? Tag.Five()");
    try expectNumber(3, "Tag.Empty() ? 2 : 3");
    try expectNumber(2, "Tag.Name() ? 2 : 3");
    try expectNumber(3, "Tag.NaNs() ? 2 : 3");
    try expectNumber(3, "Tag.None() ? 2 : 3");
    try expectNumber(30, "Tag.Zero() ? 10 : Tag.Off() ? 20 : 30");
    try expectBoolean(true, "!Tag.Zero()");
    try expectBoolean(false, "!!Tag.Empty()");
    try expectBoolean(true, "Boolean(Tag.Name())");
    try expectNumber(7, "true ? 7 : 8");
    try expectBoolean(true, "(Tag.Zero() ?? 1) || true");
    for ([_][]const u8{ "1 ?? 2 || 3", "1 || 2 ?? 3", "1 && 2 ?? 3", "-1 ** 2", "!1 ** 2" }) |bad| try expect(.rejected, bad);
}

test "text" {
    try expectText("abc", "Tag.Name()");
    try expectText("abc!", "Tag.Name() + '!'");
    try expectText("abc5", "Tag.Name() + Tag.Five()");
    try expectText("5abc", "Tag.Five() + Tag.Name()");
    try expectText("x5y0.5z", "'x' + Tag.Five() + \"y\" + Tag.Half() + 'z'");
    try expectText("abcabc-abcabc", "const s = Tag.Name() + Tag.Name(); s + '-' + s");
    try expectText("5true", "'' + Tag.Five() + Tag.On()");
    try expectText("null!", "Tag.None() + '!'");
    try expectText("NaN", "'' + Tag.NaNs()");
    try expectNumber(6, "Tag.On() + Tag.Five()");
    try expectNumber(5, "Tag.None() + Tag.Five()");
    try expectText("a5b", "`a${Tag.Five()}b`");
    try expectText(" 5 : abc ", "` ${ Tag.Five() } : ${Tag.Name()} `");
    try expectText("", "``");
    try expectText("5", "`${Five}`");
    try expectText("a`b${c", "`a\\`b\\${c`");
    try expectText("in out", "`in ${`out`}`");
    try expectText("98.5점", "점수 + '점'");
    try expectText("tab\tquote' \u{1F600}\u{3042}", "'tab\\tquote\\' \\u{1F600}\\u3042'");
    try expectText("ab", "'a\\\nb'");
    try expectText("5.00", "Tag.Five().toFixed(2)");
    try expectText("0.5", "Tag.Half().toFixed(1)");
    try expectText("1", "Tag.Half().toFixed()");
    try expectText("005", "String(Tag.Five()).padStart(3, '0')");
    try expectText("5xyx", "Tag.Five().toString().padEnd(4, 'xy')");
    try expectText("  abc", "Tag.Name().padStart(5)");
    try expectText("abc", "Tag.Name().padStart(2, '0')");
    try expectNumber(3, "Tag.Name().length");
    try expectNumber(12, "Number(Tag.Digits())");
    try expectNumber(std.math.nan(f64), "Number(Tag.Name())");
    try expectNumber(24, "Tag.Digits() * 2");
    try expectNumber(0, "Tag.Empty() * 2");
    // The text of a method result is a new string each time.
    try expectText("0.500.50", "Tag.Half().toFixed(2) + Tag.Half().toFixed(2)");
    try expect(.failed, "Tag.Name().toFixed(2)");
    try expect(.failed, "Tag.None().toString()");
    try expect(.failed, "Tag.Five().length");
    for ([_][]const u8{ "'a", "'a\nb'", "`a", "`a${1`", "'\\01'", "'\\8'", "'\\xg0'", "Tag.Name().trim()", "Tag.Name()[0]", "Tag.Name()?.length", "Tag.Five().toFixed(101)", "Tag.Five().toFixed(Tag.Five())" }) |bad| try expect(.rejected, bad);
}

test "Math" {
    try expectNumber(3, "Math.max(1, 3, 2)");
    try expectNumber(5, "Math.max(1, Tag.Five(), 2)");
    try expectNumber(0.5, "Math.min(Tag.Five(), Tag.Half())");
    try expectNumber(1, "Math.max(0, Math.min(1, Tag.Five()))");
    try expectNumber(std.math.nan(f64), "Math.max(Tag.NaNs(), 1)");
    try expectNumber(5, "Math.max(Tag.Five())");
    try expectNumber(12, "Math.max(Tag.Digits(), 3)");
    try expectNumber(5, "Math.hypot(3, 4)");
    try expectNumber(13, "Math.hypot(Tag.Five(), 12)");
    try expectNumber(3, "Math.round(2.5)");
    try expectNumber(-2, "Math.round(-2.5)");
    try expectNumber(1, "Math.sign(Tag.Five())");
    try expectNumber(3.141592653589793, "Math.PI");
    try expectNumber(32, "Math.pow(2, Tag.Five())");
    try expectNumber(29, "Math.clz32(Tag.Five())");
    try expectNumber(-5, "Math.imul(0xffffffff, Tag.Five())");
    for ([_][]const u8{ "Math.random()", "Math.max()", "Math.sin()", "Math.sin(1, 2)", "Math.pow(2)", "Math.PI()", "Math.foo", "Math", "Math['PI']" }) |bad| try expect(.rejected, bad);
}

test "arrays" {
    try expect(.{ .array = &.{ 1, 2.5, 5 } }, "[1, 2.5, Tag.Five()]");
    try expect(.{ .array = &.{ 1, 0, 0 } }, "[Tag.On(), Tag.Off(), Tag.None(),]");
    try expect(.{ .array = &.{ 5, 5 } }, "Tag.On() ? [Tag.Five(), Tag.Five()] : [0, 0]");
    try expect(.{ .array = &.{5} }, "([Tag.Five()])");
    try expect(.failed, "[Tag.Name(), 1]");
    for ([_][]const u8{ "[]", "[1,,2]", "[1, [2]]", "[1] + 1", "[...Tag.Five()]", "Tag.Five([1])", "[1, 2][0]" }) |bad| try expect(.rejected, bad);
}

test "declarations" {
    try expectNumber(35, "const a = Tag.Five(), b = a + 2; a * b");
    try expectNumber(11, "let a = 5\nlet b = 6\na + b");
    try expect(.{ .array = &.{ 25, 1 } }, "const a = Tag.Five();\n[a * a, a > 1];");
    try expectNumber(3, "1 + 2;;");
    for ([_][]const u8{ "const a = 1", "const a = 1; a = 2", "const a = 1 a", "const a = a; a", "let a = 1, a = 2; a", "const Math = 1; Math", "const a = b, b = 1; a", "1; 2", "1, 2", "{ 1 }" }) |bad| try expect(.rejected, bad);
    try expectWith(.rejected, "const a = 1; a", 0);
    try expectWith(.rejected, "1;", 0);
}

test "tags are read when and in the order JS reads them" {
    try expectReads("Five Half ", "Tag.Five() + Tag.Half()", flag_statements);
    try expectReads("Off Half ", "Tag.Off() ? Tag.Five() : Tag.Half()", flag_statements);
    try expectReads("Zero ", "Tag.Zero() && Tag.Five()", flag_statements);
    try expectReads("Five ", "Tag.Five() || Tag.Half()", flag_statements);
    try expectReads("Five,1,a,true,null,-2 ", "Tag.Five(1, 'a', true, null, -2)", flag_statements);
    try expectReads("Half Five,1,1.5 Five,5,x ", "Tag.Five(1, Tag.Half() + 1) + Tag.Five(5, 'x')", flag_statements);
    try expectReads("Name On Five,abc!,true ", "Tag.Five(Tag.Name() + '!', Tag.On())", flag_statements);
    // A bare name is converted after the operand to its right was evaluated.
    try expectReads("Half Five ", "Five + Half()", flag_statements);
    try expectReads("Five Half ", "Five + Half", flag_statements);
    try expectReads("Half Zero Five ", "Five - (Half() + Zero)", flag_statements);
    try expectNumber(4.5, "Five - Half()");
    try expectReads("Five Half ", "Five + Half()", flag_statements | flag_bare_values);
}

test "bare names" {
    for ([_][]const u8{ "Five", "Five ? 1 : 2", "!Five", "Five && 1", "1 || Five", "Five === 5", "Five ?? 1", "[Five, 1]", "Tag.Five(Half)", "Five == Half", "Five == null", "Five == Tag.None()", "Five.toFixed(1)", "Tag.Five", "Math.max(Five, Half())", "(On ? Five : 1) + 1", "const a = Five; a" }) |bad| {
        try expect(.rejected, bad);
    }
    try expectBoolean(true, "Five == 5");
    try expectBoolean(true, "Five > 4");
    try expectNumber(5, "Math.max(Five, Half)");
    const values = flag_bare_values;
    try expectWith(.{ .number = 5 }, "Five", values);
    try expectWith(.{ .number = 1 }, "On ? 1 : 2", values);
    try expectWith(.{ .number = 2 }, "Zero ? 1 : 2", values);
    try expectWith(.{ .text = "5.0" }, "Five.toFixed(1)", values);
    try expectWith(.{ .text = "abc" }, "On && Name", values);
}

test "everything else is left to V8" {
    for ([_][]const u8{
        "",             " ",            "1 +",            "(1",       "1)",        "a.b",           "a[0]",         "a = 1",        "a += 1",
        "a++",          "--a",          "new Date()",     "typeof a", "void 0",    "x => x",        "function(){}", "{}",           "({})",
        "/re/",         "1 in a",       "a instanceof b", "this",     "undefined", "'a' 'b'",       "a?.b",         "a\\u0061",     "\u{e9}t\u{e9}",
        "if (1) 2",     "return 1",     "a ? b",          "a ? b :",  "1 /* open", "Tag['Five']()", "globalThis",   "eval('1')",    "a``",
        "Tag.Five()()", "(Tag).Five()", "#a",             "@a",       "1 <!-- 2",  "String",        "String()",     "String(1, 2)", "await 1",
    }) |source| try expect(.rejected, source);
}

test "limits" {
    const a = std.heap.page_allocator;
    var deep: std.ArrayList(u8) = .empty;
    try deep.appendNTimes(a, '(', 5000);
    try deep.append(a, '1');
    try deep.appendNTimes(a, ')', 5000);
    try expect(.rejected, deep.items);
    deep.clearRetainingCapacity();
    try deep.appendNTimes(a, '-', 1);
    for (0..5000) |_| try deep.appendSlice(a, " -");
    try deep.append(a, '1');
    try expect(.rejected, deep.items);
    deep.clearRetainingCapacity();
    for (0..3000) |_| try deep.appendSlice(a, "1?1:");
    try deep.append(a, '1');
    try expect(.rejected, deep.items);
    deep.clearRetainingCapacity();
    for (0..3000) |_| try deep.appendSlice(a, "2**");
    try deep.append(a, '1');
    try expect(.rejected, deep.items);
    // A long flat chain is fine, an endless one is not.
    deep.clearRetainingCapacity();
    try deep.append(a, '0');
    for (0..200) |_| try deep.appendSlice(a, "+Half");
    try expectNumber(100, deep.items);
    for (0..200) |_| try deep.appendSlice(a, "+Half");
    try expect(.rejected, deep.items);
    deep.clearRetainingCapacity();
    try deep.appendNTimes(a, ' ', parse.max_source + 1);
    try deep.append(a, '1');
    try expect(.rejected, deep.items);
    // Text that would not end is given up.
    try expect(.failed, "const a = Tag.Name().padEnd(4096, 'x'); const b = a+a+a+a+a+a+a+a+a+a+a+a+a+a+a+a+a+a; const c = b+b+b+b+b+b; const d = c+c+c+c; d");
}

test "no input crashes the engine" {
    const tokens = [_][]const u8{
        "1",         "0",         "2.5",     "1e999",    "0x7fffffff", "'a'",    "'12'",      "''",               "`x${",    "}",           "`",       "(",       ")",  "[",  "]",  ",",    "?",    ":", "??",   "&&",     "||",         "+",          "-",  "*",         "/",          "%",         "**",
        "~",         "!",         "<",       ">",        "<=",         "==",     "===",       "!=",               "<<",      ">>",          ">>>",     "&",       "|",  "^",  ";",  "\n",   " ",    ".", "Five", "Half()", "Tag.Name()", "Tag.None()", "On", "Tag.Five(", "Tag.NaNs()", "Math.max(", "Math.hypot(",
        "Math.sin(", "Math.pow(", "Math.PI", "const a=", "a",          "let b=", ".toFixed(", ".padStart(4,'0')", ".length", ".toString()", "String(", "Number(", "//", "/*", "*/", "true", "null",
        "점수",
    };
    var prng = std.Random.DefaultPrng.init(20251225);
    const random = prng.random();
    var source: std.ArrayList(u8) = .empty;
    defer source.deinit(std.heap.page_allocator);
    var accepted: u32 = 0;
    for (0..40_000) |i| {
        source.clearRetainingCapacity();
        for (0..random.intRangeAtMost(usize, 1, 14)) |_| {
            try source.appendSlice(std.heap.page_allocator, tokens[random.uintLessThan(usize, tokens.len)]);
        }
        const result = evaluate(source.items, @truncate(i & 3), &test_tags, null) catch |err| switch (err) {
            error.UnknownTag => continue,
            else => return err,
        };
        if (result != .rejected) accepted += 1;
    }
    try testing.expect(accepted > 500);
}

test "evaluations may run at the same time" {
    const Worker = struct {
        fn work(failures: *std.atomic.Value(u32)) void {
            for (0..2000) |_| {
                expectText("x5yabcz", "'x' + Tag.Five() + 'y' + Tag.Name() + 'z'") catch {
                    _ = failures.fetchAdd(1, .monotonic);
                };
            }
        }
    };
    var failures: std.atomic.Value(u32) = .init(0);
    var threads: [4]std.Thread = undefined;
    for (&threads) |*t| t.* = try std.Thread.spawn(.{}, Worker.work, .{&failures});
    for (threads) |t| t.join();
    try testing.expectEqual(@as(u32, 0), failures.load(.monotonic));
}

test {
    _ = @import("math.zig");
    _ = @import("number.zig");
    _ = value;
}
