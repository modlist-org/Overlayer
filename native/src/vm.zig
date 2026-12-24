//! Runs compiled expressions. An evaluation stops at every tag so the caller can read it, then resumes with the value.
const std = @import("std");
const math = @import("math.zig");
const number = @import("number.zig");
const ops = @import("ops.zig");
const value = @import("value.zig");

const Value = value.Value;

pub const Op = enum(u8) {
    constant,
    load,
    call,
    swap,
    add,
    sub,
    mul,
    div,
    mod,
    pow,
    band,
    bor,
    bxor,
    shl,
    sar,
    shr,
    lt,
    le,
    gt,
    ge,
    eq,
    ne,
    seq,
    sne,
    // The right operand is a constant.
    add_k,
    sub_k,
    mul_k,
    div_k,
    mod_k,
    pow_k,
    lt_k,
    le_k,
    gt_k,
    ge_k,
    eq_k,
    ne_k,
    seq_k,
    sne_k,
    min_k,
    max_k,
    // The left operand is a constant.
    add_kl,
    sub_kl,
    div_kl,
    neg,
    plus,
    not,
    bnot,
    truth,
    text,
    call1,
    call2,
    min,
    max,
    hypot,
    /// Joins the left string with the text of the right value.
    join,
    jump,
    /// Take the condition and jump when it is false.
    jump_false,
    /// Jump keeping the value, or drop it and go on.
    keep_false,
    keep_true,
    keep_value,
    length,
    to_fixed,
    to_text,
    pad_start,
    pad_end,
    ret,
    ret_array,
};

pub const Site = extern struct {
    name: [*]const u16,
    name_len: u32,
    argc: u32,
    /// `qualified`, `bare` and `literal` bits.
    flags: u32,
    first_literal: u32,
    /// Of the name, in the source.
    position: u32,

    pub const qualified = 1;
    pub const bare = 2;
    pub const literal = 4;
};

pub const Program = struct {
    code: []const u32,
    constants: []const Value,
    pool: []const u16,
    sites: []const Site,
    literals: []const Value,
    /// Values the evaluation keeps at most.
    slots: u32,
    returns_array: bool,
    returns_scalar: bool,
    memory: std.heap.ArenaAllocator,
};

pub const Kind = enum(u32) { number, boolean, null, string, array };

/// Lives in the caller's memory and is followed by the value stack. The first four fields are the result.
pub const State = extern struct {
    num: f64,
    str: ?[*]const u16,
    len: u32,
    kind: Kind,
    pc: u32,
    sp: u32,
    program: *const Program,
    arena: ?*Arena,

    inline fn stack(s: *State) [*]Value {
        return @ptrCast(@as([*]State, @ptrCast(s)) + 1);
    }
};

pub const done = -1;
/// The result is a string in the arena, which `end` has to release.
pub const done_text = -2;
pub const failed = -3;

const max_text = 1 << 20;
const allocator = @import("memory.zig").allocator;

/// Strings built by one evaluation, back to back.
pub const Arena = struct {
    data: []u16,
    len: u32,

    var idle: ?*Arena = null;

    fn acquire() Error!*Arena {
        const arena = @atomicRmw(?*Arena, &idle, .Xchg, null, .acquire) orelse blk: {
            const new = allocator.create(Arena) catch return error.Unsupported;
            errdefer allocator.destroy(new);
            new.data = allocator.alloc(u16, 1024) catch return error.Unsupported;
            break :blk new;
        };
        arena.len = 0;
        return arena;
    }

    fn release(arena: *Arena) void {
        const large = arena.data.len > 1 << 16;
        const other = if (large) arena else @atomicRmw(?*Arena, &idle, .Xchg, arena, .acq_rel) orelse return;
        allocator.free(other.data);
        allocator.destroy(other);
    }

    fn reserve(arena: *Arena, extra: usize) Error![]u16 {
        const needed = arena.len + extra;
        if (needed > arena.data.len) {
            if (needed > max_text) return error.Unsupported;
            arena.data = allocator.realloc(arena.data, @max(needed, arena.data.len * 2)) catch return error.Unsupported;
        }
        return arena.data[arena.len..];
    }
};

pub const Error = number.Error;
const StatePtr = *State;

fn arenaOf(s: StatePtr) Error!*Arena {
    if (s.arena) |arena| return arena;
    const arena = try Arena.acquire();
    s.arena = arena;
    return arena;
}

fn textOf(s: StatePtr, v: Value) []const u16 {
    const ref = value.asString(v);
    const pool = if (ref.heap) s.arena.?.data else s.program.pool;
    return pool[ref.start..][0..ref.len];
}

fn append(s: StatePtr, arena: *Arena, v: Value) Error!void {
    if (value.isString(v)) {
        const len = value.asString(v).len;
        const room = try arena.reserve(len);
        @memcpy(room[0..len], textOf(s, v));
        arena.len += len;
    } else if (value.isNumber(v)) {
        arena.len += @intCast(number.format(value.asNumber(v), try arena.reserve(number.max_length)));
    } else {
        const word: []const u8 = if (v == value.null_value) "null" else if (v == value.true_value) "true" else "false";
        const room = try arena.reserve(word.len);
        for (word, 0..) |c, i| room[i] = c;
        arena.len += @intCast(word.len);
    }
}

fn concat(s: StatePtr, a: Value, b: Value) Error!Value {
    @branchHint(.unlikely);
    const arena = try arenaOf(s);
    var start = arena.len;
    if (value.isString(a)) {
        const left = value.asString(a);
        if (left.heap) {
            if (value.isString(b)) {
                const right = value.asString(b);
                if (right.heap and left.start + left.len == right.start) return value.string(.{ .start = left.start, .len = left.len + right.len, .heap = true });
            }
            // Growing the last string in place keeps a chain of `+` linear.
            if (left.start + left.len == arena.len) start = left.start;
        }
    }
    if (start == arena.len) try append(s, arena, a);
    try append(s, arena, b);
    return value.string(.{ .start = start, .len = arena.len - start, .heap = true });
}

fn textValue(s: StatePtr, v: Value) Error!Value {
    if (value.isString(v)) return v;
    const arena = try arenaOf(s);
    const start = arena.len;
    try append(s, arena, v);
    return value.string(.{ .start = start, .len = arena.len - start, .heap = true });
}

fn toNumber(s: StatePtr, v: Value) Error!f64 {
    if (value.isNumber(v)) return value.asNumber(v);
    if (value.isString(v)) return number.parse(textOf(s, v));
    return if (v == value.true_value) 1 else 0;
}

fn truthy(v: Value) bool {
    if (value.isNumber(v)) {
        const x = value.asNumber(v);
        return x == x and x != 0;
    }
    if (value.isString(v)) return value.asString(v).len > 0;
    return v == value.true_value;
}

fn strictEqual(s: StatePtr, a: Value, b: Value) bool {
    if (value.isNumber(a) and value.isNumber(b)) return value.asNumber(a) == value.asNumber(b);
    if (value.isString(a) and value.isString(b)) return std.mem.eql(u16, textOf(s, a), textOf(s, b));
    return a == b and !value.isNumber(a);
}

fn looseEqual(s: StatePtr, a: Value, b: Value) Error!bool {
    if (a == value.null_value or b == value.null_value) return a == b;
    if (value.isString(a) and value.isString(b) or value.isBoolean(a) and value.isBoolean(b)) return strictEqual(s, a, b);
    return try toNumber(s, a) == try toNumber(s, b);
}

/// Binary operators whose fast path did not apply.
noinline fn slow(comptime op: ops.Binary, s: StatePtr, a: Value, b: Value) Error!Value {
    switch (op) {
        .add => if (value.isString(a) or value.isString(b)) return concat(s, a, b),
        .eq => return value.boolean(try looseEqual(s, a, b)),
        .ne => return value.boolean(!try looseEqual(s, a, b)),
        .seq => return value.boolean(strictEqual(s, a, b)),
        .sne => return value.boolean(!strictEqual(s, a, b)),
        .lt, .le, .gt, .ge => if (value.isString(a) and value.isString(b)) {
            const order = std.mem.order(u16, textOf(s, a), textOf(s, b));
            return value.boolean(switch (op) {
                .lt => order == .lt,
                .le => order != .gt,
                .gt => order == .gt,
                .ge => order != .lt,
                else => unreachable,
            });
        },
        else => {},
    }
    const x = try toNumber(s, a);
    const y = try toNumber(s, b);
    if (comptime ops.isComparison(op)) return value.boolean(ops.compare(op, x, y));
    return value.foreignNumber(ops.arithmetic(op, x, y));
}

inline fn binary(comptime op: ops.Binary, s: StatePtr, a: Value, b: Value) Error!Value {
    const x = value.asNumber(a);
    const y = value.asNumber(b);
    switch (op) {
        .add, .sub, .mul, .div => {
            const r = switch (op) {
                .add => x + y,
                .sub => x - y,
                .mul => x * y,
                .div => x / y,
                else => unreachable,
            };
            // Anything that is not a number is a NaN here, so it cannot give a proper result.
            if (r == r) {
                @branchHint(.likely);
                return value.number(r);
            }
        },
        .lt, .le, .gt, .ge, .eq, .ne, .seq, .sne => if (x == x and y == y) {
            @branchHint(.likely);
            return value.boolean(ops.compare(op, x, y));
        },
        else => if (value.isNumber(a) and value.isNumber(b)) {
            @branchHint(.likely);
            return value.foreignNumber(ops.arithmetic(op, x, y));
        },
    }
    return slow(op, s, a, b);
}

fn method(op: Op, s: StatePtr, x: Value, operand: u32, fill: Value) Error!Value {
    switch (op) {
        .length => return if (value.isString(x)) value.number(@floatFromInt(value.asString(x).len)) else error.Unsupported,
        // null has no methods; V8 reports it.
        .to_text => return if (x == value.null_value) error.Unsupported else textValue(s, x),
        .to_fixed => {
            if (!value.isNumber(x)) return error.Unsupported;
            const arena = try arenaOf(s);
            const len = number.toFixed(value.asNumber(x), operand, try arena.reserve(number.max_length));
            defer arena.len += @intCast(len);
            return value.string(.{ .start = arena.len, .len = @intCast(len), .heap = true });
        },
        .pad_start, .pad_end => {
            if (!value.isString(x)) return error.Unsupported;
            const len = value.asString(x).len;
            const fill_len = value.asString(fill).len;
            if (len >= operand or fill_len == 0) return x;
            const arena = try arenaOf(s);
            const room = (try arena.reserve(operand))[0..operand];
            const pad = operand - len;
            const text = if (op == .pad_start) room[pad..] else room[0..len];
            @memcpy(text, textOf(s, x));
            const padding = if (op == .pad_start) room[0..pad] else room[len..];
            const unit = textOf(s, fill);
            for (padding, 0..) |*c, i| c.* = unit[i % fill_len];
            const start = arena.len;
            arena.len += operand;
            return value.string(.{ .start = start, .len = operand, .heap = true });
        },
        else => unreachable,
    }
}

fn drop(s: StatePtr) void {
    if (s.arena) |arena| {
        s.arena = null;
        arena.release();
    }
}

fn fail(s: StatePtr) i32 {
    @branchHint(.cold);
    drop(s);
    return failed;
}

fn finish(s: StatePtr, v: Value) i32 {
    s.str = null;
    s.len = 0;
    if (value.isNumber(v)) {
        s.kind = .number;
        s.num = value.asNumber(v);
    } else if (value.isString(v)) {
        const text = textOf(s, v);
        s.kind = .string;
        s.str = text.ptr;
        s.len = @intCast(text.len);
        if (value.asString(v).heap) return done_text;
    } else {
        s.kind = if (v == value.null_value) .null else .boolean;
        s.num = if (v == value.true_value) 1 else 0;
    }
    drop(s);
    return done;
}

fn finishArray(s: StatePtr, stack: [*]Value, first: usize, count: u32) i32 {
    for (0..count) |i| {
        const v = stack[first + i];
        // Strings convert by the rules of .NET, not of JS.
        if (value.isString(v)) return fail(s);
        stack[i] = value.number(toNumber(s, v) catch unreachable);
    }
    s.kind = .array;
    s.len = count;
    s.str = null;
    drop(s);
    return done;
}

inline fn opOf(word: u32) Op {
    return @fromBackingInt(@intCast(word & 0xFF));
}

/// The top of the stack is kept in `acc`; value n of the stack is stored at index n once something is pushed on it.
fn execute(s: StatePtr, start_pc: u32, start_sp: u32, start_acc: Value) i32 {
    const p = s.program;
    const code = p.code.ptr;
    const constants = p.constants.ptr;
    const stack = s.stack();
    var pc: usize = start_pc;
    var sp: usize = start_sp;
    var acc = start_acc;
    dispatch: switch (opOf(code[pc])) {
        .constant => {
            stack[sp] = acc;
            sp += 1;
            acc = constants[code[pc] >> 8];
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .load => {
            stack[sp] = acc;
            sp += 1;
            acc = stack[code[pc] >> 8];
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .call => {
            const word = code[pc];
            const argc = word >> 8 & 0x3F;
            stack[sp] = acc;
            s.sp = @intCast(sp + 1 - argc);
            s.pc = @intCast(pc + 1);
            return @intCast(word >> 14);
        },
        .swap => {
            const v = stack[sp - 1];
            stack[sp - 1] = acc;
            acc = v;
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        inline .add, .sub, .mul, .div, .mod, .pow, .band, .bor, .bxor, .shl, .sar, .shr, .lt, .le, .gt, .ge, .eq, .ne, .seq, .sne => |op| {
            sp -= 1;
            acc = binary(@field(ops.Binary, @tagName(op)), s, stack[sp], acc) catch return fail(s);
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        inline .add_k, .sub_k, .mul_k, .div_k, .mod_k, .pow_k, .lt_k, .le_k, .gt_k, .ge_k, .eq_k, .ne_k, .seq_k, .sne_k => |op| {
            const name = @tagName(op);
            acc = binary(@field(ops.Binary, name[0 .. name.len - 2]), s, acc, constants[code[pc] >> 8]) catch return fail(s);
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        inline .add_kl, .sub_kl, .div_kl => |op| {
            const name = @tagName(op);
            acc = binary(@field(ops.Binary, name[0 .. name.len - 3]), s, constants[code[pc] >> 8], acc) catch return fail(s);
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        inline .min_k, .max_k, .min, .max => |op| {
            const other = if (op == .min_k or op == .max_k) constants[code[pc] >> 8] else blk: {
                sp -= 1;
                break :blk stack[sp];
            };
            const x = toNumber(s, other) catch return fail(s);
            const y = toNumber(s, acc) catch return fail(s);
            acc = value.number(if (op == .min or op == .min_k) math.min(x, y) else math.max(x, y));
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .neg => {
            acc = value.number(-(toNumber(s, acc) catch return fail(s)));
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .plus => {
            acc = value.number(toNumber(s, acc) catch return fail(s));
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .bnot => {
            acc = value.number(ops.bitNot(toNumber(s, acc) catch return fail(s)));
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .not => {
            acc = value.boolean(!truthy(acc));
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .truth => {
            acc = value.boolean(truthy(acc));
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .text => {
            acc = textValue(s, acc) catch return fail(s);
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .call1 => {
            const x = toNumber(s, acc) catch return fail(s);
            acc = value.foreignNumber(ops.call1(@fromBackingInt(@intCast(code[pc] >> 8)), x));
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .call2 => {
            sp -= 1;
            const a = toNumber(s, stack[sp]) catch return fail(s);
            const b = toNumber(s, acc) catch return fail(s);
            acc = value.foreignNumber(ops.call2(@fromBackingInt(@intCast(code[pc] >> 8)), a, b));
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .hypot => {
            const count = code[pc] >> 8;
            stack[sp] = acc;
            sp = sp + 1 - count;
            for (stack[sp..][0..count]) |*v| v.* = value.number(toNumber(s, v.*) catch return fail(s));
            acc = value.foreignNumber(math.hypot(@ptrCast(stack[sp..][0..count])));
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .join => {
            sp -= 1;
            acc = concat(s, stack[sp], acc) catch return fail(s);
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .jump => {
            pc = code[pc] >> 8;
            continue :dispatch opOf(code[pc]);
        },
        .jump_false => {
            const v = acc;
            sp -= 1;
            acc = stack[sp];
            pc = if (v == value.true_value or v != value.false_value and truthy(v)) pc + 1 else code[pc] >> 8;
            continue :dispatch opOf(code[pc]);
        },
        inline .keep_false, .keep_true, .keep_value => |op| {
            const keep = switch (op) {
                .keep_false => !truthy(acc),
                .keep_true => truthy(acc),
                else => acc != value.null_value,
            };
            if (keep) {
                pc = code[pc] >> 8;
            } else {
                sp -= 1;
                acc = stack[sp];
                pc += 1;
            }
            continue :dispatch opOf(code[pc]);
        },
        .length, .to_text, .to_fixed => {
            acc = method(opOf(code[pc]), s, acc, code[pc] >> 8, 0) catch return fail(s);
            pc += 1;
            continue :dispatch opOf(code[pc]);
        },
        .pad_start, .pad_end => {
            acc = method(opOf(code[pc]), s, acc, code[pc] >> 8, constants[code[pc + 1]]) catch return fail(s);
            pc += 2;
            continue :dispatch opOf(code[pc]);
        },
        .ret => return finish(s, acc),
        .ret_array => {
            const count = code[pc] >> 8;
            stack[sp] = acc;
            return finishArray(s, stack, sp + 1 - count, count);
        },
    }
}

pub fn run(p: *const Program, s: StatePtr) i32 {
    s.program = p;
    s.arena = null;
    return execute(s, 0, 0, 0);
}

pub fn @"resume"(s: StatePtr, v: Value) i32 {
    return execute(s, s.pc, s.sp, v);
}

pub fn resumeText(s: StatePtr, text: []const u16) i32 {
    const arena = arenaOf(s) catch return fail(s);
    const room = arena.reserve(text.len) catch return fail(s);
    @memcpy(room[0..text.len], text);
    const v = value.string(.{ .start = arena.len, .len = @intCast(text.len), .heap = true });
    arena.len += @intCast(text.len);
    return @"resume"(s, v);
}

pub fn end(s: StatePtr) void {
    drop(s);
}

/// One computed argument of the call the evaluation stopped at.
pub fn argument(s: StatePtr, index: u32) Value {
    return s.stack()[s.sp + index];
}

/// Describes a value to the caller, by the first four fields of the state.
pub fn describe(s: StatePtr, pool: []const u16, v: Value) void {
    s.str = null;
    s.len = 0;
    if (value.isNumber(v)) {
        s.kind = .number;
        s.num = value.asNumber(v);
    } else if (value.isString(v)) {
        const ref = value.asString(v);
        const text = (if (ref.heap) s.arena.?.data else pool)[ref.start..][0..ref.len];
        s.kind = .string;
        s.str = text.ptr;
        s.len = ref.len;
    } else {
        s.kind = if (v == value.null_value) .null else .boolean;
        s.num = if (v == value.true_value) 1 else 0;
    }
}
