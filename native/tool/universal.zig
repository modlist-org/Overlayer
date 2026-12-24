//! universal <output> <Mach-O file>...   Joins the builds of one library for several CPUs, like Apple's lipo.
const std = @import("std");

const alignment = 14;

pub fn main(init: std.process.Init) !void {
    const arena = init.arena.allocator();
    const args = try init.minimal.args.toSlice(arena);
    if (args.len < 3) return error.Usage;
    const cwd = std.Io.Dir.cwd();

    var header: std.ArrayList(u8) = .empty;
    var body: std.ArrayList(u8) = .empty;
    try append(arena, &header, 0xCAFEBABE);
    try append(arena, &header, @intCast(args.len - 2));
    const start = std.mem.alignForward(usize, 8 + 20 * (args.len - 2), 1 << alignment);
    for (args[2..]) |path| {
        const file = try cwd.readFileAlloc(init.io, path, arena, .limited(64 << 20));
        if (file.len < 12 or std.mem.readInt(u32, file[0..4], .little) != std.macho.MH_MAGIC_64) return error.NotMachO;
        try body.appendNTimes(arena, 0, std.mem.alignForward(usize, body.items.len, 1 << alignment) - body.items.len);
        try append(arena, &header, std.mem.readInt(u32, file[4..8], .little));
        try append(arena, &header, std.mem.readInt(u32, file[8..12], .little));
        try append(arena, &header, @intCast(start + body.items.len));
        try append(arena, &header, @intCast(file.len));
        try append(arena, &header, alignment);
        try body.appendSlice(arena, file);
    }
    try header.appendNTimes(arena, 0, start - header.items.len);
    try header.appendSlice(arena, body.items);
    try cwd.writeFile(init.io, .{ .sub_path = args[1], .data = header.items });
}

fn append(arena: std.mem.Allocator, list: *std.ArrayList(u8), value: u32) !void {
    var bytes: [4]u8 = undefined;
    std.mem.writeInt(u32, &bytes, value, .big);
    try list.appendSlice(arena, &bytes);
}
