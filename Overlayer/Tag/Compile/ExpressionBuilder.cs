using Microsoft.ClearScript;
using Overlayer.Tag.Core;
using Overlayer.Tag.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;

namespace Overlayer.Tag.Compile;

public static class ExpressionBuilder {
    // Bound argument values as passed to the tag; JS batching reuses the same constants.
    internal static object[] ArgumentValues(TagCore tag, ResolvedSignature sig) =>
        [.. BuildValues(tag, sig).Cast<ConstantExpression>().Select(value => value.Value)];

    // A stand-in tag: call its made-up values with the bound arguments, typed like the real tag.
    private static Expression StandInCall(TagCore tag, Expression[] values) {
        object[] normalized = tag.NormalizeForInvoke([.. values.Cast<ConstantExpression>().Select(value => value.Value)]);
        var invoke = typeof(TagCore).GetMethod(nameof(TagCore.InvokeNormalized), BindingFlags.Instance | BindingFlags.NonPublic)!;
        return Expression.Convert(
            Expression.Call(Expression.Constant(tag), invoke, Expression.Constant(normalized, typeof(object[]))),
            tag.ReturnType);
    }

    public static Expression Build(TagCore tag, ResolvedSignature sig, List<CompileDiagnostic> diag) =>
        BuildBody(tag, sig, BuildValues(tag, sig));

    private static Expression[] BuildValues(TagCore tag, ResolvedSignature sig) {
        var parameters = tag.Parameters;
        var values = new Expression[parameters.Length];

        for (int i = 0; i < parameters.Length; i++) {
            Expression value;

            if (i < sig.Args.Length) {
                value = Expression.Constant(
                    ArgConverter.Convert(sig.Args[i], parameters[i].ParameterType),
                    typeof(object)
                );
            } else {
                object defaultValue = null;
                try {
                    defaultValue = parameters[i].DefaultValue;
                } catch { }
                if (defaultValue == null || defaultValue == DBNull.Value || defaultValue is Missing) {
                    Type paramType = parameters[i].ParameterType;
                    object fallback = paramType.IsValueType ? Activator.CreateInstance(paramType) : null;
                    value = Expression.Constant(fallback, typeof(object));
                } else {
                    value = Expression.Constant(defaultValue, typeof(object));
                }
            }

            values[i] = value;
        }
        return values;
    }

    private static Expression BuildBody(TagCore tag, ResolvedSignature sig, Expression[] values) {
        if (tag.IsO5Script && !tag.IsStandIn) {
            return ScriptCall(tag, sig);
        }
        Expression call = tag.IsStandIn ? StandInCall(tag, values) : tag.MemberType switch {
            TagMemberType.Method => Expression.Call(
                (MethodInfo)tag.Member,
                BuildCallArgs(tag.Parameters, values)
            ),

            TagMemberType.Property => Expression.Property(null, (PropertyInfo)tag.Member),

            TagMemberType.Field => Expression.Field(null, (FieldInfo)tag.Member),

            TagMemberType.JS => Expression.Call(
                Expression.Property(Expression.Constant(tag), nameof(TagCore.JSFunction)),
                typeof(ScriptObject).GetMethod(nameof(ScriptObject.Invoke), [typeof(bool), typeof(object[])])!,
                Expression.Constant(false),
                // Bound arguments are immutable constants; no per-frame array.
                Expression.Constant(values.Cast<ConstantExpression>().Select(value => value.Value).ToArray(), typeof(object[]))
            ),

            _ => throw new NotSupportedException($"Unsupported member type: {tag.MemberType}")
        };

        Expression result;

        if (tag.IsJS) {
            if (sig.HasFormat) {
                result = Expression.Call(
                    typeof(JsResultFormatter),
                    nameof(JsResultFormatter.ToFormattedString),
                    Type.EmptyTypes,
                    call,
                    Expression.Constant(sig.Format)
                );
            } else {
                result = Expression.Call(
                    typeof(JsResultFormatter),
                    nameof(JsResultFormatter.ToDisplayString),
                    Type.EmptyTypes,
                    call
                );
            }
        } else if (tag.ReturnType == typeof(string)) {
            result = Expression.Coalesce(call, Expression.Constant(""));
        } else if (MemoKeyType(tag.ReturnType) != null) {
            var value = Expression.Variable(tag.ReturnType, "value");
            result = Expression.Block([value], Expression.Assign(value, call), Memoized(tag.ReturnType, value, sig));
        } else {
            result = FormatValue(tag.ReturnType, call, sig);
        }

        return result;
    }

    // Formats `value` only when it differs from the last one.
    private static Expression Memoized(Type type, Expression value, ResolvedSignature sig) {
        Type keyType = MemoKeyType(type);
        var key = Expression.Variable(keyType, "key");
        var memoType = typeof(StringMemo<>).MakeGenericType(keyType);
        var memo = Expression.Constant(Activator.CreateInstance(memoType));
        return Expression.Block(
            [key],
            Expression.Assign(key, keyType == type
                ? value
                : type.IsEnum ? Expression.Convert(value, keyType)
                : Expression.Call(
                    typeof(BitConverter),
                    nameof(BitConverter.DoubleToInt64Bits),
                    Type.EmptyTypes,
                    Expression.Convert(value, typeof(double))
                )),
            Expression.Condition(
                Expression.Call(memo, memoType.GetMethod(nameof(StringMemo<>.Matches))!, key),
                Expression.Field(memo, memoType.GetField(nameof(StringMemo<>.Text))!),
                Expression.Call(memo, memoType.GetMethod(nameof(StringMemo<>.Store))!, key,
                    FormatValue(type, value, sig, Expression.Field(memo, memoType.GetField(nameof(StringMemo<>.Text))!)))
            )
        );
    }

    // A failed script renders as empty text, which a plain double could not express.
    private static Expression ScriptCall(TagCore tag, ResolvedSignature sig) {
        var script = Expression.Constant(tag.Script, typeof(O5ScriptTagSource));
        if (tag.ReturnType == typeof(string)) {
            return Expression.Call(script, nameof(O5ScriptTagSource.GetText), Type.EmptyTypes);
        }
        if (tag.ReturnType != typeof(double)) {
            var result = new ScriptValueText(tag.Script, sig.HasFormat ? sig.Format : null);
            return Expression.Call(Expression.Constant(result), nameof(ScriptValueText.Get), Type.EmptyTypes);
        }
        var value = Expression.Variable(typeof(double), "value");
        return Expression.Block(
            [value],
            Expression.Condition(
                Expression.Call(script, typeof(O5ScriptTagSource).GetMethod(nameof(O5ScriptTagSource.TryGetNumber))!, value),
                Memoized(typeof(double), value, sig),
                Expression.Constant(string.Empty)
            )
        );
    }

    private static Expression FormatValue(Type type, Expression value, ResolvedSignature sig, Expression previous = null) {
        if (sig.HasFormat && IsNumeric(type) && Overlayer.Native.O5Fmt.IsSupported) {
            var toDouble = Expression.Convert(value, typeof(double));
            return Expression.Call(
                typeof(Overlayer.Native.O5Fmt),
                nameof(Overlayer.Native.O5Fmt.FormatString),
                Type.EmptyTypes,
                toDouble,
                Expression.Constant(sig.Format),
                previous ?? Expression.Constant(null, typeof(string))
            );
        }

        if (sig.HasFormat && typeof(IFormattable).IsAssignableFrom(type)) {
            var direct = type.GetMethod(
                nameof(IFormattable.ToString),
                [typeof(string), typeof(IFormatProvider)]
            );

            return Expression.Call(
                direct != null ? value : Expression.Convert(value, typeof(IFormattable)),
                direct ?? typeof(IFormattable).GetMethod(
                    nameof(IFormattable.ToString),
                    [typeof(string), typeof(IFormatProvider)]
                ),
                Expression.Constant(sig.Format),
                Expression.Constant(null, typeof(IFormatProvider))
            );
        }

        var m = type.GetMethod(
            nameof(ToString),
            Type.EmptyTypes
        );

        return m != null ? Expression.Call(value, m) : Expression.Call(
            value,
            typeof(object).GetMethod(nameof(ToString))!
        );
    }

    private static bool IsNumeric(Type type) =>
        type == typeof(double) || type == typeof(float) ||
        type == typeof(int) || type == typeof(long) ||
        type == typeof(uint) || type == typeof(ulong) ||
        type == typeof(short) || type == typeof(ushort) ||
        type == typeof(byte) || type == typeof(sbyte);

    private static Type MemoKeyType(Type type) {
        if (type == typeof(double) || type == typeof(float) || type.IsEnum) {
            return typeof(long);
        }
        return type == typeof(int) || type == typeof(long) || type == typeof(uint)
            || type == typeof(ulong) || type == typeof(short) || type == typeof(ushort)
            || type == typeof(byte) || type == typeof(sbyte)
            ? type
            : null;
    }

    private static Expression[] BuildCallArgs(
    ParameterInfo[] parameters,
    Expression[] values) {
        var list = new Expression[parameters.Length];

        for (int i = 0; i < parameters.Length; i++) {
            list[i] = Expression.Convert(
                values[i],
                parameters[i].ParameterType
            );
        }

        return list;
    }
}

/// <summary>Text of a script tag that returns a number or a text; only a changed number is formatted.</summary>
public sealed class ScriptValueText(O5ScriptTagSource script, string format) {
    private readonly StringMemo<long> memo = new();

    public string Get() {
        if (!script.TryEvaluate(out double number, out string text)) {
            return string.Empty;
        }
        if (text != null) {
            return text;
        }
        long key = BitConverter.DoubleToInt64Bits(number);
        return memo.Matches(key) ? memo.Text : memo.Store(key, format == null
            ? JsResultFormatter.ToDisplayString(number)
            : JsResultFormatter.ToFormattedString(number, format));
    }
}

public sealed class StringMemo<TKey> where TKey : struct, IEquatable<TKey> {
    private bool has;
    private TKey key;
    public string Text;

    public bool Matches(TKey value) => has && key.Equals(value);

    public string Store(TKey value, string text) {
        Text = text;
        key = value;
        has = true;
        return text;
    }
}
