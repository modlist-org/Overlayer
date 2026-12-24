using System.Globalization;
using System.Runtime.CompilerServices;

namespace Overlayer.Tag.Runtime;

/// <summary>
/// <c>value.ToString(format)</c>, several times faster for the formats overlays use (<c>F2</c>, <c>N0</c>, <c>0.00</c>,
/// <c>0.##</c>). Whatever could come out differently is left to the runtime.
/// </summary>
internal sealed unsafe class NumberText {
    private const int MaxDecimals = 6;
    private const int BufferSize = 40;
    private static readonly double[] Scales = [1, 10, 100, 1000, 10000, 100000, 1000000];

    private readonly string format;
    private readonly bool simple;
    private readonly bool grouped;
    private readonly int required;
    private readonly int decimals;
    // `D4` and `X` exist only for integers, but the result of an expression is always a double.
    private readonly bool integerFormat;

    private bool plainCulture;
    private int cultureCheckedAt = Environment.TickCount - 1000;

    internal NumberText(string format) {
        this.format = format;
        if (string.IsNullOrEmpty(format)) {
            return;
        }
        char kind = char.ToUpperInvariant(format[0]);
        if (kind is 'F' or 'N') {
            simple = format.Length == 2 && format[1] is >= '0' and <= (char)('0' + MaxDecimals);
            grouped = kind == 'N';
            required = decimals = simple ? format[1] - '0' : 0;
            return;
        }
        integerFormat = kind is 'D' or 'X' && format.Skip(1).All(char.IsDigit);
        grouped = format.StartsWith("#,##0", StringComparison.Ordinal);
        int i = grouped ? 5 : 1;
        if (!grouped && format[0] != '0') {
            return;
        }
        if (i < format.Length) {
            if (format[i++] != '.' || i == format.Length) {
                return;
            }
            for (; i < format.Length && format[i] == '0'; i++) required++;
            decimals = required;
            for (; i < format.Length && format[i] == '#'; i++) decimals++;
        }
        simple = i == format.Length && decimals <= MaxDecimals;
    }

    /// <summary>These return <paramref name="previous"/> itself when the text has not changed.</summary>
    internal string Format(double value, string previous) {
        // The runtime may round to 15 digits first, which only matters close to a tie.
        if (TryFormat(value, 1e-14, previous, out string text)) {
            return text;
        }
        return integerFormat && Math.Floor(value) == value && Math.Abs(value) < 1e15
            ? ((long)value).ToString(format)
            : value.ToString(format);
    }

    internal string Format(float value, string previous) =>
        TryFormat(value, 1e-6, previous, out string text) ? text : value.ToString(format);

    internal string Format(int value, string previous) =>
        TryFormat(value, 0, previous, out string text) ? text : value.ToString(format);

    internal string Format(long value, string previous) =>
        Math.Abs((double)value) < 1e13 && TryFormat(value, 0, previous, out string text) ? text : value.ToString(format);

    [SkipLocalsInit]
    private bool TryFormat(double value, double precision, string previous, out string text) {
        text = null;
        if (!simple || !HasPlainCulture()) {
            return false;
        }
        double scaled = Math.Abs(value) * Scales[decimals];
        if (!(scaled < 1e13)) {
            return false;
        }
        long digits = (long)scaled;
        double rest = scaled - digits;
        if (Math.Abs(rest - 0.5) <= scaled * precision + 1e-9) {
            return false;
        }
        if (rest > 0.5) {
            digits++;
        }
        // Runtimes disagree on `-0.00`.
        bool negative = value < 0 || value == 0 && 1 / value < 0;
        if (negative && digits == 0) {
            return false;
        }

        char* buffer = stackalloc char[BufferSize];
        char* end = buffer + BufferSize;
        char* p = end;
        int places = decimals;
        while (places > required && digits % 10 == 0) {
            digits /= 10;
            places--;
        }
        if (places > 0) {
            for (int i = 0; i < places; i++) {
                *--p = (char)('0' + digits % 10);
                digits /= 10;
            }
            *--p = '.';
        }
        int written = 0;
        do {
            if (grouped && written > 0 && written % 3 == 0) {
                *--p = ',';
            }
            *--p = (char)('0' + digits % 10);
            digits /= 10;
            written++;
        } while (digits != 0);
        if (negative) {
            *--p = '-';
        }
        int length = (int)(end - p);
        text = Same(previous, p, length) ? previous : new string(p, 0, length);
        return true;
    }

    private static bool Same(string previous, char* text, int length) {
        if (previous == null || previous.Length != length) {
            return false;
        }
        for (int i = length - 1; i >= 0; i--) {
            if (previous[i] != text[i]) {
                return false;
            }
        }
        return true;
    }

    private bool HasPlainCulture() {
        int now = Environment.TickCount;
        if (unchecked(now - cultureCheckedAt) >= 1000) {
            cultureCheckedAt = now;
            var culture = NumberFormatInfo.CurrentInfo;
            plainCulture = culture is { NumberDecimalSeparator: ".", NegativeSign: "-" }
                && (!grouped || culture is { NumberGroupSeparator: ",", NumberNegativePattern: 1, NumberGroupSizes: [3] });
        }
        return plainCulture;
    }
}
