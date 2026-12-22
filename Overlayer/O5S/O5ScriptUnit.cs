using O5Script;
using O5Script.Common;

namespace Overlayer.O5S;

/// <summary>One compiled .o5s file: its program, its tags and what its host tags read.</summary>
internal sealed class O5ScriptUnit : IDisposable {
    private volatile O5HostBinding[] hosts = [];
    private string lastDebugOutput;
    // Per tag, then the top-level code: the host tags a run can reach.
    private readonly int[][] reads;
    // Only `std.dbg` can write output, and a script has to name it to get it.
    private readonly bool usesDebug;

    public O5ScriptEnvironment Env { get; }
    public string FilePath { get; }
    public string FileName => Path.GetFileName(FilePath);
    public string Source { get; }
    public O5ScriptProgram Program { get; }
    public O5ScriptTag[] Tags { get; }

    /// <exception cref="O5CompileException">The source does not compile.</exception>
    public O5ScriptUnit(O5ScriptEnvironment env, string filePath, string source, Func<string, O5StaticType> hostType) {
        Env = env;
        FilePath = filePath;
        Source = source;
        Program = O5ScriptEngine.Compile(source, hostType);
        usesDebug = source.IndexOf("dbg", StringComparison.OrdinalIgnoreCase) >= 0;
        reads = new int[Program.Tags.Count + 1][];
        for (int tag = 0; tag < reads.Length; tag++) {
            reads[tag] = [.. Enumerable.Range(0, Program.HostTags.Count)
                .Where(host => tag == Program.Tags.Count ? Program.MainUsesHost(host) : Program.TagUsesHost(tag, host))];
        }
        Tags = new O5ScriptTag[Program.Tags.Count];
        for (int i = 0; i < Tags.Length; i++) {
            Tags[i] = new O5ScriptTag(this, i);
        }
    }

    /// <summary>Whether compiling again with <paramref name="hostType"/> could change the result types.</summary>
    public bool TypesDiffer(Func<string, O5StaticType> hostType) {
        for (int i = 0; i < Program.HostTags.Count; i++) {
            if (hostType(Program.HostTags[i]) != Program.HostTagTypes[i]) {
                return true;
            }
        }
        return false;
    }

    public void Bind(Func<string, Overlayer.Tag.Core.TagCore> find) {
        var current = hosts;
        var next = new O5HostBinding[Program.HostTags.Count];
        for (int i = 0; i < next.Length; i++) {
            string name = Program.HostTags[i];
            var tag = find(name);
            // Compiling a reader is slow, and most tags stay when some other tag changes.
            next[i] = i < current.Length && current[i].Tag == tag ? current[i] : new O5HostBinding(name, Program.HostTagTypes[i], tag);
        }
        hosts = next;
    }

    /// <summary>Runs the top-level code once, which initializes <c>sta</c> variables. Returns why it failed, or null.</summary>
    public string RunSetup() {
        var values = new O5Value[Program.HostTags.Count];
        if (!ReadHosts(-1, values, out string error)) {
            return error ?? "A tag it reads failed";
        }
        Program.Execute(values, out var status);
        DrainDebugOutput();
        Program.SetStepLimit(O5ScriptTag.StepLimit);
        return status == O5RunStatus.Ok ? null : status.ToString();
    }

    /// <summary>Reads only the host tags the entry point can reach. <paramref name="tagIndex"/> -1 is the top-level code.</summary>
    public bool ReadHosts(int tagIndex, O5Value[] values, out string error) {
        error = null;
        var current = hosts;
        if (current.Length == 0) {
            return true;
        }
        foreach (int i in reads[tagIndex < 0 ? reads.Length - 1 : tagIndex]) {
            var result = current[i].Read(Env, out values[i]);
            if (result == O5ReadResult.Ok) {
                continue;
            }
            if (result == O5ReadResult.Recursion) {
                error = $"Tag recursion through #{current[i].Name}";
            }
            return false;
        }
        return true;
    }

    // The buffer is shared by every script on the thread and fails scripts once
    // full, so it is emptied after each run. A per-frame repeat is logged once.
    public void DrainDebugOutput() {
        if (!usesDebug) {
            return;
        }
        string output = O5ScriptEngine.DrainDebugOutput();
        if (output.Length == 0 || output == lastDebugOutput) {
            return;
        }
        lastDebugOutput = output;
        Env.Log($"[O5Script] {FileName}: {output.TrimEnd('\n')}");
    }

    public void Dispose() => Program.Dispose();
}
