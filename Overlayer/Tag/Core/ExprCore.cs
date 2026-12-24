using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Overlayer.Native;
using Overlayer.Tag.Compile;
using Overlayer.Tag.Diagnostics;
using Overlayer.Tag.Runtime;
using Overlayer.TextEngine.Parse;

namespace Overlayer.Tag.Core;

/// <summary>
/// Compiles the expressions inside <c>{…}</c>: natively where <see cref="TagExpression"/> can, otherwise in V8.
/// </summary>
public static class ExprCore {
    public delegate bool TagLookupDelegate(string name, out TagCore tag);
    public static TagLookupDelegate TagLookupProvider { get; set; }

    public static CompiledPlaceholder CompilePlaceholder(ParsedTag parsed) {
        var diags = new List<CompileDiagnostic>();
        var ctx = new DiagnosticContext(parsed.Expression, parsed.Index, parsed.Length);
        var func = Compile(parsed.Expression, parsed.Format, parsed, ctx, diags);
        return new CompiledPlaceholder(func, [.. diags]);
    }

    public static Func<string> Compile(
        string rawCode,
        string format = null,
        ParsedTag parsed = default,
        DiagnosticContext ctx = default,
        List<CompileDiagnostic> diags = null
    ) {
        string trimmed = rawCode?.Trim() ?? string.Empty;

        // Legacy JSExpr migration warning
        bool isLegacyJs = !string.IsNullOrEmpty(parsed.Expression) &&
            (parsed.Expression.Equals("JSExpr", StringComparison.OrdinalIgnoreCase) ||
             parsed.Expression.StartsWith("JSExpr(", StringComparison.OrdinalIgnoreCase));
        if (isLegacyJs) {
            diags?.Add(new CompileDiagnostic(
                DiagnosticId.LegacyJsExprDeprecated,
                CompileSeverity.Warning,
                ctx,
                []
            ));
            if (!string.IsNullOrEmpty(format)) {
                trimmed = format.Trim();
                format = null;
            } else if (parsed.Expression.StartsWith("JSExpr(", StringComparison.OrdinalIgnoreCase) && parsed.Expression.EndsWith(")")) {
                trimmed = parsed.Expression[7..^1].Trim();
            }
        }

        if (string.IsNullOrEmpty(trimmed)) {
            if (diags != null) {
                diags.Add(new CompileDiagnostic(
                    DiagnosticId.AdvancedTagException,
                    CompileSeverity.Error,
                    ctx,
                    ["Missing expression"]
                ));
            }
            return () => parsed.Raw ?? string.Empty;
        }

        bool block = isLegacyJs || IsBlock(trimmed);
        // A block may declare an `e` of its own.
        string source = NormalizeBareMathForJs(trimmed, rewriteConstants: !block);
        var native = TagExpression.Create(source, OvExpr.BareValues | (block ? OvExpr.Statements : 0), ReadTag);
        var number = new NumberResult(format);
        if (native is { IsConstant: true } && native.TryEvaluate(out var constant)) {
            string text = Display(constant, number);
            return () => text;
        }

        string script = native == null ? NormalizeBareMathForJs(trimmed, rewriteConstants: false) : CallBareTags(source, native.Sites, TagLookupProvider);
        script = isLegacyJs ? "{\n" + script + "\n}" : WrapJsBlock(script);
        string lastText = null;
        // Warn once per failure streak, not every frame (logging uses reflection and disk).
        bool warned = false;

        return () => {
            try {
                if (native != null && native.TryEvaluate(out var value, lastText)) {
                    warned = false;
                    return value.Kind == OvKind.Text ? lastText = value.Text : Display(value, number);
                }

                if (TryEvalV8(script, out var result, out string err)) {
                    warned = false;
                    if (result is double d) return number.Format(d);
                    if (result is float f) return number.Format(f);
                    if (result is int i) return number.Format(i);
                    if (result is long l) return number.Format(l);
                    return result?.ToString() ?? string.Empty;
                }

                if (err != null && !warned) {
                    warned = true;
                    LogWarning($"[ExprCore] Runtime error, Tag '{parsed.Raw}': {err}");
                }

                return string.Empty;
            } catch {
                return parsed.Raw ?? string.Empty;
            }
        };
    }

    private static TagReader ReadTag(OvExpr.Site site) =>
        TagLookupProvider != null && TagLookupProvider(site.Name, out var tag) ? TagReader.Create(tag, site) : null;

    private static string Display(in ExpressionValue value, NumberResult number) => value.Kind switch {
        // V8 has no -0 to give: an integral result arrives as an int.
        OvKind.Number => number.Format(value.Number + 0.0),
        OvKind.Boolean => value.Number != 0 ? bool.TrueString : bool.FalseString,
        OvKind.Text => value.Text,
        _ => string.Empty,
    };

    // To V8 a tag's bare name is a function, which is true in every condition.
    internal static string CallBareTags(string source, OvExpr.Site[] sites, TagLookupDelegate lookup) {
        for (int i = sites.Length - 1; i >= 0; i--) {
            var site = sites[i];
            if (site.Bare && lookup != null && lookup(site.Name, out var tag) && tag.RequiredParameterCount == 0) {
                source = source.Insert(site.Position + site.Name.Length, "()");
            }
        }
        return source;
    }

    /// <summary>Formats a number, only when it differs from the last one.</summary>
    internal sealed class NumberResult(string format) {
        private readonly StringMemo<long> memo = new();
        private readonly NumberText text = string.IsNullOrEmpty(format) ? null : new NumberText(format);

        internal string Format(double value) {
            // Bit keys distinguish signed zero and do not repeatedly miss for NaN.
            long key = BitConverter.DoubleToInt64Bits(value);
            return memo.Matches(key) ? memo.Text : memo.Store(key, Convert(value));
        }

        private string Convert(double value) {
            if (double.IsNaN(value)) return "NaN";
            if (double.IsPositiveInfinity(value)) return "Infinity";
            if (double.IsNegativeInfinity(value)) return "-Infinity";
            return text == null ? value.ToString(CultureInfo.InvariantCulture) : text.Format(value, memo.Text);
        }
    }

    internal static bool IsNumeric(Type type) =>
        type == typeof(double) || type == typeof(float) ||
        type == typeof(int) || type == typeof(long) ||
        type == typeof(uint) || type == typeof(ulong) ||
        type == typeof(short) || type == typeof(ushort) ||
        type == typeof(byte) || type == typeof(sbyte);

    private static V8ExpressionDispatch.Evaluator v8Evaluator;

    private static bool TryEvalV8(string code, out object result, out string err) {
        result = null;
        err = null;
        try {
            var evaluate = v8Evaluator;
            if (evaluate == null) {
                evaluate = V8ExpressionDispatch.Create(typeof(ExprCore).Assembly.GetType("Overlayer.Core.MainCore"));
                if (evaluate != null) Interlocked.CompareExchange(ref v8Evaluator, evaluate, null);
            }
            if (evaluate == null) {
                err = "Engine null";
                return false;
            }

            return evaluate(code, out result);
        } catch (Exception ex) {
            err = ex.Message;
        }
        return false;
    }

    private static readonly Regex ReturnKeyword = new(@"\breturn\b", RegexOptions.Compiled);

    /// <summary>
    /// Rewrites bare math helper calls (e.g. round, clamp, lerp, sin) and optionally
    /// bare constants (pi, e) into standard JS Math.* / arithmetic expressions so
    /// V8 and the native engine both know them.
    /// </summary>
    internal static string NormalizeBareMathForJs(string expr, bool rewriteConstants) {
        if (string.IsNullOrEmpty(expr)) {
            return expr;
        }

        var sb = new System.Text.StringBuilder(expr.Length + 16);
        int i = 0;
        int len = expr.Length;

        while (i < len) {
            char c = expr[i];

            // Skip string literals verbatim (single, double, backtick) with backslash escapes
            if (c == '\'' || c == '"' || c == '`') {
                int end = ScanStringLiteral(expr, i);
                sb.Append(expr, i, end - i);
                i = end;
                continue;
            }

            // Skip line / block comments verbatim
            if (c == '/' && i + 1 < len) {
                if (expr[i + 1] == '/') {
                    int end = expr.IndexOf('\n', i + 2);
                    if (end < 0) end = len;
                    sb.Append(expr, i, end - i);
                    i = end;
                    continue;
                }
                if (expr[i + 1] == '*') {
                    int end = expr.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? len : end + 2;
                    sb.Append(expr, i, end - i);
                    i = end;
                    continue;
                }
            }

            if (IsIdentStart(c)) {
                int start = i;
                i++;
                while (i < len && IsIdentPart(expr[i])) {
                    i++;
                }
                string name = expr[start..i];
                string lower = name.ToLowerInvariant();

                bool precededByDotOrDigitOrDollar = start > 0 && (
                    expr[start - 1] == '.'
                    || expr[start - 1] == '$'
                    || char.IsDigit(expr[start - 1])
                    || PrevNonWsChar(expr, start - 1) == '.'
                );
                bool precededByDeclKeyword = IsDeclarationKeywordBefore(expr, start);

                if (precededByDotOrDigitOrDollar || precededByDeclKeyword) {
                    sb.Append(name);
                    continue;
                }

                int j = SkipWs(expr, i);
                if (j < len && expr[j] == '(' && IsSupportedBareMathFn(lower)) {
                    if (TryParseCallArgs(expr, j, out var rawArgs, out int afterParen)
                        && TryRewriteMathCall(lower, rawArgs, rewriteConstants, out string rewritten)) {
                        sb.Append(rewritten);
                        i = afterParen;
                        continue;
                    }
                    sb.Append(name);
                    continue;
                }

                if (rewriteConstants && (lower == "pi" || lower == "e")) {
                    // Do not rewrite object keys (`{ e: 1 }`), assignments (`e = 1`), or calls (`e()`).
                    bool blockedNext = j < len && (
                        expr[j] == ':'
                        || expr[j] == '('
                        || (expr[j] == '=' && (j + 1 >= len || expr[j + 1] != '='))
                    );
                    if (!blockedNext && !(TagLookupProvider != null && TagLookupProvider(name, out _))) {
                        sb.Append(lower == "pi" ? "Math.PI" : "Math.E");
                        continue;
                    }
                }

                sb.Append(name);
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static bool IsIdentStart(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';
    private static bool IsIdentPart(char c) => IsIdentStart(c) || char.IsDigit(c);

    private static int SkipWs(string s, int idx) {
        while (idx < s.Length && char.IsWhiteSpace(s[idx])) {
            idx++;
        }
        return idx;
    }

    private static char PrevNonWsChar(string s, int idx) {
        while (idx >= 0 && char.IsWhiteSpace(s[idx])) {
            idx--;
        }
        return idx >= 0 ? s[idx] : '\0';
    }

    private static bool IsDeclarationKeywordBefore(string s, int identStart) {
        int k = identStart - 1;
        while (k >= 0 && char.IsWhiteSpace(s[k])) {
            k--;
        }
        if (k < 0 || !IsIdentPart(s[k])) {
            return false;
        }
        int end = k + 1;
        while (k >= 0 && IsIdentPart(s[k])) {
            k--;
        }
        int start = k + 1;
        if (!IsIdentStart(s[start])) {
            return false;
        }
        string word = s[start..end];
        return word is "function" or "var" or "let" or "const" or "class";
    }

    private static int ScanStringLiteral(string s, int start) {
        char quote = s[start];
        int i = start + 1;
        while (i < s.Length) {
            char ch = s[i];
            if (ch == '\\') {
                i += 2;
                continue;
            }
            if (ch == quote) {
                return i + 1;
            }
            i++;
        }
        return s.Length;
    }

    private static bool TryParseCallArgs(string s, int openParenIdx, out List<string> args, out int afterCloseParen) {
        args = [];
        afterCloseParen = openParenIdx;
        int len = s.Length;
        int depth = 1;
        int i = openParenIdx + 1;
        int argStart = i;

        while (i < len && depth > 0) {
            char c = s[i];
            if (c == '\'' || c == '"' || c == '`') {
                i = ScanStringLiteral(s, i);
                continue;
            }
            if (c == '/' && i + 1 < len) {
                if (s[i + 1] == '/') {
                    int end = s.IndexOf('\n', i + 2);
                    i = end < 0 ? len : end + 1;
                    continue;
                }
                if (s[i + 1] == '*') {
                    int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? len : end + 2;
                    continue;
                }
            }
            if (c == '(' || c == '[' || c == '{') {
                depth++;
            } else if (c == ')' || c == ']' || c == '}') {
                depth--;
                if (depth == 0 && c == ')') {
                    string tail = s[argStart..i];
                    if (args.Count > 0 || !string.IsNullOrWhiteSpace(tail)) {
                        args.Add(tail);
                    }
                    afterCloseParen = i + 1;
                    return true;
                }
            } else if (c == ',' && depth == 1) {
                args.Add(s[argStart..i]);
                argStart = i + 1;
            }
            i++;
        }

        return false;
    }

    private static bool IsSupportedBareMathFn(string lower) => lower is
        "sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "atan2" or
        "sinh" or "cosh" or "tanh" or "asinh" or "acosh" or "atanh" or
        "sqrt" or "cbrt" or "exp" or "exp2" or "ln" or "log" or "log2" or "log10" or
        "abs" or "sign" or "floor" or "ceil" or "round" or "trunc" or
        "min" or "max" or "clamp" or "pow" or "mod" or "fmod" or "hypot" or
        "lerp" or "step" or "smoothstep" or "deg2rad" or "rad2deg";

    private static bool TryRewriteMathCall(string lower, List<string> rawArgs, bool rewriteConstants, out string result) {
        result = string.Empty;
        string[] a = new string[rawArgs.Count];
        for (int i = 0; i < rawArgs.Count; i++) {
            a[i] = NormalizeBareMathForJs(rawArgs[i].Trim(), rewriteConstants);
        }

        switch (lower) {
            case "round":
                if (a.Length == 1) {
                    result = $"Math.round({a[0]})";
                    return true;
                }
                if (a.Length == 2) {
                    result = $"(Math.round(({a[0]}) * Math.pow(10, ({a[1]}))) / Math.pow(10, ({a[1]})))";
                    return true;
                }
                return false;
            case "log":
                if (a.Length == 1) {
                    result = $"Math.log({a[0]})";
                    return true;
                }
                if (a.Length == 2) {
                    result = $"(Math.log({a[0]}) / Math.log({a[1]}))";
                    return true;
                }
                return false;
            case "ln":
                if (a.Length != 1) return false;
                result = $"Math.log({a[0]})";
                return true;
            case "exp2":
                if (a.Length != 1) return false;
                result = $"Math.pow(2, ({a[0]}))";
                return true;
            case "clamp":
                if (a.Length != 3) return false;
                result = $"Math.min(Math.max(({a[0]}), ({a[1]})), ({a[2]}))";
                return true;
            case "lerp":
                if (a.Length != 3) return false;
                result = $"(({a[0]}) + (({a[1]}) - ({a[0]})) * ({a[2]}))";
                return true;
            case "deg2rad":
                if (a.Length != 1) return false;
                result = $"(({a[0]}) * (Math.PI / 180))";
                return true;
            case "rad2deg":
                if (a.Length != 1) return false;
                result = $"(({a[0]}) * (180 / Math.PI))";
                return true;
            case "fmod":
                if (a.Length != 2) return false;
                result = $"(({a[0]}) % ({a[1]}))";
                return true;
            case "mod":
                if (a.Length != 2) return false;
                result = $"(((({a[0]}) % ({a[1]})) + ({a[1]})) % ({a[1]}))";
                return true;
            case "step":
                if (a.Length != 2) return false;
                result = $"(({a[1]}) < ({a[0]}) ? 0 : 1)";
                return true;
            case "smoothstep":
                if (a.Length != 3) return false;
                string tExpr = $"Math.min(Math.max((({a[2]}) - ({a[0]})) / (({a[1]}) - ({a[0]})), 0), 1)";
                result = $"({tExpr} * {tExpr} * (3 - 2 * {tExpr}))";
                return true;
            case "min":
            case "max":
            case "hypot":
                if (a.Length == 0) return false;
                result = $"Math.{lower}({string.Join(", ", a)})";
                return true;
            case "atan2":
            case "pow":
                if (a.Length != 2) return false;
                result = $"Math.{lower}({a[0]}, {a[1]})";
                return true;
            default:
                if (a.Length != 1) return false;
                result = $"Math.{lower}({a[0]})";
                return true;
        }
    }

    private static bool IsBlock(string trimmed) =>
        trimmed.EndsWith(";", StringComparison.Ordinal) || trimmed.Contains("\n") || trimmed.StartsWith("{", StringComparison.Ordinal);

    private static string WrapJsBlock(string code) {
        if (string.IsNullOrEmpty(code)) return "()";
        string trimmed = code.Trim();
        if (IsBlock(trimmed)) {
            // Statements yield their last expression (like legacy JSExpr);
            // code that uses `return` runs as a function body instead.
            return ReturnKeyword.IsMatch(trimmed)
                ? $"(function(){{ {trimmed} }})()"
                : "{\n" + trimmed + "\n}";
        }
        return $"({trimmed})";
    }

    private static void LogWarning(string msg) {
        try {
            var mainCoreType = Type.GetType("Overlayer.Core.MainCore, Overlayer");
            var logProp = mainCoreType?.GetProperty("Log", BindingFlags.Public | BindingFlags.Static);
            var log = logProp?.GetValue(null);
            var wrnMethod = log?.GetType().GetMethod("Wrn", [typeof(string)]);
            wrnMethod?.Invoke(log, [msg]);
        } catch {
        }
    }
}
