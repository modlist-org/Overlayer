using Newtonsoft.Json.Linq;
using Overlayer.Core;

namespace Overlayer.KeyViewer;

// Persistent backing store for per-profile press counts, and the single owner
// of press edge state.
//
// Why edge detection lives here instead of next to the Fx text: a total-only
// canvas evaluates just Tag.KV_Count("PREFIX",""). If counting happened only
// in per-key evaluations, nothing would ever feed the store and the total
// would sit at 0 forever. Total() therefore feeds every registered code
// itself before summing, so totals advance no matter which texts exist.
//
// Counts live under UserData/.../Module/KeyViewer/Counts/{prefix}.json. A
// background worker writes them at most every few seconds; mod disable/dispose
// writes what is left synchronously.
//
// Called from generated Fx via the native KV_Count / KV_ResetCounts tags.
public static class KvCountStore {
    private sealed class Profile {
        public string Path;
        public readonly Dictionary<string, int> Counts = new(StringComparer.Ordinal);
        public readonly HashSet<string> Codes = new(StringComparer.Ordinal);
        // Sum of Counts (every stored value is >= 0).
        public long Total;
        // Registered codes plus anything stored; null after either changed.
        public string[] FeedCodes;
        public int FedFrame = -1;
        // Unsaved while the two differ.
        public long Version, SavedVersion;
        public bool SaveFailed;
    }

    private readonly struct Snapshot(string prefix, Profile profile) {
        public readonly string Prefix = prefix;
        public readonly Profile Profile = profile;
        public readonly long Version = profile.Version;
        public readonly KeyValuePair<string, int>[] Counts = [.. profile.Counts];
        public readonly string[] Codes = [.. profile.Codes];
    }

    private static readonly object gate = new object();
    // Held from snapshot to write, so an older snapshot never lands after a newer one.
    // Taken before gate, never while holding it.
    private static readonly object writeGate = new object();
    private static readonly Dictionary<string, Profile> profiles = new(StringComparer.Ordinal);
    // By prefix, then code.
    private static readonly Dictionary<string, Dictionary<string, bool>> prev =
        new Dictionary<string, Dictionary<string, bool>>(StringComparer.Ordinal);
    private static int trackedPrev;
    private static readonly List<string> pressedCodes = new();
    private static bool flushQueued;
    private static double lastFlush;
    private const double FlushIntervalSeconds = 5.0;
    private const int MaxCodesPerProfile = 4096;
    private const int MaxTrackedPrev = 8192;

    public static string Folder => Path.Combine(MainCore.Paths.ModulePath, "KeyViewer", "Counts");

    // Registers the key codes belonging to an import so Total() can feed
    // them even when no per-key text is displayed. Union semantics: repeated
    // imports accumulate, never shrink.
    public static void Register(string prefix, IEnumerable<string> keys) {
        if (string.IsNullOrEmpty(prefix) || keys == null) return;
        lock (gate) {
            var profile = LoadLocked(prefix);
            bool added = false;
            foreach (var raw in keys) {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string code = raw.Trim();
                if (code.Length == 0) continue;
                if (profile.Codes.Count >= MaxCodesPerProfile && !profile.Codes.Contains(code)) break;
                added |= profile.Codes.Add(code);
            }
            if (added) {
                profile.FeedCodes = null;
                profile.Version++;
                QueueFlushLocked(UnityEngine.Time.realtimeSinceStartup);
            }
        }
    }

    public static int Get(string prefix, string code) {
        if (string.IsNullOrEmpty(prefix) || string.IsNullOrEmpty(code)) return 0;
        lock (gate) {
            return LoadLocked(prefix).Counts.TryGetValue(code, out int value) ? value : 0;
        }
    }

    // Rising-edge feed for one key. Shared by per-key and total evaluations
    // through a single prev table, so a press is never counted twice.
    public static int Feed(string prefix, string code, bool held) {
        if (string.IsNullOrEmpty(prefix) || string.IsNullOrEmpty(code)) return 0;
        lock (gate) {
            var profile = LoadLocked(prefix);
            if (FeedLocked(prefix, code, held)) return AddLocked(profile, code, 1);
            return profile.Counts.TryGetValue(code, out int value) ? value : 0;
        }
    }

    public static int Add(string prefix, string code, int delta) {
        if (string.IsNullOrEmpty(prefix) || string.IsNullOrEmpty(code)) return 0;
        lock (gate) {
            return AddLocked(LoadLocked(prefix), code, delta);
        }
    }

    public static int Total(string prefix) {
        if (string.IsNullOrEmpty(prefix)) return 0;
        lock (gate) {
            var profile = LoadLocked(prefix);
            // Key states are fixed within a frame, so one pass per frame sees every edge.
            int frame = UnityEngine.Time.frameCount;
            if (profile.FedFrame != frame) {
                profile.FedFrame = frame;
                // Presses are added afterwards: AddLocked may drop FeedCodes.
                pressedCodes.Clear();
                foreach (var code in FeedCodesLocked(profile)) FeedHeldLocked(prefix, code);
                foreach (var code in pressedCodes) AddLocked(profile, code, 1);
            }
            return profile.Total > int.MaxValue ? int.MaxValue : (int)profile.Total;
        }
    }

    public static string Reset(string prefix) {
        if (string.IsNullOrEmpty(prefix)) return string.Empty;
        lock (gate) {
            var profile = LoadLocked(prefix);
            profile.Counts.Clear();
            profile.Total = 0;
            profile.FeedCodes = null;
            // Re-arm previous states so currently-held keys do not instantly
            // recount on the next frame.
            if (prev.TryGetValue(prefix, out var states)) {
                foreach (var code in new List<string>(states.Keys)) {
                    bool held = false;
                    try {
                        held = KeyViewerInput.IsKeyHeld(code);
                    } catch {
                    }
                    states[code] = held;
                }
            }
            profile.Version++;
            QueueFlushLocked(UnityEngine.Time.realtimeSinceStartup);
            return string.Empty;
        }
    }

    /// <summary>Writes everything unsaved before returning, after any write already in progress.</summary>
    internal static void FlushAll() => WriteUnsaved();

    private static int AddLocked(Profile profile, string code, int delta) {
        bool known = profile.Counts.TryGetValue(code, out int current);
        if (!known) {
            if (profile.Counts.Count >= MaxCodesPerProfile) return 0;
            if (!profile.Codes.Contains(code)) profile.FeedCodes = null;
        }
        int next = Math.Max(0, current + delta);
        profile.Counts[code] = next;
        profile.Total += next - current;
        profile.Version++;
        double now = UnityEngine.Time.realtimeSinceStartup;
        if (now - lastFlush >= FlushIntervalSeconds) QueueFlushLocked(now);
        return next;
    }

    // Union registered codes with anything already stored so older
    // sidecars (which predate registration) still feed correctly.
    private static string[] FeedCodesLocked(Profile profile) {
        if (profile.FeedCodes == null) {
            var union = new List<string>(profile.Codes);
            foreach (var code in profile.Counts.Keys) {
                if (!profile.Codes.Contains(code)) union.Add(code);
            }
            profile.FeedCodes = union.ToArray();
        }
        return profile.FeedCodes;
    }

    private static void FeedHeldLocked(string prefix, string code) {
        bool held;
        try {
            held = KeyViewerInput.IsKeyHeld(code);
        } catch {
            held = false;
        }
        if (FeedLocked(prefix, code, held)) pressedCodes.Add(code);
    }

    private static bool FeedLocked(string prefix, string code, bool held) {
        if (trackedPrev >= MaxTrackedPrev) {
            prev.Clear();
            trackedPrev = 0;
        }
        if (!prev.TryGetValue(prefix, out var states)) {
            prev[prefix] = states = new Dictionary<string, bool>(StringComparer.Ordinal);
        }
        bool known = states.TryGetValue(code, out bool was);
        if (!known) trackedPrev++;
        if (!known || was != held) states[code] = held;
        return held && !was;
    }

    private static void QueueFlushLocked(double now) {
        lastFlush = now;
        if (flushQueued) return;
        flushQueued = true;
        Task.Run(WriteUnsaved);
    }

    // Runs off the main thread: no Unity calls here.
    private static void WriteUnsaved() {
        lock (writeGate) {
            var snapshots = new List<Snapshot>();
            lock (gate) {
                flushQueued = false;
                foreach (var pair in profiles) {
                    if (pair.Value.Version != pair.Value.SavedVersion) snapshots.Add(new Snapshot(pair.Key, pair.Value));
                }
            }
            foreach (var snapshot in snapshots) {
                Exception failure = null;
                try {
                    Directory.CreateDirectory(Path.GetDirectoryName(snapshot.Profile.Path));
                    IO.Utility.AtomicFile.WriteAllText(snapshot.Profile.Path, Serialize(snapshot));
                } catch (Exception e) {
                    failure = e;
                }
                bool report;
                lock (gate) {
                    // Presses since the snapshot keep the profile unsaved.
                    if (failure == null) snapshot.Profile.SavedVersion = snapshot.Version;
                    report = failure != null && !snapshot.Profile.SaveFailed;
                    snapshot.Profile.SaveFailed = failure != null;
                }
                if (report) {
                    try { MainCore.Log.Wrn($"[KeyViewer] Count save failed ({snapshot.Prefix}): {failure.Message}"); } catch { }
                }
            }
        }
    }

    private static string Serialize(Snapshot snapshot) {
        var counts = new JObject();
        foreach (var pair in snapshot.Counts) counts[pair.Key] = pair.Value;
        Array.Sort(snapshot.Codes, StringComparer.Ordinal);
        return new JObject {
            ["counts"] = counts,
            ["codes"] = new JArray(snapshot.Codes)
        }.ToString();
    }

    private static Profile LoadLocked(string prefix) {
        if (profiles.TryGetValue(prefix, out var profile)) return profile;
        profile = new Profile { Path = SidecarPath(prefix) };
        profiles[prefix] = profile;
        try {
            if (!File.Exists(profile.Path)) return profile;
            var token = JToken.Parse(File.ReadAllText(profile.Path));
            if (token is JObject obj) {
                // Current format first, then the legacy flat {code: count}.
                JToken countsToken = obj["counts"] ?? token;
                if (countsToken is JObject countsObj) {
                    foreach (var property in countsObj.Properties()) {
                        if (string.IsNullOrEmpty(property.Name)) continue;
                        try {
                            int value = Math.Max(0, property.Value.Value<int>());
                            profile.Counts[property.Name] = value;
                            profile.Total += value;
                        } catch {
                            // Skip corrupt entries, keep the rest.
                        }
                        if (profile.Counts.Count >= MaxCodesPerProfile) break;
                    }
                }
                if (obj["codes"] is JArray codesArr) {
                    foreach (var item in codesArr) {
                        try {
                            string code = item.Value<string>()?.Trim();
                            if (string.IsNullOrEmpty(code)) continue;
                            if (profile.Codes.Count >= MaxCodesPerProfile && !profile.Codes.Contains(code)) break;
                            profile.Codes.Add(code);
                        } catch {
                            // Skip corrupt entries, keep the rest.
                        }
                    }
                }
            }
        } catch (Exception e) {
            try { MainCore.Log.Wrn($"[KeyViewer] Count load failed ({prefix}): {e.Message}"); } catch { }
        }
        return profile;
    }

    private static string SidecarPath(string prefix) {
        string safe = prefix ?? "KeyViewer";
        foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
        return Path.Combine(Folder, safe + ".json");
    }
}
