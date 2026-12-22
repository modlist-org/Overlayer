using System.Globalization;

namespace Overlayer.Tag.Core;

/// <summary>Evaluates a tag defined in an .o5s script. Keeps the O5Script library out of the tag core.</summary>
public abstract class O5ScriptTagSource {
    /// <summary><see cref="double"/>, <see cref="string"/>, or <see cref="object"/> when it varies per run.</summary>
    public abstract Type ReturnType { get; }

    /// <summary>False when the script failed. A null <paramref name="text"/> means the result is <paramref name="number"/>.</summary>
    public abstract bool TryEvaluate(out double number, out string text);

    public bool TryGetNumber(out double number) => TryEvaluate(out number, out string text) && text == null;

    public string GetText() => TryEvaluate(out double number, out string text)
        ? text ?? number.ToString(CultureInfo.InvariantCulture)
        : string.Empty;

    /// <summary>A boxed double, a string, or null when the script failed.</summary>
    public object GetValue() => TryEvaluate(out double number, out string text) ? text ?? (object)number : null;
}
