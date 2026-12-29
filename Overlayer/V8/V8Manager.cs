using Microsoft.ClearScript.V8;
using Overlayer.Compat.Interface;
using Overlayer.Core;
using static Overlayer.Overlay.OvObject;
using Overlayer.Tag.Core;
using Overlayer.Tag.Runtime;
using Overlayer.V8.Scripting.Diagnostic;
using Overlayer.V8.Scripting.Tag;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace Overlayer.V8;

public class V8Manager : IRuntimeService {
    public const int FxScriptTimeoutMilliseconds = 500;
    public const int FxScriptBackoffMilliseconds = 5000;
    private const int FxErrorStreakLimit = 10;
    private const int FxErrorRetryMilliseconds = 250;

    private readonly object _engineLock = new();
    private V8ScriptEngine _engine;
    private Scripting.Unity.UnityAccess _unityAccess;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);

    private readonly JSScriptLoader _scriptLoader = new();
    private readonly SemaphoreSlim _disabledScriptsSaveGate = new(1, 1);
    private readonly object _toggleRebuildSync = new();
    private Task _toggleRebuildTask;
    private long _toggleRevision;
    public IReadOnlyList<JSDiagnostic> LoaderDiagnostics => _scriptLoader.Diagnostics;

    public IReadOnlyList<string> ScriptFiles => _scriptLoader.GetScriptFiles();

    public IReadOnlyList<string> ScriptFileTags(string filePath) => _scriptLoader.GetFileTags(filePath);

    public Task InitializationTask { get; private set; }
    private FileSystemWatcher _watcher;

    /// <summary>False when the V8 native library could not be loaded (JS disabled, rest of the mod keeps running).</summary>
    public bool IsAvailable { get; private set; }
    public string UnavailableReason { get; private set; }

    public const string ImplFileName = "impl.js";
    public const string ImplDtsFileName = "impl.d.ts";
    public const string ScriptFolderName = "Script";
    private const string DisabledScriptsFileName = "DisabledScripts.json";
    private const string PrefsFileName = "Prefs.json";
    private PrefsStore _prefs;

    public string ScriptFolderPath { get; private set; }
    public string ImplFilePath { get; private set; }
    public string ImplDtsFilePath { get; private set; }

    public V8ScriptEngine Engine {
        get {
            lock (_engineLock) {
                return _engine;
            }
        }
    }

    public void Initialize() => InitializationTask = InitializeAsync();

    /// <summary>Never throws: a missing V8 native library disables JS instead of aborting mod init.</summary>
    public Task InitializeAsync() {
        ImplFilePath = Path.Combine(MainCore.Paths.JSPath, ImplFileName);
        ImplDtsFilePath = Path.Combine(MainCore.Paths.JSPath, ImplDtsFileName);
        ScriptFolderPath = Path.Combine(MainCore.Paths.JSPath, ScriptFolderName);

        if (!Directory.Exists(ScriptFolderPath)) {
            Directory.CreateDirectory(ScriptFolderPath);
            MainCore.Log.Msg($"[{nameof(V8Manager)}] Script folder created at: {ScriptFolderPath}");
        }
        lock (_engineLock) {
            _engine = TryCreateEngineLocked();
        }

        return LoadDisabledScriptsAsync();
    }

    /// <summary>Creates + binds an engine. Caller must hold <see cref="_engineLock"/>. Returns null on failure.</summary>
    private V8ScriptEngine TryCreateEngineLocked() {
        try {
            ClearScriptNativeLoader.EnsureLoaded(
                msg => MainCore.Log.Msg(msg),
                warn => MainCore.Log.Wrn(warn));
        } catch (Exception ex) {
            MainCore.Log.Wrn($"[{nameof(V8Manager)}] Native preload failed: {ex.Message}");
        }
        try {
            var engine = new V8ScriptEngine();
            BindEngine(engine);
            IsAvailable = true;
            UnavailableReason = null;
            return engine;
        } catch (DllNotFoundException ex) {
            IsAvailable = false;
            UnavailableReason = ex.Message;
            MainCore.Log.Wrn($"[{nameof(V8Manager)}] V8 unavailable (native library not resolved: {ex.Message}). JS tags/scripts are disabled; the rest of Overlayer keeps running.");
            MainCore.Log.Msg($"[{nameof(V8Manager)}] Fix: reinstall the matching per-OS zip (linux/mac zips must contain ClearScriptV8.linux-x64.so / .dylib in UserLibs) and restart the game once so it can be staged next to the executable.");
            return null;
        } catch (Exception ex) {
            IsAvailable = false;
            UnavailableReason = ex.Message;
            MainCore.Log.Wrn($"[{nameof(V8Manager)}] V8 unavailable: {ex.GetType().Name}: {ex.Message}. JS tags/scripts are disabled; the rest of Overlayer keeps running.");
            return null;
        }
    }

    public async Task LoadScriptsAsync() {
        await _reloadGate.WaitAsync().ConfigureAwait(false);
        try {
            try {
                await InitializationTask.ConfigureAwait(false);
                if (_engine == null) {
                    MainCore.Log.Wrn($"[{nameof(V8Manager)}] Engine unavailable, skipping script load.");
                    return;
                }
                GenerateImplJs(force: true);
                if (await _scriptLoader.LoadAllScriptsAsync(ScriptFolderPath, _engine, syncChanges: false).ConfigureAwait(false)) {
                    foreach (var diag in LoaderDiagnostics) {
                        MainCore.Log.Msg(diag.ToString());
                    }
                }
            } catch (Exception e) {
                MainCore.Log.Err($"[{nameof(V8Manager)}] Script load failed: {e.Message}");
            }
            await Task.Run(() => GenerateImplJs(force: false)).ConfigureAwait(false);
            TextEngineUpdater.RequestRecompileAll();
        } finally {
            _reloadGate.Release();
        }
        UpdateWatcher();
    }

    private void BindEngine(V8ScriptEngine engine) {
        _unityAccess?.Clear();
        _unityAccess = new Scripting.Unity.UnityAccess();
        engine.AddHostObject(nameof(TagAccessHelper), new TagAccessHelper());
        engine.AddHostObject(nameof(Store), Store);
        engine.AddHostObject("Prefs", _prefs ??= new PrefsStore(Path.Combine(ScriptFolderPath, PrefsFileName)));
        engine.AddHostObject("Clr", new Scripting.Clr.ClrAccess());
        engine.AddHostObject("Unity", _unityAccess);
        engine.AddHostType("GameObject", typeof(UnityEngine.GameObject));
        engine.AddHostType("Transform", typeof(UnityEngine.Transform));
        engine.AddHostType("RectTransform", typeof(UnityEngine.RectTransform));
        engine.AddHostType("Component", typeof(UnityEngine.Component));
        engine.AddHostType("Behaviour", typeof(UnityEngine.Behaviour));
        engine.AddHostType("Vector2", typeof(UnityEngine.Vector2));
        engine.AddHostType("Vector3", typeof(UnityEngine.Vector3));
        engine.AddHostType("Vector4", typeof(UnityEngine.Vector4));
        engine.AddHostType("Quaternion", typeof(UnityEngine.Quaternion));
        engine.AddHostType("Color", typeof(UnityEngine.Color));
        engine.AddHostType("Color32", typeof(UnityEngine.Color32));
        engine.AddHostType("Mathf", typeof(UnityEngine.Mathf));
        engine.AddHostType("Time", typeof(UnityEngine.Time));
        engine.AddHostType("Random", typeof(UnityEngine.Random));
        engine.AddHostType("UnityObject", typeof(UnityEngine.Object));
        engine.AddHostType("SceneManager", typeof(UnityEngine.SceneManagement.SceneManager));
        engine.AddHostType("Scene", typeof(UnityEngine.SceneManagement.Scene));
        engine.AddHostType("Application", typeof(UnityEngine.Application));
        engine.AddHostType("Screen", typeof(UnityEngine.Screen));
        engine.AddHostType("Input", typeof(UnityEngine.Input));
        engine.AddHostType("O5Input", typeof(O5Kit.Input.O5Input));
        engine.AddHostType("KeyCode", typeof(UnityEngine.KeyCode));
        engine.AddHostType("Cursor", typeof(UnityEngine.Cursor));
        engine.AddHostType("CursorLockMode", typeof(UnityEngine.CursorLockMode));
        engine.AddHostType("Camera", typeof(UnityEngine.Camera));
        engine.AddHostType("Canvas", typeof(UnityEngine.Canvas));
        engine.AddHostType("AudioSource", typeof(UnityEngine.AudioSource));
        var log = new Scripting.JSLog();
        engine.AddHostObject("Log", log);
        engine.AddHostObject("console", log);
        engine.Execute(JSTagRegistrationHost.TagTypeScript);
        // RegisterTag must exist for Fx code even when no script file is loaded.
        engine.AddHostObject(JSTagRegistrationHost.HostBindingName,
            (Action<string, object, object, string>)new JSTagRegistrationHost(_scriptLoader, "Fx").RegisterTag);
        engine.Execute(JSTagRegistrationHost.BindingScript);
        engine.Execute(TagAccessHelper.ProxyScript);
    }

    public FxStore Store { get; } = new();

    internal object InvokeCallback(Microsoft.ClearScript.ScriptObject fn, object[] callArgs) {
        lock (_engineLock) {
            if (_engine == null) {
                return null;
            }
            return fn.Invoke(false, callArgs);
        }
    }

    public void Reset() {
        _unityAccess?.Clear();
        lock (_engineLock) {
            ClearFxScriptCache();
            try {
                _engine?.Dispose();
            } catch {
            }
            _engine = TryCreateEngineLocked();
            if (_engine == null) {
                return;
            }
        }
        Scripting.Patch.JSPatchManager.RemoveAll();
        Scripting.UI.JSUIHost.RemoveAll();
        GenerateImplJs(force: true);
    }

    public event Action OnScriptsReloaded;

    public async Task ReloadScriptsAsync() {
        await _reloadGate.WaitAsync();
        try {
            var preview = await Task.Run(() => _scriptLoader.PreviewChanges(ScriptFolderPath));
            if (preview.changed.Count == 0 && preview.removed.Count == 0) {
                return;
            }
            await RebuildScriptsUnderGateAsync();
        } finally {
            _reloadGate.Release();
        }
    }

    /// <summary>Disposes the engine and re-executes every enabled script. Call with <see cref="_reloadGate"/> held.</summary>
    private async Task RebuildScriptsUnderGateAsync() {
        await InitializationTask.ConfigureAwait(false);
        await Task.Run(() => {
            _unityAccess?.Clear();
            Scripting.Patch.JSPatchManager.RemoveAll();
            Scripting.UI.JSUIHost.RemoveAll();
            TagCache.Instance.Clear();

            List<string> jsTags;
            lock (_engineLock) {
                ClearFxScriptCache();
                jsTags = JSTagManager.Clear();
                try {
                    _engine?.Dispose();
                } catch {
                }
                _engine = TryCreateEngineLocked();
            }

            if (jsTags.Count > 0) {
                TagManager.Unregister([.. jsTags], recompile: false);
            }
            _scriptLoader.ResetTracking();

            if (_engine == null) {
                MainCore.Log.Wrn($"[{nameof(V8Manager)}] Engine unavailable, skipping script rebuild.");
                return;
            }
        }).ConfigureAwait(false);

        GenerateImplJs(force: true);

        if (await _scriptLoader.LoadAllScriptsAsync(ScriptFolderPath, _engine, syncChanges: false).ConfigureAwait(false)) {
            foreach (var diag in LoaderDiagnostics) {
                MainCore.Log.Msg(diag.ToString());
            }
        }
        await Task.Run(() => GenerateImplJs(false)).ConfigureAwait(false);
        TextEngineUpdater.RequestRecompileAll();
        OnScriptsReloaded?.Invoke();
    }

    /// <summary>Forces a full rebuild regardless of file changes (e.g. after toggling a script on/off).</summary>
    public async Task RebuildScriptsAsync() {
        await _reloadGate.WaitAsync();
        try {
            await RebuildScriptsUnderGateAsync();
        } finally {
            _reloadGate.Release();
        }
    }

    // Two threads may generate at once. The later one has seen every tag of the earlier one, so its result stays.
    private long _implTicket;
    private long _implExecuted;
    private long _implWritten;
    private readonly object _implFileLock = new();

    /// <summary>Runs the tags' global functions in the engine and writes them to <see cref="ImplFilePath"/>.</summary>
    public void GenerateImplJs(bool force = false) {
        long ticket = Interlocked.Increment(ref _implTicket);
        var tags = TagManager.GetAllTags();
        var jsContent = BuildImplJsContent(tags);
        var dtsContent = BuildImplDtsContent(tags);

        lock (_engineLock) {
            if (_engine == null) {
                return;
            }
            if (ticket < _implExecuted) {
                return;
            }
            _implExecuted = ticket;
            try {
                _engine.Execute(jsContent);
            } catch (Exception ex) {
                MainCore.Log.Err($"[{nameof(V8Manager)}] Failed to load {ImplFileName}: {ex.Message}");
            }
        }

        // The files are only for editors. Texts wait for the engine lock, so nothing may take it in here.
        lock (_implFileLock) {
            if (ticket < _implWritten) {
                return;
            }
            _implWritten = ticket;
            SyncImplFile(ImplFilePath, jsContent, force);
            SyncImplFile(ImplDtsFilePath, dtsContent, force);
        }
    }

    private static void SyncImplFile(string path, string content, bool force) {
        if (string.IsNullOrEmpty(path)) {
            return;
        }
        try {
            if (!force && File.Exists(path) && File.ReadAllText(path) == content) {
                return;
            }
            File.WriteAllText(path, content);
            MainCore.Log.Msg($"[{nameof(V8Manager)}] {Path.GetFileName(path)} changed, synced.");
        } catch (Exception ex) {
            MainCore.Log.Err($"[{nameof(V8Manager)}] Failed to sync {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    private string BuildImplJsContent(IEnumerable<TagCore> tags) => ImplJsGenerator.BuildJs(tags);

    private string BuildImplDtsContent(IEnumerable<TagCore> tags) => ImplJsGenerator.BuildDts(tags);

    private const int FxCacheSize = 256;
    // Scripts still in use may exceed FxCacheSize: evicting those would compile all of them every frame.
    private const int FxCacheLimit = 4096;
    private static readonly long FxIdleTicks = 10 * Stopwatch.Frequency;

    private sealed class FxEntry(string code) {
        public readonly string Code = code;
        public bool Compiled;
        public V8Script Script;
        public string Error;
        /// <summary>Null while the script runs without errors.</summary>
        public FxFailure Failure;
        public long UsedAt;
        public bool Evicted;
        public LinkedListNode<FxEntry> Node;
    }

    private sealed class FxFailure {
        public string Message;
        /// <summary>A script that keeps throwing is retried a few times a second, not every frame.</summary>
        public int ErrorStreak;
        /// <summary>UTC ticks until which the script does not run.</summary>
        public long BlockedUntil;
    }

    // The same text object comes back every frame, and hashing long Fx code is not free.
    private sealed class ReferenceComparer : IEqualityComparer<string> {
        public bool Equals(string x, string y) => ReferenceEquals(x, y);
        public int GetHashCode(string text) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(text);
    }

    // All guarded by _engineLock.
    private readonly Dictionary<string, FxEntry> _fxByReference = new(new ReferenceComparer());
    private readonly Dictionary<string, FxEntry> _fxScripts = new(StringComparer.Ordinal);
    private readonly LinkedList<FxEntry> _fxRecent = new();
    // Kept when a script is evicted, or it would run into its next timeout at once.
    private readonly Dictionary<string, FxFailure> _fxFailures = new(StringComparer.Ordinal);

    private static readonly long FxTimeoutTicks = (long)(FxScriptTimeoutMilliseconds * 0.001 * Stopwatch.Frequency);
    private Thread _watchdogThread;
    private volatile bool _watchdogRunning;
    private long _evalActiveStart;
    private long _evalActiveSeq;
    private V8ScriptEngine _evalActiveEngine;
    private volatile bool _evalTimedOut;
    private long _evalSeq;

    /// <summary>The cached script of a text. Caller must hold <see cref="_engineLock"/>.</summary>
    private FxEntry GetFx(string code) {
        long now = Stopwatch.GetTimestamp();
        if (!_fxByReference.TryGetValue(code, out var entry) || entry.Evicted) {
            if (!_fxScripts.TryGetValue(code, out entry)) {
                EvictFxScripts(now);
                entry = new FxEntry(code);
                _fxFailures.TryGetValue(code, out entry.Failure);
                entry.Node = _fxRecent.AddFirst(entry);
                _fxScripts[code] = entry;
            }
            if (_fxByReference.Count >= FxCacheLimit) {
                _fxByReference.Clear();
            }
            _fxByReference[code] = entry;
        }
        entry.UsedAt = now;
        if (_fxRecent.First != entry.Node) {
            _fxRecent.Remove(entry.Node);
            _fxRecent.AddFirst(entry.Node);
        }
        return entry;
    }

    private void EvictFxScripts(long now) {
        bool evicted = false;
        while (_fxScripts.Count >= FxCacheSize) {
            var oldest = _fxRecent.Last.Value;
            if (_fxScripts.Count < FxCacheLimit && now - oldest.UsedAt < FxIdleTicks) {
                break;
            }
            _fxRecent.RemoveLast();
            _fxScripts.Remove(oldest.Code);
            oldest.Evicted = evicted = true;
            DisposeFx(oldest);
        }
        if (evicted) {
            // Several text objects may lead to one script.
            _fxByReference.Clear();
        }
    }

    private static void DisposeFx(FxEntry entry) {
        try {
            entry.Script?.Dispose();
        } catch {
        }
        entry.Script = null;
    }

    private void CompileFx(FxEntry entry) {
        if (entry.Compiled) {
            return;
        }
        entry.Compiled = true;
        try {
            entry.Script = _engine.Compile(entry.Code);
        } catch (Exception ex) {
            entry.Error = ex.Message;
        }
    }

    public string GetFxCompileError(string code) {
        if (string.IsNullOrWhiteSpace(code)) {
            return null;
        }

        lock (_engineLock) {
            if (_engine == null) {
                return null;
            }

            try {
                var entry = GetFx(code);
                CompileFx(entry);
                return entry.Error;
            } catch {
                return null;
            }
        }
    }

    public bool TryEvaluateFx(string code, out object result) {
        result = null;
        if (string.IsNullOrWhiteSpace(code)) {
            return false;
        }

        lock (_engineLock) {
            if (_engine == null) {
                return false;
            }

            try {
                var entry = GetFx(code);
                if (entry.Failure != null && DateTime.UtcNow.Ticks < entry.Failure.BlockedUntil) {
                    return false;
                }

                CompileFx(entry);
                if (entry.Script == null) {
                    return false;
                }

                return RunGuarded(entry, _engine, out result);
            } catch {
                result = null;
                return false;
            }
        }
    }

    private void EnsureWatchdogStarted() {
        if (_watchdogThread != null && _watchdogThread.IsAlive) return;
        _watchdogRunning = true;
        _watchdogThread = new Thread(WatchdogLoop) {
            IsBackground = true,
            Name = "Overlayer_V8_Watchdog"
        };
        _watchdogThread.Start();
    }

    private void StopWatchdog() {
        _watchdogRunning = false;
    }

    private void WatchdogLoop() {
        while (_watchdogRunning) {
            Thread.Sleep(50);
            long start = Volatile.Read(ref _evalActiveStart);
            if (start != 0) {
                long elapsed = Stopwatch.GetTimestamp() - start;
                if (elapsed > FxTimeoutTicks) {
                    _evalTimedOut = true;
                    try {
                        Volatile.Read(ref _evalActiveEngine)?.Interrupt();
                    } catch {
                    }
                }
            }
        }
    }

    private bool RunGuarded(FxEntry entry, V8ScriptEngine engine, out object result) {
        result = null;
        EnsureWatchdogStarted();

        long seq = Interlocked.Increment(ref _evalSeq);
        Volatile.Write(ref _evalActiveSeq, seq);
        Volatile.Write(ref _evalActiveEngine, engine);
        _evalTimedOut = false;
        Volatile.Write(ref _evalActiveStart, Stopwatch.GetTimestamp());

        try {
            result = engine.Evaluate(entry.Script);
        } catch (Exception ex) {
            result = null;
            if (_evalTimedOut) {
                RecordTimeout(entry);
            } else {
                RecordRuntimeError(entry, ex.Message);
            }

            return false;
        } finally {
            Volatile.Write(ref _evalActiveStart, 0L);
            Volatile.Write(ref _evalActiveEngine, null);
        }

        if (_evalTimedOut) {
            result = null;
            RecordTimeout(entry);
            return false;
        }

        if (entry.Failure != null) {
            entry.Failure = null;
            _fxFailures.Remove(entry.Code);
        }
        return result != null;
    }

    private FxFailure GetFailure(FxEntry entry) {
        if (entry.Failure != null) {
            return entry.Failure;
        }
        if (_fxFailures.Count >= FxCacheSize) {
            // Those that wait stay, whatever their number.
            long now = DateTime.UtcNow.Ticks;
            foreach (string code in _fxFailures.Where(f => f.Value.BlockedUntil <= now).Select(f => f.Key).ToArray()) {
                _fxFailures.Remove(code);
                if (_fxScripts.TryGetValue(code, out var other)) {
                    other.Failure = null;
                }
            }
        }
        return _fxFailures[entry.Code] = entry.Failure = new FxFailure();
    }

    private void RecordRuntimeError(FxEntry entry, string message) {
        message ??= "error";
        int newline = message.IndexOf('\n');
        if (newline >= 0) {
            message = message[..newline];
        }

        if (message.Length > 200) {
            message = message[..200];
        }

        var failure = GetFailure(entry);
        failure.Message = message;
        failure.ErrorStreak = Math.Min(failure.ErrorStreak + 1, FxErrorStreakLimit);
        if (failure.ErrorStreak == FxErrorStreakLimit) {
            failure.BlockedUntil = DateTime.UtcNow.Ticks + FxErrorRetryMilliseconds * TimeSpan.TicksPerMillisecond;
        }
    }

    private void RecordTimeout(FxEntry entry) {
        var failure = GetFailure(entry);
        failure.BlockedUntil = DateTime.UtcNow.Ticks + FxScriptBackoffMilliseconds * TimeSpan.TicksPerMillisecond;
        failure.Message = $"Script timed out after {FxScriptTimeoutMilliseconds}ms.";

        string preview = entry.Code.Replace('\n', ' ');
        if (preview.Length > 120) {
            preview = preview[..120];
        }
        MainCore.Log.Wrn($"[{nameof(V8Manager)}] Fx script timed out after {FxScriptTimeoutMilliseconds}ms, cooling down: {preview}");
    }

    public string GetFxRuntimeError(string code) {
        if (string.IsNullOrWhiteSpace(code)) {
            return null;
        }

        lock (_engineLock) {
            return _fxFailures.TryGetValue(code, out var failure) ? failure.Message : null;
        }
    }

    private void ClearFxScriptCache() {
        foreach (var entry in _fxScripts.Values) {
            entry.Evicted = true;
            DisposeFx(entry);
        }

        _fxByReference.Clear();
        _fxScripts.Clear();
        _fxRecent.Clear();
        _fxFailures.Clear();
    }

    public void ReloadScriptFile(string filePath) {
        _ = ReloadScriptFileAsync(filePath);
    }

    public void UnloadScriptFile(string filePath) {
        _ = UnloadScriptFileAsync(filePath);
    }

    public async Task UnloadScriptFileAsync(string filePath) {
        await InitializationTask.ConfigureAwait(false);
        await _reloadGate.WaitAsync().ConfigureAwait(false);
        try {
            await RebuildScriptsUnderGateAsync().ConfigureAwait(false);
        } catch (Exception e) {
            MainCore.Log.Err($"[{nameof(V8Manager)}] Script unload failed: {e.Message}");
        } finally {
            _reloadGate.Release();
        }
    }

    public async Task ReloadScriptFileAsync(string filePath) {
        await InitializationTask.ConfigureAwait(false);
        await _reloadGate.WaitAsync().ConfigureAwait(false);
        try {
            await RebuildScriptsUnderGateAsync().ConfigureAwait(false);
        } catch (Exception e) {
            MainCore.Log.Err($"[{nameof(V8Manager)}] Script reload failed: {e.Message}");
        } finally {
            _reloadGate.Release();
        }
    }

    public bool IsScriptEnabled(string filePath) {
        try {
            return !_scriptLoader.IsFileDisabled(JSScriptLoader.RelativeName(ScriptFolderPath, filePath));
        } catch {
            return true;
        }
    }

    public async Task SetScriptEnabledAsync(string filePath, bool enabled) {
        await InitializationTask.ConfigureAwait(false);
        string name;
        try {
            name = JSScriptLoader.RelativeName(ScriptFolderPath, filePath);
        } catch {
            return;
        }
        if (!_scriptLoader.SetFileDisabled(name, !enabled)) {
            return;
        }
        Task saveTask = SaveDisabledScriptsAsync();
        Task rebuildTask = RequestToggleRebuildAsync();
        await Task.WhenAll(saveTask, rebuildTask).ConfigureAwait(false);
    }

    private async Task LoadDisabledScriptsAsync() {
        _scriptLoader.SetDisabledFileNames([]);
        try {
            string path = Path.Combine(ScriptFolderPath, DisabledScriptsFileName);
            if (!File.Exists(path)) {
                return;
            }
            string json = await Task.Run(() => File.ReadAllText(path)).ConfigureAwait(false);
            var names = Newtonsoft.Json.JsonConvert.DeserializeObject<HashSet<string>>(json);
            if (names == null) {
                return;
            }
            _scriptLoader.SetDisabledFileNames(names);
            if (await Task.Run(PruneOrphanDisabledScripts).ConfigureAwait(false)) {
                await SaveDisabledScriptsAsync().ConfigureAwait(false);
            }
        } catch (Exception e) {
            MainCore.Log.Wrn($"[{nameof(V8Manager)}] Failed to load disabled scripts: {e.Message}");
        }
    }

    private bool PruneOrphanDisabledScripts() {
        HashSet<string> diskFiles;
        try {
            diskFiles = new HashSet<string>(
                JSScriptLoader.FindScripts(ScriptFolderPath).Select(file => JSScriptLoader.RelativeName(ScriptFolderPath, file)),
                StringComparer.OrdinalIgnoreCase);
        } catch {
            return false;
        }
        bool removed = false;
        foreach (string name in _scriptLoader.GetDisabledFileNames()) {
            if (!diskFiles.Contains(name)) {
                _scriptLoader.SetFileDisabled(name, false);
                removed = true;
            }
        }
        return removed;
    }

    private async Task SaveDisabledScriptsAsync() {
        await _disabledScriptsSaveGate.WaitAsync().ConfigureAwait(false);
        try {
            string path = Path.Combine(ScriptFolderPath, DisabledScriptsFileName);
            string content = SerializeDisabledScripts();
            await Task.Run(() => File.WriteAllText(path, content)).ConfigureAwait(false);
        } catch (Exception e) {
            MainCore.Log.Wrn($"[{nameof(V8Manager)}] Failed to save disabled scripts: {e.Message}");
        } finally {
            _disabledScriptsSaveGate.Release();
        }
    }

    private string SerializeDisabledScripts() => Newtonsoft.Json.JsonConvert.SerializeObject(
        _scriptLoader.GetDisabledFileNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
        Newtonsoft.Json.Formatting.Indented);

    private Task RequestToggleRebuildAsync() {
        lock (_toggleRebuildSync) {
            _toggleRevision++;
            return _toggleRebuildTask ??= RebuildToggledScriptsAsync();
        }
    }

    private async Task RebuildToggledScriptsAsync() {
        try {
            while (true) {
                // Coalesce rapid switches into one engine rebuild.
                await Task.Delay(100).ConfigureAwait(false);
                long revision;
                lock (_toggleRebuildSync) {
                    revision = _toggleRevision;
                }

                await RebuildScriptsAsync().ConfigureAwait(false);

                lock (_toggleRebuildSync) {
                    if (revision == _toggleRevision) {
                        _toggleRebuildTask = null;
                        return;
                    }
                }
            }
        } catch {
            lock (_toggleRebuildSync) {
                _toggleRebuildTask = null;
            }
            throw;
        }
    }

    public void UpdateWatcher() {
        bool enabled = MainCore.Conf.EnableJSScriptWatcher;
        if (enabled && _watcher == null) {
            _watcher = new FileSystemWatcher(ScriptFolderPath, "*.js") {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                IncludeSubdirectories = true
            };
            _watcher.Changed += OnScriptChanged;
            _watcher.Created += OnScriptChanged;
            _watcher.Deleted += OnScriptChanged;
            _watcher.Renamed += OnScriptChanged;
            _watcher.EnableRaisingEvents = true;
        } else if (!enabled && _watcher != null) {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    private CancellationTokenSource _watchDebounce;
    private void OnScriptChanged(object sender, FileSystemEventArgs e) {
        _watchDebounce?.Cancel();
        _watchDebounce?.Dispose();
        var cts = _watchDebounce = new CancellationTokenSource();
        _ = DebouncedReloadAsync(cts.Token);
    }

    private async Task DebouncedReloadAsync(CancellationToken cancellationToken) {
        try {
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            await ReloadScriptsAsync().ConfigureAwait(false);
        } catch (OperationCanceledException) {
        } catch (Exception e) {
            MainCore.Log.Err($"[{nameof(V8Manager)}] Script reload failed: {e.Message}");
        }
    }

    public void Dispose() {
        _unityAccess?.Clear();
        StopWatchdog();
        lock (_engineLock) {
            ClearFxScriptCache();
            _watcher?.Dispose();
            _engine?.Dispose();
            _engine = null;
        }
        _prefs?.Flush();
        try {
            _reloadGate.Dispose();
        } catch {
        }
    }
}
