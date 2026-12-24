using Microsoft.ClearScript;
using Overlayer.Native;
using Overlayer.Tag.Core;
using Overlayer.Tag.Runtime;
using System.Text.RegularExpressions;

namespace Overlayer.Overlay;

/// <summary>
/// Runs a graph's expression, in which <c>t</c> is the time and a tag is written as <c>X</c>, <c>X()</c>,
/// <c>{X}</c> or <c>Tag("X")</c>.
/// </summary>
public sealed class GraphExpressionEngine : IDisposable {
    public enum EngineKind {
        None,
        ZigNative,
        V8Script
    }

    public delegate ScriptObject V8EvaluatorDelegate(string code);

    public static ExprCore.TagLookupDelegate DefaultTagLookup { get; set; }
    public static V8EvaluatorDelegate DefaultV8Evaluator { get; set; }

    private static readonly Regex TagReference = new(@"\bTag\s*\(\s*(?<q>[""'])(?<name>[A-Za-z0-9_]+)\k<q>\s*\)|\{\s*(?<name>[A-Za-z0-9_]+)\s*\}", RegexOptions.Compiled);

    private readonly ExprCore.TagLookupDelegate tagLookup;
    private readonly V8EvaluatorDelegate v8Evaluator;
    private readonly List<TagCore> boundTags = [];

    private TagExpression native;
    private TagReader.Variable time;
    private string script;
    private ScriptObject function;

    public EngineKind Kind { get; private set; }
    public string CurrentCode { get; private set; }
    public IReadOnlyList<TagCore> BoundTags => boundTags;

    public GraphExpressionEngine(ExprCore.TagLookupDelegate tagLookup = null, V8EvaluatorDelegate v8Evaluator = null) {
        this.tagLookup = tagLookup ?? DefaultTagLookup;
        this.v8Evaluator = v8Evaluator ?? DefaultV8Evaluator;
    }

    public void Compile(string code) {
        if (code == CurrentCode && Kind != EngineKind.None) {
            return;
        }
        Dispose();
        CurrentCode = code;
        if (string.IsNullOrWhiteSpace(code)) {
            return;
        }

        string calls = TagReference.Replace(code, match => {
            string name = match.Groups["name"].Value;
            return TryFindTag(name, out _) ? $"Tag.{name}()" : match.Value;
        });
        string source = ExprCore.NormalizeBareMathForJs(calls, rewriteConstants: true);
        time = new TagReader.Variable();
        native = TagExpression.Create(source, OvExpr.BareValues, Resolve);
        if (native == null) {
            script = ExprCore.NormalizeBareMathForJs(calls, rewriteConstants: false);
        } else {
            script = ExprCore.CallBareTags(source, native.Sites, TryFindTag);
            foreach (var site in native.Sites) {
                if (TryFindTag(site.Name, out var tag) && !boundTags.Contains(tag)) {
                    boundTags.Add(tag);
                }
            }
            if (native.IsBound) {
                Kind = EngineKind.ZigNative;
                return;
            }
        }
        CompileScript();
    }

    private bool TryFindTag(string name, out TagCore tag) {
        tag = null;
        return name != "t" && tagLookup != null && tagLookup(name, out tag);
    }

    private TagReader Resolve(OvExpr.Site site) =>
        site is { Name: "t", Bare: true } ? time : TryFindTag(site.Name, out var tag) ? TagReader.Create(tag, site) : null;

    private void CompileScript() {
        try {
            function = v8Evaluator?.Invoke($"(function(t){{ return ({script}); }})");
        } catch {
            function = null;
        }
        // Not tried again until the code changes.
        script = null;
        if (function != null) {
            Kind = EngineKind.V8Script;
        }
    }

    public bool Evaluate(float now, out float value) {
        value = 0f;
        if (native != null) {
            time.Value = now;
            if (native.TryEvaluate(out var result)) {
                try {
                    return IsUsable(result.Kind == OvKind.Text ? Convert.ToDouble(result.Text) : result.Number, result.Kind != OvKind.Null, out value);
                } catch (FormatException) {
                    return false;
                }
            }
            if (script != null) {
                CompileScript();
            }
        }
        if (function == null) {
            return false;
        }
        try {
            object raw = function.Invoke(false, now);
            return raw != null && raw != Undefined.Value && IsUsable(Convert.ToDouble(raw), true, out value);
        } catch {
            ReleaseFunction();
            return false;
        }
    }

    private static bool IsUsable(double number, bool exists, out float value) {
        value = (float)number;
        if (exists && !float.IsNaN(value) && !float.IsInfinity(value)) {
            return true;
        }
        value = 0f;
        return false;
    }

    private void ReleaseFunction() {
        try {
            (function as IDisposable)?.Dispose();
        } catch {
        }
        function = null;
        Kind = native != null ? EngineKind.ZigNative : EngineKind.None;
    }

    public void Dispose() {
        ReleaseFunction();
        native = null;
        time = null;
        script = null;
        boundTags.Clear();
        Kind = EngineKind.None;
    }
}
