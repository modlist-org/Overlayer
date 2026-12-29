using Overlayer.Core;
using Overlayer.Tag.Runtime;
using System.Collections.Concurrent;
using System.Reflection;
using static Overlayer.Overlay.OvObject;

namespace Overlayer.Tag.Core;

public static class TagManager {
    static TagManager() {
        ExprCore.TagLookupProvider = TryGet;
    }

    private static readonly object _lock = new();

    private static readonly HashSet<Assembly> _registeredAssemblies = [];
    private static volatile Dictionary<string, TagCore> _tags = [];

    public static int Count => _tags.Count;

    /// <summary>Changes identity whenever the set of global tags does.</summary>
    internal static object Snapshot => _version;
    // Replaced after the tags themselves: who reads it first never keeps an old tag for the new version.
    private static volatile object _version = new();

    // Changes of an open batch, null for a removed tag. Every thread sees them at once, as a script may use a tag
    // right after it registers it; only the copy of the whole set and the cache reset wait for the end.
    private static volatile ConcurrentDictionary<string, TagCore> _pending;
    private static int _openBatches;

    /// <summary>Until this is disposed, <see cref="Set"/> and <see cref="Unregister"/> are cheap per tag.</summary>
    internal static IDisposable Batch() {
        lock (_lock) {
            _openBatches++;
            _pending ??= new(StringComparer.Ordinal);
        }
        return new OpenBatch();
    }

    private sealed class OpenBatch : IDisposable {
        public void Dispose() {
            int changes;
            lock (_lock) {
                if (--_openBatches > 0) {
                    return;
                }
                changes = _pending.Count;
                if (changes > 0) {
                    Publish(CopyTags());
                }
                _pending = null;
            }
            if (changes > 0) {
                TagCache.Instance.Clear();
                Changed?.Invoke();
                MainCore.Log.Msg($"[{nameof(TagManager)}] {changes} tags updated. Total tags: {_tags.Count}");
            }
        }
    }

    // Both with _lock held.
    private static Dictionary<string, TagCore> CopyTags() {
        var copy = new Dictionary<string, TagCore>(_tags);
        if (_pending != null) {
            foreach (var change in _pending) {
                if (change.Value == null) {
                    copy.Remove(change.Key);
                } else {
                    copy[change.Key] = change.Value;
                }
            }
        }
        return copy;
    }

    private static void Publish(Dictionary<string, TagCore> tags) {
        _tags = tags;
        _pending?.Clear();
        _version = new();
    }

    /// <summary>The set of global tags changed. Raised on whichever thread changed it.</summary>
    public static event Action Changed;

    public static async Task RegisterAsync(Assembly asm) {
        lock (_lock) {
            if (_registeredAssemblies.Contains(asm)) {
                MainCore.Log.Msg($"[{nameof(TagManager)}] Assembly '{asm.GetName().Name}' is already registered.");
                return;
            }
            _registeredAssemblies.Add(asm);
        }

        MainCore.Log.Msg($"[{nameof(TagManager)}] Registration started for: {asm.GetName().Name}");
        try {
            var list = await TagLoader.LoadAsync(asm).ConfigureAwait(false);
            await MainCore.V8.InitializationTask.ConfigureAwait(false);
            MainCore.Log.Msg($"[{nameof(TagManager)}] Found tags in '{asm.GetName().Name}': {list.Count}");

            if (list.Count == 0) {
                return;
            }

            lock (_lock) {
                var newDict = CopyTags();
                foreach (var tag in list) {
                    newDict[tag.Name] = tag;
                }
                Publish(newDict);
            }

            TagCache.Instance.Clear();
            Changed?.Invoke();

            MainCore.Log.Msg($"[{nameof(TagManager)}] Registration completed for '{asm.GetName().Name}'. Total tags: {_tags.Count}");
            MainCore.V8.GenerateImplJs();
            TextEngineUpdater.RequestRecompileAll();
        } catch (Exception e) {
            MainCore.Log.Msg($"[{nameof(TagManager)}] Registration failed for '{asm.GetName().Name}': {e}");

            lock (_lock) {
                _registeredAssemblies.Remove(asm);
            }
        }
    }

    public static bool Register(TagCore[] tags) {
        if (tags == null || tags.Length == 0) {
            return false;
        }

        int registeredCount = 0;
        lock (_lock) {
            var newDict = CopyTags();
            foreach (var tag in tags) {
                if (tag != null && !newDict.ContainsKey(tag.Name)) {
                    newDict[tag.Name] = tag;
                    registeredCount++;
                }
            }

            if (registeredCount == 0) {
                return false;
            }

            Publish(newDict);
        }

        TagCache.Instance.Clear();
        Changed?.Invoke();

        MainCore.Log.Msg($"[{nameof(TagManager)}] {registeredCount} tags registered. Total tags: {_tags.Count}");

        MainCore.V8.GenerateImplJs();
        TextEngineUpdater.RequestRecompileAll();

        return true;
    }

    public static bool Unregister(string[] tagNames, bool recompile = true) {
        if (tagNames == null || tagNames.Length == 0) {
            return false;
        }

        int removedCount = 0;
        bool batched;
        lock (_lock) {
            batched = _pending != null;
            var newDict = batched ? null : CopyTags();
            foreach (var name in tagNames) {
                if (batched ? TryGetGlobal(name, out _) : newDict.Remove(name)) {
                    removedCount++;
                    if (batched) {
                        _pending[name] = null;
                    }
                }
            }

            if (removedCount == 0) {
                return false;
            }

            if (batched) {
                _version = new();
            } else {
                Publish(newDict);
                MainCore.Log.Msg($"[{nameof(TagManager)}] {removedCount} tags unregistered. Total tags: {_tags.Count}");
            }
        }

        if (!batched) {
            TagCache.Instance.Clear();
            Changed?.Invoke();
        }
        if (recompile) {
            TextEngineUpdater.RequestRecompileAll();
        }

        return true;
    }

    public static bool TryGet(string name, out TagCore tag)
        => (LocalTagSet.Current != null && LocalTagSet.Current.TryGet(name, out tag)) || TryGetGlobal(name, out tag);

    private static bool TryGetGlobal(string name, out TagCore tag) {
        if (_pending is { } pending && pending.TryGetValue(name, out tag)) {
            return tag != null;
        }
        return _tags.TryGetValue(name, out tag);
    }

    public static List<TagCore> GetAllTags() {
        lock (_lock) {
            return _pending == null ? [.. _tags.Values] : [.. CopyTags().Values];
        }
    }

    public static void Set(TagCore tag) {
        lock (_lock) {
            if (_pending != null) {
                _pending[tag.Name] = tag;
                _version = new();
                return;
            }
            var newMap = CopyTags();
            newMap[tag.Name] = tag;
            Publish(newMap);
        }
        TagCache.Instance.Clear();
        Changed?.Invoke();
        MainCore.Log.Msg($"[{nameof(TagManager)}] Tag updated: {tag.Name}");
    }

    /// <summary>
    /// Removes and adds tags in one step, so no text sees a half-replaced set. Only
    /// removes a name still held by the given tag, and never replaces another tag.
    /// </summary>
    internal static void Swap(IReadOnlyCollection<TagCore> remove, IReadOnlyCollection<TagCore> add) {
        lock (_lock) {
            var newDict = CopyTags();
            foreach (var tag in remove) {
                if (newDict.TryGetValue(tag.Name, out var current) && current == tag) {
                    newDict.Remove(tag.Name);
                }
            }
            foreach (var tag in add) {
                if (!newDict.ContainsKey(tag.Name)) {
                    newDict.Add(tag.Name, tag);
                }
            }
            Publish(newDict);
        }
        TagCache.Instance.Clear();
        Changed?.Invoke();
        TextEngineUpdater.RequestRecompileAll();
    }

    public static void Dispose() {
        lock (_lock) {
            Publish([]);
            _registeredAssemblies.Clear();
        }
        TagCache.Instance.Clear();
        MainCore.Log.Msg($"[{nameof(TagManager)}] Disposed");
    }
}
