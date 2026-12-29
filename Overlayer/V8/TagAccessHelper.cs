using Microsoft.ClearScript;
using Microsoft.ClearScript.V8.FastProxy;
using Overlayer.Core;
using Overlayer.Tag.Core;
using Overlayer.Tag.Runtime;
using System.Collections.Concurrent;
using System.Reflection;

namespace Overlayer.V8;

public class TagAccessHelper {
    private const int RepeatMilliseconds = 5000;

    /// <summary>Defines <c>Tag</c>. A tag's function is made at its first call.</summary>
    public const string ProxyScript = """
        globalThis.Tag = (() => {
            const functions = Object.create(null);
            return new Proxy({}, {
                get: function(target, prop) {
                    return functions[prop] ??= (() => {
                        let call;
                        return function(...args) { return (call ??= TagAccessHelper.Function(String(prop)))(...args); };
                    })();
                }
            });
        })();
        """;

    private static readonly ConcurrentDictionary<string, (string Message, int Time)> reported = new();

    public object Get(string tagName, params object[] args) =>
        TagManager.TryGet(tagName, out var tag) ? Invoke(tagName, tag, args, args?.Length ?? 0) : null;

    // Of one set of tags. Immutable, as several threads may call the same function.
    private sealed class Lookup(object tags, TagCore tag) {
        public readonly object Tags = tags;
        public readonly TagCore Tag = tag;
    }

    /// <summary>The same as <see cref="Get"/> for one tag, without the reflection of a host object's method.</summary>
    public V8FastHostFunction Function(string tagName) {
        Lookup last = null;
        return new(tagName, (bool _, in V8FastArgs args, in V8FastResult result) => {
            TagCore tag;
            if (LocalTagSet.Current != null) {
                TagManager.TryGet(tagName, out tag);
            } else {
                // Read before the tag, so a change in between only makes the next call look again.
                object tags = TagManager.Snapshot;
                var lookup = last;
                if (lookup == null || !ReferenceEquals(lookup.Tags, tags)) {
                    TagManager.TryGet(tagName, out tag);
                    last = lookup = new Lookup(tags, tag);
                }
                tag = lookup.Tag;
            }
            if (tag == null) {
                result.SetNull();
                return;
            }
            int count = args.Count;
            var values = count == 0 ? [] : new object[count];
            for (int i = 0; i < count; i++) {
                values[i] = Read(args, i);
            }
            Write(result, Invoke(tagName, tag, values, count));
        });
    }

    private static object Invoke(string tagName, TagCore tag, object[] args, int count) {
        Patch.Lazy.LazyPatchController.Touch(tagName);
        // The generated JS wrappers pass every parameter on (`Fps(windowMs)`), so `Fps()`
        // arrives as an undefined argument; left off, it takes the parameter's default.
        while (count > 0 && args[count - 1] is Undefined) {
            count--;
        }
        try {
            return tag.InvokeFirst(args, count);
        } catch (Exception e) {
            Report(tagName, e);
            return null;
        }
    }

    // What ClearScript passes to a host method.
    private static object Read(in V8FastArgs args, int index) {
        if (args.IsUndefined(index)) return Undefined.Value;
        if (args.IsNull(index)) return null;
        if (!args.TryGet(index, out object value)) return null;
        return value is double number ? JsBatch.Narrow(number) : value;
    }

    private static void Write(in V8FastResult result, object value) {
        switch (value) {
            case null: result.SetNull(); break;
            case double number: result.Set(number); break;
            case int number: result.Set(number); break;
            case float number: result.Set(number); break;
            case bool flag: result.Set(flag); break;
            case string text: result.Set(text); break;
            default: result.Set(value); break;
        }
    }

    /// <summary>
    /// Logs what a tag threw. The expression goes on with null, as after <see cref="Get"/>. A tag that fails every
    /// frame is not logged every frame.
    /// </summary>
    internal static void Report(string tagName, Exception error) {
        var cause = error is TargetInvocationException { InnerException: { } inner } ? inner : error;
        // A concurrent script reload disposed the engine.
        if (cause is ObjectDisposedException) {
            return;
        }
        int now = Environment.TickCount;
        if (reported.TryGetValue(tagName, out var last) && last.Message == cause.Message && unchecked(now - last.Time) is >= 0 and < RepeatMilliseconds) {
            return;
        }
        reported[tagName] = (cause.Message, now);
        MainCore.Log.Wrn($"[{nameof(TagAccessHelper)}] Error in {tagName}: {cause.GetType().Name} - {cause.Message}");
    }
}
