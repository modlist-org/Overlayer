using Overlayer.Tag.Core;
using Overlayer.V8;
using System.Reflection;
using Xunit;

namespace Overlayer.Tests;

[Collection("ExprCore.TagLookupProvider")]
public sealed class TagAccessTests {
    private static object result;
    private static readonly List<string> received = [];

    public static object TaResult() => result;
    public static object TaEcho(object a, object b = null) => a;
    public static object TaArgs(params object[] values) {
        received.Add(string.Join("|", values.Select(v => v is null ? "null" : $"{(v is Microsoft.ClearScript.ScriptObject ? "ScriptObject" : v.GetType().Name)}:{(v is Microsoft.ClearScript.ScriptObject o ? o["x"] : v)}")));
        return null;
    }
    public static double TaThrows() => throw new InvalidOperationException("no game");
    public static string TaMixed(int a, double b = 2.5, string c = "c", bool d = true) => FormattableString.Invariant($"{a}|{b}|{c}|{d}");

    private static TestV8Host Host() {
        foreach (string name in new[] { nameof(TaResult), nameof(TaEcho), nameof(TaArgs), nameof(TaThrows), nameof(TaMixed) }) {
            TagManager.Set(new TagCore(name, typeof(TagAccessTests).GetMethod(name)!, TagType.None));
        }
        var v8 = new TestV8Host();
        v8.Engine.AddHostObject(nameof(TagAccessHelper), new TagAccessHelper());
        v8.Engine.Execute(ImplJsGenerator.BuildJs(TagManager.GetAllTags()));
        return v8;
    }

    [Fact]
    public void Arguments_ArriveAsThroughAHostMethod() {
        using var v8 = Host();
        foreach (string args in new[] {
            "1", "1.5", "0.1", "-0", "1e10", "2147483647", "2147483648", "16777217.5", "1e300", "NaN", "Infinity", "''", "'한글🎵'", "true", "false", "null", "undefined, 1",
            "1, undefined", "{x: 5}", "10n", "'a', 2, null, 3.25, undefined, true, 'z', 8, 9", "",
        }) {
            received.Clear();
            v8.Engine.Execute($"TagAccessHelper.Get('TaArgs', {(args == "" ? "...[]" : args)}); Tag.TaArgs({args});");
            Assert.Equal(2, received.Count);
            Assert.Equal(received[0], received[1]);
        }
    }

    [Fact]
    public void Results_LookAsThroughAHostMethod() {
        using var v8 = Host();
        foreach (object value in new object[] {
            null, 1, 1.5, -0.0, 0.1f, double.NaN, true, "text", "", 'c', (byte)3, 5L, long.MaxValue, ulong.MaxValue, 1.5m, uint.MaxValue, DayOfWeek.Friday,
            new List<int> { 1, 2 }, new[] { 1, 2 }, new UnityEngine.Vector2(3, 4), DateTime.UnixEpoch, Microsoft.ClearScript.Undefined.Value,
        }) {
            result = value;
            foreach (string probe in new[] { "typeof v", "String(v)", "v === null", "v == null ? 0 : v.Count ?? v.Length ?? v.x", "Object.is(v, -0)", "v" }) {
                object expected = v8.Engine.Evaluate($"(v => {probe})(TagAccessHelper.Get('TaResult'))");
                object actual = v8.Engine.Evaluate($"(v => {probe})(Tag.TaResult())");
                Assert.True(Equals(expected, actual), $"{value} ({value?.GetType().Name}) {probe}: {expected} / {actual}");
            }
        }
    }

    [Fact]
    public void Tag_BehavesLikeANamespaceOfFunctions() {
        using var v8 = Host();
        object Run(string code) => v8.Engine.Evaluate(code);
        Assert.Equal("function", Run("typeof Tag.TaMixed"));
        Assert.Equal(true, Run("Tag.TaMixed === Tag.TaMixed"));
        Assert.Equal("1|2.5|c|True", Run("TaMixed(1)"));
        Assert.Equal("1|3|c|False", Run("Tag.TaMixed(1.2, '3', undefined ?? 'c', false)"));
        Assert.Equal("7|2.5|c|True", Run("Tag.TaMixed.call(null, 7)"));
        Assert.Equal("7|8|c|True", Run("[[7, 8]].map(a => Tag.TaMixed(...a))[0]"));
        Assert.Equal(true, Run("Tag.TaThrows() === null && Tag.TaMissing() === null"));
        Assert.Equal(5, Run("Tag.TaEcho({x: 5}).x"));
        Assert.Equal(6, Run("Tag.TaEcho(() => 6)()"));
        TagManager.Set(new TagCore("TaMissing", typeof(TagAccessTests).GetMethod(nameof(TaMixed))!, TagType.None));
        Assert.Equal("0|2.5|c|True", Run("Tag.TaMissing()"));
        TagManager.Set(new TagCore("TaMissing", (Microsoft.ClearScript.ScriptObject)Run("((...a) => a.length)"), [], TagType.None));
        Assert.Equal(2, Run("Tag.TaMissing(1, 2)"));
        Assert.Equal("[object Object]", Run("String(Object.prototype.toString.call(Tag))"));
    }
}
