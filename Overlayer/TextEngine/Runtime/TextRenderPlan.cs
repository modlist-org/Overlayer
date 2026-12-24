using Overlayer.TextEngine.Parse;

namespace Overlayer.TextEngine.Runtime;

/// <summary>Puts the values of a text's placeholders between its fixed parts.</summary>
internal sealed class TextRenderPlan {
    private readonly string template;
    private readonly (int Index, int Length)[] slots;

    internal TextRenderPlan(string template, IReadOnlyList<ParsedTag> tags) {
        this.template = template;
        slots = new (int, int)[tags.Count];
        int last = 0;
        for (int i = 0; i < tags.Count; i++) {
            var tag = tags[i];
            if (tag.Index < last || tag.Length < 0 || tag.Index > template.Length - tag.Length)
                throw new ArgumentException("Tag ranges must be ordered, non-overlapping and inside the template.");
            slots[i] = (tag.Index, tag.Length);
            last = tag.Index + tag.Length;
        }
    }

    internal int OutputLength(ReadOnlySpan<string> values) {
        int length = template.Length;
        checked {
            for (int i = 0; i < slots.Length; i++) {
                if (values[i] != null) length += values[i].Length - slots[i].Length;
            }
        }
        return length;
    }

    /// <summary>Writes what fits. A value of null leaves its placeholder as it is.</summary>
    internal int Compose(ReadOnlySpan<string> values, Span<char> destination) {
        int written = 0;
        int last = 0;
        for (int i = 0; i < slots.Length && written < destination.Length; i++) {
            var (index, length) = slots[i];
            Copy(template.AsSpan(last, index - last), destination, ref written);
            string value = values[i];
            Copy(value == null ? template.AsSpan(index, length) : value.AsSpan(), destination, ref written);
            last = index + length;
        }
        if (written < destination.Length) Copy(template.AsSpan(last), destination, ref written);
        return written;
    }

    private static void Copy(ReadOnlySpan<char> source, Span<char> destination, ref int written) {
        int length = Math.Min(source.Length, destination.Length - written);
        source[..length].CopyTo(destination[written..]);
        written += length;
    }
}
