//! The library's C interface. Overlayer/Native is its only caller.
const std = @import("std");
const expr = @import("expr.zig");
const input = @import("input.zig");
const vertex = @import("vertex.zig");

/// The process belongs to the game: no signal handlers or signal stacks of our own.
pub const std_options: std.Options = .{ .enable_segfault_handler = false, .signal_stack_size = null };

/// Raised with every incompatible change of an export, together with AbiVersion in OvNative.cs.
const abi_version = 1;

comptime {
    _ = expr;
}

export fn ov_abi_version() u32 {
    return abi_version;
}

export fn ov_graph_build_quads(
    points_ptr: [*]const vertex.Point2D,
    count: usize,
    transform: vertex.MapTransform,
    half_thickness: f32,
    out_quads_ptr: [*]vertex.Quad2D,
    max_quads: usize,
) usize {
    return vertex.buildGraphQuads(points_ptr[0..count], transform, half_thickness, out_quads_ptr[0..max_quads]);
}

export fn ov_graph_build_fill_quads(
    points_ptr: [*]const vertex.Point2D,
    count: usize,
    transform: vertex.MapTransform,
    base_y: f32,
    out_quads_ptr: [*]vertex.Quad2D,
    max_quads: usize,
) usize {
    return vertex.buildGraphFillQuads(points_ptr[0..count], transform, base_y, out_quads_ptr[0..max_quads]);
}

export fn ov_raw_input_start() bool {
    return input.start();
}

export fn ov_raw_input_stop() void {
    input.stop();
}

export fn ov_raw_input_poll_count() u32 {
    return input.pollCount();
}

export fn ov_raw_input_is_running() bool {
    return input.isRunning();
}

export fn ov_raw_input_simulate_press() void {
    input.simulateKeyPress();
}
