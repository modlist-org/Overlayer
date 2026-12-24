using Overlayer.Native;
using Xunit;

namespace Overlayer.Tests;

internal static class NativeLib {
    // OVERLAYER_REQUIRE_NATIVE turns a library that does not load into failures instead of skipped tests.
    public static readonly string SkipReason =
        OvNative.IsAvailable || Environment.GetEnvironmentVariable("OVERLAYER_REQUIRE_NATIVE") == "1"
            ? null
            : "No native library: " + OvNative.UnavailableReason;
}

public sealed class NativeFactAttribute : FactAttribute {
    public NativeFactAttribute() => Skip = NativeLib.SkipReason;
}

public sealed class NativeTheoryAttribute : TheoryAttribute {
    public NativeTheoryAttribute() => Skip = NativeLib.SkipReason;
}
