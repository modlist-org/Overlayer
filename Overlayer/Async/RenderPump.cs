using HarmonyLib;
using Overlayer.Core;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Overlayer.Async;

/// <summary>
/// Fallback frame driver for titles where no MonoBehaviour update callback
/// fires on runtime-added objects (observed: Superliminal 2019.4 — Awake runs,
/// but Update/LateUpdate/FixedUpdate/OnGUI never do, and MelonLoader OnUpdate
/// never arrives either). Drives <see cref="MainCore.Tick"/> from the native
/// render callbacks instead, which must fire while the game draws frames.
/// Where updates do arrive, the callbacks are removed again after a few frames.
/// </summary>
public static class RenderPump {
    private const int ConfirmingUpdates = 10;

    private static readonly object _sync = new();
    private static bool _hooked;
    private static bool _patched;
    private static bool _watchesScenes;
    private static volatile bool _probing;
    private static int _updates;
    private static HarmonyLib.Harmony _harmony;
    private static Compat.OverlayerLogger _log;
    private static Camera.CameraCallback _onPreRender;

    internal static bool UpdatesConfirmed => !_probing;

    public static void Ensure(HarmonyLib.Harmony harmony, Compat.OverlayerLogger log) {
        lock (_sync) {
            _harmony = harmony;
            _log = log;
            Hook();
            PatchRender();
            if (!_watchesScenes) {
                _watchesScenes = true;
                try {
#if ML && IL2CPP
                    SceneManager.sceneLoaded += new Action<Scene, LoadSceneMode>(OnSceneLoaded);
#else
                    SceneManager.sceneLoaded += OnSceneLoaded;
#endif
                } catch (Exception ex) {
                    log.Wrn($"[RenderPump] sceneLoaded subscribe failed: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
    }

    // A scene load may destroy our root, and with it the objects whose updates were confirmed.
    // Only onPreRender is re-hooked here; re-patching Camera.Render on every scene load could hitch.
    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        lock (_sync) {
            Hook();
        }
    }

    private static void Hook() {
        _updates = 0;
        if (!_probing) {
            _probing = true;
            MainThread.Enqueue(Probe);
        }
        if (_hooked) {
            return;
        }
        _hooked = true;
        try {
#if ML && IL2CPP
            _onPreRender ??= new Action<Camera>(OnPreRender);
#else
            _onPreRender ??= OnPreRender;
#endif
            Camera.onPreRender += _onPreRender;
        } catch (Exception ex) {
            _log.Err($"[RenderPump] onPreRender subscribe failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // Runs in the Update of MainThread, which sits on the same object as UpdatePump: where one is called, both are.
    private static void Probe() {
        lock (_sync) {
            if (++_updates < ConfirmingUpdates) {
                MainThread.Enqueue(Probe);
                return;
            }
            _probing = false;
            Unhook();
        }
    }

    private static void Unhook() {
        if (_hooked) {
            _hooked = false;
            try {
                Camera.onPreRender -= _onPreRender;
            } catch (Exception ex) {
                _log.Wrn($"[RenderPump] onPreRender unsubscribe failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
        if (_patched) {
            _patched = false;
            try {
                _harmony.Unpatch(RenderMethod, PostfixMethod);
            } catch (Exception ex) {
                _log.Wrn($"[RenderPump] Camera.Render unpatch failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private static MethodInfo RenderMethod => typeof(Camera).GetMethod("Render", Type.EmptyTypes);
    private static MethodInfo PostfixMethod => typeof(RenderPump).GetMethod(nameof(RenderPostfix), BindingFlags.NonPublic | BindingFlags.Static);

    private static void PatchRender() {
        if (_patched) {
            return;
        }
        try {
            MethodInfo render = RenderMethod;
            if (render == null) {
                _log.Err("[RenderPump] Camera.Render() not found.");
                return;
            }
            _harmony.Patch(render, postfix: new HarmonyMethod(PostfixMethod));
            _patched = true;
        } catch (Exception ex) {
            _log.Err($"[RenderPump] Camera.Render patch failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void OnPreRender(Camera cam) => Drive();

    private static void RenderPostfix() => Drive();

    private static void Drive() {
        if (MainCore.Runtime == null) {
            return;
        }
        try {
            MainCore.Tick();
        } catch (Exception ex) {
            try {
                MainCore.Log.Msg($"[RenderPump] Tick threw: {ex.GetType().Name}: {ex.Message}");
            } catch {
            }
        }
    }
}
