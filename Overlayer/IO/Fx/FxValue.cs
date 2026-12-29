using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;
using Overlayer.Core;
using Overlayer.IO.Interface;
using Overlayer.Native;
using Overlayer.Tag.Runtime;
using Overlayer.TextEngine.Core;
using UnityEngine;

namespace Overlayer.IO.Fx;

public interface IFxValue {
    Type ValueType { get; }

    bool UseFx { get; set; }

    string Expression { get; set; }

    bool HasFx { get; }

    object EvaluateObject();

    IFxValue CopyFx();

    JToken SerializeFx();

    void DeserializeFx(JToken token);
}

public abstract class FxValue {
    private protected const string FxKey = "Fx";

    // Bumped whenever any value's UseFx/Engine changes, so callers can cache
    // "does this object have any Fx" instead of re-walking every value per frame.
    private static int fxVersion;
    internal static int FxVersion => Volatile.Read(ref fxVersion);
    private protected static void BumpFxVersion() => Interlocked.Increment(ref fxVersion);

    protected static readonly ConcurrentDictionary<Type, Func<string, object>> Converters = new();
    private protected static volatile int converterEpoch;

    protected static readonly ConcurrentDictionary<Type, Func<JToken, object>> RawReaders = new();

    protected static readonly ConcurrentDictionary<Type, Func<object, JToken>> RawWriters = new();

    public static void ClearConverters() {
        converterEpoch++;
        Converters.Clear();
        RawReaders.Clear();
        RawWriters.Clear();
        FxConverters.MarkUnregistered();
    }

    internal static string WrapJsBlock(string code) => "{\n" + (code ?? string.Empty) + "\n}";

    internal static int JsBlockPrefixLength => 2;

    internal static string SanitizeJsExpression(string code) {
        if (string.IsNullOrEmpty(code)) {
            return code;
        }

        bool dirty = false;
        foreach (char c in code) {
            if (c == '\u200B' || c == '\u200C' || c == '\u200D' || c == '\uFEFF') {
                dirty = true;
                break;
            }
        }

        if (!dirty) {
            return code;
        }

        var sb = new StringBuilder(code.Length);
        foreach (char c in code) {
            if (c != '\u200B' && c != '\u200C' && c != '\u200D' && c != '\uFEFF') {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    internal static bool TryEvaluateJs(string code, out object result) => TryEvaluateSanitizedJs(SanitizeJsExpression(code), out result);

    internal static bool TryEvaluateSanitizedJs(string code, out object result) {
        result = null;
        try {
            var v8 = MainCore.V8;
            if (v8 == null) {
                return false;
            }

            return v8.TryEvaluateFx(code, out result) && result != null;
        } catch {
            result = null;
            return false;
        }
    }

    internal static bool TryConvertScalar(Type targetType, string rendered) {
        try {
            return FxNumeric.TryEvaluate(rendered, targetType, out _);
        } catch {
            return false;
        }
    }

    internal static bool TryConvertRegistered(Type targetType, string rendered) {
        try {
            if (!Converters.TryGetValue(targetType, out var converter)) {
                return false;
            }

            converter(rendered);
            return true;
        } catch {
            return false;
        }
    }

    internal static bool TryConvertEnum(Type enumType, string rendered) {
        var text = rendered?.Trim();
        if (string.IsNullOrEmpty(text)) {
            return false;
        }

        if (int.TryParse(text, out _)) {
            return true;
        }

        try {
            Enum.Parse(enumType, text, true);
            return true;
        } catch {
            return false;
        }
    }

}

public sealed class FxValue<T> : FxValue, IFxValue, ISettingsFile, ICopyable<FxValue<T>>, IDisposable {
    static FxValue() {
        if (typeof(T).IsEnum) {
            Register(raw => {
                if (string.IsNullOrWhiteSpace(raw)) return default!;
                if (int.TryParse(raw, out var intVal)) return (T)Enum.ToObject(typeof(T), intVal);
                try {
                    return (T)Enum.Parse(typeof(T), raw, true);
                } catch {
                    return default!;
                }
            }, pure: true);
            return;
        }

        Func<string, T> converter = Type.GetTypeCode(typeof(T)) switch {
            TypeCode.Byte => s => byte.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.SByte => s => sbyte.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.Int16 => s => short.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.UInt16 => s => ushort.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.Int32 => s => int.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.UInt32 => s => uint.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.Int64 => s => long.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.UInt64 => s => ulong.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.Single => s => float.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.Double => s => double.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.Decimal => s => decimal.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.Boolean => s => bool.TryParse(s, out var v) ? (T)(object)v : default!,
            TypeCode.String => s => (T)(object)s,
            _ => null!
        };

        if (converter != null) {
            RegisterConverter(converter);
        }
    }

    /// <summary>Makes a value of the numbers an Fx returned as an array; false when their count does not fit.</summary>
    internal delegate bool ArrayReader(ReadOnlySpan<float> numbers, out T value);

    private sealed class Converter(Func<string, T> convert, ArrayReader reader, int minimum, int full, bool pure, int epoch) {
        public readonly Func<string, T> Convert = convert;
        public readonly ArrayReader Reader = reader;
        /// <summary>How many numbers <see cref="Reader"/> takes at least, and at most.</summary>
        public readonly int Minimum = minimum, Full = full;
        /// <summary>Whether a text always converts to the same value.</summary>
        public readonly bool Pure = pure;
        public readonly int Epoch = epoch;
    }

    private static Converter registered;

    public static void RegisterConverter(Func<string, T> converter) => Register(converter, pure: false);

    internal static void RegisterConverter(Func<string, T> converter, ArrayReader reader, int minimum, int full) =>
        Register(converter, pure: false, reader, minimum, full);

    private static void Register(Func<string, T> converter, bool pure, ArrayReader reader = null, int minimum = 0, int full = 0) {
        registered = new Converter(converter, reader, minimum, full, pure, converterEpoch);
        Converters[typeof(T)] = s => converter(s)!;
    }

    private enum Family { Registered, Number, Text }

    private static readonly Family ValueFamily = typeof(T) == typeof(string) ? Family.Text
        : !typeof(T).IsEnum && Type.GetTypeCode(typeof(T)) is TypeCode.Boolean or >= TypeCode.SByte and <= TypeCode.Decimal
            ? Family.Number : Family.Registered;

    // What Convert.ChangeType(JsBatch.Narrow(value)) returns, without the boxes.
    private static readonly Func<double, T> FromNumber = (Func<double, T>)(object)(
        typeof(T) == typeof(float) ? (object)(Func<double, float>)(value => value == 0 ? 0f : (float)value)
        : typeof(T) == typeof(double) ? (object)(Func<double, double>)(value => value == 0 ? 0d : value)
        : typeof(T) == typeof(int) ? (object)(Func<double, int>)Convert.ToInt32
        : typeof(T) == typeof(bool) ? (object)(Func<double, bool>)(value => value != 0)
        : (Func<double, T>)(value => (T)Convert.ChangeType(JsBatch.Narrow(value), typeof(T), CultureInfo.InvariantCulture)));

    public static void RegisterRawReader(Func<JToken, T> reader) {
        RawReaders[typeof(T)] = t => reader(t)!;
    }

    public static void RegisterRawWriter(Func<T, JToken> writer) {
        RawWriters[typeof(T)] = o => writer((T)o);
    }

    private T staticValue = default!;

    /// <summary>What has to be worked out only once per text.</summary>
    private sealed class Prepared(string source) {
        public readonly string Source = source;
        /// <summary>Without invisible characters.</summary>
        public readonly string Code = SanitizeJsExpression(source);
        /// <summary>What V8 runs.</summary>
        public string Script => field ??= WrapJsBlock(Code);
        /// <summary>Null when only V8 can run the text.</summary>
        public TagExpression Native;
        public bool HasConstant;
        public T Constant;
        public float[] ConstantArray;
        /// <summary>The numbers written in the text, for when no engine runs it; null when it has none that fit.</summary>
        public float[] TextNumbers;
        /// <summary>Of the constant or of <see cref="TextNumbers"/>. Registering again always makes another one.</summary>
        public Converter Converter;
    }

    private Prepared prepared;

    private Tag.Core.LocalTagScope localTagScope;

    /// <summary>Tags registered by this value's Fx code (<c>RegisterTag</c>); null when none.</summary>
    public Tag.Core.LocalTagSet LocalTags => UseFx ? localTagScope?.Tags : null;

    private static Prepared Prepare(string source) {
        var result = new Prepared(source);
        if (!string.IsNullOrEmpty(result.Code)) {
            var native = TagExpression.Create(result.Code, OvExpr.Statements);
            // Arrays make vectors and colors, single values everything else.
            result.Native = native == null || (ValueFamily == Family.Registered ? native.ReturnsArray : native.ReturnsScalar) ? native : null;
        }
        return result;
    }

    public T Value {
        get => Evaluate();
        set => staticValue = value;
    }

    public T StaticValue {
        get => staticValue;
        set => staticValue = value;
    }

    // The template engine compiles its text, which most Fx never need: they run as code.
    // It exists from the first time something asks for it; until then only the text does.
    private TextEngineCore engine;
    private string expression;

    private string Source => engine != null ? engine.Text : expression;

    public TextEngineCore Engine {
        get => engine ??= expression == null ? null : new TextEngineCore { Text = expression };
        set {
            engine = value;
            expression = null;
            BumpFxVersion();
        }
    }

    public bool UseFx {
        get;
        set {
            field = value;
            BumpFxVersion();
        }
    }

    public bool HasFx => UseFx && Source != null;

    public string Expression {
        get => Source ?? string.Empty;
        set {
            value ??= string.Empty;
            if (engine != null) {
                engine.Text = value;
            } else if (expression != value) {
                bool added = expression == null;
                expression = value;
                if (added) {
                    BumpFxVersion();
                }
            }
        }
    }

    #region IFxValue
    Type IFxValue.ValueType => typeof(T);

    string IFxValue.Expression {
        get => Expression;
        set => Expression = value;
    }

    object IFxValue.EvaluateObject() => Evaluate()!;

    IFxValue IFxValue.CopyFx() => Copy();

    JToken IFxValue.SerializeFx() => Serialize();

    void IFxValue.DeserializeFx(JToken token) => Deserialize(token);
    #endregion

    #region Mode helpers
    public void SetStatic(T value) {
        staticValue = value;
        UseFx = false;
    }

    public void SetExpression(string expression) {
        Expression = expression ?? string.Empty;
        UseFx = true;
    }

    public void DisableFx() => UseFx = false;

    public void EnsureEngine() => Expression = Expression;
    #endregion

    #region Constructors
    public FxValue() { }

    public FxValue(T value, TextEngineCore engine = null, bool useFx = false) {
        staticValue = value;
        Engine = engine;
        UseFx = useFx;
    }

    public FxValue(string expression) {
        UseFx = true;
        Expression = expression;
    }

    public FxValue(string expression, TextEngineCore engine, bool useFx = true) {
        Engine = engine;
        Expression = expression;
        UseFx = useFx;
    }
    #endregion

    public T Evaluate() {
        if (!UseFx) {
            return staticValue;
        }

        string source = Source;
        if (string.IsNullOrEmpty(source)) {
            return staticValue;
        }

        // The setter keeps the instance while the text is the same.
        var fx = prepared;
        if (fx == null || !ReferenceEquals(fx.Source, source)) {
            prepared = fx = Prepare(source);
        }
        return ValueFamily switch {
            Family.Number => EvaluateNumber(fx),
            Family.Text => (T)(object)EvaluateText(fx),
            _ => EvaluateRegistered(fx),
        };
    }

    private T EvaluateNumber(Prepared fx) {
        if (fx.HasConstant) {
            return fx.Constant;
        }
        if (string.IsNullOrEmpty(fx.Code)) {
            return staticValue;
        }
        try {
            if (fx.Native != null && fx.Native.TryEvaluate(out var value)) {
                switch (value.Kind) {
                    case OvKind.Number or OvKind.Boolean:
                        T number = FromNumber(value.Number);
                        if (fx.Native.IsConstant) {
                            fx.Constant = number;
                            fx.HasConstant = true;
                        }
                        return number;
                    case OvKind.Text:
                        return (T)Convert.ChangeType(value.Text, typeof(T), CultureInfo.InvariantCulture);
                }
            } else if (TryEvaluateSanitizedJs(fx.Script, out var result)) {
                return (T)Convert.ChangeType(result, typeof(T), CultureInfo.InvariantCulture);
            }
        } catch {
        }
        return FxNumeric.TryEvaluate(fx.Code, typeof(T), out var plain) ? (T)plain : staticValue;
    }

    // The last text and, when it was made of a number, that number's bits.
    private string lastText;
    private long lastNumber;
    private bool lastWasNumber;

    private string EvaluateText(Prepared fx) {
        try {
            string text = null;
            if (fx.Native != null && fx.Native.TryEvaluate(out var value, lastText)) {
                text = value.Kind switch {
                    OvKind.Text => value.Text,
                    OvKind.Boolean => value.Number != 0 ? bool.TrueString : bool.FalseString,
                    OvKind.Number => NumberText(value.Number),
                    _ => null,
                };
                lastText = text;
                if (value.Kind != OvKind.Number) {
                    lastWasNumber = false;
                }
                // Tags the previous text registered go away with it.
                if (localTagScope?.Tags != null) {
                    localTagScope.Begin();
                    localTagScope.End(true);
                }
            } else {
                var scope = localTagScope ??= new Tag.Core.LocalTagScope();
                bool ok = false;
                object result = null;
                scope.Begin();
                try {
                    ok = TryEvaluateSanitizedJs(fx.Script, out result);
                } finally {
                    scope.End(ok);
                }
                if (ok) {
                    text = Convert.ToString(result, CultureInfo.InvariantCulture);
                }
            }
            if (!string.IsNullOrEmpty(text)) {
                return text;
            }
        } catch {
        }
        return Engine.Get() ?? fx.Source;
    }

    private string NumberText(double value) {
        long bits = BitConverter.DoubleToInt64Bits(value);
        if (!lastWasNumber || bits != lastNumber) {
            lastText = Convert.ToString(JsBatch.Narrow(value), CultureInfo.InvariantCulture);
            lastNumber = bits;
            lastWasNumber = true;
        }
        return lastText;
    }

    private T EvaluateRegistered(Prepared fx) {
        var converter = registered;
        if (converter == null || converter.Epoch != converterEpoch && !converter.Pure) {
            throw new InvalidOperationException(
                $"Type '{typeof(T).FullName}' requires a custom converter to be registered via FxValue<{typeof(T).Name}>.RegisterConverter().");
        }
        if (fx.HasConstant && ReferenceEquals(fx.Converter, converter)) {
            return fx.Constant;
        }
        if (string.IsNullOrEmpty(fx.Code)) {
            return staticValue;
        }
        try {
            if (converter.Reader != null) {
                return TryReadArray(fx, converter, out T value) ? value ?? staticValue : staticValue;
            }
            T converted = converter.Convert(fx.Code);
            if (converter.Pure) {
                fx.Constant = converted;
                fx.Converter = converter;
                fx.HasConstant = true;
            }
            return converted ?? staticValue;
        } catch {
            return staticValue;
        }
    }

    // The native engine, then V8, then the numbers as they are written.
    [System.Runtime.CompilerServices.SkipLocalsInit]
    private static bool TryReadArray(Prepared fx, Converter converter, out T value) {
        if (fx.ConstantArray != null) {
            return converter.Reader(fx.ConstantArray, out value);
        }
        Span<float> numbers = stackalloc float[FxConverters.MaxComponents];
        int count = fx.Native?.EvaluateArray(numbers) ?? 0;
        if (count is > 0 and <= FxConverters.MaxComponents) {
            if (fx.Native.IsConstant) {
                fx.ConstantArray = numbers[..count].ToArray();
            }
            if (converter.Reader(numbers[..count], out value)) {
                return true;
            }
        }
        if (FxConverters.TryRunArray(fx.Script, numbers, out count) && converter.Reader(numbers[..count], out value)) {
            return true;
        }
        // Depends on nothing but the text, so it is read once, also when it fails.
        if (!ReferenceEquals(fx.Converter, converter)) {
            fx.TextNumbers = FxConverters.TryReadNumbers(fx.Code, converter.Minimum, converter.Full, numbers, out count)
                ? numbers[..count].ToArray() : null;
            fx.Converter = converter;
        }
        value = default;
        return fx.TextNumbers != null && converter.Reader(fx.TextNumbers, out value);
    }

    // Safe serializer for primitive types, enums, collections, and custom objects.
    // Bypasses reflection-emit JsonSerializer for basic types to avoid Mono/IL2CPP issues.
    private static JToken SafeFromObject(object value) {
        if (value == null) return JValue.CreateNull();
        switch (value) {
            case bool b: return new JValue(b);
            case string s: return new JValue(s);
            case int i: return new JValue(i);
            case float f: return new JValue(f);
            case double d: return new JValue(d);
            case long l: return new JValue(l);
            case short sh: return new JValue(sh);
            case byte by: return new JValue(by);
            case decimal dec: return new JValue(dec);
            case System.Collections.IEnumerable enumerable when value is not string:
                var arr = new JArray();
                foreach (var item in enumerable) {
                    arr.Add(SafeFromObject(item));
                }
                return arr;
            default:
                if (value.GetType().IsEnum) {
                    return new JValue(value.ToString());
                }
                try {
                    return JToken.FromObject(value);
                } catch (Exception ex) {
                    MainCore.Log?.Err($"[FxValue] SafeFromObject fallback failed for {value.GetType()}: {ex}");
                    return JValue.CreateNull();
                }
        }
    }

    public FxValue<T> Copy() {
        var copy = new FxValue<T>(staticValue, null, UseFx);
        if (Source is { } source) {
            copy.Expression = source;
        }
        return copy;
    }

    public JToken Serialize() {
        if (!UseFx) {
            if (staticValue == null) return JValue.CreateNull();
            if (typeof(T).IsEnum) return new JValue(staticValue.ToString());
            try {
                if (RawWriters.TryGetValue(typeof(T), out var writer)) {
                    return writer(staticValue);
                }
                if (staticValue is ISettingsFile file) {
                    return file.Serialize();
                }
            } catch (Exception ex) {
                MainCore.Log?.Err($"[FxValue] RawWriter failed for {typeof(T)}: {ex}");
                return JValue.CreateNull();
            }
            return SafeFromObject(staticValue);
        }

        var obj = new JObject {
            [FxKey] = Expression
        };
        try {
            if (RawWriters.TryGetValue(typeof(T), out var writer)) {
                obj["Value"] = writer(staticValue);
            } else if (staticValue is ISettingsFile file) {
                obj["Value"] = file.Serialize();
            } else {
                obj["Value"] = SafeFromObject(staticValue);
            }
        } catch {
        }
        return obj;
    }

    public void Deserialize(JToken token) {
        if (token == null || token.Type == JTokenType.Null) {
            UseFx = false;
            // Never overwrite existing fallback with default! when JSON token is null
            return;
        }

        if (token is JObject obj && obj.ContainsKey(FxKey)) {
            UseFx = true;

            var engineText = obj[FxKey]?.Value<string>() ?? string.Empty;
            Expression = engineText;
            if (obj.ContainsKey("Value")) {
                var valToken = obj["Value"];
                if (valToken == null || valToken.Type == JTokenType.Null) return;
                try {
                    if (RawReaders.TryGetValue(typeof(T), out var raw)) {
                        var r = raw(valToken);
                        if (r is T typed) {
                            staticValue = typed;
                        }
                    } else if (typeof(T) == typeof(bool)) {
                        staticValue = (T)(object)valToken.Value<bool>();
                    } else if (typeof(T) == typeof(string)) {
                        staticValue = (T)(object)(valToken.Value<string>() ?? string.Empty);
                    } else if (typeof(T) == typeof(float)) {
                        staticValue = (T)(object)valToken.Value<float>();
                    } else if (typeof(T) == typeof(double)) {
                        staticValue = (T)(object)valToken.Value<double>();
                    } else if (typeof(T) == typeof(int)) {
                        staticValue = (T)(object)valToken.Value<int>();
                    } else if (typeof(T) == typeof(long)) {
                        staticValue = (T)(object)valToken.Value<long>();
                    } else if (typeof(T).IsEnum) {
                        if (valToken.Type == JTokenType.String) {
                            try {
                                staticValue = (T)Enum.Parse(typeof(T), valToken.Value<string>(), true);
                            } catch { }
                        } else if (valToken.Type == JTokenType.Integer) {
                            staticValue = (T)Enum.ToObject(typeof(T), valToken.Value<int>());
                        }
                    } else if (typeof(T) == typeof(List<string>) && valToken is JArray jarr) {
                        var list = new List<string>();
                        foreach (var el in jarr) list.Add(el?.Value<string>() ?? string.Empty);
                        staticValue = (T)(object)list;
                    } else {
                        staticValue = valToken.ToObject<T>()!;
                    }
                } catch {
                }
            }
        } else {
            UseFx = false;
            try {
                if (RawReaders.TryGetValue(typeof(T), out var raw)) {
                    var r = raw(token);
                    if (r is T typed) {
                        staticValue = typed;
                        return;
                    }
                }
                if (typeof(T) == typeof(bool)) {
                    staticValue = (T)(object)token.Value<bool>();
                    return;
                }
                if (typeof(T) == typeof(string)) {
                    staticValue = (T)(object)(token.Value<string>() ?? string.Empty);
                    return;
                }
                if (typeof(T) == typeof(float)) {
                    staticValue = (T)(object)token.Value<float>();
                    return;
                }
                if (typeof(T) == typeof(double)) {
                    staticValue = (T)(object)token.Value<double>();
                    return;
                }
                if (typeof(T) == typeof(int)) {
                    staticValue = (T)(object)token.Value<int>();
                    return;
                }
                if (typeof(T) == typeof(long)) {
                    staticValue = (T)(object)token.Value<long>();
                    return;
                }
                if (typeof(T).IsEnum) {
                    if (token.Type == JTokenType.String) {
                        try {
                            staticValue = (T)Enum.Parse(typeof(T), token.Value<string>(), true);
                            return;
                        } catch { }
                    } else if (token.Type == JTokenType.Integer) {
                        staticValue = (T)Enum.ToObject(typeof(T), token.Value<int>());
                        return;
                    }
                }
                if (typeof(T) == typeof(List<string>) && token is JArray jarr) {
                    var list = new List<string>();
                    foreach (var el in jarr) list.Add(el?.Value<string>() ?? string.Empty);
                    staticValue = (T)(object)list;
                    return;
                }
                staticValue = token.ToObject<T>()!;
            } catch {
                // Keep existing staticValue on error
            }
        }
    }

    public void Dispose() {
        engine?.Dispose();
        Engine = null;
    }

    #region Operators
    public static implicit operator FxValue<T>(T value) => new(value);

    public static implicit operator T(FxValue<T> fx) => fx == null ? default! : fx.Value;
    #endregion

    public override string ToString() {
        if (HasFx) {
            return Engine.Get() ?? staticValue?.ToString() ?? string.Empty;
        }

        return staticValue?.ToString() ?? string.Empty;
    }

    #region Factory Methods
    public static FxValue<T> FromValue(T value) => new(value);

    public static FxValue<T> FromExpression(string expression) => new(expression);

    public static FxValue<T> Create(T value, TextEngineCore engine, bool useFx = true)
        => new(value, engine, useFx);

    public static FxValue<T> Create(string expression, TextEngineCore engine, bool useFx = true)
        => new(expression, engine, useFx);
    #endregion
}

public static class FxUtil {
    // The Unity types of IL2CPP may lack a generic equality, so the default comparer would box
    // both values on every call. Overloads win over the generic one.
    public static bool Changed(ref Vector2 cache, Vector2 current) {
        if (cache.x.Equals(current.x) && cache.y.Equals(current.y)) {
            return false;
        }

        cache = current;
        return true;
    }

    public static bool Changed(ref Vector3 cache, Vector3 current) {
        if (cache.x.Equals(current.x) && cache.y.Equals(current.y) && cache.z.Equals(current.z)) {
            return false;
        }

        cache = current;
        return true;
    }

    public static bool Changed(ref Vector4 cache, Vector4 current) {
        if (cache.x.Equals(current.x) && cache.y.Equals(current.y) && cache.z.Equals(current.z) && cache.w.Equals(current.w)) {
            return false;
        }

        cache = current;
        return true;
    }

    public static bool Changed(ref Color cache, Color current) {
        if (cache.r.Equals(current.r) && cache.g.Equals(current.g) && cache.b.Equals(current.b) && cache.a.Equals(current.a)) {
            return false;
        }

        cache = current;
        return true;
    }

    public static bool Changed(ref Rect cache, Rect current) {
        if (cache.x.Equals(current.x) && cache.y.Equals(current.y)
            && cache.width.Equals(current.width) && cache.height.Equals(current.height)) {
            return false;
        }

        cache = current;
        return true;
    }

    public static bool Changed(ref Quaternion cache, Quaternion current) {
        if (cache.x.Equals(current.x) && cache.y.Equals(current.y) && cache.z.Equals(current.z) && cache.w.Equals(current.w)) {
            return false;
        }

        cache = current;
        return true;
    }

    // Delegate-free variant of ApplyIfChanged for per-frame paths: callers
    // write `if(Changed(ref cache, value)) target = cache;` so no closure is
    // allocated each tick.
    public static bool Changed<T>(ref T cache, T current) {
        if (EqualityComparer<T>.Default.Equals(cache, current)) {
            return false;
        }

        cache = current;
        return true;
    }

    public static bool ApplyIfChanged<T>(ref T cache, T current, Action<T> apply) {
        if (EqualityComparer<T>.Default.Equals(cache, current)) {
            return false;
        }

        cache = current;
        apply(current);
        return true;
    }

    public static bool HasFx(IFxValue fx) => fx != null && fx.HasFx;

    public static bool HasAnyFx(IEnumerable<IFxValue> values) {
        if (values == null) {
            return false;
        }

        foreach (var v in values) {
            if (v != null && v.HasFx) {
                return true;
            }
        }

        return false;
    }
}
