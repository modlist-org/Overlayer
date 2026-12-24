//! Parses the JS expressions Overlayer runs without V8. A source is rejected unless every part of it is understood;
//! the caller then hands it to V8, so rejecting is always safe and accepting is a promise to behave like V8.
const std = @import("std");
const number = @import("number.zig");
const math = @import("math.zig");
const ops = @import("ops.zig");

pub const Error = error{ Unsupported, OutOfMemory };

const Unary = ops.Unary;
const Binary = ops.Binary;
const Logical = ops.Logical;
const Func1 = ops.Func1;
const Func2 = ops.Func2;
const FuncN = ops.FuncN;
pub const Method = enum { length, padEnd, padStart, toFixed, toString };
pub const Convert = enum { string, number, boolean };

pub const Range = struct { start: u32, len: u32 };

/// One place where the source reads a tag.
pub const Site = struct {
    /// Of the name, in the string pool.
    name: Range,
    /// Of the name, in the source.
    position: u32,
    /// Written as `Tag.X`; otherwise it names the global `X`.
    qualified: bool,
    /// Written without parentheses.
    bare: bool,
    args: []const *Node = &.{},

    pub fn literal(site: Site) bool {
        for (site.args) |arg| if (!arg.isLiteral()) return false;
        return true;
    }
};

pub const Node = struct {
    kind: Kind,
    /// Of the tree below, which bounds the recursion over it.
    height: u16 = 1,
    parenthesized: bool = false,

    pub const Kind = union(enum) {
        number: f64,
        boolean: bool,
        null,
        string: Range,
        local: u32,
        site: u32,
        unary: struct { op: Unary, x: *Node },
        binary: struct { op: Binary, a: *Node, b: *Node },
        logical: struct { op: Logical, a: *Node, b: *Node },
        conditional: struct { test_: *Node, a: *Node, b: *Node },
        call1: struct { f: Func1, x: *Node },
        call2: struct { f: Func2, a: *Node, b: *Node },
        calln: struct { f: FuncN, args: []const *Node },
        convert: struct { to: Convert, x: *Node },
        /// Strings and expressions in turn.
        template: []const *Node,
        method: struct { m: Method, x: *Node, count: u32 = 0, fill: ?*Node = null },
        array: []const *Node,
    };

    pub fn isLiteral(node: *const Node) bool {
        return switch (node.kind) {
            .number, .boolean, .null, .string => true,
            else => false,
        };
    }
};

pub const Program = struct {
    /// Initializers of `const` and `let`, in order.
    locals: []const *Node,
    root: *Node,
    sites: []const Site,
    pool: []const u16,
};

pub const Options = struct {
    /// Declarations and semicolons, as in the body of an Fx.
    statements: bool,
};

pub const max_source = 32 * 1024;
pub const max_height = 300;
const max_depth = 128;
pub const max_args = 63;

pub fn parse(arena: std.mem.Allocator, source: []const u16, options: Options) Error!Program {
    if (source.len > max_source) return error.Unsupported;
    var p: Parser = .{ .arena = arena, .src = source };
    p.skipSpace();
    var locals: std.ArrayList(*Node) = .empty;
    if (options.statements) {
        while (p.takeWord("const") or p.takeWord("let")) {
            while (true) {
                const name = p.takeIdentifier() orelse return error.Unsupported;
                if (isReserved(name)) return error.Unsupported;
                if (!p.takeAssign()) return error.Unsupported;
                const value = try p.expression();
                // A name read before its declaration throws in V8.
                for (p.sites.items) |site| {
                    if (!site.qualified and std.mem.eql(u16, p.poolText(site.name), name)) return error.Unsupported;
                }
                if (p.findLocal(name) != null) return error.Unsupported;
                try p.locals.append(arena, name);
                try locals.append(arena, value);
                if (!p.take(',')) break;
            }
            if (!p.take(';') and !p.after_newline) return error.Unsupported;
        }
    }
    const root = try p.expression();
    if (options.statements) while (p.take(';')) {};
    if (p.pos != source.len) return error.Unsupported;
    return .{ .locals = locals.items, .root = root, .sites = p.sites.items, .pool = p.pool.items };
}

const Parser = struct {
    arena: std.mem.Allocator,
    src: []const u16,
    pos: usize = 0,
    after_newline: bool = false,
    depth: u32 = 0,
    sites: std.ArrayList(Site) = .empty,
    pool: std.ArrayList(u16) = .empty,
    locals: std.ArrayList([]const u16) = .empty,

    fn at(p: *const Parser, offset: usize) u16 {
        return if (p.pos + offset < p.src.len) p.src[p.pos + offset] else 0;
    }

    fn skipSpace(p: *Parser) void {
        p.after_newline = false;
        while (p.pos < p.src.len) {
            const c = p.src[p.pos];
            if (c == '/' and p.at(1) == '/') {
                while (p.pos < p.src.len and !number.isLineBreak(p.src[p.pos])) p.pos += 1;
            } else if (c == '/' and p.at(1) == '*') {
                var end = p.pos + 2;
                while (end + 1 < p.src.len and !(p.src[end] == '*' and p.src[end + 1] == '/')) end += 1;
                // Left where it is, an unterminated comment is a syntax error for every caller.
                if (end + 1 >= p.src.len) return;
                for (p.src[p.pos..end]) |unit| if (number.isLineBreak(unit)) {
                    p.after_newline = true;
                };
                p.pos = end + 2;
            } else if (number.isSpace(c)) {
                if (number.isLineBreak(c)) p.after_newline = true;
                p.pos += 1;
            } else break;
        }
    }

    fn advance(p: *Parser, n: usize) void {
        p.pos += n;
        p.skipSpace();
    }

    /// Takes a punctuator that is not the start of a longer one.
    fn take(p: *Parser, comptime c: u8) bool {
        if (p.pos >= p.src.len or p.src[p.pos] != c) return false;
        p.advance(1);
        return true;
    }

    fn takeAssign(p: *Parser) bool {
        if (p.at(0) != '=' or p.at(1) == '=' or p.at(1) == '>') return false;
        p.advance(1);
        return true;
    }

    fn peekIdentifier(p: *const Parser) ?[]const u16 {
        if (p.pos >= p.src.len or !isIdentifierStart(p.src[p.pos])) return null;
        var end = p.pos + 1;
        while (end < p.src.len and isIdentifierPart(p.src[end])) end += 1;
        // An escape or a letter outside the known ranges would continue the name.
        if (end < p.src.len and (p.src[end] == '\\' or p.src[end] >= 0x80 and !number.isSpace(p.src[end]))) return null;
        return p.src[p.pos..end];
    }

    fn takeIdentifier(p: *Parser) ?[]const u16 {
        const name = p.peekIdentifier() orelse return null;
        p.advance(name.len);
        return name;
    }

    fn takeWord(p: *Parser, comptime word: []const u8) bool {
        const name = p.peekIdentifier() orelse return false;
        if (!eql(name, word)) return false;
        p.advance(name.len);
        return true;
    }

    fn findLocal(p: *const Parser, name: []const u16) ?u32 {
        for (p.locals.items, 0..) |local, i| if (std.mem.eql(u16, local, name)) return @intCast(i);
        return null;
    }

    fn poolText(p: *const Parser, range: Range) []const u16 {
        return p.pool.items[range.start..][0..range.len];
    }

    fn intern(p: *Parser, text: []const u16) Error!Range {
        const start = p.pool.items.len;
        try p.pool.appendSlice(p.arena, text);
        return .{ .start = @intCast(start), .len = @intCast(text.len) };
    }

    fn node(p: *Parser, whole: Node.Kind) Error!*Node {
        const kind = fold(whole);
        var height: u16 = 0;
        switch (kind) {
            .number, .boolean, .null, .string, .local, .site => {},
            .unary => |n| height = n.x.height,
            .call1 => |n| height = n.x.height,
            .convert => |n| height = n.x.height,
            .method => |n| height = n.x.height,
            .binary => |n| height = @max(n.a.height, n.b.height),
            .logical => |n| height = @max(n.a.height, n.b.height),
            .call2 => |n| height = @max(n.a.height, n.b.height),
            .conditional => |n| height = @max(n.test_.height, n.a.height, n.b.height),
            .calln => |n| for (n.args) |x| {
                height = @max(height, x.height);
            },
            .template, .array => |items| for (items) |x| {
                height = @max(height, x.height);
            },
        }
        if (height >= max_height) return error.Unsupported;
        const n = try p.arena.create(Node);
        n.* = .{ .kind = kind, .height = height + 1 };
        return n;
    }

    fn fold(kind: Node.Kind) Node.Kind {
        switch (kind) {
            .unary => |n| switch (n.x.kind) {
                .number => |x| return switch (n.op) {
                    .neg => .{ .number = -x },
                    .plus => .{ .number = x },
                    .bnot => .{ .number = ops.bitNot(x) },
                    .not => .{ .boolean = x == 0 or x != x },
                },
                .boolean => |x| if (n.op == .not) return .{ .boolean = !x },
                else => {},
            },
            .binary => |n| if (n.a.kind == .number and n.b.kind == .number) {
                const a = n.a.kind.number;
                const b = n.b.kind.number;
                return if (ops.isComparison(n.op)) .{ .boolean = ops.compare(n.op, a, b) } else .{ .number = ops.arithmetic(n.op, a, b) };
            },
            .call1 => |n| if (n.x.kind == .number) return .{ .number = ops.call1(n.f, n.x.kind.number) },
            .call2 => |n| if (n.a.kind == .number and n.b.kind == .number) return .{ .number = ops.call2(n.f, n.a.kind.number, n.b.kind.number) },
            .calln => |n| {
                var values: [max_args]f64 = undefined;
                for (n.args, 0..) |arg, i| values[i] = if (arg.kind == .number) arg.kind.number else return kind;
                if (n.f == .hypot) return .{ .number = math.hypot(values[0..n.args.len]) };
                var result = values[0];
                for (values[1..n.args.len]) |x| result = if (n.f == .max) math.max(result, x) else math.min(result, x);
                return .{ .number = result };
            },
            else => {},
        }
        return kind;
    }

    fn enter(p: *Parser) Error!void {
        p.depth += 1;
        if (p.depth > max_depth) return error.Unsupported;
    }

    fn expression(p: *Parser) Error!*Node {
        try p.enter();
        defer p.depth -= 1;
        const condition = try p.binary(1);
        if (p.at(0) != '?') return condition;
        p.advance(1);
        const a = try p.expression();
        if (!p.take(':')) return error.Unsupported;
        const b = try p.expression();
        return p.node(.{ .conditional = .{ .test_ = condition, .a = a, .b = b } });
    }

    const Operator = struct { precedence: u8, len: u8, op: union(enum) { binary: Binary, logical: Logical } };

    fn operator(p: *const Parser) Error!?Operator {
        const a = p.at(0);
        const b = p.at(1);
        const c = p.at(2);
        const found: Operator = switch (a) {
            '|' => if (b == '|') .{ .precedence = 1, .len = 2, .op = .{ .logical = .lor } } else .{ .precedence = 3, .len = 1, .op = .{ .binary = .bor } },
            '?' => if (b == '?') .{ .precedence = 1, .len = 2, .op = .{ .logical = .nullish } } else if (b == '.' and !(c >= '0' and c <= '9')) return error.Unsupported else return null,
            '&' => if (b == '&') .{ .precedence = 2, .len = 2, .op = .{ .logical = .land } } else .{ .precedence = 5, .len = 1, .op = .{ .binary = .band } },
            '^' => .{ .precedence = 4, .len = 1, .op = .{ .binary = .bxor } },
            '=' => if (b == '=') (if (c == '=') .{ .precedence = 6, .len = 3, .op = .{ .binary = .seq } } else .{ .precedence = 6, .len = 2, .op = .{ .binary = .eq } }) else return error.Unsupported,
            '!' => if (b == '=') (if (c == '=') .{ .precedence = 6, .len = 3, .op = .{ .binary = .sne } } else .{ .precedence = 6, .len = 2, .op = .{ .binary = .ne } }) else return error.Unsupported,
            '<' => if (b == '<') .{ .precedence = 8, .len = 2, .op = .{ .binary = .shl } } else if (b == '=') .{ .precedence = 7, .len = 2, .op = .{ .binary = .le } } else .{ .precedence = 7, .len = 1, .op = .{ .binary = .lt } },
            '>' => if (b == '>') (if (c == '>') .{ .precedence = 8, .len = 3, .op = .{ .binary = .shr } } else .{ .precedence = 8, .len = 2, .op = .{ .binary = .sar } }) else if (b == '=') .{ .precedence = 7, .len = 2, .op = .{ .binary = .ge } } else .{ .precedence = 7, .len = 1, .op = .{ .binary = .gt } },
            '+' => if (b == '+') return error.Unsupported else .{ .precedence = 9, .len = 1, .op = .{ .binary = .add } },
            '-' => if (b == '-') return error.Unsupported else .{ .precedence = 9, .len = 1, .op = .{ .binary = .sub } },
            '*' => if (b == '*') return error.Unsupported else .{ .precedence = 10, .len = 1, .op = .{ .binary = .mul } },
            '/' => .{ .precedence = 10, .len = 1, .op = .{ .binary = .div } },
            '%' => .{ .precedence = 10, .len = 1, .op = .{ .binary = .mod } },
            else => return null,
        };
        // Compound assignment. Comparisons that end in '=' are already whole.
        const comparison = switch (found.op) {
            .binary => |op| switch (op) {
                .lt, .gt, .le, .ge, .eq, .ne, .seq, .sne => true,
                else => false,
            },
            .logical => false,
        };
        if (!comparison and p.at(found.len) == '=') return error.Unsupported;
        return found;
    }

    fn binary(p: *Parser, lowest: u8) Error!*Node {
        var left = try p.power();
        while (try p.operator()) |found| {
            if (found.precedence < lowest) break;
            p.advance(found.len);
            const right = try p.binary(found.precedence + 1);
            left = switch (found.op) {
                .binary => |op| try p.node(.{ .binary = .{ .op = op, .a = left, .b = right } }),
                .logical => |op| blk: {
                    if (mixes(op, left) or mixes(op, right)) return error.Unsupported;
                    break :blk try p.node(.{ .logical = .{ .op = op, .a = left, .b = right } });
                },
            };
        }
        return left;
    }

    /// `??` next to an unparenthesized `||` or `&&` is a syntax error.
    fn mixes(op: Logical, side: *const Node) bool {
        if (side.parenthesized) return false;
        return switch (side.kind) {
            .logical => |n| (op == .nullish) != (n.op == .nullish),
            else => false,
        };
    }

    fn power(p: *Parser) Error!*Node {
        try p.enter();
        defer p.depth -= 1;
        const op: ?Unary = switch (p.at(0)) {
            '-' => if (p.at(1) == '-') return error.Unsupported else .neg,
            '+' => if (p.at(1) == '+') return error.Unsupported else .plus,
            '!' => .not,
            '~' => .bnot,
            else => null,
        };
        if (op) |unary| {
            p.advance(1);
            const x = try p.unaryOperand();
            // `-a ** b` is a syntax error.
            if (p.at(0) == '*' and p.at(1) == '*') return error.Unsupported;
            return p.node(.{ .unary = .{ .op = unary, .x = x } });
        }
        const base = try p.postfix();
        if (p.at(0) != '*' or p.at(1) != '*') return base;
        if (p.at(2) == '=') return error.Unsupported;
        p.advance(2);
        return p.node(.{ .binary = .{ .op = .pow, .a = base, .b = try p.power() } });
    }

    fn unaryOperand(p: *Parser) Error!*Node {
        const start = p.at(0);
        if (start == '-' or start == '+' or start == '!' or start == '~') return p.power();
        return p.postfix();
    }

    fn postfix(p: *Parser) Error!*Node {
        var x = try p.primary();
        while (true) {
            switch (p.at(0)) {
                '.' => {
                    p.advance(1);
                    x = try p.member(x);
                },
                '(', '[', '`' => return error.Unsupported,
                '?' => return if (p.at(1) == '.' and !(p.at(2) >= '0' and p.at(2) <= '9')) error.Unsupported else x,
                else => return x,
            }
        }
    }

    fn member(p: *Parser, x: *Node) Error!*Node {
        const name = p.takeIdentifier() orelse return error.Unsupported;
        const m = methodOf(name) orelse return error.Unsupported;
        if (m == .length) return p.node(.{ .method = .{ .m = m, .x = x } });
        if (!p.take('(')) return error.Unsupported;
        var count: u32 = 0;
        var fill: ?*Node = null;
        switch (m) {
            .length => unreachable,
            .toString => if (p.at(0) != ')') return error.Unsupported,
            .toFixed => if (p.at(0) != ')') {
                count = try p.literalCount(number.max_fixed_digits);
            },
            .padStart, .padEnd => {
                count = try p.literalCount(4096);
                if (p.take(',')) {
                    const f = try p.expression();
                    if (f.kind != .string) return error.Unsupported;
                    fill = f;
                }
            },
        }
        if (!p.take(')')) return error.Unsupported;
        return p.node(.{ .method = .{ .m = m, .x = x, .count = count, .fill = fill } });
    }

    fn literalCount(p: *Parser, limit: u32) Error!u32 {
        const n = try p.expression();
        const v = if (n.kind == .number) n.kind.number else return error.Unsupported;
        if (!(v >= 0 and v <= @as(f64, @floatFromInt(limit)) and v == @trunc(v))) return error.Unsupported;
        return @intFromFloat(v);
    }

    fn primary(p: *Parser) Error!*Node {
        const c = p.at(0);
        switch (c) {
            '0'...'9' => return p.numeric(),
            '.' => return if (p.at(1) >= '0' and p.at(1) <= '9') p.numeric() else error.Unsupported,
            '"', '\'' => return p.string(),
            '`' => return p.template(),
            '(' => {
                p.advance(1);
                const x = try p.expression();
                if (!p.take(')')) return error.Unsupported;
                x.parenthesized = true;
                return x;
            },
            '[' => {
                p.advance(1);
                const items = try p.list(']');
                return p.node(.{ .array = items });
            },
            else => {},
        }
        const name = p.takeIdentifier() orelse return error.Unsupported;
        if (p.findLocal(name)) |local| return p.node(.{ .local = local });
        if (eql(name, "true")) return p.node(.{ .boolean = true });
        if (eql(name, "false")) return p.node(.{ .boolean = false });
        if (eql(name, "null")) return p.node(.null);
        if (eql(name, "NaN")) return p.node(.{ .number = std.math.nan(f64) });
        if (eql(name, "Infinity")) return p.node(.{ .number = std.math.inf(f64) });
        if (eql(name, "Math")) return p.mathMember();
        if (eql(name, "Tag")) {
            if (p.at(0) != '.') return error.Unsupported;
            p.advance(1);
            const member_name = p.takeIdentifier() orelse return error.Unsupported;
            // `Tag.X` without a call is a function whose text or number is never useful.
            if (p.at(0) != '(') return error.Unsupported;
            return p.site(member_name, true);
        }
        inline for (.{ .{ "String", Convert.string }, .{ "Number", Convert.number }, .{ "Boolean", Convert.boolean } }) |entry| {
            if (eql(name, entry[0])) {
                if (!p.take('(')) return error.Unsupported;
                const args = try p.list(')');
                if (args.len != 1) return error.Unsupported;
                return p.node(.{ .convert = .{ .to = entry[1], .x = args[0] } });
            }
        }
        if (isReserved(name)) return error.Unsupported;
        return p.site(name, false);
    }

    fn site(p: *Parser, name: []const u16, qualified: bool) Error!*Node {
        const range = try p.intern(name);
        const position: u32 = @intCast(name.ptr - p.src.ptr);
        const bare = !p.take('(');
        const args = if (bare) &[_]*Node{} else try p.list(')');
        try p.sites.append(p.arena, .{ .name = range, .position = position, .qualified = qualified, .bare = bare, .args = args });
        const n = try p.node(.{ .site = @intCast(p.sites.items.len - 1) });
        for (args) |arg| n.height = @max(n.height, arg.height + 1);
        if (n.height > max_height) return error.Unsupported;
        return n;
    }

    /// Expressions up to the closing bracket. A trailing comma is allowed.
    fn list(p: *Parser, comptime close: u8) Error![]const *Node {
        var items: std.ArrayList(*Node) = .empty;
        while (!p.take(close)) {
            if (items.items.len == max_args) return error.Unsupported;
            try items.append(p.arena, try p.expression());
            if (p.take(close)) break;
            if (!p.take(',')) return error.Unsupported;
        }
        return items.items;
    }

    fn mathMember(p: *Parser) Error!*Node {
        if (p.at(0) != '.') return error.Unsupported;
        p.advance(1);
        const wide = p.takeIdentifier() orelse return error.Unsupported;
        if (wide.len > 8) return error.Unsupported;
        var buffer: [8]u8 = undefined;
        for (wide, 0..) |c, i| buffer[i] = if (c < 0x80) @intCast(c) else return error.Unsupported;
        const name = buffer[0..wide.len];
        const constants = std.StaticStringMap(f64).initComptime(.{
            .{ "E", 2.718281828459045 },        .{ "LN10", 2.302585092994046 },   .{ "LN2", 0.6931471805599453 },
            .{ "LOG10E", 0.4342944819032518 },  .{ "LOG2E", 1.4426950408889634 }, .{ "PI", 3.141592653589793 },
            .{ "SQRT1_2", 0.7071067811865476 }, .{ "SQRT2", 1.4142135623730951 },
        });
        if (constants.get(name)) |value| return p.node(.{ .number = value });
        const f1 = std.meta.stringToEnum(Func1, name);
        const f2 = std.meta.stringToEnum(Func2, name);
        const fN = std.meta.stringToEnum(FuncN, name);
        if (f1 == null and f2 == null and fN == null) return error.Unsupported;
        if (!p.take('(')) return error.Unsupported;
        const args = try p.list(')');
        if (f1) |f| {
            if (args.len != 1) return error.Unsupported;
            return p.node(.{ .call1 = .{ .f = f, .x = args[0] } });
        }
        if (f2) |f| {
            if (args.len != 2) return error.Unsupported;
            return p.node(.{ .call2 = .{ .f = f, .a = args[0], .b = args[1] } });
        }
        if (args.len == 0) return error.Unsupported;
        return p.node(.{ .calln = .{ .f = fN.?, .args = args } });
    }

    fn numeric(p: *Parser) Error!*Node {
        var end = p.pos;
        const radix: u32 = if (p.at(0) != '0') 0 else switch (p.at(1)) {
            'x', 'X' => 16,
            'o', 'O' => 8,
            'b', 'B' => 2,
            // Legacy octal, or a decimal with a leading zero.
            '0'...'9', '_' => return error.Unsupported,
            else => 0,
        };
        var text: std.ArrayList(u16) = .empty;
        if (radix != 0) end += 2;
        var digits_before = false;
        while (end < p.src.len) : (end += 1) {
            const c = p.src[end];
            if (c == '_') {
                const next = if (end + 1 < p.src.len) p.src[end + 1] else 0;
                const base = if (radix == 0) 10 else radix;
                if (!digits_before or number.digitValue(next) >= base) return error.Unsupported;
                digits_before = false;
                continue;
            }
            const digit = if (radix != 0) number.digitValue(c) < radix else c >= '0' and c <= '9';
            if (radix == 0 and !digit) {
                const sign = (c == '+' or c == '-') and text.items.len > 0 and (text.getLast() == 'e' or text.getLast() == 'E');
                if (c == '.') {
                    if (std.mem.indexOfAny(u16, text.items, &.{ '.', 'e', 'E' }) != null) break;
                } else if (c == 'e' or c == 'E') {
                    if (std.mem.indexOfAny(u16, text.items, &.{ 'e', 'E' }) != null) break;
                } else if (!sign) break;
            } else if (!digit) break;
            digits_before = digit;
            try text.append(p.arena, c);
        }
        // `1px`, `1n` and `1.toFixed()` are not numbers.
        if (end < p.src.len and (isIdentifierPart(p.src[end]) or p.src[end] == '\\' or p.src[end] >= 0x80 and !number.isSpace(p.src[end]))) return error.Unsupported;
        const parsed = if (radix != 0) try number.parseRadix(text.items, radix) else try number.parseDecimal(text.items);
        p.advance(end - p.pos);
        return p.node(.{ .number = parsed orelse return error.Unsupported });
    }

    fn string(p: *Parser) Error!*Node {
        const quote = p.src[p.pos];
        const start = p.pool.items.len;
        p.pos += 1;
        while (true) {
            if (p.pos >= p.src.len) return error.Unsupported;
            const c = p.src[p.pos];
            if (c == quote) break;
            if (c == '\n' or c == '\r') return error.Unsupported;
            if (c == '\\') {
                try p.escape();
                continue;
            }
            try p.pool.append(p.arena, c);
            p.pos += 1;
        }
        p.advance(1);
        return p.node(.{ .string = .{ .start = @intCast(start), .len = @intCast(p.pool.items.len - start) } });
    }

    /// At a backslash.
    fn escape(p: *Parser) Error!void {
        const c = p.at(1);
        p.pos += 2;
        if (p.pos > p.src.len) return error.Unsupported;
        const unit: u16 = switch (c) {
            'n' => '\n',
            't' => '\t',
            'r' => '\r',
            'b' => 0x08,
            'f' => 0x0C,
            'v' => 0x0B,
            '0' => if (p.at(0) >= '0' and p.at(0) <= '9') return error.Unsupported else 0,
            '1'...'9' => return error.Unsupported,
            'x' => @intCast(try p.hex(2)),
            'u' => blk: {
                if (p.at(0) != '{') break :blk @intCast(try p.hex(4));
                p.pos += 1;
                var value: u32 = 0;
                var digits: u32 = 0;
                while (p.at(0) != '}') : (p.pos += 1) {
                    const d = number.digitValue(p.at(0));
                    if (d >= 16) return error.Unsupported;
                    value = value * 16 + d;
                    digits += 1;
                    if (value > 0x10FFFF) return error.Unsupported;
                }
                if (digits == 0) return error.Unsupported;
                p.pos += 1;
                if (value < 0x10000) break :blk @intCast(value);
                try p.pool.append(p.arena, @intCast(0xD800 + ((value - 0x10000) >> 10)));
                break :blk @intCast(0xDC00 + ((value - 0x10000) & 0x3FF));
            },
            '\r' => {
                if (p.at(0) == '\n') p.pos += 1;
                return;
            },
            '\n', 0x2028, 0x2029 => return,
            else => c,
        };
        try p.pool.append(p.arena, unit);
    }

    fn hex(p: *Parser, comptime digits: u32) Error!u32 {
        var value: u32 = 0;
        for (0..digits) |_| {
            const d = number.digitValue(p.at(0));
            if (d >= 16) return error.Unsupported;
            value = value * 16 + d;
            p.pos += 1;
        }
        return value;
    }

    fn template(p: *Parser) Error!*Node {
        var parts: std.ArrayList(*Node) = .empty;
        p.pos += 1;
        while (true) {
            const start = p.pool.items.len;
            while (true) {
                if (p.pos >= p.src.len) return error.Unsupported;
                const c = p.src[p.pos];
                if (c == '`' or c == '$' and p.at(1) == '{') break;
                if (c == '\\') {
                    try p.escape();
                    continue;
                }
                p.pos += 1;
                if (c == '\r') {
                    if (p.at(0) == '\n') p.pos += 1;
                    try p.pool.append(p.arena, '\n');
                } else try p.pool.append(p.arena, c);
            }
            const len = p.pool.items.len - start;
            if (len > 0) try parts.append(p.arena, try p.node(.{ .string = .{ .start = @intCast(start), .len = @intCast(len) } }));
            if (p.src[p.pos] == '`') break;
            if (parts.items.len >= 2 * max_args) return error.Unsupported;
            p.advance(2);
            const x = try p.expression();
            // The template's text starts right after the brace, spaces included.
            if (p.at(0) != '}') return error.Unsupported;
            p.pos += 1;
            try parts.append(p.arena, try p.node(.{ .convert = .{ .to = .string, .x = x } }));
        }
        p.advance(1);
        return p.node(.{ .template = parts.items });
    }
};

fn methodOf(name: []const u16) ?Method {
    inline for (comptime std.enums.values(Method)) |m| if (eql(name, @tagName(m))) return m;
    return null;
}

pub fn eql(name: []const u16, comptime text: []const u8) bool {
    if (name.len != text.len) return false;
    for (text, 0..) |c, i| if (name[i] != c) return false;
    return true;
}

/// ASCII, Hangul, kana and CJK. Other letters are left to V8.
fn isIdentifierStart(c: u16) bool {
    return switch (c) {
        'a'...'z', 'A'...'Z', '_', '$' => true,
        0x1100...0x11FF, 0x3041...0x3096, 0x30A1...0x30FA, 0x30FC, 0x3131...0x318E, 0x3400...0x4DBF, 0x4E00...0x9FFF, 0xAC00...0xD7A3 => true,
        else => false,
    };
}

fn isIdentifierPart(c: u16) bool {
    return isIdentifierStart(c) or c >= '0' and c <= '9';
}

/// Words that never name a tag, or whose meaning is not implemented.
fn isReserved(name: []const u16) bool {
    inline for (.{
        "arguments", "async",      "await",  "break",   "case",       "catch",     "class",   "const",   "continue", "debugger", "default",
        "delete",    "do",         "else",   "enum",    "eval",       "export",    "extends", "finally", "for",      "function", "globalThis",
        "if",        "implements", "import", "in",      "instanceof", "interface", "let",     "new",     "of",       "package",  "private",
        "protected", "public",     "return", "static",  "super",      "switch",    "this",    "throw",   "try",      "typeof",   "undefined",
        "var",       "void",       "while",  "with",    "yield",      "true",      "false",   "null",    "NaN",      "Infinity", "Math",
        "Tag",       "String",     "Number", "Boolean",
    }) |word| if (eql(name, word)) return true;
    return false;
}
