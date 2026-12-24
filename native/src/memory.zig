//! The allocator of the library. std's thread-caching one keeps thread-local state, which is best avoided in a
//! library that a game loads at run time.
const std = @import("std");
const builtin = @import("builtin");
const Alignment = std.mem.Alignment;

pub const allocator: std.mem.Allocator = if (builtin.os.tag == .windows)
    .{ .ptr = undefined, .vtable = &process_heap.vtable }
else
    std.heap.c_allocator;

const process_heap = struct {
    extern "kernel32" fn GetProcessHeap() callconv(.winapi) ?*anyopaque;
    extern "kernel32" fn HeapAlloc(heap: ?*anyopaque, flags: u32, bytes: usize) callconv(.winapi) ?[*]u8;
    extern "kernel32" fn HeapFree(heap: ?*anyopaque, flags: u32, memory: [*]u8) callconv(.winapi) c_int;

    const vtable: std.mem.Allocator.VTable = .{ .alloc = alloc, .resize = resize, .remap = remap, .free = free };

    fn alloc(_: *anyopaque, len: usize, alignment: Alignment, _: usize) ?[*]u8 {
        // What HeapAlloc guarantees.
        if (alignment.toByteUnits() > 2 * @sizeOf(usize)) return null;
        return HeapAlloc(GetProcessHeap(), 0, len);
    }

    fn resize(_: *anyopaque, _: []u8, _: Alignment, _: usize, _: usize) bool {
        return false;
    }

    fn remap(_: *anyopaque, _: []u8, _: Alignment, _: usize, _: usize) ?[*]u8 {
        return null;
    }

    fn free(_: *anyopaque, memory: []u8, _: Alignment, _: usize) void {
        _ = HeapFree(GetProcessHeap(), 0, memory.ptr);
    }
};

test "allocates" {
    const a = try allocator.alloc(u64, 100);
    defer allocator.free(a);
    for (a, 0..) |*x, i| x.* = i;
    const b = try allocator.realloc(try allocator.dupe(u64, a), 5000);
    defer allocator.free(b);
    try std.testing.expectEqualSlices(u64, a, b[0..100]);
}
