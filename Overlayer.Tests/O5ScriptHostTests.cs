using O5Script;
using Overlayer.Native;
using Overlayer.O5S;
using Overlayer.Overlay;
using Overlayer.Tag.Compile;
using Overlayer.Tag.Core;
using Overlayer.TextEngine.Parse;
using Xunit;

namespace Overlayer.Tests;

public sealed class O5ScriptFactAttribute : FactAttribute {
    public O5ScriptFactAttribute() => Skip = O5ScriptEngine.IsAvailable ? null : "O5Script has no native library for this OS";

    public bool NeedsOverlayerNative {
        get => false;
        set => Skip ??= value ? NativeLib.SkipReason : null;
    }
}

[Collection("ExprCore.TagLookupProvider")]
public sealed class O5ScriptHostTests : IDisposable {
    private enum Grade { Low, High }

    private static double bpm;
    private static string title;
    private static int hiddenReads;
    private static Func<object> nested;

    public static double Bpm() => bpm;
    public static string Title() => title;
    private static Grade CurrentGrade() => Grade.High;
    public static bool Playing() => true;
    public static double Scaled(double by) => bpm * by;
    public static double Hidden() => ++hiddenReads;
    public static object Nested() => nested();

    private readonly Dictionary<string, TagCore> tags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> files = new(StringComparer.Ordinal);
    private readonly List<string> touched = [];
    private readonly List<string> logs = [];
    private readonly List<string> warnings = [];
    private readonly O5ScriptHost host;
    private int frame = 1;
    private long now = 1000;

    public O5ScriptHostTests() {
        bpm = 180;
        title = "Song";
        hiddenReads = 0;
        nested = () => 0.0;
        foreach (string name in new[] { nameof(Bpm), nameof(Title), nameof(CurrentGrade), nameof(Playing), nameof(Scaled), nameof(Hidden), nameof(Nested) }) {
            AddGameTag(name, name);
        }
        ExprCore.TagLookupProvider = Find;
        host = new O5ScriptHost(new O5ScriptEnvironment {
            Lookup = Find,
            Swap = (remove, add) => {
                foreach (var tag in remove) {
                    if (tags.TryGetValue(tag.Name, out var current) && current == tag) {
                        tags.Remove(tag.Name);
                    }
                }
                foreach (var tag in add) {
                    tags.TryAdd(tag.Name, tag);
                }
            },
            Touch = touched.Add,
            Frame = () => frame,
            Milliseconds = () => now,
            Log = logs.Add,
            Warn = warnings.Add,
        });
    }

    public void Dispose() => host.Dispose();

    private bool Find(string name, out TagCore tag) => tags.TryGetValue(name, out tag);

    private void AddGameTag(string name, string method) => tags[name] = new TagCore(name,
        typeof(O5ScriptHostTests).GetMethod(method, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!, TagType.None);

    private bool Load(string source, string file = "main.o5s") {
        files[file] = source;
        return Reload();
    }

    private bool Reload() => host.Commit(host.Prepare(files.Select(pair => (pair.Key, pair.Value))));

    private object Value(string tag) => tags[tag].Invoke();

    private object NextFrame(string tag) {
        frame++;
        return Value(tag);
    }

    private string Render(string name, string format = null) {
        string raw = format == null ? $"{{{name}}}" : $"{{{name}:{format}}}";
        var compiled = Compiler.Compile(tags[name], new ParsedTag(raw, name, format, 0, raw.Length));
        Assert.True(compiled.IsValid);
        return compiled.Get();
    }

    private O5ScriptDiagnosticId[] Problems => [.. host.Diagnostics.Select(d => d.Id)];

    // ---- Host tags ----

    [O5ScriptFact]
    public void HostTags_AreReadAndTouched() {
        Load("tag Double => #Bpm * 2;");
        Assert.Equal(360.0, Value("Double"));
        Assert.Contains("Bpm", touched);
        bpm = 200;
        Assert.Equal(400.0, NextFrame("Double"));
        Assert.Empty(host.Diagnostics);
    }

    [O5ScriptFact]
    public void HostTags_KeepTheirType() {
        Load("tag Text => \"{#Title}/{#CurrentGrade}/{#Playing}\"; tag IsSong => #Title == \"Song\" ? 1 : 0;");
        Assert.Equal("Song/High/1", Value("Text"));
        Assert.Equal(1.0, Value("IsSong"));
        title = null;
        Assert.Equal("/High/1", NextFrame("Text"));
    }

    [O5ScriptFact]
    public void MisusedStringHostTag_IsACompileError() {
        Load("// Title is text\ntag Bad => #Title * 2;");
        var problem = Assert.Single(host.Diagnostics);
        Assert.Equal(O5ScriptDiagnosticId.CompileError, problem.Id);
        Assert.Equal(["TypeMismatch", 2], problem.Data);
        Assert.False(tags.ContainsKey("Bad"));
    }

    [O5ScriptFact]
    public void OnlyHostTagsTheTagUses_AreRead() {
        Load("tag Plain => #Bpm; tag Other => #Hidden;");
        Value("Plain");
        Assert.Equal(0, hiddenReads);
        Value("Other");
        Assert.Equal(1, hiddenReads);
    }

    [O5ScriptFact]
    public void MissingAndUnusableHostTags_AreReported() {
        Load("tag A => #Nope; tag B => #Scaled;");
        Assert.Equal([O5ScriptDiagnosticId.MissingHostTag, O5ScriptDiagnosticId.HostTagNeedsArguments], Problems);
        Assert.False(host.Diagnostics[0].IsError);
        Assert.Equal(0.0, Value("A"));
        Assert.Equal(0.0, Value("B"));
    }

    [O5ScriptFact]
    public void Rebind_FollowsReplacedTags_AndAsksForARetype() {
        Load("tag A => #Later;");
        Assert.Equal(typeof(object), tags["A"].ReturnType);

        AddGameTag("Later", nameof(Title));
        Assert.True(host.Rebind());
        Assert.Equal("Song", NextFrame("A"));
        Assert.True(Reload());
        Assert.Equal(typeof(string), tags["A"].ReturnType);
        Assert.False(host.Rebind());
        Assert.Empty(host.Diagnostics);
    }

    [O5ScriptFact]
    public void Scripts_ReadEachOthersTags_InAnyOrder() {
        files["a.o5s"] = "tag Outer => #Inner + \"!\"; tag Sum => #Number + 1;";
        files["b.o5s"] = "tag Inner => #Title; tag Number => 41;";
        Reload();
        Assert.Empty(host.Diagnostics);
        Assert.Equal("Song!", Value("Outer"));
        Assert.Equal(42.0, Value("Sum"));
    }

    // ---- Result types and rendering ----

    [O5ScriptFact]
    public void ResultTypes_ArePerTag() {
        Load("tag N => 1.5; tag S => \"text\"; tag D => #Bpm > 100 ? \"fast\" : 0;");
        Assert.Equal(typeof(double), tags["N"].ReturnType);
        Assert.Equal(typeof(string), tags["S"].ReturnType);
        Assert.Equal(typeof(object), tags["D"].ReturnType);
        Assert.Equal("1.5", Render("N"));
        Assert.Equal("1.50", Render("N", "0.00"));
        Assert.Equal("text", Render("S"));
        Assert.Equal("fast", Render("D"));
        bpm = 1;
        frame++;
        Assert.Equal("0", Render("D"));
        Assert.Equal("0.0", Render("D", "0.0"));
    }

    [O5ScriptFact]
    public void NumberFormat_OnAStringTag_IsRejected() {
        Load("tag S => \"text\";");
        Assert.False(Compiler.Compile(tags["S"], new ParsedTag("{S:0.00}", "S", "0.00", 0, 8)).IsValid);
    }

    [O5ScriptFact(NeedsOverlayerNative = true)]
    public void NumericTags_StayOnTheNativePaths() {
        Load("tag N => #Bpm / 2;");
        var compiled = ExprCore.CompilePlaceholder(new ParsedTag("{N + 10}", "N + 10", (string)null, 0, 8));
        Assert.True(compiled.IsValid);
        Assert.Equal("100", compiled.Get());

        using var graph = new GraphExpressionEngine(Find);
        graph.Compile("N * 2");
        Assert.Equal(GraphExpressionEngine.EngineKind.ZigNative, graph.Kind);
        Assert.True(graph.Evaluate(0f, out float value));
        Assert.Equal(180f, value);

        // The graph keeps its getter, so it must reach the reloaded script.
        Load("tag N => #Bpm;");
        frame++;
        Assert.True(graph.Evaluate(1f, out value));
        Assert.Equal(360f, value);
    }

    // ---- Evaluation ----

    [O5ScriptFact]
    public void SetupRunsOnce_AndTagsRunOncePerFrame() {
        Load("sta start = #Bpm; sta runs = 0; tag Runs => { runs += 1; runs } tag Start => start;");
        bpm = 1;
        Assert.Equal(180.0, Value("Start"));
        Assert.Equal(1.0, Value("Runs"));
        Assert.Equal(1.0, Value("Runs"));
        Assert.Equal("1", Render("Runs"));
        Assert.Equal(2.0, NextFrame("Runs"));
    }

    [O5ScriptFact]
    public void Recursion_FailsInsteadOfLooping() {
        Load("tag A => #B + 1; tag B => #A + 1;");
        Assert.Null(Value("A"));
        Assert.Equal("", Render("A"));
        Assert.Contains(warnings, w => w.Contains("recursion"));
        Assert.Contains(O5ScriptDiagnosticId.RuntimeError, Problems);
    }

    [O5ScriptFact]
    public void TagsOfOneScript_MayReadEachOther() {
        Load("tag Base => 1; tag Next => #Base + 1;");
        Assert.Equal(2.0, Value("Next"));
        Assert.Empty(warnings);
    }

    [O5ScriptFact]
    public void ChainsDeeperThanTheLimit_Fail() {
        string chain = "tag T0 => 1;";
        for (int i = 1; i <= O5ScriptTag.MaxDepth; i++) {
            chain += $" tag T{i} => #T{i - 1} + 1;";
        }
        Load(chain);
        Assert.Equal((double)O5ScriptTag.MaxDepth, Value($"T{O5ScriptTag.MaxDepth - 1}"));
        frame++;
        Assert.Null(Value($"T{O5ScriptTag.MaxDepth}"));
        Assert.Single(warnings);
    }

    [O5ScriptFact]
    public void Recursion_ThroughAGameTag_Fails() {
        Load("tag Loop => #Nested == 0 ? 1 : 2;");
        nested = () => Value("Loop");
        Assert.Equal(1.0, Value("Loop"));
        Assert.Equal(1.0, NextFrame("Loop"));
    }

    // ---- Failures ----

    [O5ScriptFact]
    public void StepLimit_BacksOffForFiveSeconds() {
        Load("sta runs = 0; tag Hang => { runs += 1; lop tru {} } tag Runs => runs;");
        Assert.Null(Value("Hang"));
        Assert.Equal("", Render("Hang"));
        now += O5ScriptTag.StepLimitBackoffMilliseconds - 1;
        Assert.Null(NextFrame("Hang"));
        Assert.Equal(1.0, Value("Runs"));
        now += 1;
        Assert.Null(NextFrame("Hang"));
        Assert.Equal(2.0, Value("Runs"));
        Assert.Contains("StepLimitExceeded", Assert.Single(warnings));
    }

    [O5ScriptFact]
    public void RepeatedErrors_AreRetriedLessOften_AndLoggedOncePerStreak() {
        const string source = """
            sta runs = 0;
            tag Pick => { runs += 1; let a = [1, 2]; a[#Bpm] }
            tag Runs => runs;
            """;
        bpm = 5;
        Load(source);
        for (int i = 0; i < O5ScriptTag.ErrorStreakLimit; i++) {
            Assert.Null(NextFrame("Pick"));
        }
        Assert.Null(NextFrame("Pick"));
        Assert.Equal((double)O5ScriptTag.ErrorStreakLimit, Value("Runs"));
        Assert.Contains("OutOfBounds", Assert.Single(warnings));

        bpm = 1;
        now += O5ScriptTag.ErrorRetryMilliseconds;
        Assert.Equal(2.0, NextFrame("Pick"));
        Assert.Empty(host.Diagnostics);

        bpm = 5;
        Assert.Null(NextFrame("Pick"));
        Assert.Equal(2, warnings.Count);
    }

    [O5ScriptFact]
    public void FailedDependency_FailsQuietly_AndCountsAsZeroInExpressions() {
        bpm = 5;
        Load("tag Bad => { let a = [1]; a[#Bpm] } tag Uses => #Bad + 1;");
        Assert.Null(Value("Uses"));
        Assert.Contains("'Bad'", Assert.Single(warnings));
        if (OvNative.IsAvailable) Assert.Equal("1", ExprCore.Compile("Bad + 1")());
    }

    [O5ScriptFact]
    public void DebugOutput_IsLogged_AndRepeatsAreNot() {
        Load("con Dbg = @(\"std.dbg\"); tag T => { Dbg.out(#Bpm); 1 }");
        for (int i = 0; i < 100; i++) {
            Assert.Equal(1.0, NextFrame("T"));
        }
        Assert.Equal("[O5Script] main.o5s: 180", Assert.Single(logs));
        bpm = 90;
        NextFrame("T");
        Assert.Equal(2, logs.Count);
    }

    // ---- Reload ----

    [O5ScriptFact]
    public void FailedReload_KeepsThePreviousVersion() {
        Load("sta runs = 0; tag T => { runs += 1; runs }");
        Value("T");

        Assert.False(Load("tag T => ;"));
        Assert.Equal([O5ScriptDiagnosticId.CompileError], Problems);
        Assert.Equal(2.0, NextFrame("T"));

        bpm = 9;
        Assert.False(Load("let a = [1]; a[#Bpm]; tag T => 0;"));
        Assert.Equal([O5ScriptDiagnosticId.SetupFailed], Problems);
        Assert.Equal(3.0, NextFrame("T"));

        files["main.o5s"] = null;
        Assert.False(Reload());
        Assert.Equal([O5ScriptDiagnosticId.ReadFailed], Problems);
        Assert.Equal(4.0, NextFrame("T"));

        Assert.True(Load("tag T => 7;"));
        Assert.Empty(host.Diagnostics);
        Assert.Equal(7.0, NextFrame("T"));
    }

    [O5ScriptFact]
    public void Reload_KeepsTheStateOfUnchangedScripts() {
        Load("sta runs = 0; tag Runs => { runs += 1; runs }", "a.o5s");
        Value("Runs");
        Assert.True(Load("tag New => 1;", "b.o5s"));
        Assert.Equal(2.0, NextFrame("Runs"));
        Assert.False(Reload());
    }

    [O5ScriptFact]
    public void CompiledText_FollowsTheReload() {
        Load("tag T => 1;");
        var text = Compiler.Compile(tags["T"], new ParsedTag("{T}", "T", (string)null, 0, 3));
        Assert.Equal("1", text.Get());
        Load("tag T => 2;");
        Load("tag T => 3;");
        frame++;
        Assert.Equal("3", text.Get());
    }

    [O5ScriptFact]
    public void DeletedScript_LosesItsTags() {
        Load("tag T => 1;");
        var old = tags["T"];
        files.Clear();
        Assert.True(Reload());
        Assert.False(tags.ContainsKey("T"));
        Assert.Empty(host.ScriptFiles);
        frame++;
        Assert.Null(old.Invoke());
        Assert.Empty(warnings);
    }

    [O5ScriptFact]
    public void ExistingTags_AreNeverReplaced_AndFreedNamesAreTaken() {
        Load("tag Bpm => 1; tag Own => 2;");
        Assert.Equal([O5ScriptDiagnosticId.DuplicateTag], Problems);
        Assert.Equal(180.0, Value("Bpm"));
        Assert.Equal(2.0, Value("Own"));

        tags.Remove("Bpm");
        host.Rebind();
        Assert.Equal(1.0, Value("Bpm"));
        Assert.Empty(host.Diagnostics);
    }

    [O5ScriptFact]
    public void Dispose_RemovesTags_AndStopsLateReloads() {
        Load("tag T => 1;");
        var tag = tags["T"];
        var draft = host.Prepare([("other.o5s", "tag U => 1;")]);
        host.Dispose();
        Assert.False(tags.ContainsKey("T"));
        Assert.Null(tag.Invoke());
        Assert.False(host.Commit(draft));
        Assert.False(tags.ContainsKey("U"));
        Assert.Empty(host.ScriptFiles);
    }

    [O5ScriptFact]
    public void ParallelReads_RunTheTagOncePerFrame() {
        Load("sta runs = 0; tag T => { runs += 1; runs }");
        for (int i = 1; i <= 50; i++) {
            frame++;
            Parallel.For(0, 8, _ => Value("T"));
            Assert.Equal((double)i, Value("T"));
        }
        Assert.Empty(warnings);
    }
}
