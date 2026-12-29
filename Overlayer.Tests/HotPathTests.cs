using Microsoft.ClearScript;
using Overlayer.IO.Fx;
using Overlayer.KeyViewer;
using Overlayer.Native;
using Overlayer.O5S;
using Overlayer.Tag.Compile;
using Overlayer.Tag.Core;
using Overlayer.TagImpl;
using Overlayer.TextEngine.Parse;
using Overlayer.V8;
using System.Reflection;
using UnityEngine;
using Xunit;

namespace Overlayer.Tests;

// The per-frame shortcuts must return what the plain path returned.
[Collection("ExprCore.TagLookupProvider")]
public sealed class HotPathTests {
    private enum Grade : byte { Low, High = 200 }

    private static double number;
    private static float single;
    private static int integer;
    private static decimal money;
    private static bool flag;
    private static Grade grade;

    public static double HpNum() => number;
    public static float HpSingle() => single;
    public static int HpInt() => integer;
    public static decimal HpMoney() => money;
    public static bool HpFlag() => flag;
    private static Grade HpGrade() => grade;
    public static double HpThrows() => throw new InvalidOperationException("no game");
    public static string HpArgs(int a, double b = 2.5, string c = "c") => FormattableString.Invariant($"{a}|{b}|{c}");
    public static string HpMany(string first, params int[] rest) => first + ":" + string.Join(",", rest);

    private static TagCore Tag(string method) {
        var tag = new TagCore(method, typeof(HotPathTests).GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!, TagType.None);
        TagManager.Set(tag);
        return tag;
    }

    private static Func<string> Render(TagCore tag, string format = null) =>
        Compiler.Compile(tag, new ParsedTag(tag.Name, tag.Name, format, 0, tag.Name.Length)).Get;

    [Fact]
    public void Format_ReusesTheTextOnlyWhileItIsTheSame() {
        var render = Render(Tag(nameof(HpNum)), "F2");
        number = 99.121;
        string first = render();
        Assert.Equal("99.12", first);
        number = 99.122;
        Assert.Same(first, render());
        number = 99.13;
        Assert.Equal("99.13", render());
        number = 9.13;
        Assert.Equal("9.13", render());
    }

    [Fact]
    public void EnumTag_FollowsItsValue() {
        var render = Render(Tag(nameof(HpGrade)));
        grade = Grade.High;
        Assert.Equal("High", render());
        grade = Grade.Low;
        Assert.Equal("Low", render());
        grade = (Grade)7;
        Assert.Equal("7", render());
    }

    [Fact]
    public void Invoke_ConvertsAndFillsArguments() {
        var tag = Tag(nameof(HpArgs));
        object[] exact = [1, 2.0, "x"], convert = ["1", 2, 'x'];
        Assert.Equal("1|2|x", tag.Invoke(exact));
        Assert.Equal("1|2|x", tag.Invoke(convert));
        Assert.Equal("1", convert[0]);
        Assert.Equal("1|2.5|c", tag.Invoke(1));
        Assert.Equal("0|2.5|c", tag.Invoke());
        Assert.Equal("0|2.5|c", tag.Invoke(null));
        Assert.Equal("1|0|", tag.Invoke(1, null, null));
        var many = Tag(nameof(HpMany));
        Assert.Equal("a:", many.Invoke("a"));
        Assert.Equal("a:1,2", many.Invoke("a", 1, "2"));
        Assert.IsType<InvalidOperationException>(Assert.Throws<TargetInvocationException>(() => Tag(nameof(HpThrows)).Invoke()).InnerException);
    }

    [Fact]
    public void TagFromJs_TreatsTrailingUndefinedAsLeftOut() {
        Tag(nameof(HpArgs));
        using var v8 = new TestV8Host();
        TagManager.Set(new TagCore("HpJs", (ScriptObject)v8.Engine.Evaluate("((...a) => a.length)"), [], TagType.None));
        var access = new TagAccessHelper();
        Assert.Equal("1|2.5|c", access.Get(nameof(HpArgs), 1, Undefined.Value, Undefined.Value));
        Assert.Equal("1|3|c", access.Get(nameof(HpArgs), 1, 3, Undefined.Value));
        Assert.Equal(1, access.Get("HpJs", 1, Undefined.Value));
        Assert.Equal(0, access.Get("HpJs"));
    }

    [Fact]
    public void EffectTags_ReadEveryKindOfNumber() {
        Tag(nameof(HpSingle)); Tag(nameof(HpInt)); Tag(nameof(HpMoney)); Tag(nameof(HpFlag)); Tag(nameof(HpThrows));
        single = 0.1f;
        Assert.Equal(0.1, Effects.EasedValue(nameof(HpSingle), speed: 0));
        single = 0.2f;
        Effects.EasedValue(nameof(HpSingle), speed: 0);
        Assert.Equal(0.2, Effects.EasedValue(nameof(HpSingle), speed: 0));
        integer = int.MinValue;
        Assert.Equal((double)int.MinValue, Effects.EasedValue(nameof(HpInt), speed: 0));
        money = 1.5m;
        Assert.Equal(1.5, Effects.EasedValue(nameof(HpMoney), speed: 0));
        flag = true;
        Assert.Equal(7, Effects.MovingMan(nameof(HpFlag), 1, 2, 7, 500));
        Assert.Equal(7, Effects.MovingMan(nameof(HpThrows), 1, 2, 7, 500));
        Assert.Equal(7, Effects.MovingMan("HpMissing", 1, 2, 7, 500));
    }

    [Fact]
    public void EasedValue_AnimatesSeparatelyInATextWithItsOwnTags() {
        var tag = Tag(nameof(HpNum));
        number = 10;
        Assert.Equal(10, Effects.EasedValue(nameof(HpNum)));
        LocalTagSet.Current = new LocalTagSet(new() { [nameof(HpNum)] = TagCore.StandIn(tag, _ => 50.0) });
        try {
            Assert.Equal(50, Effects.EasedValue(nameof(HpNum)));
        } finally {
            LocalTagSet.Current = null;
        }
        Assert.Equal(10, Effects.EasedValue(nameof(HpNum)));
    }

    [Fact]
    public void ColorRange_KeepsTheTextOnlyForTheSameColor() {
        Tag(nameof(HpNum));
        string At(double value, int maxLength = -1) {
            number = value;
            return Effects.ColorRange(nameof(HpNum), 0, 1, "000000", "FFFFFF", maxLength: maxLength);
        }
        string half = At(0.5);
        Assert.Equal("808080", half);
        Assert.Same(half, At(0.5001));
        Assert.Equal("8080", At(0.5002, 4));
        Assert.Equal("FFFFFF", At(1));
        Assert.Equal("000000", At(0));
    }

    [Theory]
    [InlineData("2.5", 2)]
    [InlineData("3.5", 4)]
    [InlineData("-2.5", -2)]
    [InlineData("1 / 0", 9)]
    [InlineData("3000000000 + 1", 9)]
    public void FxInt_RoundsLikeConvert(string code, int expected) {
        var value = FxValue<int>.FromExpression(code);
        value.StaticValue = 9;
        Assert.Equal(expected, value.Evaluate());
    }

    [NativeFact]
    public void FxFloat_HasNoNegativeZero() {
        Assert.Equal(0, BitConverter.SingleToInt32Bits(FxValue<float>.FromExpression("-1 * 0").Evaluate()));
        Assert.Equal(0.1f, FxValue<float>.FromExpression("0.2 / 2").Evaluate());
    }

    [NativeFact]
    public void FxVectors_DoNotShareTheirBuffer() {
        FxConverters.RegisterDefaultConverters();
        Assert.Equal(new Color(1, 2, 3, 4), FxValue<Color>.FromExpression("[1, 2, 3, 4]").Evaluate());
        Assert.Equal(new Color(5, 6, 7, 1), FxValue<Color>.FromExpression("[5, 6, 7]").Evaluate());
        Assert.Equal(new Vector2(8, 9), FxValue<Vector2>.FromExpression("[8, 9]").Evaluate());
        Assert.Null(FxConverters.Vector2Overflow);
        Assert.Equal(new Vector2(1, 2), FxValue<Vector2>.FromExpression("[1, 2, 3, 4]").Evaluate());
        Assert.Equal(new Vector2(3, 4), FxConverters.Vector2Overflow);
        var broken = FxValue<Vector2>.FromExpression("[nope]");
        broken.StaticValue = new Vector2(6, 6);
        Assert.Equal(new Vector2(6, 6), broken.Evaluate());
    }

    // Without an engine only the numbers in the text are left; what is no number never throws, however often it is read.
    [Fact]
    public void FxVectors_WithoutAnEngineUseTheNumbersInTheText() {
        FxConverters.RegisterDefaultConverters();
        Assert.Null(Overlayer.Core.MainCore.V8);
        // Not for the native engine.
        Assert.Equal(new Color(9, 9, 9, 9), Evaluate("[1, 2, 3].map(x => x)", new Color(9, 9, 9, 9)));
        Assert.Equal(new Vector2(9, 9), Evaluate("[Date.now(), 1]", new Vector2(9, 9)));
        Assert.Equal(new Vector2(1, 2), FxConverters.ParseVector2("[1, 2]"));
        Assert.Equal(new Vector2(1, 2), FxConverters.ParseVector2("1; 2; 3"));
        Assert.Equal(new Color(1, 2, 3, 1), FxConverters.ParseColor("1, 2, 3"));
        Assert.Throws<FormatException>(() => FxConverters.ParseColor("[1, 2]"));
        Assert.Throws<FormatException>(() => FxConverters.ParseVector2("[x, 2]"));

        static T Evaluate<T>(string code, T fallback) {
            var value = FxValue<T>.FromExpression(code);
            value.StaticValue = fallback;
            int thrown = 0;
            int thread = Environment.CurrentManagedThreadId;
            void Count(object sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e) {
                if (Environment.CurrentManagedThreadId == thread) thrown++;
            }
            value.Evaluate();
            AppDomain.CurrentDomain.FirstChanceException += Count;
            try {
                for (int i = 0; i < 100; i++) Assert.Equal(fallback, value.Evaluate());
            } finally {
                AppDomain.CurrentDomain.FirstChanceException -= Count;
            }
            Assert.Equal(0, thrown);
            return value.Evaluate();
        }
    }

    [Fact]
    public void FxVectors_ComeFromTheScriptEngineAsSoonAsThereIsOne() {
        FxConverters.RegisterDefaultConverters();
        var value = FxValue<Vector2>.FromExpression("[0, 1].map(x => x + 1)");
        value.StaticValue = new Vector2(9, 9);
        Assert.Equal(new Vector2(9, 9), value.Evaluate());
        using var v8 = new TestV8Host();
        Overlayer.Core.MainCore.V8 = v8;
        try {
            Assert.Equal(new Vector2(1, 2), value.Evaluate());
        } finally {
            Overlayer.Core.MainCore.V8 = null;
        }
    }

    [Fact]
    public void Changed_ComparesEveryComponent() {
        static void Check<T>(Func<T, T, bool> changed, T value, params T[] others) {
            Assert.False(changed(value, value));
            foreach (var other in others) Assert.True(changed(value, other));
        }
        Check((a, b) => FxUtil.Changed(ref a, b) && a.Equals(b), new Vector2(1, 2), new Vector2(0, 2), new Vector2(1, 0));
        Check((a, b) => FxUtil.Changed(ref a, b) && a.Equals(b), new Vector3(1, 2, 3), new Vector3(0, 2, 3), new Vector3(1, 0, 3), new Vector3(1, 2, 0));
        Check((a, b) => FxUtil.Changed(ref a, b) && a.Equals(b), new Vector4(1, 2, 3, 4),
            new Vector4(0, 2, 3, 4), new Vector4(1, 0, 3, 4), new Vector4(1, 2, 0, 4), new Vector4(1, 2, 3, 0));
        Check((a, b) => FxUtil.Changed(ref a, b) && a.Equals(b), new Color(1, 2, 3, 4),
            new Color(0, 2, 3, 4), new Color(1, 0, 3, 4), new Color(1, 2, 0, 4), new Color(1, 2, 3, 0));
        // A NaN must not count as a change every frame.
        Check((a, b) => FxUtil.Changed(ref a, b), new Vector2(float.NaN, 1));
    }

    [Fact]
    public void Fx_KeepsItsTextWithoutATemplateEngine() {
        var value = new FxValue<float>("1 + 1") { StaticValue = 5 };
        Assert.True(value.HasFx);
        Assert.Equal("1 + 1", value.Expression);
        var copy = value.Copy();
        value.Expression = "3";
        Assert.Equal("1 + 1", copy.Expression);
        Assert.Equal(5, copy.StaticValue);
        Assert.Equal("1 + 1", copy.Serialize()["Fx"]!.ToString());
        Assert.Equal("3", value.Engine.Text);
        value.Engine.Text = "4";
        Assert.Equal("4", value.Expression);
        value.Dispose();
        Assert.False(value.HasFx);
        Assert.Null(value.Engine);
        Assert.False(new FxValue<float>(1f).HasFx);
    }

    [Fact]
    public void BoundEffects_FollowTheirTag() {
        var effect = new Effects.Bound();
        Assert.False(effect.TryColorRangeProgress("HpLater", 0, 10, "Linear", out _));
        number = 5;
        TagManager.Set(new TagCore("HpLater", typeof(HotPathTests).GetMethod(nameof(HpNum))!, TagType.None));
        Assert.True(effect.TryColorRangeProgress("HpLater", 0, 10, "Linear", out float progress));
        Assert.Equal(0.5f, progress);
        integer = 10;
        TagManager.Set(new TagCore("HpLater", typeof(HotPathTests).GetMethod(nameof(HpInt))!, TagType.None));
        Assert.True(effect.TryColorRangeProgress("HpLater", 0, 10, "Linear", out progress));
        Assert.Equal(1f, progress);
        Assert.Equal(7, effect.MovingMan("HpMissing", 1, 2, 7, 500, false, "Linear"));
    }

    [Fact]
    public void Prefs_ReadAtOnceAndWriteOnlyChanges() {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try {
            var prefs = new PrefsStore(path);
            prefs.Set("a", 1);
            Assert.Equal(1L, Convert.ToInt64(prefs.Get("a")));
            Assert.False(File.Exists(path));
            prefs.Flush();
            Assert.Equal(1L, Convert.ToInt64(new PrefsStore(path).Get("a")));
            File.Delete(path);
            prefs.Set("a", 1);
            prefs.Flush();
            Assert.False(File.Exists(path));
            prefs.Set("a", 2);
            Assert.True(SpinWait.SpinUntil(() => File.Exists(path), TimeSpan.FromSeconds(10)));
            Assert.Equal(2L, Convert.ToInt64(new PrefsStore(path).Get("a")));
        } finally {
            File.Delete(path);
        }
    }

    [Fact]
    public void FxConverters_CanBeReplacedAndCleared() {
        FxValue<TimeSpan>.RegisterConverter(TimeSpan.Parse);
        var value = FxValue<TimeSpan>.FromExpression("00:00:05");
        Assert.Equal(TimeSpan.FromSeconds(5), value.Evaluate());
        FxValue<TimeSpan>.RegisterConverter(_ => TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, value.Evaluate());
        FxValue.ClearConverters();
        try {
            Assert.Throws<InvalidOperationException>(() => value.Evaluate());
        } finally {
            FxConverters.RegisterDefaultConverters();
        }
    }

    [Fact]
    public void GradientColor_HexFollowsItsColors() {
        var gradient = new GradientColor(new Color(1, 0, 0), new Color(0, 1, 0), new Color(0, 0, 1), new Color(0, 0, 0, 0));
        Assert.Equal(("FF0000FF", "00FF00FF", "0000FFFF", "00000000"), (gradient.TLHex, gradient.TRHex, gradient.BLHex, gradient.BRHex));
        gradient.SolidColor = true;
        Assert.Equal("FF0000FF", gradient.BRHex);
    }

    private static void Frame(params KeyCode[] keys) {
        UnityEngine.Time.frameCount++;
        UnityEngine.Input.Held.Clear();
        UnityEngine.Input.Held.UnionWith(keys);
    }

    [Fact]
    public void BoundKeyViewerCalls_GiveWhatTheTagsGive() {
        Func<T> Bind<T>(string method, params object[] arguments) =>
            new TagCore(method, typeof(KeyViewerInput).GetMethod(method)!, TagType.None).CreateReader<T>(arguments);
        string slot = Guid.NewGuid().ToString("N");
        object[] Ease(string name) => ["A|b", name, "1", "0.5", "0.1", "OutExpo", "0.2", "Linear"];
        var tag = typeof(KeyViewerInput).GetMethod(nameof(KeyViewerInput.EaseScalar))!;
        var bound = Bind<double>(nameof(KeyViewerInput.EaseScalar), Ease(slot + "1"));
        Assert.Equal(1, Bind<double>(nameof(KeyViewerInput.EaseScalar), "A", "", "1", "2", "1", "", "1", "")());
        var held = Bind<bool>(nameof(KeyViewerInput.IsKeyHeld), " b ");
        Assert.False(Bind<bool>(nameof(KeyViewerInput.IsKeyHeld), "nope")());
        var random = new Random(2);
        for (int i = 0; i < 300; i++) {
            Frame(random.Next(4) switch { 0 => [KeyCode.A], 1 => [KeyCode.B], _ => i % 40 < 20 ? [KeyCode.A] : [] });
            UnityEngine.Time.unscaledTime += 0.016f;
            Assert.Equal((double)tag.Invoke(null, Ease(slot + "2"))!, bound());
            Assert.Equal(KeyViewerInput.IsKeyHeld("B"), held());
            // The same slot, however it is called.
            Assert.Equal(bound(), (double)tag.Invoke(null, Ease(slot + "1"))!);
        }
        for (int i = 0; i < 8200; i++) KeyViewerInput.EaseScalar("A", slot + "x" + i, "1", "0", "1", "", "1", "");
        Frame();
        Assert.Equal((double)tag.Invoke(null, Ease(slot + "1"))!, bound());
    }

    [Fact]
    public void TextWithoutTags_IsReadyAtOnce() {
        using var engine = new Overlayer.TextEngine.Core.TextEngineCore { Text = "a" };
        for (int i = 0; i < 10; i++) {
            engine.Text = "Combo " + i;
            Assert.Equal("Combo " + i, engine.Get());
        }
        engine.Text = "{1 + 1} x";
        engine.Text = "plain";
        Thread.Sleep(50);
        Assert.Equal("plain", engine.Get());
    }

    [Fact]
    public void KeyCounts_CountEachPressOnce() {
        string prefix = Guid.NewGuid().ToString("N");
        KvCountStore.Register(prefix, ["A", "B"]);
        KvCountStore.Add(prefix, "C", 5);
        Frame(KeyCode.A, KeyCode.C);
        Assert.Equal(7, KvCountTags.Count(prefix, ""));
        Assert.Equal(7, KvCountTags.Count(prefix, ""));
        Assert.Equal(1, KvCountTags.Count(prefix, "A"));
        Frame();
        Assert.Equal(7, KvCountTags.Count(prefix, ""));
        Frame(KeyCode.A);
        Assert.Equal(2, KvCountTags.Count(prefix, "A"));
        Assert.Equal(8, KvCountTags.Count(prefix, ""));
        KvCountTags.Reset(prefix);
        Assert.Equal(0, KvCountTags.Count(prefix, ""));
        Frame();
        KvCountTags.Count(prefix, "");
        Frame(KeyCode.A);
        Assert.Equal(1, KvCountTags.Count(prefix, ""));
    }

    [Fact]
    public void EaseScalar_MovesBetweenReleasedAndPressed() {
        string slot = Guid.NewGuid().ToString("N");
        double At(float time) {
            UnityEngine.Time.unscaledTime = time;
            return KeyViewerInput.EaseScalar("A|B", slot, "1", "3", "1", "Linear", "2", "Linear");
        }
        Frame();
        Assert.Equal(1, At(100));
        Frame(KeyCode.B);
        Assert.Equal(1, At(100));
        Frame(KeyCode.B);
        Assert.Equal(2, At(100.5f));
        Frame(KeyCode.B);
        Assert.Equal(3, At(102));
        Frame();
        At(102);
        Frame();
        Assert.Equal(2, At(103));
    }

    [Fact]
    public void LocalTagScope_DropsTagsNoLongerRegistered() {
        var tag = Tag(nameof(HpNum));
        var scope = new LocalTagScope();
        scope.Begin(); scope.Set("A", "a", tag); scope.Set("B", "b", tag); scope.End(true);
        var both = scope.Tags;
        scope.Begin(); Assert.True(scope.IsUnchanged("A", "a")); Assert.True(scope.IsUnchanged("B", "b")); scope.End(true);
        Assert.Same(both, scope.Tags);
        scope.Begin(); scope.IsUnchanged("A", "a"); scope.End(false);
        Assert.Same(both, scope.Tags);
        scope.Begin(); scope.IsUnchanged("A", "a"); scope.End(true);
        Assert.Equal(["A"], scope.Tags.Tags.Keys);
        scope.Begin(); scope.End(true);
        Assert.Null(scope.Tags);
    }

    [O5ScriptFact]
    public void ScriptHostTags_FollowEveryKindOfValue() {
        var tags = new Dictionary<string, TagCore>();
        foreach (string name in new[] { nameof(HpNum), nameof(HpMoney), nameof(HpFlag), nameof(HpGrade), nameof(HpThrows) }) tags[name] = Tag(name);
        var touched = new List<string>();
        var logs = new List<string>();
        int frame = 0;
        using var host = new O5ScriptHost(new O5ScriptEnvironment {
            Lookup = (string name, out TagCore tag) => tags.TryGetValue(name, out tag),
            Swap = (_, add) => { foreach (var tag in add) tags[tag.Name] = tag; },
            Touch = touched.Add,
            Frame = () => frame,
            Milliseconds = () => 0,
            Log = logs.Add,
            Warn = _ => { },
        });
        host.Commit(host.Prepare([("a.o5s", """
            tag All => "{#HpMoney}/{#HpFlag}/{#HpGrade}";
            tag Mixed => #HpNum > 1 ? "high" : #HpNum;
            tag Fails => #HpThrows;
            """), ("b.o5s", "con D = @(\"std.DBG\"); tag Says => { D.out(\"hi\"); ret 1; };")]));
        object Next(string name) { frame++; return tags[name].Invoke(); }

        (money, flag, grade) = (1.5m, true, Grade.High);
        Assert.Equal("1.5/1/High", Next("All"));
        (money, flag, grade) = (2.5m, false, Grade.Low);
        Assert.Equal("2.5/0/Low", Next("All"));
        // Once: LazyPatchController forgets a tag only after 10 seconds.
        Assert.Single(touched, nameof(HpGrade));

        var mixed = Render(tags["Mixed"], "F1");
        number = 0.25;
        frame++;
        Assert.Equal(0.25.ToString("F1"), mixed());
        number = 5;
        frame++;
        Assert.Equal("high", mixed());

        Assert.Null(Next("Fails"));
        Assert.Contains(host.Diagnostics, d => d.Data.Contains("no game"));
        logs.Clear();
        if (tags.ContainsKey("Says")) {
            Next("Says");
            Assert.Contains(logs, line => line.Contains("hi"));
        } else {
            Assert.Fail(string.Join("\n", host.Diagnostics));
        }
    }
}
