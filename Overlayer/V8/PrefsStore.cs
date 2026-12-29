using Newtonsoft.Json.Linq;
using Overlayer.Core;
using Overlayer.IO.Utility;

namespace Overlayer.V8;

// Like Store, but saved to disk so script settings survive restarts.
// Values should be JSON-friendly (bool, number, string). Namespace your
// keys per script, e.g. Prefs.Set("HideUI.judgements", true).
// Get sees a change at once; the file follows a moment later, off the calling thread.
public sealed class PrefsStore(string path) {
    private const int SaveDelayMilliseconds = 500;

    private readonly object _lock = new();
    // Taken before _lock, so that the last write is of the last values.
    private readonly object _fileLock = new();
    private bool _dirty;
    private bool _saveScheduled;
    private JObject _values;

    public object Get(string key, object fallback = null) {
        if (string.IsNullOrEmpty(key)) {
            return fallback;
        }
        lock (_lock) {
            return Values().TryGetValue(key, out var token) && token is JValue v ? v.Value : fallback;
        }
    }

    public object Set(string key, object value) {
        if (string.IsNullOrEmpty(key)) {
            return value;
        }
        lock (_lock) {
            var token = value == null ? JValue.CreateNull() : JToken.FromObject(value);
            if (!Values().TryGetValue(key, out var previous) || !JToken.DeepEquals(previous, token)) {
                _values[key] = token;
                RequestSave();
            }
        }
        return value;
    }

    public bool Remove(string key) {
        lock (_lock) {
            if (!Values().Remove(key)) {
                return false;
            }
            RequestSave();
            return true;
        }
    }

    private JObject Values() {
        if (_values != null) {
            return _values;
        }
        try {
            _values = File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : [];
        } catch (Exception e) {
            MainCore.Log.Wrn($"[{nameof(PrefsStore)}] Failed to read {path}: {e.Message}");
            _values = [];
        }
        return _values;
    }

    private void RequestSave() {
        _dirty = true;
        if (_saveScheduled) {
            return;
        }
        _saveScheduled = true;
        _ = Task.Run(async () => {
            await Task.Delay(SaveDelayMilliseconds).ConfigureAwait(false);
            lock (_lock) {
                _saveScheduled = false;
            }
            Flush();
        });
    }

    /// <summary>Writes pending changes now.</summary>
    internal void Flush() {
        lock (_fileLock) {
            string text;
            lock (_lock) {
                if (!_dirty) {
                    return;
                }
                _dirty = false;
                text = _values.ToString();
            }
            try {
                AtomicFile.WriteAllText(path, text);
            } catch (Exception e) {
                lock (_lock) {
                    // Goes along with the next change, or the flush at the end.
                    _dirty = true;
                }
                MainCore.Log.Wrn($"[{nameof(PrefsStore)}] Failed to save {path}: {e.Message}");
            }
        }
    }
}
