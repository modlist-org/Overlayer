using Overlayer.Native;
using Overlayer.Tag.Core;
using System.Runtime.CompilerServices;

namespace Overlayer.Tag.Runtime;

/// <summary>A result of <see cref="TagExpression"/>.</summary>
internal struct ExpressionValue {
    public OvKind Kind;
    public double Number;
    public string Text;

    public readonly bool Truth => Kind switch {
        OvKind.Text => !string.IsNullOrEmpty(Text),
        OvKind.Null => false,
        _ => Number == Number && Number != 0,
    };

    /// <summary>What V8 would return to .NET.</summary>
    public readonly object ToObject() => Kind switch {
        OvKind.Number => JsBatch.Narrow(Number),
        OvKind.Boolean => Number != 0,
        OvKind.Text => Text,
        _ => null,
    };
}

/// <summary>
/// An expression run by the native engine, with its tags read directly. It follows changes of the registered tags.
/// Every evaluation may decline, for example while a tag is a script's; the caller then uses V8.
/// </summary>
internal sealed unsafe class TagExpression {
    private const int RetryMilliseconds = 5000;

    // Immutable, so a thread never sees readers of another set of tags.
    private sealed class Binding(object tags, TagReader[] readers) {
        public readonly object Tags = tags;
        /// <summary>Null when a tag cannot be read natively.</summary>
        public readonly TagReader[] Readers = readers;
    }

    private readonly OvExpr expression;
    private readonly Func<OvExpr.Site, TagReader> resolve;
    private readonly LocalTagSet locals = LocalTagSet.Current;
    private volatile Binding binding;
    private volatile bool failed;
    private int failedAt;

    private TagExpression(OvExpr expression, Func<OvExpr.Site, TagReader> resolve) {
        this.expression = expression;
        this.resolve = resolve;
    }

    /// <summary>Whether the value can never change.</summary>
    internal bool IsConstant => expression.Sites.Length == 0;

    internal bool ReturnsScalar => expression.ReturnsScalar;

    internal bool ReturnsArray => expression.ReturnsArray;

    internal OvExpr.Site[] Sites => expression.Sites;

    /// <summary>Null when V8 has to run the source.</summary>
    /// <param name="flags">Flags of <see cref="OvExpr.Compile"/>.</param>
    /// <param name="resolve">Finds the readers of the names; the registered tags by default.</param>
    internal static TagExpression Create(string source, uint flags, Func<OvExpr.Site, TagReader> resolve = null) {
        var expression = OvExpr.Compile(source, flags);
        return expression == null ? null : new TagExpression(expression, resolve ?? ReadTag);
    }

    private static TagReader ReadTag(OvExpr.Site site) =>
        TagManager.TryGet(site.Name, out var tag) ? TagReader.Create(tag, site) : null;

    /// <summary>Whether the tags can be read without V8 right now.</summary>
    internal bool IsBound => Readers() != null;

    private TagReader[] Readers() {
        object tags = TagManager.Snapshot;
        var current = binding;
        if (current == null || !ReferenceEquals(current.Tags, tags)) {
            binding = current = new Binding(tags, Bind());
        }
        if (failed) {
            if (unchecked(Environment.TickCount - failedAt) is >= 0 and < RetryMilliseconds) {
                return null;
            }
            failed = false;
        }
        return current.Readers;
    }

    private TagReader[] Bind() {
        var sites = expression.Sites;
        var readers = new TagReader[sites.Length];
        // Whoever evaluates first, the names mean what they meant where the source was compiled.
        var previous = LocalTagSet.Current;
        LocalTagSet.Current = locals;
        try {
            for (int i = 0; i < sites.Length; i++) {
                readers[i] = resolve(sites[i]);
                if (readers[i] == null) {
                    return null;
                }
            }
        } finally {
            LocalTagSet.Current = previous;
        }
        return readers;
    }

    private int Run(TagReader[] readers, OvState* state) {
        int next = expression.Run(state);
        while (next >= 0) {
            next = readers[next].Read(state);
        }
        if (next == OvExpr.Failed) {
            // V8 repeats the whole expression now, so it keeps the job for a while.
            failedAt = Environment.TickCount;
            failed = true;
        }
        return next;
    }

    /// <summary>Evaluates to a single value. False when V8 has to do it.</summary>
    /// <param name="previous">Returned again when the text has not changed.</param>
    [SkipLocalsInit]
    internal bool TryEvaluate(out ExpressionValue value, string previous = null) {
        value = default;
        var readers = Readers();
        if (readers == null) {
            return false;
        }
        byte* memory = stackalloc byte[expression.MemorySize];
        var state = OvExpr.Align(memory);
        int end = Run(readers, state);
        if (end == OvExpr.Failed || state->Kind == OvKind.Array) {
            return false;
        }
        value.Kind = state->Kind;
        value.Number = state->Number;
        if (state->Kind == OvKind.Text) {
            value.Text = Same(previous, state) ? previous : new string(state->Text, 0, (int)state->Length);
            if (end == OvExpr.DoneText) {
                OvExpr.End(state);
            }
        }
        GC.KeepAlive(expression);
        return true;
    }

    /// <summary>Evaluates to an array of numbers. False when V8 has to do it, or it is not an array.</summary>
    /// <returns>The length of the array, of which no more than <paramref name="into"/> holds is copied; or -1.</returns>
    [SkipLocalsInit]
    internal int EvaluateArray(Span<float> into) {
        var readers = Readers();
        if (readers == null) {
            return -1;
        }
        byte* memory = stackalloc byte[expression.MemorySize];
        var state = OvExpr.Align(memory);
        int end = Run(readers, state);
        int count = -1;
        if (end == OvExpr.Done && state->Kind == OvKind.Array) {
            count = (int)state->Length;
            double* values = expression.Values(state);
            for (int i = 0; i < count && i < into.Length; i++) {
                // -0 becomes 0, as in V8's integer results.
                into[i] = (float)values[i] + 0f;
            }
        } else if (end == OvExpr.DoneText) {
            OvExpr.End(state);
        }
        GC.KeepAlive(expression);
        return count;
    }

    private static bool Same(string previous, OvState* state) {
        int length = (int)state->Length;
        if (previous == null || previous.Length != length) {
            return false;
        }
        fixed (char* p = previous) {
            char* text = state->Text;
            for (int i = 0; i < length; i++) {
                if (p[i] != text[i]) {
                    return false;
                }
            }
        }
        return true;
    }
}
