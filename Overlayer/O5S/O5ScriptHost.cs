using O5Script;
using O5Script.Common;
using Overlayer.Tag.Core;

namespace Overlayer.O5S;

/// <summary>
/// The set of loaded scripts. <see cref="Prepare"/> compiles off the main thread
/// without touching what is live; <see cref="Commit"/> swaps the result in.
/// Callers serialize Prepare/Commit pairs.
/// </summary>
internal sealed class O5ScriptHost(O5ScriptEnvironment env) : IDisposable {
    // Types only narrow from pass to pass, so this is a safety net.
    private const int MaxTypePasses = 8;

    private volatile Dictionary<string, O5ScriptUnit> units = new(StringComparer.Ordinal);
    private volatile O5ScriptDiagnostic[] loadErrors = [];
    private volatile O5ScriptDiagnostic[] bindingErrors = [];
    private bool disposed;

    public sealed class Draft {
        internal readonly Dictionary<string, O5ScriptUnit> Compiled = new(StringComparer.Ordinal);
        internal readonly HashSet<string> Files = new(StringComparer.Ordinal);
        internal readonly List<O5ScriptDiagnostic> Errors = [];
    }

    public IReadOnlyList<string> ScriptFiles => [.. units.Keys.OrderBy(file => file, StringComparer.OrdinalIgnoreCase)];

    public IReadOnlyList<string> FileTags(string filePath) =>
        units.TryGetValue(filePath, out var unit) ? [.. unit.Tags.Select(tag => tag.Name)] : [];

    public IReadOnlyList<O5ScriptDiagnostic> Diagnostics {
        get {
            List<O5ScriptDiagnostic> all = [.. loadErrors, .. bindingErrors];
            foreach (var unit in units.Values) {
                foreach (var tag in unit.Tags) {
                    if (tag.Error is { } error) {
                        all.Add(new O5ScriptDiagnostic(O5ScriptDiagnosticId.RuntimeError, unit.FilePath, tag.Name, error));
                    }
                }
            }
            return all;
        }
    }

    /// <summary>Compiles new and changed files. A null source means the file could not be read.</summary>
    public Draft Prepare(IEnumerable<(string Path, string Source)> files) {
        var draft = new Draft();
        var live = units;
        var pending = new List<(string Path, string Source)>();
        foreach (var file in files) {
            draft.Files.Add(file.Path);
            if (file.Source == null) {
                draft.Errors.Add(new O5ScriptDiagnostic(O5ScriptDiagnosticId.ReadFailed, file.Path));
            } else if (!live.TryGetValue(file.Path, out var unit) || unit.Source != file.Source || TypesDiffer(unit)) {
                pending.Add(file);
            }
        }

        // Scripts may read each other's tags, whose types are only known once compiled.
        var types = new Dictionary<string, O5StaticType>(StringComparer.Ordinal);
        O5StaticType TypeOf(string name) {
            var tag = env.Find(name);
            if (tag != null && !tag.IsO5Script) {
                return O5HostBinding.TypeOf(tag);
            }
            if (types.TryGetValue(name, out var type)) {
                return type;
            }
            bool replaced = pending.Any(file => live.TryGetValue(file.Path, out var unit) && unit.Tags.Any(t => t.Core == tag));
            return replaced ? O5StaticType.Dynamic : O5HostBinding.TypeOf(tag);
        }
        for (int pass = 0; pass < MaxTypePasses; pass++) {
            bool changed = false;
            foreach (var file in pending.ToArray()) {
                if (draft.Compiled.TryGetValue(file.Path, out var previous)) {
                    if (!previous.TypesDiffer(TypeOf)) {
                        continue;
                    }
                    previous.Dispose();
                    draft.Compiled.Remove(file.Path);
                }
                changed = true;
                try {
                    draft.Compiled[file.Path] = new O5ScriptUnit(env, file.Path, file.Source, TypeOf);
                } catch (O5CompileException e) {
                    draft.Errors.Add(new O5ScriptDiagnostic(O5ScriptDiagnosticId.CompileError, file.Path, e.Error, e.Line));
                    pending.Remove(file);
                }
            }
            if (!changed) {
                break;
            }
            types.Clear();
            foreach (var unit in draft.Compiled.Values) {
                foreach (var tag in unit.Tags) {
                    if (!types.ContainsKey(tag.Name)) {
                        types.Add(tag.Name, O5HostBinding.TypeOf(tag.Core));
                    }
                }
            }
        }
        return draft;
    }

    // Unknown tags keep the type a script already has: JS tags are briefly gone while JS reloads.
    private bool TypesDiffer(O5ScriptUnit unit) {
        for (int i = 0; i < unit.Program.HostTags.Count; i++) {
            var tag = env.Find(unit.Program.HostTags[i]);
            if (tag != null && O5HostBinding.TypeOf(tag) != unit.Program.HostTagTypes[i]) {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Main thread only. Runs the new scripts' top-level code, then replaces the
    /// old ones. A file that failed keeps its previous version. Returns whether
    /// the set of scripts changed.
    /// </summary>
    public bool Commit(Draft draft) {
        if (disposed) {
            Discard(draft);
            return false;
        }

        var errors = draft.Errors;
        var added = new Dictionary<string, TagCore>(StringComparer.Ordinal);
        foreach (var tag in draft.Compiled.Values.SelectMany(unit => unit.Tags)) {
            if (!added.ContainsKey(tag.Name)) {
                added.Add(tag.Name, tag.Core);
            }
        }
        TagCore FindNew(string name) {
            var tag = env.Find(name);
            return (tag == null || tag.IsO5Script) && added.TryGetValue(name, out var own) ? own : tag;
        }
        foreach (var unit in draft.Compiled.Values) {
            unit.Bind(FindNew);
        }
        foreach (var unit in draft.Compiled.Values.ToArray()) {
            string failure;
            try {
                failure = unit.RunSetup();
            } catch (Exception e) {
                failure = e.Message;
            }
            if (failure != null) {
                errors.Add(new O5ScriptDiagnostic(O5ScriptDiagnosticId.SetupFailed, unit.FilePath, failure));
                draft.Compiled.Remove(unit.FilePath);
                unit.Dispose();
            }
        }

        var next = new Dictionary<string, O5ScriptUnit>(draft.Compiled, StringComparer.Ordinal);
        var retired = new List<O5ScriptUnit>();
        foreach (var pair in units) {
            if (next.ContainsKey(pair.Key) || !draft.Files.Contains(pair.Key)) {
                retired.Add(pair.Value);
            } else {
                next.Add(pair.Key, pair.Value);
            }
        }
        loadErrors = [.. errors];
        if (draft.Compiled.Count == 0 && retired.Count == 0) {
            return false;
        }

        units = next;
        env.Swap([.. retired.SelectMany(unit => unit.Tags).Select(tag => tag.Core)],
            [.. draft.Compiled.Values.SelectMany(unit => unit.Tags).Select(tag => tag.Core)]);
        foreach (var tag in retired.SelectMany(unit => unit.Tags)) {
            if (env.Find(tag.Name)?.Script is O5ScriptTag current && current != tag) {
                tag.ReplaceWith(current);
            }
        }
        Rebind();
        foreach (var unit in retired) {
            unit.Dispose();
        }
        return true;
    }

    /// <summary>
    /// Main thread only. Points every script at the current tags. Returns true when
    /// a host tag changed type, which needs another <see cref="Prepare"/>.
    /// </summary>
    public bool Rebind() {
        if (disposed) {
            return false;
        }
        var live = units;
        TagCore[] lost = [.. live.Values.SelectMany(unit => unit.Tags).Where(tag => env.Find(tag.Name) == null).Select(tag => tag.Core)];
        if (lost.Length > 0) {
            env.Swap([], lost);
        }

        bool retype = false;
        var errors = new List<O5ScriptDiagnostic>();
        foreach (var unit in live.Values) {
            unit.Bind(env.Find);
            retype |= TypesDiffer(unit);
            foreach (string name in unit.Program.HostTags) {
                var tag = env.Find(name);
                if (!O5HostBinding.IsUsable(tag)) {
                    errors.Add(new O5ScriptDiagnostic(
                        tag == null ? O5ScriptDiagnosticId.MissingHostTag : O5ScriptDiagnosticId.HostTagNeedsArguments,
                        unit.FilePath, name));
                }
            }
            foreach (var tag in unit.Tags) {
                if (env.Find(tag.Name) != tag.Core) {
                    errors.Add(new O5ScriptDiagnostic(O5ScriptDiagnosticId.DuplicateTag, unit.FilePath, tag.Name));
                }
            }
        }
        bindingErrors = [.. errors];
        return retype;
    }

    private static void Discard(Draft draft) {
        foreach (var unit in draft.Compiled.Values) {
            unit.Dispose();
        }
        draft.Compiled.Clear();
    }

    public void Dispose() {
        if (disposed) {
            return;
        }
        disposed = true;
        var live = units;
        units = new Dictionary<string, O5ScriptUnit>(StringComparer.Ordinal);
        env.Swap([.. live.Values.SelectMany(unit => unit.Tags).Select(tag => tag.Core)], []);
        foreach (var unit in live.Values) {
            unit.Dispose();
        }
    }
}
