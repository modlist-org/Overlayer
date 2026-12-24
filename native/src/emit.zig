//! Turns a parsed source into code for the interpreter.
const std = @import("std");
const ops = @import("ops.zig");
const parse = @import("parse.zig");
const value = @import("value.zig");
const vm = @import("vm.zig");

const Node = parse.Node;
const Op = vm.Op;
const Value = value.Value;

pub const Error = parse.Error;

/// What a bare tag name stands for.
pub const Names = enum {
    /// Its value.
    values,
    /// As in V8, a function that gives the value where JS asks for a primitive.
    functions,
};

/// How the value of a node is used.
const Use = enum { primitive, value };

const Emitter = struct {
    arena: std.mem.Allocator,
    source: *const parse.Program,
    names: Names,
    code: std.ArrayList(u32) = .empty,
    constants: std.ArrayList(Value) = .empty,
    depth: u32 = 0,
    slots: u32 = 1,
    returns_array: bool = false,
    returns_scalar: bool = false,

    fn emit(e: *Emitter, op: Op, operand: u32) Error!void {
        if (operand >= 1 << 24) return error.Unsupported;
        try e.code.append(e.arena, @as(u32, @backingInt(op)) | operand << 8);
    }

    fn pushed(e: *Emitter) void {
        e.depth += 1;
        e.slots = @max(e.slots, e.depth + 1);
    }

    fn constant(e: *Emitter, v: Value) Error!u32 {
        const recent = e.constants.items.len -| 32;
        for (e.constants.items[recent..], recent..) |known, i| if (known == v) return @intCast(i);
        try e.constants.append(e.arena, v);
        return @intCast(e.constants.items.len - 1);
    }

    fn literal(node: *const Node) ?Value {
        return switch (node.kind) {
            .number => |x| value.foreignNumber(x),
            .boolean => |x| value.boolean(x),
            .null => value.null_value,
            .string => |range| value.string(.{ .start = range.start, .len = range.len, .heap = false }),
            else => null,
        };
    }

    fn isFunction(e: *const Emitter, node: *const Node) bool {
        return e.names == .functions and node.kind == .site and e.source.sites[node.kind.site].bare;
    }

    fn readsTags(node: *const Node) bool {
        return switch (node.kind) {
            .number, .boolean, .null, .string, .local => false,
            .site => true,
            .unary => |n| readsTags(n.x),
            .call1 => |n| readsTags(n.x),
            .convert => |n| readsTags(n.x),
            .method => |n| readsTags(n.x),
            .binary => |n| readsTags(n.a) or readsTags(n.b),
            .logical => |n| readsTags(n.a) or readsTags(n.b),
            .call2 => |n| readsTags(n.a) or readsTags(n.b),
            .conditional => |n| readsTags(n.test_) or readsTags(n.a) or readsTags(n.b),
            .calln => |n| anyReadsTags(n.args),
            .template, .array => |items| anyReadsTags(items),
        };
    }

    fn anyReadsTags(items: []const *Node) bool {
        for (items) |x| if (readsTags(x)) return true;
        return false;
    }

    /// Whether the value can only be a number, boolean or string.
    fn neverNull(node: *const Node) bool {
        return switch (node.kind) {
            .number, .boolean, .string, .unary, .binary, .call1, .call2, .calln, .convert, .template, .method => true,
            .null, .local, .site, .array => false,
            .logical => |n| neverNull(n.a) and neverNull(n.b),
            .conditional => |n| neverNull(n.a) and neverNull(n.b),
        };
    }

    /// JS evaluates every operand before it converts the first, and only then calls the function of a bare name.
    fn checkOrder(e: *const Emitter, args: []const *Node) Error!void {
        for (args, 0..) |arg, i| {
            if (!e.isFunction(arg)) continue;
            for (args[i + 1 ..]) |later| if (!e.isFunction(later) and readsTags(later)) return error.Unsupported;
        }
    }

    fn arguments(e: *Emitter, args: []const *Node) Error!void {
        try e.checkOrder(args);
        for (args) |arg| try e.expression(arg, .primitive);
    }

    fn binary(e: *Emitter, op: ops.Binary, a: *const Node, b: *const Node) Error!void {
        const use: Use = if (op == .seq or op == .sne) .value else .primitive;
        if (op == .eq or op == .ne) {
            // A function equals neither null nor another function, whatever its value is.
            if (e.isFunction(a) and (e.isFunction(b) or !neverNull(b))) return error.Unsupported;
            if (e.isFunction(b) and !neverNull(a)) return error.Unsupported;
        }
        if (b.kind == .number) {
            const with_constant: ?Op = switch (op) {
                inline .add, .sub, .mul, .div, .mod, .pow, .lt, .le, .gt, .ge, .eq, .ne, .seq, .sne => |o| @field(Op, @tagName(o) ++ "_k"),
                else => null,
            };
            if (with_constant) |o| {
                try e.expression(a, use);
                return e.emit(o, try e.constant(literal(b).?));
            }
        } else if (a.kind == .number) {
            const with_constant: ?Op = switch (op) {
                .add => .add_kl,
                .sub => .sub_kl,
                .div => .div_kl,
                .mul => .mul_k,
                .lt => .gt_k,
                .le => .ge_k,
                .gt => .lt_k,
                .ge => .le_k,
                .eq => .eq_k,
                .ne => .ne_k,
                .seq => .seq_k,
                .sne => .sne_k,
                else => null,
            };
            if (with_constant) |o| {
                try e.expression(b, use);
                return e.emit(o, try e.constant(literal(a).?));
            }
        }
        if (e.isFunction(a) and !e.isFunction(b) and readsTags(b)) {
            try e.expression(b, use);
            try e.expression(a, use);
            try e.emit(.swap, 0);
        } else {
            try e.expression(a, use);
            try e.expression(b, use);
        }
        try e.emit(switch (op) {
            inline else => |o| @field(Op, @tagName(o)),
        }, 0);
        e.depth -= 1;
    }

    fn jump(e: *Emitter, op: Op) Error!usize {
        try e.emit(op, 0);
        return e.code.items.len - 1;
    }

    fn land(e: *Emitter, from: usize) Error!void {
        if (e.code.items.len >= 1 << 24) return error.Unsupported;
        e.code.items[from] |= @as(u32, @intCast(e.code.items.len)) << 8;
    }

    /// Leaves one value on the stack.
    fn expression(e: *Emitter, node: *const Node, use: Use) Error!void {
        if (literal(node)) |v| {
            try e.emit(.constant, try e.constant(v));
            return e.pushed();
        }
        switch (node.kind) {
            .number, .boolean, .null, .string => unreachable,
            .local => |index| {
                try e.emit(.load, index + 1);
                e.pushed();
            },
            .site => |index| {
                const site = e.source.sites[index];
                if (use == .value and e.isFunction(node)) return error.Unsupported;
                var argc: u32 = 0;
                if (!site.literal()) {
                    for (site.args) |arg| try e.expression(arg, .value);
                    argc = @intCast(site.args.len);
                }
                try e.emit(.call, index << 6 | argc);
                e.depth -= argc;
                e.pushed();
            },
            .unary => |n| {
                try e.expression(n.x, if (n.op == .not) .value else .primitive);
                try e.emit(switch (n.op) {
                    .neg => .neg,
                    .plus => .plus,
                    .not => .not,
                    .bnot => .bnot,
                }, 0);
            },
            .binary => |n| try e.binary(n.op, n.a, n.b),
            .logical => |n| {
                try e.expression(n.a, .value);
                const over = try e.jump(switch (n.op) {
                    .land => .keep_false,
                    .lor => .keep_true,
                    .nullish => .keep_value,
                });
                e.depth -= 1;
                try e.expression(n.b, .value);
                try e.land(over);
            },
            .conditional => |n| {
                try e.expression(n.test_, .value);
                const otherwise = try e.jump(.jump_false);
                e.depth -= 1;
                try e.expression(n.a, .value);
                const over = try e.jump(.jump);
                e.depth -= 1;
                try e.land(otherwise);
                try e.expression(n.b, .value);
                try e.land(over);
            },
            .call1 => |n| {
                try e.expression(n.x, .primitive);
                try e.emit(.call1, @backingInt(n.f));
            },
            .call2 => |n| {
                try e.arguments(&.{ n.a, n.b });
                try e.emit(.call2, @backingInt(n.f));
                e.depth -= 1;
            },
            .calln => |n| {
                try e.checkOrder(n.args);
                if (n.f == .hypot) {
                    try e.arguments(n.args);
                    try e.emit(.hypot, @intCast(n.args.len));
                    e.depth -= @intCast(n.args.len - 1);
                    return;
                }
                try e.expression(n.args[0], .primitive);
                if (n.args.len == 1) return e.emit(.plus, 0);
                for (n.args[1..]) |arg| {
                    if (arg.kind == .number) {
                        try e.emit(if (n.f == .max) .max_k else .min_k, try e.constant(literal(arg).?));
                        continue;
                    }
                    try e.expression(arg, .primitive);
                    try e.emit(if (n.f == .max) .max else .min, 0);
                    e.depth -= 1;
                }
            },
            .convert => |n| {
                try e.expression(n.x, if (n.to == .boolean) .value else .primitive);
                try e.emit(switch (n.to) {
                    .string => .text,
                    .number => .plus,
                    .boolean => .truth,
                }, 0);
            },
            .template => |parts| {
                if (parts.len == 0) {
                    try e.emit(.constant, try e.constant(value.string(.{ .start = 0, .len = 0, .heap = false })));
                    return e.pushed();
                }
                try e.expression(parts[0], .value);
                for (parts[1..]) |part| {
                    // The join converts, so the number is written where it belongs.
                    try e.expression(if (part.kind == .convert) part.kind.convert.x else part, .primitive);
                    try e.emit(.join, 0);
                    e.depth -= 1;
                }
            },
            .method => |n| {
                try e.expression(n.x, .value);
                switch (n.m) {
                    .length => try e.emit(.length, 0),
                    .toString => try e.emit(.to_text, 0),
                    .toFixed => try e.emit(.to_fixed, n.count),
                    .padStart, .padEnd => {
                        try e.emit(if (n.m == .padStart) .pad_start else .pad_end, n.count);
                        const space = value.string(.{ .start = @intCast(e.source.pool.len), .len = 1, .heap = false });
                        try e.code.append(e.arena, try e.constant(if (n.fill) |fill| literal(fill).? else space));
                    },
                }
            },
            .array => return error.Unsupported,
        }
    }

    /// The value of the whole source.
    fn result(e: *Emitter, node: *const Node) Error!void {
        switch (node.kind) {
            .conditional => |n| {
                try e.expression(n.test_, .value);
                const otherwise = try e.jump(.jump_false);
                e.depth -= 1;
                const depth = e.depth;
                try e.result(n.a);
                e.depth = depth;
                try e.land(otherwise);
                try e.result(n.b);
            },
            .array => |items| {
                if (items.len == 0) return error.Unsupported;
                for (items) |item| try e.expression(item, .value);
                try e.emit(.ret_array, @intCast(items.len));
                e.returns_array = true;
            },
            else => {
                try e.expression(node, .value);
                try e.emit(.ret, 0);
                e.returns_scalar = true;
            },
        }
    }
};

const max_slots = 256;
const max_sites = 1 << 12;

pub fn build(backing: std.mem.Allocator, source: *const parse.Program, names: Names) Error!*vm.Program {
    var scratch = std.heap.ArenaAllocator.init(backing);
    defer scratch.deinit();
    if (source.sites.len > max_sites) return error.Unsupported;
    var e: Emitter = .{ .arena = scratch.allocator(), .source = source, .names = names };
    for (source.locals) |local| try e.expression(local, .value);
    try e.result(source.root);
    if (e.slots > max_slots) return error.Unsupported;

    const p = try backing.create(vm.Program);
    errdefer backing.destroy(p);
    p.memory = std.heap.ArenaAllocator.init(backing);
    errdefer p.memory.deinit();
    const memory = p.memory.allocator();
    p.code = try memory.dupe(u32, e.code.items);
    p.constants = try memory.dupe(Value, e.constants.items);
    // The default filler of padStart follows the pool of the source.
    const pool = try memory.alloc(u16, source.pool.len + 1);
    @memcpy(pool[0..source.pool.len], source.pool);
    pool[source.pool.len] = ' ';
    p.pool = pool;
    const sites = try memory.alloc(vm.Site, source.sites.len);
    var literals: std.ArrayList(Value) = .empty;
    for (sites, source.sites) |*out, site| {
        const is_literal = site.literal();
        out.* = .{
            .name = pool.ptr + site.name.start,
            .name_len = site.name.len,
            .argc = @intCast(site.args.len),
            .flags = (if (site.qualified) @as(u32, vm.Site.qualified) else 0) | (if (site.bare) @as(u32, vm.Site.bare) else 0) |
                (if (is_literal) @as(u32, vm.Site.literal) else 0),
            .first_literal = @intCast(literals.items.len),
            .position = site.position,
        };
        if (is_literal) for (site.args) |arg| try literals.append(e.arena, Emitter.literal(arg).?);
    }
    p.sites = sites;
    p.literals = try memory.dupe(Value, literals.items);
    p.slots = e.slots;
    p.returns_array = e.returns_array;
    p.returns_scalar = e.returns_scalar;
    return p;
}

pub fn destroy(backing: std.mem.Allocator, p: *vm.Program) void {
    p.memory.deinit();
    backing.destroy(p);
}
