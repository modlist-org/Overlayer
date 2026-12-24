using Microsoft.ClearScript;
using Overlayer.Core;
using Overlayer.IO.Fx;
using Overlayer.Native;
using Overlayer.Tag.Core;
using Overlayer.Tag.Runtime;
using Overlayer.TextEngine.Parse;
using Overlayer.V8;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace Overlayer.Tests;

// The native engine must be indistinguishable from V8, tag calls included, for every source it accepts.
[Collection("ExprCore.TagLookupProvider")]
public sealed class NativeParityTests(ITestOutputHelper output) : IDisposable {
    public static class Tags {
        internal static readonly List<string> Calls = [];
        private static T Log<T>(string call, T value) {
            Calls.Add(call);
            return value;
        }
        public static double NpNum() => Log("Num", 12.25);
        public static double NpNan() => Log("Nan", double.NaN);
        public static double NpNegZero => Log("NegZero", -0.0);
        public static float NpSingle() => Log("Single", 0.1f);
        public static int NpInt => Log("Int", -7);
        public static long NpLong() => Log("Long", 1L << 40);
        public static bool NpYes() => Log("Yes", true);
        public static bool NpNo() => Log("No", false);
        public static string NpText() => Log("Text", "Aé한🎵");
        public static string NpDigits() => Log("Digits", " 42 ");
        public static string NpEmpty() => Log("Empty", "");
        public static string NpNull() => Log("Null", (string)null);
        public static double NpThrows() {
            Calls.Add("Throws");
            throw new InvalidOperationException();
        }
        public static double NpSum(double a, double b = 2.5) => Log(FormattableString.Invariant($"Sum({a:R},{b:R})"), a + b);
        public static string NpJoin(string a, int b = 3, bool c = true) => Log($"Join({a},{b},{c})", a + b + c);
    }

    private static readonly string[] Names = [.. typeof(Tags).GetMembers(BindingFlags.Public | BindingFlags.Static)
        .Where(m => m is PropertyInfo || m is MethodInfo { IsSpecialName: false }).Select(m => m.Name)];

    private readonly TestV8Host v8 = NewHost();

    private static TestV8Host NewHost() {
        var tags = Names.Select(name => new TagCore(name, typeof(Tags).GetMember(name)[0], TagType.None)).ToArray();
        foreach (var tag in tags) {
            TagManager.Set(tag);
        }
        ExprCore.TagLookupProvider = TagManager.TryGet;
        var host = new TestV8Host();
        host.Engine.AddHostObject(nameof(TagAccessHelper), new TagAccessHelper());
        host.Engine.Execute(ImplJsGenerator.BuildJs(tags));
        return host;
    }

    public void Dispose() {
        MainCore.V8 = null;
        ExprCore.TagLookupProvider = null;
        v8.Dispose();
    }

    private sealed class Generator(Random random) {
        private static readonly string[] Numbers = [
            "0", "1", "2", "3", "7", "10", "0.5", "1.5", "2.5", "0.1", "1e21", "1e-7", "4294967296", "2147483648", "0x7fffffff", ".25",
            "NaN", "Infinity", "Math.PI", "Math.E", "NpNum()", "NpNan()", "NpNegZero()", "NpSingle()", "NpInt()", "NpLong()", "Tag.NpNum()",
            "NpThrows()", "NpNum", "NpInt", "NpSingle", "Tag.NpSum(1)", "NpSum(0.1, 3)", "null",
        ];
        private static readonly string[] Texts = [
            "''", "'a'", "\"b \"", "'12'", "' 3.5 '", "'x\\u0041\\n'", "'한글'", "`t`", "NpText()", "NpDigits()", "NpEmpty()", "Tag.NpText()", "NpDigits", "NpJoin('q')", "Tag.NpJoin('z', 5, false)",
        ];
        private static readonly string[] Truths = ["true", "false", "NpYes()", "NpNo()", "Tag.NpYes()"];
        private static readonly string[] Arithmetic = ["+", "-", "*", "/", "%", "&", "|", "^", "<<", ">>", ">>>"];
        private static readonly string[] Comparison = ["<", "<=", ">", ">=", "==", "!=", "===", "!=="];
        private static readonly string[] Functions = [
            "abs", "ceil", "floor", "round", "sign", "trunc", "sqrt", "fround", "clz32", "sin", "cos", "atan", "exp", "log", "log2", "log10", "cbrt", "tanh", "asinh",
        ];

        private string Pick(string[] from) => from[random.Next(from.Length)];

        public string Any(int depth) => random.Next(10) switch {
            < 6 => Number(depth),
            < 8 => Text(depth),
            _ => Truth(depth),
        };

        public string Number(int depth) {
            if (depth == 0 || random.Next(4) == 0) return Pick(Numbers);
            string a = random.Next(8) == 0 ? Any(depth - 1) : Number(depth - 1);
            return random.Next(10) switch {
                < 4 => $"({a} {Pick(Arithmetic)} {Any(depth - 1)})",
                4 => $"(-{a})",
                5 => $"({Pick(["+", "~"])}{Any(depth - 1)})",
                6 => $"({Truth(depth - 1)} ? {a} : {Number(depth - 1)})",
                7 => $"Math.{Pick(Functions)}({a})",
                8 => $"Math.{Pick(["min", "max", "hypot"])}({a}, {Number(depth - 1)})",
                _ => random.Next(3) switch {
                    0 => $"({a} {Pick(["||", "&&", "??"])} {Number(depth - 1)})",
                    1 => $"Number({Any(depth - 1)})",
                    _ => $"{Text(depth - 1)}.length",
                },
            };
        }

        public string Text(int depth) {
            if (depth == 0 || random.Next(4) == 0) return Pick(Texts);
            return random.Next(7) switch {
                0 => $"({Text(depth - 1)} + {Any(depth - 1)})",
                1 => $"({Any(depth - 1)} + {Text(depth - 1)})",
                2 => $"`<{'$'}{{{Any(depth - 1)}}}>{'$'}{{ {Any(depth - 1)} }}`",
                3 => $"({Truth(depth - 1)} ? {Text(depth - 1)} : {Text(depth - 1)})",
                4 => $"({Number(depth - 1)}).toFixed({random.Next(5)})",
                5 => $"String({Any(depth - 1)})",
                _ => $"({Text(depth - 1)}).padStart({random.Next(9)}, '*')",
            };
        }

        public string Truth(int depth) {
            if (depth == 0 || random.Next(4) == 0) return Pick(Truths);
            return random.Next(5) switch {
                < 3 => $"({Any(depth - 1)} {Pick(Comparison)} {Any(depth - 1)})",
                3 => $"(!{Any(depth - 1)})",
                _ => $"({Truth(depth - 1)} {Pick(["&&", "||"])} {Truth(depth - 1)})",
            };
        }
    }

    private static object[] Array(object result) => result is System.Collections.IList list ? [.. list.Cast<object>()] : null;

    private (object Value, string Error, string Calls) RunV8(string code) {
        Tags.Calls.Clear();
        object value = null;
        string error = null;
        try {
            value = v8.Engine.Evaluate("{\n" + code + "\n}");
        } catch (Exception e) {
            error = e.Message;
        }
        return (value, error, string.Join(" ", Tags.Calls));
    }

    private static bool Same(object expected, object actual) => (expected, actual) switch {
        (double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b) || double.IsNaN(a) && double.IsNaN(b)
            // pow comes from the platform's C library in V8.
            || Math.Abs(BitConverter.DoubleToInt64Bits(a) - BitConverter.DoubleToInt64Bits(b)) <= 1,
        _ => Equals(expected, actual),
    };

    [NativeFact]
    public void RandomExpressions_GiveTheSameValueAndCallTheSameTags() {
        var generator = new Generator(new Random(20261225));
        int accepted = 0, completed = 0;
        const int total = 30000;
        for (int i = 0; i < total; i++) {
            string code = i % 3 == 0 ? generator.Text(4) : i % 3 == 1 ? generator.Number(5) : generator.Any(5);
            var native = TagExpression.Create(code, OvExpr.Statements);
            if (native == null) continue;
            accepted++;
            Assert.True(native.IsBound, code);
            Tags.Calls.Clear();
            if (!native.TryEvaluate(out var value)) continue;
            completed++;
            string calls = string.Join(" ", Tags.Calls);
            var expected = RunV8(code);
            Assert.True(expected.Error == null, $"{code}: V8 {expected.Error}");
            Assert.True(Same(expected.Value, value.ToObject()), $"{code}: V8 {expected.Value} ({expected.Value?.GetType().Name}), native {value.ToObject()} ({value.ToObject()?.GetType().Name})");
            Assert.True(expected.Calls == calls, $"{code}: V8 called {expected.Calls}, native {calls}");
        }
        output.WriteLine($"{accepted}/{total} accepted, {completed} completed");
        Assert.True(completed > total * 0.7);
    }

    // Damaged sources: whatever the native engine still accepts has to be valid and mean the same in V8.
    [NativeFact]
    public void DamagedExpressions_AreRefusedOrRunLikeInV8() {
        var random = new Random(77);
        var generator = new Generator(random);
        const string noise = "()[]{}'\"`$.,;:?!+-*/%&|^~<>= \n\t0123456789eExXnabt_\\\u00e9\u2028\ud83c";
        int completed = 0;
        for (int i = 0; i < 40000; i++) {
            var code = new System.Text.StringBuilder(generator.Any(3));
            for (int changes = random.Next(1, 4); changes > 0 && code.Length > 0; changes--) {
                int at = random.Next(code.Length);
                switch (random.Next(4)) {
                    case 0: code.Remove(at, 1); break;
                    case 1: code.Insert(at, noise[random.Next(noise.Length)]); break;
                    case 2: code[at] = noise[random.Next(noise.Length)]; break;
                    default:
                        int length = Math.Min(random.Next(1, 12), code.Length - at);
                        code.Insert(random.Next(code.Length), code.ToString(at, length));
                        break;
                }
            }
            string source = code.ToString();
            var native = TagExpression.Create(source, OvExpr.Statements);
            Tags.Calls.Clear();
            if (native == null || !native.TryEvaluate(out var value)) continue;
            completed++;
            string calls = string.Join(" ", Tags.Calls);
            var expected = RunV8(source);
            Assert.True(expected.Error == null, $"{source}: V8 {expected.Error}");
            Assert.True(Same(expected.Value is Undefined ? null : expected.Value, value.ToObject()), $"{source}: V8 {expected.Value}, native {value.ToObject()}");
            Assert.True(expected.Calls == calls, $"{source}: V8 called {expected.Calls}, native {calls}");
        }
        output.WriteLine($"{completed} completed");
        Assert.True(completed > 2000);
    }

    [NativeFact]
    public void ManyThreads_ShareOneExpression_AndNothingLeaks() {
        var shared = TagExpression.Create("`${1 + 2}` + 'x'.padStart(300, 'ab') + (0.1 + 0.2)", OvExpr.Statements);
        shared.TryEvaluate(out var first);
        void Work() => Parallel.For(0, 16, worker => {
            for (int i = 0; i < 4000; i++) {
                Assert.True(shared.TryEvaluate(out var value));
                Assert.Equal(first.Text, value.Text);
                Assert.True(TagExpression.Create($"{worker} * {i} + 'px'", OvExpr.Statements).TryEvaluate(out value));
                Assert.Equal(worker * i + "px", value.Text);
            }
        });
        static long Settle() {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            return Process.GetCurrentProcess().PrivateMemorySize64;
        }
        Work();
        Work();
        long before = Settle();
        for (int i = 0; i < 6; i++) Work();
        long grown = Settle() - before;
        output.WriteLine($"{grown / 1024} KiB more after {6 * 64000} programs");
        // One program takes more than 200 bytes.
        Assert.True(grown < 40 << 20);
    }

    [NativeFact]
    public void RandomArrays_GiveTheSameNumbers() {
        var random = new Random(5);
        var generator = new Generator(random);
        Span<float> numbers = stackalloc float[64];
        int completed = 0;
        for (int i = 0; i < 3000; i++) {
            string code = "[" + string.Join(", ", Enumerable.Range(0, random.Next(1, 6)).Select(_ => generator.Number(3))) + "]";
            if (random.Next(3) == 0) code = $"({generator.Truth(2)} ? {code} : [1, 2])";
            var native = TagExpression.Create(code, OvExpr.Statements);
            if (native == null) continue;
            Tags.Calls.Clear();
            int count = native.EvaluateArray(numbers);
            if (count < 0) continue;
            completed++;
            string calls = string.Join(" ", Tags.Calls);
            var expected = RunV8(code);
            var values = Array(expected.Value);
            Assert.True(values != null && values.Length == count, code);
            Assert.True(expected.Calls == calls, code);
            for (int n = 0; n < count; n++) {
                float single = Convert.ToSingle(values[n], CultureInfo.InvariantCulture);
                Assert.True(single.Equals(numbers[n]) || Math.Abs(single - numbers[n]) <= Math.Abs(single) * 1e-6f, $"{code} [{n}]: V8 {single}, native {numbers[n]}");
            }
        }
        Assert.True(completed > 1500, completed.ToString());
    }

    [NativeTheory]
    [InlineData("const a = NpNum() * 2; let b = a + 1, c = `${b}`; c + a")]
    [InlineData("let a = NpInt()\nlet b = 2\na * b")]
    [InlineData("NpNum() > 5 // comment\n && NpYes() /* more */")]
    [InlineData("NpYes() ? NpText().length : NpThrows()")]
    [InlineData("NpNull() ?? 'none'")]
    [InlineData("NpNull() + 1")]
    [InlineData("NpThrows() + 1")]
    [InlineData("NpSum(NpNum(), NpInt() * 2) + NpSum(NpNum())")]
    [InlineData("NpJoin(NpText(), NpNum() > 1 ? 4 : 5, NpNo())")]
    [InlineData("(255).toString() + (0.1 + 0.2) + 1e300 + 1e-10 + -0")]
    [InlineData("'5' * '4' + +NpDigits()")]
    [InlineData("NpNum; ")]
    [InlineData("-(2 ** 3) ** 2 % 5")]
    [InlineData("undefined")]
    [InlineData("typeof NpNum")]
    [InlineData("NpNum.name")]
    [InlineData("Math.random")]
    [InlineData("Missing()")]
    [InlineData("null")]
    [InlineData("NpYes ? 1 : 2")]
    [InlineData("[NpNum * 2, 36].length")]
    public void Sources_AreRefusedOrRunLikeInV8(string code) {
        var native = TagExpression.Create(code, OvExpr.Statements);
        Tags.Calls.Clear();
        if (native == null || !native.TryEvaluate(out var value)) return;
        string calls = string.Join(" ", Tags.Calls);
        var expected = RunV8(code);
        Assert.Null(expected.Error);
        Assert.Equal(expected.Value, value.ToObject());
        Assert.Equal(expected.Calls, calls);
    }

    // What the documentation and the tutorial show has to run without V8.
    [NativeTheory]
    [InlineData("NpYes() || NpNo()")]
    [InlineData("[NpNum * 12, 36]")]
    [InlineData("[1, 0.85 + NpNum() * 0.15, 0.5 + NpNum() * 0.5, 1]")]
    [InlineData("0.55 + 0.45 * Math.sin(NpNum() * 4)")]
    [InlineData("NpJoin('Space') ? 1 : 0.3")]
    [InlineData("[NpInt() + Math.sin(NpNum() * 3) * 40, NpLong()]")]
    [InlineData("(Tag.NpYes(\"A\") ? ([Tag.NpSum(\"1\",\"0.92\"), 1]) : ([0, Tag.NpSum(\"2\")]))")]
    public void DocumentedFx_IsNative(string code) => Assert.True(TagExpression.Create(code, OvExpr.Statements)?.IsBound);

    [Fact]
    public void Texts_LookTheSameWithAndWithoutTheLibrary() {
        MainCore.V8 = v8;
        foreach (var (text, expected) in new[] {
            ("{clamp(NpNum / 144, 0, 1):0.00}", "0.09"),
            ("{NpNum() >= 60 ? \"<color=#4ADE80>OK</color>\" : \"<color=#F87171>LOW</color>\"}", "<color=#F87171>LOW</color>"),
            ("{round(NpNum, 1):0.00}", "12.30"),
            ("{floor(NpNum * 10) / 10:0.0}", "12.2"),
            ("{NpInt > 0}", "False"),
            ("{NpNegZero * 1}", "0"),
            ("{0 / NpNegZero}", "NaN"),
            ("{1 / NpNegZero}", "-Infinity"),
            ("{let e = 5; e * NpInt();}", "-35"),
            ("{NpNull() + 'x'}", "nullx"),
            ("{NpText() + '!'}", "Aé한🎵!"),
            ("{Missing + 1}", ""),
            ("{NpSum(1, 2) * 2 : F1}", "6.0"),
        }) {
            var parsed = Assert.Single(Parser.Parse(text));
            Assert.Equal(expected, ExprCore.CompilePlaceholder(parsed).Get());
        }
    }

    [NativeFact]
    public void Texts_UseTheValueOfATagWithoutParentheses() {
        MainCore.V8 = v8;
        string Run(string code) => ExprCore.Compile(code)();
        Assert.Equal("b", Run("NpNo ? 'a' : 'b'"));
        Assert.Equal("12.3", Run("NpNum.toFixed(1)"));
        Assert.Equal(Math.PI.ToString(CultureInfo.InvariantCulture), Run("pi"));
        // The same after the tag becomes a script's, which only V8 can call.
        var switching = ExprCore.Compile("NpSwitch ? 'a' : 'b'");
        Assert.Equal("", switching());
        TagManager.Set(new TagCore("NpSwitch", (ScriptObject)v8.Engine.Evaluate("(() => false)"), [], TagType.None));
        v8.Engine.Execute("globalThis.NpSwitch = () => Tag.NpSwitch();");
        Assert.Equal("b", ExprCore.Compile("NpSwitch ? 'a' : 'b'")());
    }

    [Fact]
    public void Fx_GivesTheSameWithAndWithoutTheLibrary() {
        MainCore.V8 = v8;
        FxConverters.RegisterDefaultConverters();
        static T Run<T>(string code, T fallback = default) {
            var fx = FxValue<T>.FromExpression(code);
            fx.StaticValue = fallback;
            var first = fx.Evaluate();
            Assert.Equal(first, fx.Evaluate());
            return first;
        }
        Assert.Equal(24.5f, Run<float>("NpNum() * 2"));
        Assert.Equal(1f, Run<float>("NpYes()"));
        Assert.Equal(42f, Run<float>("NpDigits()"));
        Assert.Equal(9f, Run("NpText()", 9f));
        Assert.Equal(9f, Run("NpNull()", 9f));
        Assert.Equal(9f, Run("nope", 9f));
        Assert.Equal(12, Run<int>("NpNum()"));
        Assert.Equal(9, Run("1e20", 9));
        Assert.True(Run<bool>("NpNum() > 3"));
        Assert.True(Run<bool>("NpNum()"));
        Assert.False(Run("NpText()", false));
        Assert.Equal(200, Run<byte>("100 * 2"));
        Assert.Equal(1.5m, Run<decimal>("1.5"));
        Assert.Equal("Aé한🎵1", Run<string>("NpText() + 1"));
        Assert.Equal("12.25", Run<string>("NpNum()"));
        Assert.Equal("True", Run<string>("NpYes()"));
        Assert.Equal(new Vector2(24.5f, 36), Run<Vector2>("[NpNum * 2, 36]"));
        Assert.Equal(new Color(1, 0, 12.25f, 1), Run<Color>("[NpYes(), NpNull(), NpNum()]"));
        Assert.Equal(new Color(1, 2, 3, 1), Run("[1, 2]", new Color(1, 2, 3, 1)));
        Assert.Equal(StringComparison.Ordinal, Run<StringComparison>("ordinal"));
        Assert.Equal(StringComparison.Ordinal, Run<StringComparison>("4"));
    }

    [Fact]
    public void Fx_FollowsItsTextAndTheTags() {
        MainCore.V8 = v8;
        var fx = FxValue<float>.FromExpression("1 + 1");
        Assert.Equal(2, fx.Evaluate());
        fx.Expression = "NpNum()";
        Assert.Equal(12.25f, fx.Evaluate());
        fx.Expression = "3";
        Assert.Equal(3, fx.Evaluate());
        fx.Expression = "";
        fx.StaticValue = 8;
        Assert.Equal(8, fx.Evaluate());
    }

    public static IEnumerable<object[]> Formats => new[] { "F0", "F1", "F2", "F3", "f6", "N0", "N2", "0", "0.0", "0.00", "0.##", "0.0#", "#,##0", "#,##0.00", "000", "P1", "E2", "G", "D4", "X" }.Select(f => new object[] { f });

    [Theory]
    [MemberData(nameof(Formats))]
    public void Numbers_LookLikeTheRuntimesOwn(string format) {
        var number = new NumberText(format);
        var random = new Random(3);
        string previous = null;
        for (int i = 0; i < 20000; i++) {
            double value = i switch {
                0 => 0, 1 => -0.0, 2 => 0.5, 3 => 1.005, 4 => 0.125, 5 => -0.001, 6 => 999999.9999999, 7 => 1e15, 8 => 1e300, 9 => 2.5, 10 => 1e13,
                _ => (random.NextDouble() - 0.4) * Math.Pow(10, random.Next(-3, 15)),
            };
            if (i % 5 == 0) value = Math.Round(value, random.Next(0, 7));
            if (format is not ("D4" or "X")) {
                Assert.Equal(value.ToString(format), previous = number.Format(value, previous));
                Assert.Equal(((float)value).ToString(format), previous = number.Format((float)value, previous));
            }
            int whole = random.Next(int.MinValue, int.MaxValue) >> random.Next(32);
            Assert.Equal(whole.ToString(format), previous = number.Format(whole, previous));
            Assert.Equal(((long)whole * whole).ToString(format), previous = number.Format((long)whole * whole, previous));
        }
    }

    [Fact]
    public void DecayingCounter_AddsUpTheRecentEvents() {
        var random = new Random(1);
        var counter = new TagImpl.DecayingCounter(64, 10);
        var times = new Queue<double>();
        double now = 0;
        for (int i = 0; i < 5000; i++) {
            now += random.NextDouble() * (random.Next(100) == 0 ? 15 : 0.3);
            if (random.Next(2) == 0) {
                counter.Add(now);
                times.Enqueue(now);
                if (times.Count > 64) times.Dequeue();
            }
            while (times.Count > 0 && now - times.Peek() > 10) times.Dequeue();
            Assert.Equal(times.Sum(t => Math.Exp(t - now)), counter.Sum(now), 9);
        }
    }

    [NativeFact]
    public void NativeIsMuchFasterThanV8() {
        const string code = "Math.max(NpNum() * 2, Math.round(NpInt() / 3)) + (NpSingle() > 0 ? Math.sqrt(NpLong()) : 0) | 0";
        var native = TagExpression.Create(code, OvExpr.Statements);
        const int rounds = 20000;
        double sink = 0;
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < rounds; i++) {
            native.TryEvaluate(out var value);
            sink += value.Number;
            Tags.Calls.Clear();
        }
        double nativeTime = watch.Elapsed.TotalNanoseconds / rounds;
        watch.Restart();
        for (int i = 0; i < rounds / 20; i++) {
            v8.TryEvaluateFx(code, out object value);
            sink += Convert.ToDouble(value);
            Tags.Calls.Clear();
        }
        double scriptTime = watch.Elapsed.TotalNanoseconds / (rounds / 20);
        output.WriteLine($"native {nativeTime:F0} ns, V8 {scriptTime:F0} ns ({sink})");
        Assert.True(nativeTime * 5 < scriptTime);
    }
}
