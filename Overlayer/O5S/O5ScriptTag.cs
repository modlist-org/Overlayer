using O5Script.Common;
using Overlayer.Tag.Core;
using System.Reflection;

namespace Overlayer.O5S;

/// <summary>One tag of a loaded script: evaluated at most once per frame, backed off while it fails.</summary>
internal sealed class O5ScriptTag : O5ScriptTagSource {
    // Well under a millisecond of interpreter time. Setup code gets the full limit.
    public const int StepLimit = 100_000;
    public const int MaxDepth = 32;
    // Same cool-down as Fx scripts (V8Manager).
    public const int StepLimitBackoffMilliseconds = 5000;
    public const int ErrorRetryMilliseconds = 250;
    public const int ErrorStreakLimit = 10;

    [ThreadStatic] private static int depth;

    private readonly O5ScriptUnit unit;
    private readonly int index;
    // Only the evaluating thread writes it.
    private readonly O5Value[] hostValues;
    private readonly object gate = new();

    private int evaluatingThread;
    private bool hasFrame;
    private int frame;
    private bool succeeded;
    private double number;
    private string text;
    private int errorStreak;
    private long retryAt = long.MinValue;
    private volatile O5ScriptTag successor;

    public string Name { get; }
    public TagCore Core { get; }
    public override Type ReturnType { get; }
    /// <summary>Why the tag currently fails, or null.</summary>
    public string Error { get; private set; }

    public O5ScriptTag(O5ScriptUnit unit, int index) {
        this.unit = unit;
        this.index = index;
        Name = unit.Program.Tags[index];
        ReturnType = unit.Program.TagTypes[index] switch {
            O5StaticType.Num => typeof(double),
            O5StaticType.Str => typeof(string),
            _ => typeof(object),
        };
        hostValues = new O5Value[unit.Program.HostTags.Count];
        Core = new TagCore(Name, this);
    }

    /// <summary>Texts and graphs compiled against this tag keep working after a reload.</summary>
    public void ReplaceWith(O5ScriptTag next) => successor = next;

    private O5ScriptTag Latest() {
        var next = successor;
        if (next == null) {
            return this;
        }
        while (next.successor is { } later) {
            next = later;
        }
        successor = next;
        return next;
    }

    public override bool TryEvaluate(out double number, out string text) => Read(out number, out text) == O5ReadResult.Ok;

    /// <summary><see cref="O5ReadResult.Recursion"/> means this tag was not run: it is already running, or the chain of tags is too deep.</summary>
    public O5ReadResult Read(out double number, out string text) => Latest().ReadCore(out number, out text);

    private O5ReadResult ReadCore(out double resultNumber, out string resultText) {
        resultNumber = 0.0;
        resultText = null;
        int thread = Environment.CurrentManagedThreadId;
        int now = unit.Env.Frame();
        lock (gate) {
            if (evaluatingThread == thread) {
                return O5ReadResult.Recursion;
            }
            // No waiting for another thread: it may be waiting for a lock (V8) this one holds.
            if (evaluatingThread != 0 || (hasFrame && frame == now)) {
                return Cached(out resultNumber, out resultText);
            }
            if (depth >= MaxDepth) {
                return O5ReadResult.Recursion;
            }
            if (retryAt != long.MinValue && unit.Env.Milliseconds() < retryAt) {
                Store(now, false, 0.0, null);
                return O5ReadResult.Failed;
            }
            evaluatingThread = thread;
        }

        bool ok = false;
        double value = 0.0;
        string str = null;
        string error = null;
        bool stepLimit = false;
        depth++;
        try {
            ok = Run(out value, out str, out error, out stepLimit);
        } catch (Exception e) {
            error = (e is TargetInvocationException { InnerException: { } inner } ? inner : e).Message;
        } finally {
            depth--;
            bool report;
            lock (gate) {
                evaluatingThread = 0;
                Store(now, ok, value, str);
                report = Record(ok, error, stepLimit);
            }
            if (report) {
                unit.Env.Warn($"[O5Script] {unit.FileName}: tag '{Name}' failed: {error}");
            }
        }
        resultNumber = value;
        resultText = str;
        return ok ? O5ReadResult.Ok : O5ReadResult.Failed;
    }

    private bool Run(out double value, out string str, out string error, out bool stepLimit) {
        value = 0.0;
        str = null;
        stepLimit = false;
        if (!unit.ReadHosts(index, hostValues, out error)) {
            return false;
        }
        var result = unit.Program.EvalTag(index, hostValues, out var status);
        unit.DrainDebugOutput();
        if (status != O5RunStatus.Ok) {
            // Invalid: the script was unloaded, which is not the script's error.
            error = status == O5RunStatus.Invalid ? null : status.ToString();
            stepLimit = status == O5RunStatus.StepLimitExceeded;
            return false;
        }
        value = result.Num;
        str = result.Type == O5Type.Str ? result.Str ?? string.Empty : null;
        return true;
    }

    private O5ReadResult Cached(out double resultNumber, out string resultText) {
        resultNumber = number;
        resultText = text;
        return succeeded ? O5ReadResult.Ok : O5ReadResult.Failed;
    }

    private void Store(int now, bool ok, double value, string str) {
        hasFrame = true;
        frame = now;
        succeeded = ok;
        number = ok ? value : 0.0;
        text = ok ? str : null;
    }

    /// <summary>Returns true when this failure starts a streak and should be logged.</summary>
    private bool Record(bool ok, string error, bool stepLimit) {
        if (ok) {
            errorStreak = 0;
            retryAt = long.MinValue;
            Error = null;
            return false;
        }
        // The tag it reads failed and already reported why.
        if (error == null) {
            return false;
        }
        Error = error;
        errorStreak = Math.Min(errorStreak + 1, ErrorStreakLimit);
        if (stepLimit) {
            retryAt = unit.Env.Milliseconds() + StepLimitBackoffMilliseconds;
        } else if (errorStreak >= ErrorStreakLimit) {
            retryAt = unit.Env.Milliseconds() + ErrorRetryMilliseconds;
        }
        return errorStreak == 1;
    }
}
