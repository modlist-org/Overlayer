using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Overlayer.Tag.Runtime;

namespace Overlayer.Native;

/// <summary>How a value or result of the native engine is stored in <see cref="OvState"/>.</summary>
internal enum OvKind : uint {
    Number,
    Boolean,
    Null,
    Text,
    Array,
}

/// <summary>The part of an evaluation's memory that C# reads. The engine's own fields and stack follow.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct OvState {
    public double Number;
    public char* Text;
    public uint Length;
    public OvKind Kind;
}

/// <summary>
/// A JavaScript expression compiled by the native engine (native/src/expr.zig). It gives exactly what V8 would,
/// or is refused: at compile time when any part of the source is outside its subset, or by <see cref="Failed"/>.
/// </summary>
internal sealed unsafe class OvExpr {
    /// <summary>Declarations and semicolons are allowed, as in the body of an Fx.</summary>
    internal const uint Statements = 1;

    /// <summary>A tag name without parentheses is the tag's value. Without this it is a function, as in V8.</summary>
    internal const uint BareValues = 2;

    // Results of Run and the Resume functions other than the index of a site.
    internal const int Done = -1;
    /// <summary>The result is a text that <see cref="End"/> has to release.</summary>
    internal const int DoneText = -2;
    internal const int Failed = -3;

    /// <summary>One place in the source that reads a tag.</summary>
    internal sealed class Site {
        public string Name;
        /// <summary>Written as <c>Tag.Name(…)</c>.</summary>
        public bool Qualified;
        /// <summary>Written without parentheses.</summary>
        public bool Bare;
        /// <summary>Of the name, in the source.</summary>
        public int Position;
        public int ArgumentCount;
        /// <summary>The arguments as V8 would pass them, or null when they are computed.</summary>
        public object[] Literals;
    }

    private readonly nint handle;

    internal readonly Site[] Sites;
    internal readonly bool ReturnsScalar;
    internal readonly bool ReturnsArray;

    /// <summary>Bytes <see cref="Run"/> needs, with room to align them.</summary>
    internal readonly int MemorySize;
    private readonly int valuesOffset;

    private OvExpr(nint handle) {
        this.handle = handle;
        Info info;
        ov_expr_info(handle, &info);
        MemorySize = (int)info.StateSize + 8;
        valuesOffset = (int)info.ValuesOffset;
        ReturnsScalar = (info.Results & 1) != 0;
        ReturnsArray = (info.Results & 2) != 0;
        Sites = info.SiteCount == 0 ? [] : new Site[info.SiteCount];
        for (uint i = 0; i < Sites.Length; i++) {
            Sites[i] = ReadSite(i);
        }
    }

    ~OvExpr() => ov_expr_free(handle);

    /// <summary>Null when V8 has to run the source, or the library is missing.</summary>
    internal static OvExpr Compile(string source, uint flags) {
        if (string.IsNullOrEmpty(source) || !OvNative.IsAvailable) {
            return null;
        }
        nint handle;
        fixed (char* p = source) {
            handle = ov_expr_compile(p, (nuint)source.Length, flags);
        }
        return handle == 0 ? null : new OvExpr(handle);
    }

    private Site ReadSite(uint index) {
        SiteInfo info;
        ov_expr_site(handle, index, &info);
        var site = new Site {
            Name = new string(info.Name, 0, (int)info.NameLength),
            Qualified = (info.Flags & 1) != 0,
            Bare = (info.Flags & 2) != 0,
            Position = (int)info.Position,
            ArgumentCount = (int)info.ArgumentCount,
        };
        if ((info.Flags & 4) != 0) {
            site.Literals = info.ArgumentCount == 0 ? [] : new object[info.ArgumentCount];
            byte* memory = stackalloc byte[sizeof(OvState) + 8];
            var state = Align(memory);
            for (uint i = 0; i < site.Literals.Length; i++) {
                ov_expr_literal(handle, index, i, state);
                site.Literals[i] = ReadValue(state);
            }
        }
        return site;
    }

    internal static OvState* Align(byte* memory) => (OvState*)(((nuint)memory + 7) & ~(nuint)7);

    /// <summary>What V8 would pass to .NET for the value in <paramref name="state"/>.</summary>
    internal static object ReadValue(OvState* state) => state->Kind switch {
        OvKind.Number => JsBatch.Narrow(state->Number),
        OvKind.Boolean => state->Number != 0,
        OvKind.Text => new string(state->Text, 0, (int)state->Length),
        _ => null,
    };

    /// <summary>The numbers of an <see cref="OvKind.Array"/> result; there are <see cref="OvState.Length"/> of them.</summary>
    internal double* Values(OvState* state) => (double*)((byte*)state + valuesOffset);

    /// <summary>Starts an evaluation. Returns the site whose value has to be passed to a Resume function, or how it ended.</summary>
    internal int Run(OvState* state) => ov_expr_run(handle, state);

    internal static int Resume(OvState* state, double value) => ov_expr_resume_number(state, value);

    internal static int Resume(OvState* state, bool value) => ov_expr_resume_boolean(state, value ? 1u : 0u);

    internal static int ResumeNull(OvState* state) => ov_expr_resume_null(state);

    internal static int Resume(OvState* state, string value) {
        if (value == null) {
            return ov_expr_resume_null(state);
        }
        fixed (char* p = value) {
            return ov_expr_resume_text(state, p, (uint)value.Length);
        }
    }

    /// <summary>A computed argument of the site the evaluation waits at.</summary>
    internal static object Argument(OvState* state, int index) {
        ov_expr_argument(state, (uint)index);
        return ReadValue(state);
    }

    internal static void End(OvState* state) => ov_expr_end(state);

    [StructLayout(LayoutKind.Sequential)]
    private struct Info {
        public uint StateSize;
        public uint ValuesOffset;
        public uint SiteCount;
        public uint Results;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SiteInfo {
        public char* Name;
        public uint NameLength;
        public uint ArgumentCount;
        public uint Flags;
        public uint FirstLiteral;
        public uint Position;
    }

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint ov_expr_compile(char* source, nuint length, uint flags);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ov_expr_free(nint program);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ov_expr_info(nint program, Info* info);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ov_expr_site(nint program, uint index, SiteInfo* site);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ov_expr_literal(nint program, uint site, uint index, OvState* state);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    [SuppressGCTransition]
    private static extern int ov_expr_run(nint program, OvState* state);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    [SuppressGCTransition]
    private static extern int ov_expr_resume_number(OvState* state, double value);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    [SuppressGCTransition]
    private static extern int ov_expr_resume_boolean(OvState* state, uint value);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    [SuppressGCTransition]
    private static extern int ov_expr_resume_null(OvState* state);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    [SuppressGCTransition]
    private static extern int ov_expr_resume_text(OvState* state, char* text, uint length);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ov_expr_argument(OvState* state, uint index);

    [DllImport(OvNative.LibraryName, CallingConvention = CallingConvention.Cdecl)]
    [SuppressGCTransition]
    private static extern void ov_expr_end(OvState* state);
}
