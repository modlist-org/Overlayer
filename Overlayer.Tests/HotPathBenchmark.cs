using System.Diagnostics;
using Microsoft.ClearScript;
using Overlayer.Core;
using Overlayer.IO.Fx;
using Overlayer.KeyViewer;
using Overlayer.O5S;
using Overlayer.Overlay;
using Overlayer.Patch.Lazy;
using Overlayer.Tag.Compile;
using Overlayer.Tag.Core;
using Overlayer.TagImpl;
using Overlayer.TextEngine.Core;
using Overlayer.TextEngine.Parse;
using Overlayer.V8;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace Overlayer.Tests;

// Opt-in, one call per row, best of several rounds:
// DOTNET_TieredCompilation=0 OVERLAYER_BENCHMARK=1 ./test.sh -c Release --filter HotPathBenchmark --logger "console;verbosity=detailed"
[Collection("ExprCore.TagLookupProvider")]
public sealed class HotPathBenchmark(ITestOutputHelper output) {
    private enum Grade { Low, High }

    private static double number = 99.123456;
    private static int count;
    private static float single = 1.5f;
    private static readonly object BoxedArg = 500;

    public static double Num() => number;
    public static int Count() => count;
    public static float Single() => single;
    public static bool Flag() => true;
    public static string Title() => "Song Title";
    private static Grade CurrentGrade() => Grade.High;
    public static double WithArgs(int window = 0, double scale = 1) => window * scale;

    private readonly Dictionary<string, TagCore> tags = new[] {
        nameof(Num), nameof(Count), nameof(Single), nameof(Flag), nameof(Title), nameof(CurrentGrade), nameof(WithArgs),
    }.ToDictionary(name => name, name => new TagCore(name, typeof(HotPathBenchmark).GetMethod(name,
        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!, TagType.None));

    private static bool Enabled => Environment.GetEnvironmentVariable("OVERLAYER_BENCHMARK") == "1";

    private bool Find(string name, out TagCore tag) => tags.TryGetValue(name, out tag);

    private Func<string> Render(string text) {
        var parsed = Parser.Parse(text)[0];
        return tags.TryGetValue(parsed.Expression, out var tag) ? Compiler.Compile(tag, parsed).Get : ExprCore.CompilePlaceholder(parsed).Get;
    }

    [Fact]
    public void Tags() {
        if (!Enabled) return;
        ExprCore.TagLookupProvider = Find;
        try {
            var fixedPoint = Render("{Num:F2}");
            var plain = Render("{Num}");
            var integer = Render("{Count}");
            var expr = Render("{Num * 2 + 1:F1}");
            var grade = Render("{CurrentGrade}");
            int i = 0;
            Measure("tag :F2, unchanged value", () => fixedPoint());
            Measure("tag :F2, new value, same text", () => { number = 99.12 + (++i & 1023) * 1e-7; fixedPoint(); });
            Measure("tag :F2, new text", () => { number = ++i & 1023; fixedPoint(); });
            Measure("tag no format, new text", () => { number = ++i & 1023; plain(); });
            Measure("tag int, new text", () => { count = ++i & 1023; integer(); });
            Measure("tag enum, unchanged", () => grade());
            Measure("native expr :F1, new value, same text", () => { number = 99.12 + (++i & 1023) * 1e-7; expr(); });
            Measure("native expr :F1, new text", () => { number = ++i & 1023; expr(); });

            var num = tags[nameof(Num)];
            var args = tags[nameof(WithArgs)];
            object[] typed = [500, 2.0], converted = [500.0, 2.0];
            Measure("TagCore.Invoke(), no parameters", () => num.Invoke());
            Measure("TagCore.Invoke, matching argument types", () => args.Invoke(typed));
            Measure("TagCore.Invoke, converted arguments", () => args.Invoke(converted));
        } finally {
            ExprCore.TagLookupProvider = null;
        }
    }

    [Fact]
    public async Task TextFrame() {
        if (!Enabled) return;
        foreach (var tag in tags.Values) TagManager.Set(tag);
        ExprCore.TagLookupProvider = Find;
        var engines = new List<TextEngineCore>();
        try {
            for (int n = 0; n < 10; n++) {
                var engine = new TextEngineCore { Text = $"#{n} {{Count}}x {{Num:F2}}% {{Title}} {{Num * 2:F1}}" };
                while (engine.State == TextEngineState.Compiling) await Task.Delay(1);
                engines.Add(engine);
            }
            var results = new string[engines.Count];
            int i = 0;
            number = 99.123456;
            Measure("10 texts x4 tags, unchanged", () => TextEngineCore.GetAll(engines, results));
            Measure("10 texts x4 tags, new values, same text", () => { number = 99.12 + (++i & 1023) * 1e-7; TextEngineCore.GetAll(engines, results); });
            Measure("10 texts x4 tags, new text", () => { count = ++i & 1023; number = i & 1023; TextEngineCore.GetAll(engines, results); });
        } finally {
            foreach (var engine in engines) engine.Dispose();
            ExprCore.TagLookupProvider = null;
        }
    }

    [Fact]
    public void Graph() {
        if (!Enabled) return;
        using var numeric = new GraphExpressionEngine(Find);
        using var flag = new GraphExpressionEngine(Find);
        numeric.Compile("Num * 0.5 + sin(t)");
        flag.Compile("Flag * 0.5 + t");
        Assert.Equal(GraphExpressionEngine.EngineKind.ZigNative, flag.Kind);
        float now = 0;
        Measure("graph, numeric tag", () => numeric.Evaluate(now += 0.01f, out _));
        Measure("graph, bool tag", () => flag.Evaluate(now += 0.01f, out _));
    }

    [O5ScriptFact]
    public void ScriptTags() {
        if (!Enabled) return;
        int frame = 0;
        ExprCore.TagLookupProvider = Find;
        using var host = new O5ScriptHost(new O5ScriptEnvironment {
            Lookup = Find,
            Swap = (_, add) => { foreach (var tag in add) tags[tag.Name] = tag; },
            Touch = LazyPatchController.Touch,
            Frame = () => Volatile.Read(ref frame),
            Milliseconds = () => (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency)),
            Log = _ => { },
            Warn = _ => { },
        });
        try {
            host.Commit(host.Prepare([("bench.o5s", """
                tag SPure => 1 + 2;
                tag SNum => #Num * 2 + #Single;
                tag SFlag => #Flag ? 1 : 0;
                tag SEnum => #CurrentGrade == "High" ? 1 : 0;
                tag STitle => #Title == "Song Title" ? 1 : 0;
                tag SText => "{#Num} x";
                tag SChain => #SNum + #SFlag;
                tag SMixed => #Num > 5000 ? "high" : #Single;
                """)]));
            Assert.Empty(host.Diagnostics);
            foreach (string name in new[] { "SPure", "SNum", "SFlag", "SEnum", "STitle", "SText", "SChain" }) {
                var source = tags[name].Script;
                Measure($"O5Script {name}, once per frame", () => { frame++; source.TryEvaluate(out _, out _); });
            }
            var cached = tags["SNum"].Script;
            Measure("O5Script SNum, again in the same frame", () => cached.TryEvaluate(out _, out _));
            var shown = Render("{SNum:F2}");
            int i = 0;
            var mixed = Render("{SMixed}");
            Measure("O5Script number-or-text tag in a text, unchanged", () => { frame++; mixed(); });
            Measure("O5Script SNum:F2 in a text, new text", () => { frame++; number = ++i & 1023; shown(); });
        } finally {
            ExprCore.TagLookupProvider = null;
        }
    }

    [Fact]
    public void JsToTag() {
        if (!Enabled) return;
        foreach (var tag in tags.Values) TagManager.Set(tag);
        var access = new TagAccessHelper();
        object[] none = [], omitted = [Undefined.Value, Undefined.Value], given = [BoxedArg, 2.0], partial = [BoxedArg, Undefined.Value];
        Measure("Tag.X() from JS, no parameters", () => access.Get(nameof(Num), none));
        Measure("Tag.X() from JS, arguments left out", () => access.Get(nameof(WithArgs), omitted));
        Measure("Tag.X(a) from JS, second left out", () => access.Get(nameof(WithArgs), partial));
        Measure("Tag.X(a, b) from JS", () => access.Get(nameof(WithArgs), given));
    }

    [Fact]
    public void EffectTags() {
        if (!Enabled) return;
        foreach (var tag in tags.Values) TagManager.Set(tag);
        int i = 0;
        number = 50;
        Measure("EasedValue, double tag", () => { Time.realtimeSinceStartup += 0.001f; Effects.EasedValue(nameof(Num)); });
        Measure("EasedValue, int tag", () => { Time.realtimeSinceStartup += 0.001f; Effects.EasedValue(nameof(Count)); });
        Measure("EasedValue, float tag", () => { Time.realtimeSinceStartup += 0.001f; Effects.EasedValue(nameof(Single)); });
        Measure("ColorRange, unchanged", () => Effects.ColorRange(nameof(Num), 0, 1024, "FF0000", "00FF00"));
        Measure("ColorRange, new value, same color", () => { number = 50 + (++i & 1023) * 1e-4; Effects.ColorRange(nameof(Num), 0, 1024, "FF0000", "00FF00"); });
        LocalTagSet.Current = new LocalTagSet(new() { ["Local"] = tags[nameof(Num)] });
        try {
            Measure("EasedValue in a text with its own tags", () => Effects.EasedValue(nameof(Num)));
        } finally {
            LocalTagSet.Current = null;
        }
        var scope = new LocalTagScope();
        scope.Begin();
        scope.Set("Local", "() => 1", tags[nameof(Num)]);
        scope.End(true);
        Measure("RegisterTag scope, unchanged", () => { scope.Begin(); scope.IsUnchanged("Local", "() => 1"); scope.End(true); });
    }

    [Fact]
    public void Fx() {
        if (!Enabled) return;
        FxConverters.RegisterDefaultConverters();
        var single = FxValue<float>.FromExpression("Math.min(1, 0.25 * 3)");
        var integer = FxValue<int>.FromExpression("2 + 3");
        var vector = FxValue<Vector2>.FromExpression("[10 + 5, 20]");
        var color = FxValue<Color>.FromExpression("[1, 0.5, 0.25, 1]");
        var gradient = FxValue<GradientColor>.FromExpression("[1, 0.5, 0.25, 1]");
        Measure("Fx float", () => single.Evaluate());
        Measure("Fx int", () => integer.Evaluate());
        Measure("Fx Vector2", () => vector.Evaluate());
        Measure("Fx Color", () => color.Evaluate());
        Measure("Fx GradientColor", () => gradient.Evaluate());
    }

    [Fact]
    public void KeyViewer() {
        if (!Enabled) return;
        KvCountStore.Register("Bench", ["A", "B", "C", "D", "E", "F", "G", "H"]);
        Measure("KV_EaseScalar, one key", () => { NextFrame(); KeyViewerInput.EaseScalar("A", "x", "0", "10.5", "0.1", "OutQuad", "0.1", "OutQuad"); });
        Measure("KV_EaseScalar, any of 8 keys", () => { NextFrame(); KeyViewerInput.EaseScalar("A|B|C|D|E|F|G|H", "x", "0", "10.5", "0.1", "OutQuad", "0.1", "OutQuad"); });
        Measure("KV_Count, one key", () => { NextFrame(); KvCountTags.Count("Bench", "A"); });
        Measure("KV_Count, total of 8 keys", () => { NextFrame(); KvCountTags.Count("Bench", ""); });
        Measure("EaseProgress (rain particle)", () => KeyViewerInput.EaseProgress("OutQuad", 0.5f));
    }

    private static void NextFrame() {
        Time.frameCount++;
        Time.unscaledTime += 0.001f;
    }

    private void Measure(string label, Action call) {
        const int warmup = 5000, calls = 20000, rounds = 9;
        for (int i = 0; i < warmup; i++) call();
        double best = double.MaxValue;
        long allocated = long.MaxValue;
        for (int round = 0; round < rounds; round++) {
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < calls; i++) call();
            long elapsed = Stopwatch.GetTimestamp() - start;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            best = Math.Min(best, elapsed * 1e9 / Stopwatch.Frequency / calls);
            allocated = Math.Min(allocated, bytes);
        }
        output.WriteLine($"HOT|{label}|{best:F1}|{allocated / (double)calls:F1}");
    }
}
