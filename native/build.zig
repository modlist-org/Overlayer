//! zig build                       the library for this computer, for development and the C# tests
//! zig build dist --release=fast   the libraries of every platform Overlayer ships for
//! zig build test                  unit tests
//!
//! Both kinds of build go to zig-out/dist, laid out as in UserLibs.
const std = @import("std");
const builtin = @import("builtin");

const Platform = struct { file: []const u8, target: std.Target.Query };

// The libraries run on other computers: no CPU features or C library newer than the games themselves need.
const linux: Platform = .{
    .file = "liboverlayernative.so",
    .target = .{ .cpu_arch = .x86_64, .cpu_model = .baseline, .os_tag = .linux, .abi = .gnu, .glibc_version = .{ .major = 2, .minor = 17, .patch = 0 } },
};
const windows: Platform = .{
    .file = "overlayernative.dll",
    .target = .{ .cpu_arch = .x86_64, .cpu_model = .baseline, .os_tag = .windows, .abi = .gnu },
};
const windows_x86: Platform = .{
    .file = "x86/overlayernative.dll",
    .target = .{ .cpu_arch = .x86, .cpu_model = .baseline, .os_tag = .windows, .abi = .gnu },
};
const mac_file = "liboverlayernative.dylib";
const mac_x64: std.Target.Query = .{ .cpu_arch = .x86_64, .cpu_model = .baseline, .os_tag = .macos, .os_version_min = .{ .semver = .{ .major = 10, .minor = 13, .patch = 0 } } };
const mac_arm64: std.Target.Query = .{ .cpu_arch = .aarch64, .cpu_model = .baseline, .os_tag = .macos, .os_version_min = .{ .semver = .{ .major = 11, .minor = 0, .patch = 0 } } };

pub fn build(b: *std.Build) void {
    const host: Platform = switch (builtin.os.tag) {
        .windows => if (builtin.cpu.arch == .x86) windows_x86 else windows,
        .macos => .{ .file = mac_file, .target = if (builtin.cpu.arch == .aarch64) mac_arm64 else mac_x64 },
        else => linux,
    };
    const target = b.standardTargetOptions(.{ .default_target = host.target });
    const optimize = b.standardOptimizeOption(.{ .preferred_optimize_mode = .fast });
    b.getInstallStep().dependOn(install(b, library(b, target, optimize), host.file));

    const dist = b.step("dist", "Build the libraries of every platform");
    for ([_]Platform{ linux, windows, windows_x86 }) |platform| {
        dist.dependOn(install(b, library(b, b.resolveTargetQuery(platform.target), optimize), platform.file));
    }
    const join = b.addRunArtifact(b.addExecutable(.{
        .name = "universal",
        .root_module = b.createModule(.{ .root_source_file = b.path("tool/universal.zig"), .target = b.graph.host }),
    }));
    const universal = join.addOutputFileArg(mac_file);
    for ([_]std.Target.Query{ mac_x64, mac_arm64 }) |query| join.addFileArg(library(b, b.resolveTargetQuery(query), optimize));
    dist.dependOn(install(b, universal, mac_file));

    const test_step = b.step("test", "Run unit tests");
    for ([_][]const u8{ "expr", "memory", "vertex_test", "input" }) |name| {
        const tests = b.addTest(.{ .name = name, .root_module = module(b, name, target, optimize) });
        test_step.dependOn(&b.addRunArtifact(tests).step);
    }
}

fn install(b: *std.Build, file: std.Build.LazyPath, name: []const u8) *std.Build.Step {
    return &b.addInstallFileWithDir(file, .{ .custom = "dist" }, name).step;
}

fn library(b: *std.Build, target: std.Build.ResolvedTarget, optimize: std.builtin.Optimize) std.Build.LazyPath {
    const lib = b.addLibrary(.{ .name = "overlayernative", .root_module = module(b, "root", target, optimize), .linkage = .dynamic });
    // dyld finds a loaded library by this name, and it is what Mono asks for.
    if (target.result.os.tag == .macos) lib.install_name = mac_file;
    return lib.getEmittedBin();
}

fn module(b: *std.Build, name: []const u8, target: std.Build.ResolvedTarget, optimize: std.builtin.Optimize) *std.Build.Module {
    return b.createModule(.{
        .root_source_file = b.path(b.fmt("src/{s}.zig", .{name})),
        .target = target,
        .optimize = optimize,
        .strip = optimize != .debug,
        // On Windows kernel32 and user32 are enough, and every installation has them.
        .link_libc = target.result.os.tag != .windows,
    });
}
