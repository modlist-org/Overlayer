using Microsoft.ClearScript.V8;
using Overlayer.Core;
using Overlayer.Tag.Core;
using Overlayer.V8.Scripting.Diagnostic;
using System.Security.Cryptography;
using static Overlayer.Overlay.OvObject;

namespace Overlayer.V8.Scripting.Tag;

public class JSScriptLoader {
    private readonly object _syncLock = new();
    private readonly SemaphoreSlim _debounceLock = new(1, 1);

    public List<JSDiagnostic> Diagnostics { get; } = [];
    private readonly Dictionary<string, string> _fileHashes = [];
    private readonly Dictionary<string, List<string>> _fileToTags = [];

    /// <summary>Script names relative to the script folder ("a.js", "utils/b.js") skipped by the loader. Guarded by <see cref="_syncLock"/>; use the helpers below.</summary>
    private readonly HashSet<string> _disabledFileNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>All *.js files under <paramref name="root"/>, including subfolders. Skips dot-folders and node_modules.</summary>
    public static string[] FindScripts(string root) => [.. Directory
        .GetFiles(root, "*.js", SearchOption.AllDirectories)
        .Where(file => !RelativeName(root, file).Split(['/']).Any(part => part.StartsWith(".") || part.Equals("node_modules", StringComparison.OrdinalIgnoreCase)))];

    /// <summary>Path of <paramref name="file"/> relative to <paramref name="root"/>, with '/' separators.</summary>
    public static string RelativeName(string root, string file) => file.StartsWith(root, StringComparison.OrdinalIgnoreCase)
        ? file[root.Length..].TrimStart('/', '\\').Replace('\\', '/')
        : Path.GetFileName(file);

    public bool IsFileDisabled(string fileName) {
        lock (_syncLock) {
            return _disabledFileNames.Contains(fileName);
        }
    }

    /// <summary>Returns true when the set changed.</summary>
    public bool SetFileDisabled(string fileName, bool disabled) {
        lock (_syncLock) {
            return disabled ? _disabledFileNames.Add(fileName) : _disabledFileNames.Remove(fileName);
        }
    }

    public List<string> GetDisabledFileNames() {
        lock (_syncLock) {
            return [.. _disabledFileNames];
        }
    }

    public void SetDisabledFileNames(IEnumerable<string> names) {
        lock (_syncLock) {
            _disabledFileNames.Clear();
            foreach (string name in names) {
                if (!string.IsNullOrWhiteSpace(name)) {
                    _disabledFileNames.Add(name.Trim());
                }
            }
        }
    }

    public async Task<bool> LoadAllScriptsAsync(string folderPath, V8ScriptEngine engine, bool syncChanges = true) {
        if (engine == null) {
            return false;
        }
        if (!await _debounceLock.WaitAsync(0)) {
            return false;
        }

        try {
            bool hasChanges = false;
            await Task.Run(() => {
                lock (_syncLock) {
                    Diagnostics.Clear();
                    var files = FindScripts(folderPath);
                    var currentFiles = new HashSet<string>(files);

                    using (TagManager.Batch()) {
                        List<string> removedFiles = [.. _fileHashes.Keys.Where(f => !currentFiles.Contains(f))];
                        foreach (var file in removedFiles) {
                            UnloadScript(file);
                            hasChanges = true;
                        }

                        foreach (var file in files) {
                            if (IsDisabled(file)) {
                                if (_fileHashes.ContainsKey(file)) {
                                    UnloadScript(file);
                                    hasChanges = true;
                                }
                                continue;
                            }
                            string currentHash = TryGetFileHash(file);
                            if (currentHash == null) {
                                continue;
                            }
                            if (_fileHashes.TryGetValue(file, out var existingHash) && existingHash == currentHash) {
                                continue;
                            }

                            UnloadScript(file);
                            LoadScriptInternal(file, currentHash, engine);
                            hasChanges = true;
                        }
                    }

                    if (hasChanges && syncChanges) {
                        SyncV8AndRecompile();
                    }
                }
            });

            return true;
        } finally {
            _debounceLock.Release();
        }
    }

    public void LoadScript(string filePath, string hash, V8ScriptEngine engine) {
        if (engine == null) {
            return;
        }
        lock (_syncLock) {
            using (TagManager.Batch()) {
                UnloadScript(filePath);
                LoadScriptInternal(filePath, hash, engine);
            }

            SyncV8AndRecompile();
        }
    }

    private void LoadScriptInternal(string filePath, string hash, V8ScriptEngine engine) {
        if (engine == null) {
            Diagnostics.Add(new JSDiagnostic(JSTagDiagnosticId.ScriptError, JSSeverity.Error, filePath,
                new InvalidOperationException("V8 engine unavailable (native library not loaded)")));
            return;
        }
        var host = new JSTagRegistrationHost(this, filePath);
        engine.AddHostObject(
            JSTagRegistrationHost.HostBindingName,
            (Action<string, object, object, string>)host.RegisterTag
        );

        try {
            engine.Execute(JSTagRegistrationHost.BindingScript);
            var patchHost = new Scripting.Patch.JSPatchHost(this, filePath);
            engine.AddHostObject(
                Scripting.Patch.JSPatchHost.HostBindingName,
                (Func<object, object, string, string, int>)patchHost.AddPatch
            );
            engine.AddHostObject(
                "__OverlayerRemovePatch",
                (Func<object, bool>)patchHost.RemovePatch
            );
            engine.Execute(Scripting.Patch.JSPatchHost.BindingScript);
            var uiHost = new Scripting.UI.JSUIHost(filePath);
            engine.AddHostObject("__OverlayerAddTab", (Func<object, object, object, int>)uiHost.AddTab);
            engine.AddHostObject("__OverlayerRebuildTab", (Func<object, object, bool>)uiHost.RebuildTab);
            engine.AddHostObject("__OverlayerRemoveTab", (Func<object, bool>)uiHost.RemoveTab);
            engine.Execute(Scripting.UI.JSUIHost.BindingScript);
            string source = ReadScriptSource(filePath);
            if (source == null) {
                Diagnostics.Add(new JSDiagnostic(JSTagDiagnosticId.ScriptError, JSSeverity.Error, filePath,
                    new IOException($"Could not read '{Path.GetFileName(filePath)}' (locked by editor?)")));
                return;
            }
            string processed = JSScriptPreprocessor.RemoveImplImports(source);
            engine.Execute(processed);
            _fileHashes[filePath] = hash;
        } catch (Exception e) {
            Diagnostics.Add(new JSDiagnostic(JSTagDiagnosticId.ScriptError, JSSeverity.Error, filePath, e));
        }
    }

    private static string ReadScriptSource(string filePath) {
        for (int i = 0; i < 10; i++) {
            try {
                return File.ReadAllText(filePath);
            } catch (IOException) {
                Thread.Sleep(50);
            }
        }
        return null;
    }

    private static void SyncV8AndRecompile() {
        MainCore.V8.GenerateImplJs();
        TextEngineUpdater.RequestRecompileAll();
    }

    private void UnloadScript(string filePath) {
        Scripting.Patch.JSPatchManager.RemoveFile(filePath);
        Scripting.UI.JSUIHost.RemoveFile(filePath);
        if (_fileToTags.TryGetValue(filePath, out var tags)) {
            if (tags != null && tags.Count > 0) {
                foreach (var tag in tags) {
                    JSTagManager.Remove(tag);
                }
                TagManager.Unregister([.. tags]);
            }
            _fileToTags.Remove(filePath);
        }
        _fileHashes.Remove(filePath);
    }

    public void RegisterFileTag(string filePath, string tagName) {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(tagName)) {
            return;
        }

        lock (_syncLock) {
            if (!_fileToTags.TryGetValue(filePath, out var tags)) {
                tags = [];
                _fileToTags[filePath] = tags;
            }

            if (!tags.Contains(tagName)) {
                tags.Add(tagName);
            }
        }
    }

    public (List<string> changed, List<string> removed) PreviewChanges(string folderPath) {
        var changed = new List<string>();
        var removed = new List<string>();
        lock (_syncLock) {
            string[] files;
            try {
                files = FindScripts(folderPath);
            } catch {
                return (changed, removed);
            }
            var current = new HashSet<string>(files);
            foreach (var tracked in _fileHashes.Keys) {
                if (!current.Contains(tracked)) {
                    removed.Add(tracked);
                }
            }
            foreach (var file in files) {
                if (IsDisabled(file)) {
                    continue;
                }
                string hash = TryGetFileHash(file);
                if (hash == null || !_fileHashes.TryGetValue(file, out var existing) || existing != hash) {
                    changed.Add(file);
                }
            }
        }
        return (changed, removed);
    }

    public IReadOnlyList<string> GetScriptFiles() {
        lock (_syncLock) {
            return [.. _fileHashes.Keys.OrderBy(f => f)];
        }
    }

    public IReadOnlyList<string> GetFileTags(string filePath) {
        lock (_syncLock) {
            return _fileToTags.TryGetValue(filePath, out var tags) ? [.. tags] : [];
        }
    }

    /// <summary>Clears all load tracking. The next load re-executes every file (used after an engine rebuild).</summary>
    public void ResetTracking() {
        lock (_syncLock) {
            _fileHashes.Clear();
            _fileToTags.Clear();
        }
    }

    public void ReloadFile(string filePath, V8ScriptEngine engine) {
        if (engine == null) {
            return;
        }
        lock (_syncLock) {
            if (IsDisabled(filePath)) {
                if (_fileHashes.ContainsKey(filePath)) {
                    UnloadScript(filePath);
                    SyncV8AndRecompile();
                }
                return;
            }
            string hash = TryGetFileHash(filePath);
            if (hash == null) {
                return;
            }
            using (TagManager.Batch()) {
                UnloadScript(filePath);
                LoadScriptInternal(filePath, hash, engine);
            }
            SyncV8AndRecompile();
        }
    }

    public void UnloadScriptFile(string filePath) {
        lock (_syncLock) {
            if (!_fileHashes.ContainsKey(filePath)) {
                return;
            }
            UnloadScript(filePath);
            SyncV8AndRecompile();
        }
    }

    private bool IsDisabled(string filePath) {
        try {
            return IsFileDisabled(RelativeName(MainCore.V8.ScriptFolderPath, filePath));
        } catch {
            return false;
        }
    }

    private static string TryGetFileHash(string filePath) {
        try {
            return GetFileHash(filePath);
        } catch {
            return null;
        }
    }

    private static string GetFileHash(string filePath) {
        using var sha256 = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        return BitConverter.ToString(sha256.ComputeHash(stream));
    }
}
