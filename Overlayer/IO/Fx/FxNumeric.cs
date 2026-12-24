using System.Globalization;

namespace Overlayer.IO.Fx;

/// <summary>Reads a plain number, for when neither engine could run the text.</summary>
internal static class FxNumeric {
    public static bool TryEvaluate(string rendered, Type targetType, out object value) {
        value = null;
        if (string.IsNullOrEmpty(rendered)
            || !double.TryParse(rendered, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            || double.IsNaN(number) || double.IsInfinity(number)) {
            return false;
        }
        try {
            value = Convert.ChangeType(number, targetType, CultureInfo.InvariantCulture);
            return true;
        } catch {
            return false;
        }
    }
}
