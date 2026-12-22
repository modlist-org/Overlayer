using O5Script;
using Overlayer.Async;
using Overlayer.Compat.Interface;
using Overlayer.Core;
using Overlayer.Patch.Lazy;
using Overlayer.Tag.Core;
using System.Diagnostics;

namespace Overlayer.O5S;

/// <summary>Loads .o5s files from UserData/Overlayer/O5Script and registers their tags.</summary>
public sealed class O5ScriptManager : IRuntimeService, IRuntimeTick {
    private readonly SemaphoreSlim reloadGate = new(1, 1);
    private readonly O5ScriptHost host;
    private FileSystemWatcher watcher;
    private CancellationTokenSource watchDebounce;
    private int frame;
    private int tagsChanged;
    private volatile bool disposed;

    /// <summary>False when the O5Script native library is missing or outdated. The rest of the mod keeps running.</summary>
    public bool IsAvailable { get; private set; }

    public string ScriptFolderPath { get; private set; }

    /// <summary>Loaded scripts. A script whose latest edit failed to load stays listed with its previous version.</summary>
    public IReadOnlyList<string> ScriptFiles => host.ScriptFiles;
    public IReadOnlyList<string> ScriptFileTags(string filePath) => host.FileTags(filePath);
    public IReadOnlyList<O5ScriptDiagnostic> Diagnostics => host.Diagnostics;

    /// <summary>Raised after a reload, on any thread.</summary>
    public event Action OnReloaded;

    public O5ScriptManager() => host = new O5ScriptHost(new O5ScriptEnvironment {
        Lookup = TagManager.TryGet,
        Swap = TagManager.Swap,
        Touch = LazyPatchController.Touch,
        // Time.frameCount is main thread only, and JS may read tags from another thread.
        Frame = () => Volatile.Read(ref frame),
        Milliseconds = () => (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency)),
        Log = message => MainCore.Log.Msg(message),
        Warn = message => MainCore.Log.Wrn(message),
    });

    public void Initialize() {
        ScriptFolderPath = MainCore.Paths.O5ScriptPath;
        IsAvailable = O5ScriptEngine.IsAvailable;
        if (!IsAvailable) {
            MainCore.Log.Wrn($"[{nameof(O5ScriptManager)}] O5Script native library is missing or outdated. .o5s scripts are disabled; the rest of Overlayer keeps running.");
            return;
        }
        TagManager.Changed += OnTagsChanged;
    }

    private void OnTagsChanged() => Interlocked.Exchange(ref tagsChanged, 1);

    public void Tick() {
        Interlocked.Increment(ref frame);
        if (!IsAvailable || Interlocked.Exchange(ref tagsChanged, 0) == 0) {
            return;
        }
        if (host.Rebind()) {
            _ = ReloadAsync();
        }
    }

    public async Task LoadAsync(Task after) {
        try {
            await after.ConfigureAwait(false);
        } catch (Exception e) {
            MainCore.Log.Wrn($"[{nameof(O5ScriptManager)}] Tags were not fully loaded: {e.Message}");
        }
        await ReloadAsync().ConfigureAwait(false);
        MainThread.Enqueue(UpdateWatcher);
    }

    /// <summary>Loads new and changed files and drops deleted ones. Unchanged scripts keep their state. Never throws.</summary>
    public async Task ReloadAsync() {
        if (!IsAvailable || disposed) {
            return;
        }
        await reloadGate.WaitAsync().ConfigureAwait(false);
        try {
            var draft = await Task.Run(() => host.Prepare(ReadScripts(ScriptFolderPath))).ConfigureAwait(false);
            // Setup code reads game tags, and texts must not render halfway through the swap.
            bool changed = await RunOnMainThread(() => host.Commit(draft)).ConfigureAwait(false);
            foreach (var diagnostic in host.Diagnostics) {
                MainCore.Log.Wrn($"[{nameof(O5ScriptManager)}] {diagnostic}");
            }
            if (changed && !disposed) {
                await Task.Run(() => MainCore.V8.GenerateImplJs()).ConfigureAwait(false);
            }
        } catch (Exception e) {
            MainCore.Log.Err($"[{nameof(O5ScriptManager)}] Reload failed: {e}");
        } finally {
            reloadGate.Release();
        }
        OnReloaded?.Invoke();
    }

    private static Task<T> RunOnMainThread<T>(Func<T> action) {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        MainThread.Enqueue(() => {
            try {
                done.SetResult(action());
            } catch (Exception e) {
                done.SetException(e);
            }
        });
        return done.Task;
    }

    /// <summary>All .o5s files under <paramref name="root"/>, including subfolders. Skips dot-folders.</summary>
    public static string[] FindScripts(string root) => [.. Directory
        .GetFiles(root, "*.o5s", SearchOption.AllDirectories)
        .Where(file => !V8.Scripting.Tag.JSScriptLoader.RelativeName(root, file).Split('/').Any(part => part.StartsWith(".")))
        .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)];

    private static List<(string Path, string Source)> ReadScripts(string root) =>
        [.. FindScripts(root).Select(file => (file, ReadSource(file)))];

    // Editors briefly lock a file while saving it.
    private static string ReadSource(string filePath) {
        for (int i = 0; i < 10; i++) {
            try {
                return File.ReadAllText(filePath);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Thread.Sleep(50);
            }
        }
        return null;
    }

    /// <summary>Follows the Auto Reload switch, which .js and .o5s scripts share. Main thread only.</summary>
    public void UpdateWatcher() {
        bool enabled = MainCore.Conf.EnableJSScriptWatcher && IsAvailable && !disposed;
        if (enabled && watcher == null) {
            watcher = new FileSystemWatcher(ScriptFolderPath, "*.o5s") {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                IncludeSubdirectories = true
            };
            watcher.Changed += OnScriptChanged;
            watcher.Created += OnScriptChanged;
            watcher.Deleted += OnScriptChanged;
            watcher.Renamed += OnScriptChanged;
            watcher.EnableRaisingEvents = true;
        } else if (!enabled && watcher != null) {
            watcher.Dispose();
            watcher = null;
        }
    }

    private void OnScriptChanged(object sender, FileSystemEventArgs e) {
        var next = new CancellationTokenSource();
        Interlocked.Exchange(ref watchDebounce, next)?.Cancel();
        _ = DebouncedReloadAsync(next.Token);
    }

    private async Task DebouncedReloadAsync(CancellationToken cancellationToken) {
        try {
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        } catch (OperationCanceledException) {
            return;
        }
        await ReloadAsync().ConfigureAwait(false);
    }

    public void Dispose() {
        disposed = true;
        TagManager.Changed -= OnTagsChanged;
        Interlocked.Exchange(ref watchDebounce, null)?.Cancel();
        watcher?.Dispose();
        watcher = null;
        host.Dispose();
    }
}
