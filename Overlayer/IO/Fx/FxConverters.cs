using System.Globalization;
using Newtonsoft.Json.Linq;
using Overlayer.IO;
using UnityEngine;

namespace Overlayer.IO.Fx;

public static class FxConverters {
    private static bool _defaultsRegistered;

    internal static void MarkUnregistered() => _defaultsRegistered = false;

    public static void RegisterDefaultConverters() {
        // Idempotent: Initialize can run again after Dispose.
        if (_defaultsRegistered) {
            return;
        }
        _defaultsRegistered = true;

        // "[x, y]" — each component is a numeric expression
        FxValue<Vector2>.RegisterConverter(ParseVector2, ReadVector2, 2, 2);

        // "[x, y, z]"
        FxValue<Vector3>.RegisterConverter(ParseVector3, ReadVector3, 3, 3);

        // "[x, y, z, w]"
        FxValue<Vector4>.RegisterConverter(ParseVector4, ReadVector4, 4, 4);

        // "[x, y, width, height]"
        FxValue<Rect>.RegisterConverter(ParseRect, ReadRect, 4, 4);

        // "[x, y, z, w]" || "[x, y, z]" (euler)
        FxValue<Quaternion>.RegisterConverter(ParseQuaternion, ReadQuaternion, 3, 4);

        // "[r, g, b, a]"
        FxValue<Color>.RegisterConverter(ParseColor, ReadColor, 3, 4);

        // "[r1,g1,b1,a1,...]" (16) || "[r,g,b,a]"
        FxValue<GradientColor>.RegisterConverter(ParseGradientColor, ReadGradientColor, 4, 16);

        FxValue<Vector2>.RegisterRawReader(ReadVector2);
        FxValue<Vector3>.RegisterRawReader(ReadVector3);
        FxValue<Vector4>.RegisterRawReader(ReadVector4);
        FxValue<Rect>.RegisterRawReader(ReadRect);
        FxValue<Quaternion>.RegisterRawReader(ReadQuaternion);
        FxValue<Color>.RegisterRawReader(ReadColor);
        FxValue<GradientColor>.RegisterRawReader(ReadGradientColor);

        FxValue<Vector2>.RegisterRawWriter(v => new JArray(v.x, v.y));
        FxValue<Vector3>.RegisterRawWriter(v => new JArray(v.x, v.y, v.z));
        FxValue<Vector4>.RegisterRawWriter(v => new JArray(v.x, v.y, v.z, v.w));
        FxValue<Rect>.RegisterRawWriter(r => new JArray(r.x, r.y, r.width, r.height));
        FxValue<Quaternion>.RegisterRawWriter(q => new JArray(q.x, q.y, q.z, q.w));
        FxValue<Color>.RegisterRawWriter(c => new JArray(c.r, c.g, c.b, c.a));
        FxValue<GradientColor>.RegisterRawWriter(g => g.Serialize());
    }

    public static void RegisterEnumConverter<TEnum>() where TEnum : struct, Enum {
        FxValue<TEnum>.RegisterConverter(raw => ParseEnum<TEnum>(raw));
    }

    #region Parsers

    // Elements 2 and 3 of the last `[x, y, w, h]` parsed on this thread, so a
    // position can also set the size without running its JS a second time.
    [ThreadStatic] internal static Vector2? Vector2Overflow;

    private static bool ReadVector2(ReadOnlySpan<float> a, out Vector2 value) {
        Vector2Overflow = a.Length >= 4 ? new Vector2(a[2], a[3]) : null;
        value = a.Length >= 2 ? new Vector2(a[0], a[1]) : default;
        return a.Length >= 2;
    }

    public static Vector2 ParseVector2(string raw) {
        Vector2Overflow = null;
        return Parse<Vector2>(raw, ReadVector2, 2, 2);
    }

    private static bool ReadVector3(ReadOnlySpan<float> a, out Vector3 value) {
        value = a.Length >= 3 ? new Vector3(a[0], a[1], a[2]) : default;
        return a.Length >= 3;
    }

    public static Vector3 ParseVector3(string raw) => Parse<Vector3>(raw, ReadVector3, 3, 3);

    private static bool ReadVector4(ReadOnlySpan<float> a, out Vector4 value) {
        value = a.Length >= 4 ? new Vector4(a[0], a[1], a[2], a[3]) : default;
        return a.Length >= 4;
    }

    public static Vector4 ParseVector4(string raw) => Parse<Vector4>(raw, ReadVector4, 4, 4);

    private static bool ReadRect(ReadOnlySpan<float> a, out Rect value) {
        value = a.Length >= 4 ? new Rect(a[0], a[1], a[2], a[3]) : default;
        return a.Length >= 4;
    }

    public static Rect ParseRect(string raw) => Parse<Rect>(raw, ReadRect, 4, 4);

    private static bool ReadQuaternion(ReadOnlySpan<float> a, out Quaternion value) {
        value = a.Length >= 4 ? new Quaternion(a[0], a[1], a[2], a[3])
            : a.Length == 3 ? Quaternion.Euler(a[0], a[1], a[2]) : default;
        return a.Length >= 3;
    }

    public static Quaternion ParseQuaternion(string raw) => Parse<Quaternion>(raw, ReadQuaternion, 3, 4);

    private static bool ReadColor(ReadOnlySpan<float> a, out Color value) {
        value = a.Length >= 3 ? new Color(a[0], a[1], a[2], a.Length >= 4 ? a[3] : 1.0f) : default;
        return a.Length >= 3;
    }

    public static Color ParseColor(string raw) => Parse<Color>(raw, ReadColor, 3, 4);

    private static bool ReadGradientColor(ReadOnlySpan<float> a, out GradientColor value) {
        value = a.Length >= 16 ? new GradientColor(
                new Color(a[0], a[1], a[2], a[3]),
                new Color(a[4], a[5], a[6], a[7]),
                new Color(a[8], a[9], a[10], a[11]),
                new Color(a[12], a[13], a[14], a[15]))
            : a.Length >= 4 ? new GradientColor(new Color(a[0], a[1], a[2], a[3]), true) : default;
        return a.Length >= 4;
    }

    public static GradientColor ParseGradientColor(string raw) => Parse<GradientColor>(raw, ReadGradientColor, 4, 16);

    public static TEnum ParseEnum<TEnum>(string raw, TEnum fallback = default) where TEnum : struct, Enum {
        if (string.IsNullOrWhiteSpace(raw)) {
            return fallback;
        }

        if (int.TryParse(raw, out var intVal)) {
            return (TEnum)Enum.ToObject(typeof(TEnum), intVal);
        }

        return Enum.TryParse<TEnum>(raw, true, out var result) ? result : fallback;
    }

    #endregion

    #region Helpers

    internal const int MaxComponents = 64;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, string> Scripts = new();

    // FxValue tries the native engine first; this is V8, then the numbers as they are written.
    private static T Parse<T>(string raw, FxValue<T>.ArrayReader reader, int minimum, int full) {
        Span<float> numbers = stackalloc float[MaxComponents];
        if (!string.IsNullOrWhiteSpace(raw)) {
            string script = Scripts.GetValue(raw, text => FxValue.SanitizeJsExpression(FxValue.WrapJsBlock(text.Trim())));
            if (TryRunArray(script, numbers, out int count) && reader(numbers[..count], out T value)
                || TryReadNumbers(FxValue.SanitizeJsExpression(raw), minimum, full, numbers, out count)
                && reader(numbers[..count], out value)) {
                return value;
            }
        }
        throw new FormatException($"Expected at least {minimum} numbers.");
    }

    /// <summary>Runs <paramref name="script"/> in V8; true when it gave an array of numbers.</summary>
    internal static bool TryRunArray(string script, Span<float> numbers, out int count) {
        count = 0;
        object result = null;
        try {
            if (FxValue.TryEvaluateSanitizedJs(script, out result)
                && result is System.Collections.IList { Count: > 0 and <= MaxComponents } list) {
                int length = list.Count;
                for (int i = 0; i < length; i++) {
                    numbers[i] = Convert.ToSingle(list[i], CultureInfo.InvariantCulture);
                }
                count = length;
                return true;
            }
        } catch {
        } finally {
            // Release the V8 array handle now instead of leaving it to the finalizer.
            (result as IDisposable)?.Dispose();
        }

        return false;
    }

    /// <summary>
    /// Reads "[1, 2, 3]" without running anything. Takes <paramref name="full"/> numbers when there are as many parts,
    /// else <paramref name="minimum"/>; false when there are fewer or one of them is no number.
    /// </summary>
    internal static bool TryReadNumbers(string input, int minimum, int full, Span<float> numbers, out int count) {
        count = 0;
        var text = input.AsSpan().Trim();
        if (text.Length >= 2 && text[0] == '[' && text[^1] == ']') {
            text = text[1..^1];
        }

        int parts = 0;
        int valid = 0;
        int depth = 0;
        int start = 0;
        for (int i = 0; i <= text.Length; i++) {
            if (i < text.Length) {
                char c = text[i];
                if (c is '(' or '[') {
                    depth++;
                } else if (c is ')' or ']') {
                    depth--;
                }
                if (c is not (',' or ';') || depth != 0) {
                    continue;
                }
            }
            var part = text[start..i].Trim();
            start = i + 1;
            if (part.IsEmpty) {
                continue;
            }
            if (valid == parts && valid < full && TryNumber(part, out numbers[valid])) {
                valid++;
            }
            parts++;
        }

        count = parts >= full ? full : minimum;
        return valid >= count;
    }

    private static bool TryNumber(ReadOnlySpan<char> text, out float value) {
#if NET6_0_OR_GREATER
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
#else
        return float.TryParse(text.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
#endif
    }

    private static float Num(JToken t, float fallback = 0f) {
        try {
            return t == null ? fallback : t.Value<float>();
        } catch {
            return fallback;
        }
    }

    public static Vector2 ReadVector2(JToken token) {
        if (token is JArray arr && arr.Count >= 2) {
            return new Vector2(Num(arr[0]), Num(arr[1]));
        }

        return Vector2.zero;
    }

    public static Vector3 ReadVector3(JToken token) {
        if (token is JArray arr && arr.Count >= 3) {
            return new Vector3(Num(arr[0]), Num(arr[1]), Num(arr[2]));
        }

        return Vector3.zero;
    }

    public static Vector4 ReadVector4(JToken token) {
        if (token is JArray arr && arr.Count >= 4) {
            return new Vector4(Num(arr[0]), Num(arr[1]), Num(arr[2]), Num(arr[3]));
        }

        return Vector4.zero;
    }

    public static Rect ReadRect(JToken token) {
        if (token is JArray arr && arr.Count >= 4) {
            return new Rect(Num(arr[0]), Num(arr[1]), Num(arr[2]), Num(arr[3]));
        }

        return Rect.zero;
    }

    public static Quaternion ReadQuaternion(JToken token) {
        if (token is JArray arr && arr.Count >= 4) {
            return new Quaternion(Num(arr[0]), Num(arr[1]), Num(arr[2]), Num(arr[3]));
        }

        return Quaternion.identity;
    }

    public static Color ReadColor(JToken token) {
        if (token is JArray arr && arr.Count >= 3) {
            return new Color(Num(arr[0]), Num(arr[1]), Num(arr[2]), arr.Count >= 4 ? Num(arr[3], 1f) : 1f);
        }

        return Color.white;
    }

    public static GradientColor ReadGradientColor(JToken token) {
        var g = new GradientColor();
        g.Deserialize(token);

        return g;
    }

    #endregion
}
