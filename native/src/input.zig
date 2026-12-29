//! Counts key presses on a thread of its own, so none is missed however long a frame takes.
const std = @import("std");
const builtin = @import("builtin");

const platform = switch (builtin.os.tag) {
    .windows => windows,
    .linux => linux,
    else => unsupported,
};

var presses: std.atomic.Value(u32) = .init(0);
var running: std.atomic.Value(bool) = .init(false);
var busy: std.atomic.Value(bool) = .init(false);
var thread: ?std.Thread = null;

pub fn isRunning() bool {
    return running.load(.acquire);
}

/// The presses since the last call.
pub fn pollCount() u32 {
    return presses.swap(0, .monotonic);
}

pub fn simulateKeyPress() void {
    _ = presses.fetchAdd(1, .monotonic);
}

/// False when the system does not let us read the keyboard.
pub fn start() bool {
    // Meant for one thread; a second caller is turned away rather than left to corrupt the state.
    if (busy.swap(true, .acquire)) return false;
    defer busy.store(false, .release);
    if (isRunning()) return true;
    finish();
    if (!platform.open()) return false;
    _ = pollCount();
    running.store(true, .release);
    // glibc takes the thread-local data of the whole process out of it, and fails when too little is left.
    thread = std.Thread.spawn(.{ .stack_size = 1024 * 1024 }, run, .{}) catch {
        running.store(false, .release);
        platform.close();
        return false;
    };
    if (platform.ready()) return true;
    finish();
    return false;
}

pub fn stop() void {
    if (busy.swap(true, .acquire)) return;
    defer busy.store(false, .release);
    if (thread != null) platform.wake();
    finish();
}

/// Waits for a thread that is ending or has ended.
fn finish() void {
    const t = thread orelse return;
    t.join();
    thread = null;
    platform.close();
}

fn run() void {
    platform.run();
    running.store(false, .release);
}

const unsupported = struct {
    fn open() bool {
        return false;
    }
    fn close() void {}
    fn ready() bool {
        return false;
    }
    fn wake() void {}
    fn run() void {}
};

const windows = struct {
    const Handle = ?*anyopaque;
    const KeyboardEvent = extern struct { key: u32, scan_code: u32, flags: u32, time: u32, extra: usize };
    const Message = extern struct { window: Handle, message: u32, wparam: usize, lparam: isize, time: u32, x: i32, y: i32 };
    const HookProc = *const fn (code: c_int, wparam: usize, lparam: isize) callconv(.winapi) isize;

    extern "user32" fn SetWindowsHookExW(kind: c_int, proc: HookProc, module: Handle, thread_id: u32) callconv(.winapi) Handle;
    extern "user32" fn UnhookWindowsHookEx(hook: Handle) callconv(.winapi) c_int;
    extern "user32" fn CallNextHookEx(hook: Handle, code: c_int, wparam: usize, lparam: isize) callconv(.winapi) isize;
    extern "user32" fn PeekMessageW(message: *Message, window: Handle, first: u32, last: u32, remove: u32) callconv(.winapi) c_int;
    extern "user32" fn MsgWaitForMultipleObjects(count: u32, handles: [*]const Handle, all: c_int, milliseconds: u32, wake_mask: u32) callconv(.winapi) u32;
    extern "kernel32" fn CreateEventW(attributes: Handle, manual: c_int, initial: c_int, name: ?[*:0]const u16) callconv(.winapi) Handle;
    extern "kernel32" fn SetEvent(event: Handle) callconv(.winapi) c_int;
    extern "kernel32" fn WaitForSingleObject(handle: Handle, milliseconds: u32) callconv(.winapi) u32;
    extern "kernel32" fn CloseHandle(handle: Handle) callconv(.winapi) c_int;
    extern "kernel32" fn GetModuleHandleW(name: ?[*:0]const u16) callconv(.winapi) Handle;
    extern "kernel32" fn GetCurrentThread() callconv(.winapi) Handle;
    extern "kernel32" fn SetThreadPriority(handle: Handle, priority: c_int) callconv(.winapi) c_int;

    const low_level_keyboard = 13;
    const key_down = 0x0100;
    const key_up = 0x0101;
    const system_key_down = 0x0104;
    const system_key_up = 0x0105;
    const infinite = 0xFFFF_FFFF;
    const all_input = 0x04FF;
    const time_critical = 15;

    var quit: Handle = null;
    var hooked: Handle = null;
    var hook: Handle = null;
    /// Windows repeats a held key as further presses.
    var held: [256]bool = undefined;

    fn open() bool {
        quit = CreateEventW(null, 1, 0, null);
        hooked = CreateEventW(null, 1, 0, null);
        if (quit != null and hooked != null) return true;
        close();
        return false;
    }

    fn close() void {
        for ([_]*Handle{ &quit, &hooked }) |event| {
            if (event.* != null) _ = CloseHandle(event.*);
            event.* = null;
        }
    }

    /// The hook belongs to the thread, so only the thread can tell whether there is one.
    fn ready() bool {
        _ = WaitForSingleObject(hooked, infinite);
        return hook != null;
    }

    fn wake() void {
        _ = SetEvent(quit);
    }

    fn onKey(code: c_int, wparam: usize, lparam: isize) callconv(.winapi) isize {
        if (code >= 0) {
            const event: *const KeyboardEvent = @ptrFromInt(@as(usize, @bitCast(lparam)));
            key(wparam, event.key);
        }
        return CallNextHookEx(null, code, wparam, lparam);
    }

    fn key(message: usize, virtual_key: u32) void {
        const state = &held[virtual_key & 0xFF];
        switch (message) {
            key_down, system_key_down => {
                if (!state.*) simulateKeyPress();
                state.* = true;
            },
            key_up, system_key_up => state.* = false,
            else => {},
        }
    }

    fn run() void {
        // Every key press in the system waits for this thread.
        _ = SetThreadPriority(GetCurrentThread(), time_critical);
        @memset(&held, false);
        hook = SetWindowsHookExW(low_level_keyboard, onKey, GetModuleHandleW(null), 0);
        const installed = hook != null;
        _ = SetEvent(hooked);
        if (!installed) return;
        // Windows calls the hook while the thread looks for messages.
        while (MsgWaitForMultipleObjects(1, &.{quit}, 0, infinite, all_input) == 1) {
            var message: Message = undefined;
            while (PeekMessageW(&message, null, 0, 0, 1) != 0) {}
        }
        _ = UnhookWindowsHookEx(hook);
    }
};

const linux = struct {
    const os = std.os.linux;
    const Event = extern struct { seconds: isize, microseconds: isize, kind: u16, code: u16, value: i32 };

    const kind_key = 1;
    const pressed = 1;
    /// The codes of mouse and gamepad buttons follow.
    const last_key = 0xFF;
    /// The codes up to the keypad and F12, which only keyboards have.
    const typing_keys = 11;
    const max_nodes = 256;
    const rescan_milliseconds = 3000;
    const max_rescan_milliseconds = 60 * 1000;

    var stop_event: os.fd_t = -1;
    /// `stop_event`, then the keyboards.
    var fds: [33]os.pollfd = undefined;
    var nodes: [fds.len]usize = undefined;
    var count: usize = 0;

    fn open() bool {
        const event = os.eventfd(0, os.EFD.CLOEXEC | os.EFD.NONBLOCK);
        if (os.errno(event) != .SUCCESS) return false;
        stop_event = @intCast(event);
        fds[0] = .{ .fd = stop_event, .events = os.POLL.IN };
        count = 1;
        // A keyboard that is off limits would be missed without a word, so then none is used.
        if (findKeyboards() and count > 1) return true;
        close();
        return false;
    }

    fn close() void {
        for (fds[1..count]) |keyboard| _ = os.close(keyboard.fd);
        count = 0;
        _ = os.close(stop_event);
        stop_event = -1;
    }

    fn ready() bool {
        return true;
    }

    fn wake() void {
        const one: u64 = 1;
        _ = os.write(stop_event, std.mem.asBytes(&one), @sizeOf(u64));
    }

    /// Opens the keyboards that are not open yet. False if any input device may not be read.
    fn findKeyboards() bool {
        var allowed = true;
        for (0..max_nodes) |node| {
            if (count == fds.len) break;
            if (std.mem.indexOfScalar(usize, nodes[1..count], node) != null) continue;
            var buffer: [32]u8 = undefined;
            const path = std.fmt.bufPrintSentinel(&buffer, "/dev/input/event{d}", .{node}, 0) catch unreachable;
            const result = os.open(path, .{ .NONBLOCK = true, .CLOEXEC = true }, 0);
            switch (os.errno(result)) {
                .SUCCESS => {},
                .ACCES, .PERM => {
                    allowed = false;
                    continue;
                },
                else => continue,
            }
            const fd: os.fd_t = @intCast(result);
            if (!isKeyboard(fd)) {
                _ = os.close(fd);
                continue;
            }
            fds[count] = .{ .fd = fd, .events = os.POLL.IN };
            nodes[count] = node;
            count += 1;
        }
        return allowed;
    }

    fn isKeyboard(fd: os.fd_t) bool {
        var keys: [last_key / 8 + 1]u8 = @splat(0);
        const request = os.IOCTL.IOR('E', 0x20 + kind_key, @TypeOf(keys));
        if (os.errno(os.ioctl(fd, request, @intFromPtr(&keys))) != .SUCCESS) return false;
        return std.mem.indexOfNone(u8, keys[0..typing_keys], &.{0}) != null;
    }

    /// False when the device is gone.
    fn readEvents(fd: os.fd_t) bool {
        var events: [64]Event = undefined;
        while (true) {
            const bytes = os.read(fd, @ptrCast(&events), @sizeOf(@TypeOf(events)));
            switch (os.errno(bytes)) {
                .SUCCESS => {},
                .INTR => continue,
                .AGAIN => return true,
                else => return false,
            }
            if (bytes == 0) return false;
            for (events[0 .. bytes / @sizeOf(Event)]) |event| {
                if (event.kind == kind_key and event.code <= last_key and event.value == pressed) simulateKeyPress();
            }
        }
    }

    /// A device that is off limits mostly stays so, and each look opens every node.
    fn nextRescan(delay: i32, allowed: bool) i32 {
        return if (allowed) rescan_milliseconds else @min(delay * 2, max_rescan_milliseconds);
    }

    fn run() void {
        var delay: i32 = rescan_milliseconds;
        while (true) {
            const ready_count = os.poll(&fds, @intCast(count), delay);
            switch (os.errno(ready_count)) {
                .SUCCESS => {},
                .INTR => continue,
                else => return,
            }
            if (ready_count == 0) {
                // One may have been plugged in.
                delay = nextRescan(delay, findKeyboards());
                continue;
            }
            if (fds[0].revents != 0) return;
            var i = count;
            while (i > 1) {
                i -= 1;
                if (fds[i].revents == 0 or readEvents(fds[i].fd)) continue;
                _ = os.close(fds[i].fd);
                delay = rescan_milliseconds;
                count -= 1;
                fds[i] = fds[count];
                nodes[i] = nodes[count];
            }
        }
    }
};

const testing = std.testing;

test "presses are counted until they are asked for" {
    _ = pollCount();
    for (0..3) |_| simulateKeyPress();
    try testing.expectEqual(@as(u32, 3), pollCount());
    try testing.expectEqual(@as(u32, 0), pollCount());
}

test "starts and stops" {
    for (0..3) |_| {
        // Depends on the permissions of whoever runs the test.
        const started = start();
        try testing.expectEqual(started, isRunning());
        try testing.expectEqual(started, start());
        stop();
        try testing.expect(!isRunning());
        stop();
    }
}

test "looking for keyboards slows down while one is off limits" {
    if (builtin.os.tag != .linux) return error.SkipZigTest;
    var delay: i32 = linux.rescan_milliseconds;
    delay = linux.nextRescan(delay, false);
    try testing.expectEqual(@as(i32, 6000), delay);
    for (0..40) |_| delay = linux.nextRescan(delay, false);
    try testing.expectEqual(@as(i32, linux.max_rescan_milliseconds), delay);
    try testing.expectEqual(@as(i32, linux.rescan_milliseconds), linux.nextRescan(delay, true));
}

test "a held key is one press" {
    if (builtin.os.tag != .windows) return error.SkipZigTest;
    _ = pollCount();
    @memset(&windows.held, false);
    for ([_]usize{ windows.key_down, windows.key_down, windows.key_up, windows.key_down }) |message| windows.key(message, 'A');
    windows.key(windows.system_key_down, 'B');
    try testing.expectEqual(@as(u32, 3), pollCount());
}

test "only presses of keys count" {
    if (builtin.os.tag != .linux) return error.SkipZigTest;
    const os = std.os.linux;
    var ends: [2]os.fd_t = undefined;
    try testing.expectEqual(.SUCCESS, os.errno(os.pipe2(&ends, .{ .NONBLOCK = true })));
    defer _ = os.close(ends[0]);
    const press: linux.Event = .{ .seconds = 0, .microseconds = 0, .kind = linux.kind_key, .code = 30, .value = 1 };
    var release = press;
    release.value = 0;
    var repeat = press;
    repeat.value = 2;
    var click = press;
    click.code = 0x110;
    var movement = press;
    movement.kind = 2;
    const events = [_]linux.Event{ press, repeat, release, click, movement };
    _ = pollCount();
    for (0..30) |_| _ = os.write(ends[1], @ptrCast(&events), @sizeOf(@TypeOf(events)));
    try testing.expect(linux.readEvents(ends[0]));
    try testing.expectEqual(@as(u32, 30), pollCount());
    _ = os.close(ends[1]);
    try testing.expect(!linux.readEvents(ends[0]));
}
