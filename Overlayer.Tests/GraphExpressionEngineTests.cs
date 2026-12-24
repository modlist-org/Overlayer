using Overlayer.Native;
using Overlayer.Overlay;
using Overlayer.Tag.Core;
using System.Reflection;
using Xunit;

namespace Overlayer.Tests;

public sealed class GraphExpressionEngineTests {
    public static class FakeGraphTags {
        public static double MyKps() => 15.0;
        public static double MyFps() => 60.0;
    }

    private static readonly Dictionary<string, TagCore> TestTags = new(StringComparer.OrdinalIgnoreCase);

    static GraphExpressionEngineTests() {
        var kpsMethod = typeof(FakeGraphTags).GetMethod(nameof(FakeGraphTags.MyKps), BindingFlags.Public | BindingFlags.Static);
        var fpsMethod = typeof(FakeGraphTags).GetMethod(nameof(FakeGraphTags.MyFps), BindingFlags.Public | BindingFlags.Static);
        TestTags["MyKps"] = new TagCore("MyKps", kpsMethod, TagType.None);
        TestTags["MyFps"] = new TagCore("MyFps", fpsMethod, TagType.None);

        // JS Tag mockup: TagCore with jsInvoker (null for unit test)
        TestTags["MyJsTag"] = new TagCore("MyJsTag", null, [], TagType.None, "mock js tag", typeof(double));

        GraphExpressionEngine.DefaultTagLookup = (string name, out TagCore tag) => TestTags.TryGetValue(name, out tag);
    }

    [NativeFact]
    public void PureMathExpression_UsesZigNative() {
        using var engine = new GraphExpressionEngine();
        engine.Compile("50 + 40 * Math.sin(t * 2)");

        Assert.Equal(GraphExpressionEngine.EngineKind.ZigNative, engine.Kind);
        Assert.Empty(engine.BoundTags);

        Assert.True(engine.Evaluate(0f, out float val0));
        Assert.Equal(50f, val0);

        Assert.True(engine.Evaluate((float)(Math.PI / 4.0), out float valPi4));
        Assert.True(Math.Abs(valPi4 - 90f) < 1e-4);
    }

    [NativeFact]
    public void JsOnlySyntax_RunsNativeWithJsSemantics() {
        using var engine = new GraphExpressionEngine();
        engine.Compile("(Math.max(t, Tag(\"MyKps\")) << 36) + Math.round(-2.5) + Math.hypot(3, 4)");
        Assert.Equal(GraphExpressionEngine.EngineKind.ZigNative, engine.Kind);
        Assert.True(engine.Evaluate(20f, out float val));
        Assert.Equal((20 << 36) - 2 + 5, val);
        engine.Compile("1 / (t - 1)");
        Assert.False(engine.Evaluate(1f, out float inf));
        Assert.Equal(0f, inf);
    }

    [NativeFact]
    public void TagFuncExpression_UsesZigNativeWithFastGetter() {
        using var engine = new GraphExpressionEngine();
        engine.Compile("Tag(\"MyKps\") * 2");

        Assert.Equal(GraphExpressionEngine.EngineKind.ZigNative, engine.Kind);
        Assert.Single(engine.BoundTags);
        Assert.Equal("MyKps", engine.BoundTags[0].Name);

        Assert.True(engine.Evaluate(0f, out float val));
        // 15 * 2 = 30
        Assert.Equal(30f, val);
    }

    [NativeFact]
    public void BracketTagExpression_UsesZigNativeWithFastGetter() {
        using var engine = new GraphExpressionEngine();
        engine.Compile("{MyFps} / 2 + 5");

        Assert.Equal(GraphExpressionEngine.EngineKind.ZigNative, engine.Kind);
        Assert.Single(engine.BoundTags);
        Assert.Equal("MyFps", engine.BoundTags[0].Name);

        Assert.True(engine.Evaluate(0f, out float val));
        // 60 / 2 + 5 = 35
        Assert.Equal(35f, val);
    }

    [NativeFact]
    public void BareIdentifierTagExpression_UsesZigNative() {
        using var engine = new GraphExpressionEngine();
        engine.Compile("MyKps * 3");

        Assert.Equal(GraphExpressionEngine.EngineKind.ZigNative, engine.Kind);
        Assert.Single(engine.BoundTags);
        Assert.Equal("MyKps", engine.BoundTags[0].Name);

        Assert.True(engine.Evaluate(0f, out float val));
        // 15 * 3 = 45
        Assert.Equal(45f, val);
    }

    [NativeFact]
    public void MultiTagAndMathMixedExpression_UsesZigNative() {
        using var engine = new GraphExpressionEngine();
        engine.Compile("MyFps + MyKps * 2");

        Assert.Equal(GraphExpressionEngine.EngineKind.ZigNative, engine.Kind);
        Assert.Equal(2, engine.BoundTags.Count);

        Assert.True(engine.Evaluate(0f, out float val));
        // 60 + 15 * 2 = 90
        Assert.Equal(90f, val);
    }

    [Fact]
    public void EveryExpression_GivesTheSameWithAndWithoutTheLibrary() {
        using var v8 = new TestV8Host();
        v8.Engine.Execute("globalThis.Tag = { MyKps: () => 15, MyFps: () => 60 }; globalThis.MyKps = Tag.MyKps; globalThis.MyFps = Tag.MyFps; MyKps.valueOf = MyKps; MyFps.valueOf = MyFps;");
        foreach (string code in new[] {
            "Tag(\"MyKps\") + {MyFps} / t", "MyKps() > 10 ? 1 : 2", "MyKps > 20", "'12.5'", "null", "'x'", "0 / 0",
            "clamp(MyFps, 0, 50) + round(t, 1)", "[1, 2, 3].reduce((a, b) => a + b) * {MyKps}", "nope + 1",
        }) {
            using var engine = new GraphExpressionEngine(v8Evaluator: js => (Microsoft.ClearScript.ScriptObject)v8.Engine.Evaluate(js));
            engine.Compile(code);
            bool ok = engine.Evaluate(4.26f, out float value);
            string source = code.Replace("Tag(\"MyKps\")", "15").Replace("{MyFps}", "60").Replace("{MyKps}", "15").Replace("MyKps()", "15")
                .Replace("MyKps", "15").Replace("MyFps", "60").Replace("clamp(60, 0, 50) + round(t, 1)", "54.3");
            object expected = null;
            try { expected = v8.Engine.Evaluate($"(t => ({source}))({4.26f:R})"); } catch { }
            float number = float.NaN;
            try { number = expected is null ? float.NaN : Convert.ToSingle(expected); } catch { }
            Assert.True(ok == !float.IsNaN(number), code);
            if (ok) Assert.Equal(number, value, 1e-5);
        }
    }

    [Fact]
    public void JsTag_AvoidsZig_AndFallsBackToV8() {
        using var engine = new GraphExpressionEngine();
        // Since MyJsTag is a JS tag (tag.IsJS == true), it MUST NOT use ZigNative!
        engine.Compile("MyJsTag() * 2");

        Assert.NotEqual(GraphExpressionEngine.EngineKind.ZigNative, engine.Kind);
    }

    [Fact]
    public void ComplexJsStatement_AvoidsZig_AndFallsBack() {
        using var engine = new GraphExpressionEngine();
        // Syntax with 'var' or multiple statements that Zig cannot parse
        engine.Compile("var a = 10; a * 2");

        Assert.NotEqual(GraphExpressionEngine.EngineKind.ZigNative, engine.Kind);
    }
}
