using O5Script.Common;
using Overlayer.Tag.Core;
using System.Globalization;

namespace Overlayer.O5S;

internal enum O5ReadResult { Ok, Recursion, Failed }

/// <summary>Reads one <c>#HostTag</c> of a script as the type the script was compiled with.</summary>
internal sealed class O5HostBinding {
    // LazyPatchController forgets a tag after 10 s and itself ignores repeats within 1 s.
    private const int TouchIntervalMilliseconds = 500;

    private readonly O5StaticType declared;
    private readonly O5ScriptTag script;
    private readonly TagCore other;
    private readonly bool touch;
    private bool touched;
    private int touchedAt;

    // How `other` is read without boxing. All null: through Invoke.
    private readonly Func<double> number;
    private readonly Func<bool> flag;
    private readonly Func<string> text;
    private readonly Func<long> enumValue;
    private Tuple<long, string> enumName;

    public string Name { get; }
    public TagCore Tag { get; }

    public O5HostBinding(string name, O5StaticType declared, TagCore tag) {
        Name = name;
        this.declared = declared;
        Tag = tag;
        if (!IsUsable(tag)) {
            return;
        }
        // Script and JS tags touch what they read themselves.
        touch = tag.Member != null;
        if (tag.IsO5Script && !tag.IsStandIn && tag.Script is O5ScriptTag source) {
            script = source;
            return;
        }
        other = tag;
        Type type = tag.ReturnType;
        if (declared == O5StaticType.Num) {
            if (type == typeof(bool)) {
                flag = tag.CreateReader<bool>();
            } else if (TypeOf(tag) == O5StaticType.Num) {
                number = tag.CreateReader<double>();
            }
        } else if (declared == O5StaticType.Str) {
            if (type == typeof(string)) {
                text = tag.CreateReader<string>();
            } else if (type.IsEnum) {
                enumValue = tag.CreateReader<long>();
            }
        }
    }

    public static bool IsUsable(TagCore tag) => tag != null && tag.RequiredParameterCount == 0;

    public static O5StaticType TypeOf(TagCore tag) {
        if (!IsUsable(tag)) {
            return O5StaticType.Dynamic;
        }
        Type type = tag.ReturnType;
        if (type == typeof(string) || type.IsEnum) {
            return O5StaticType.Str;
        }
        return type == typeof(bool) || type == typeof(decimal) || ExprCore.IsNumeric(type) ? O5StaticType.Num : O5StaticType.Dynamic;
    }

    public O5ReadResult Read(O5ScriptEnvironment env, out O5Value value) {
        if (touch) {
            int now = Environment.TickCount;
            if (!touched || unchecked(now - touchedAt) is < 0 or >= TouchIntervalMilliseconds) {
                touched = true;
                touchedAt = now;
                env.Touch(Name);
            }
        }
        if (script != null) {
            var result = script.Read(out double n, out string str);
            value = result != O5ReadResult.Ok ? default : str != null ? Coerce(str) : Coerce(n);
            return result;
        }
        value = number != null ? new O5Value(number())
            : flag != null ? new O5Value(flag() ? 1.0 : 0.0)
            : text != null ? new O5Value(text() ?? string.Empty)
            : enumValue != null ? new O5Value(EnumName(enumValue()))
            : Coerce(other?.Invoke());
        return O5ReadResult.Ok;
    }

    private string EnumName(long value) {
        var last = enumName;
        if (last == null || last.Item1 != value) {
            enumName = last = Tuple.Create(value, Enum.ToObject(other.ReturnType, value).ToString());
        }
        return last.Item2;
    }

    private O5Value Coerce(double value) => declared == O5StaticType.Str
        ? new O5Value(value.ToString(CultureInfo.InvariantCulture))
        : new O5Value(value);

    private O5Value Coerce(object value) {
        if (value is null or Microsoft.ClearScript.Undefined) {
            return declared == O5StaticType.Str ? new O5Value(string.Empty) : O5Value.Zero;
        }
        if (value is bool flag) {
            return Coerce(flag ? 1.0 : 0.0);
        }
        if (value is decimal || ExprCore.IsNumeric(value.GetType())) {
            return Coerce(Convert.ToDouble(value, CultureInfo.InvariantCulture));
        }
        string text = value.ToString() ?? string.Empty;
        if (declared != O5StaticType.Num) {
            return new O5Value(text);
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? new O5Value(parsed) : O5Value.Zero;
    }
}
