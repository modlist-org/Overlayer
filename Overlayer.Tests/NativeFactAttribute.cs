using Overlayer.Native;
using Xunit;

namespace Overlayer.Tests;

internal static class NativeLib {
    // Runs when either lib is present, so a half-installed native build still fails loudly.
    public static readonly string SkipReason = O5Native.IsAvailable || OvNative.IsAvailable
        ? null
        : "Zig native libs are not built";
}

public sealed class NativeFactAttribute : FactAttribute {
    public NativeFactAttribute() => Skip = NativeLib.SkipReason;
}

public sealed class NativeTheoryAttribute : TheoryAttribute {
    public NativeTheoryAttribute() => Skip = NativeLib.SkipReason;
}
