using System.Runtime.InteropServices;

namespace Overlayer.Native;

/// <summary>Finds and loads the native library. Without it every caller uses its managed path.</summary>
internal static class OvNative {
    internal const string LibraryName = "overlayernative";

    // Raised with every incompatible change of the C interface, together with abi_version in root.zig.
    private const uint AbiVersion = 1;

    private static readonly bool IsWindows = Path.DirectorySeparatorChar == '\\';
    private static readonly bool IsMac = !IsWindows && File.Exists("/System/Library/CoreServices/SystemVersion.plist");

#if NET6_0_OR_GREATER
    private static IntPtr library;
#endif

    // After the fields TryLoad reads.
    private static readonly bool available = TryLoad();

    public static bool IsAvailable => available;

    /// <summary>Why the library is not in use, or null when it is.</summary>
    public static string UnavailableReason { get; private set; }

    public static string LoadedPath { get; private set; }

    private static bool TryLoad() {
        string reason = "library not found";
        try {
            foreach (string path in CandidatePaths()) {
                try {
                    if (!File.Exists(path)) {
                        continue;
                    }
                    if (!Load(path)) {
                        reason = $"{path} could not be loaded";
                        continue;
                    }
                    uint version = ov_abi_version();
                    if (version != AbiVersion) {
                        reason = $"{path} has interface version {version}, {AbiVersion} is required";
                        break;
                    }
                    LoadedPath = path;
                    return true;
                } catch (Exception e) {
                    reason = $"{path}: {e.Message}";
                }
            }
        } catch (Exception e) {
            reason = e.Message;
        }
        UnavailableReason = reason;
        return false;
    }

    // Only places the user or the installation controls; the working directory is not one of them.
    private static IEnumerable<string> CandidatePaths() {
        string explicitPath = Environment.GetEnvironmentVariable("OVERLAYER_NATIVE_PATH");
        if (!string.IsNullOrEmpty(explicitPath)) {
            yield return Path.GetFullPath(explicitPath);
        }

        // Mono resolves an import by the file name of a loaded library, so the 32-bit one cannot have a name of its own.
        string file = IsWindows ? LibraryName + ".dll" : "lib" + LibraryName + (IsMac ? ".dylib" : ".so");
        if (IsWindows && IntPtr.Size == 4) {
            file = Path.Combine("x86", file);
        }
        string directory = null;
        try {
            directory = Path.GetDirectoryName(typeof(OvNative).Assembly.Location);
        } catch {
        }
        if (string.IsNullOrEmpty(directory)) {
            directory = AppDomain.CurrentDomain.BaseDirectory;
        }
        if (string.IsNullOrEmpty(directory)) {
            yield break;
        }
        yield return Path.Combine(directory, file);
        yield return Path.Combine(directory, "UserLibs", file);
        string parent = Path.GetDirectoryName(directory.TrimEnd('/', '\\'));
        if (!string.IsNullOrEmpty(parent)) {
            yield return Path.Combine(parent, "UserLibs", file);
        }
    }

#if NET6_0_OR_GREATER
    private static bool Load(string path) {
        if (!NativeLibrary.TryLoad(path, out library)) {
            return false;
        }
        NativeLibrary.SetDllImportResolver(typeof(OvNative).Assembly,
            (name, _, _) => name == LibraryName ? library : IntPtr.Zero);
        return true;
    }
#else
    private static bool Load(string path) {
        const int now = 2;
        if (IsWindows) {
            return LoadLibraryW(path) != IntPtr.Zero;
        }
        if (IsMac) {
            return DlopenMac(path, now | 8) != IntPtr.Zero;
        }
        try {
            return DlopenLinux(path, now | 0x100) != IntPtr.Zero;
        } catch (DllNotFoundException) {
            // glibc 2.34 moved dlopen; a distribution may no longer ship the old library.
            return DlopenLinuxLibc(path, now | 0x100) != IntPtr.Zero;
        }
    }

    [DllImport("libdl.so.2", EntryPoint = "dlopen", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern IntPtr DlopenLinux(string fileName, int flags);

    [DllImport("libc.so.6", EntryPoint = "dlopen", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern IntPtr DlopenLinuxLibc(string fileName, int flags);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dlopen", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern IntPtr DlopenMac(string fileName, int flags);

    [DllImport("kernel32", EntryPoint = "LoadLibraryW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryW(string fileName);
#endif

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint ov_abi_version();
}
