using Newtonsoft.Json.Linq;
using Overlayer.IO.Fx;
using Overlayer.IO.Interface;
using Overlayer.IO.Overlay;
using Overlayer.ModuleAPI;
using Overlayer.TextEngine.Core;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

#if ML && IL2CPP
using MelonLoader;
using Il2CppTMPro;
#else
using TMPro;
#endif

namespace Overlayer.Overlay;

public sealed class OvObject : ISettingsFile {
    public readonly GameObject GameObject;
    public RectTransform RectTransform { get; private set; }
    public CanvasGroup CanvasGroup { get; private set; }

    internal string SourceFile { get; set; }

    public TextEngineUpdater TextUpdater { get; private set; }

    public OvObject Parent { get; private set; }
    public readonly List<OvObject> Children = [];

    public OvObjectSettings Config = new();

    private bool _hasAnyFx;
    private int _hasAnyFxVersion = -1;
    private int _hasAnyFxFrame;
    private OvObjectSettings _hasAnyFxConfig;
    private const int FxCheckFrames = 60;
    private static int _nextFxCheck;
    private readonly int _fxCheckOffset = _nextFxCheck++ % FxCheckFrames;

    // Walking every settings value is ~300 calls; recompute only when an Fx
    // flag changed, the config was swapped, or (safety net) once a second,
    // each object in a frame of its own.
    public bool HasAnyFx {
        get {
            var config = Config;
            if (config == null) {
                return false;
            }
            int version = FxValue.FxVersion;
            int frame = Time.frameCount;
            if (version != _hasAnyFxVersion || !ReferenceEquals(config, _hasAnyFxConfig)
                || (frame + _fxCheckOffset) % FxCheckFrames == 0 && frame != _hasAnyFxFrame
                || frame - _hasAnyFxFrame > FxCheckFrames || frame < _hasAnyFxFrame) {
                _hasAnyFx = config.HasAnyFx;
                _hasAnyFxVersion = version;
                _hasAnyFxConfig = config;
                _hasAnyFxFrame = frame;
            }
            return _hasAnyFx;
        }
    }

    private string _lastName;
    private bool _lastEnabled;
    private bool _lastHasRectMask2D;
    private bool _lastRectMask2DEnabled;
    private string _lastText;
    private RectMask2D _rectMask;
    private Vector2 _layoutTextSize;

    public OvObject() : this(false) {
    }

    public OvObject(bool bare) {
        GameObject = new GameObject("OvObject");
        if (bare) {
            Config.RectTransformConfig = null;
            Config.CanvasGroupConfig = null;
            Config.TransformConfig = new();
        } else {
            RectTransform = GameObject.AddComponent<RectTransform>();
            CanvasGroup = GameObject.AddComponent<CanvasGroup>();
            Config.RectTransformConfig = new();
            Config.CanvasGroupConfig = new();
        }

        ApplyConfig();
    }

    public OvObject CreateOvObject() {
        var obj = new OvObject(bare: Config.RectTransformConfig == null);
        Attach(obj);
        return obj;
    }

    public OvObject Clone() {
        var clone = new OvObject(bare: Config.RectTransformConfig == null) {
            Config = Config.Copy()
        };
        clone.ApplyComponent();
        clone.ApplyConfig();

        foreach (var child in Children) {
            clone.Attach(child.Clone());
        }

        return clone;
    }

    public void ApplyConfig() {
        bool wasEnabled = _lastEnabled;
        _lastName = Config.Name.Value;
        _lastEnabled = Config.Enabled.Value;
        GameObject.name = _lastName;
        GameObject.SetActive(_lastEnabled);
        Config.RectTransformConfig?.ToUnity(GameObject);
        Config.CanvasGroupConfig?.ToUnity(GameObject);
        Config.TransformConfig?.ToUnity(GameObject);
        if (Config.TextConfig != null) {
            // The text engine writes the text; TextConfig.Text only holds that of old files.
            Config.TextEngineConfig ??= OvTextSettings.FromLegacy(Config.TextConfig.Text.Value);
            Config.TextConfig.ToUnity(GameObject, includeText: false);
            _lastText = Config.TextEngineConfig.Text.Value;
            if (TextUpdater?.Engine != null) TextUpdater.Engine.LocalTags = Config.TextEngineConfig.Text.LocalTags;
            TextUpdater?.SetText(_lastText);
        }
        Config.MovingManConfig?.ToUnity(GameObject);
        Config.ColorRangeConfig?.ToUnity(GameObject);
        Config.CanvasConfig?.ToUnity(GameObject);
        Config.HorizontalLayoutGroupConfig?.ToUnity(GameObject);
        Config.VerticalLayoutGroupConfig?.ToUnity(GameObject);
        Config.GridLayoutGroupConfig?.ToUnity(GameObject);
#if !IL2CPP
        Config.GraphConfig?.ToUnity(GameObject);
#endif
        Config.RainConfig?.ToUnity(GameObject);
        Config.ImageConfig?.ToUnity(GameObject);
        Config.MaskConfig?.ToUnity(GameObject);
        Config.ShadowConfig?.ToUnity(GameObject);
        Config.OutlineConfig?.ToUnity(GameObject);
        Config.ContentSizeFitterConfig?.ToUnity(GameObject);

#if !IL2CPP
        Config.BoxCollider2DConfig?.ToUnity(GameObject);
        Config.Rigidbody2DConfig?.ToUnity(GameObject);
#endif
        ApplyIfAvailable<MeshFilter>(Config.MeshFilterConfig);
        ApplyIfAvailable<MeshRenderer>(Config.MeshRendererConfig);
        ApplyIfAvailable<BoxCollider>(Config.BoxColliderConfig);
        ApplyIfAvailable<SphereCollider>(Config.SphereColliderConfig);
        ApplyIfAvailable<CapsuleCollider>(Config.CapsuleColliderConfig);
        ApplyIfAvailable<MeshCollider>(Config.MeshColliderConfig);
        ApplyIfAvailable<Rigidbody>(Config.RigidbodyConfig);
        ApplyIfAvailable<Light>(Config.LightConfig);
        _lastHasRectMask2D = Config.HasRectMask2D.Value;
        _lastRectMask2DEnabled = Config.RectMask2DEnabled.Value;
        if (_lastEnabled && !wasEnabled) {
            RefreshChildren(resumed: true);
        }
    }

    private void ApplyIfAvailable<T>(IO.UnityComponent.UnityComponentSettingsBase cfg) where T : Component {
        if (cfg != null && O5Kit.Behaviour.UnityUtils.IsComponentTypeAvailable<T>()) {
            cfg.ToUnity(GameObject);
        }
    }

    private void RefreshIfAvailable<T>(IO.UnityComponent.UnityComponentSettingsBase cfg) where T : Component {
        if (cfg != null && O5Kit.Behaviour.UnityUtils.IsComponentTypeAvailable<T>()) {
            cfg.RefreshFx(GameObject);
        }
    }

    public void RefreshFx() => RefreshFx(resumed: false);

    // resumed: this object was not shown until now, so its text is from before as well.
    internal void RefreshFx(bool resumed) {
        if (GameObject == null || Config == null) {
            return;
        }

        // Nothing below a disabled object shows, so only what may enable it again runs.
        if (!Config.Enabled.Value) {
            if (_lastEnabled) {
                _lastEnabled = false;
                GameObject.SetActive(false);
            }
            return;
        }
        bool enabling = !_lastEnabled;
        resumed |= enabling;

        if (HasAnyFx) {
            if (FxUtil.Changed(ref _lastName, Config.Name.Value)) GameObject.name = _lastName;
            Config.RectTransformConfig?.RefreshFx(GameObject);
            Config.CanvasGroupConfig?.RefreshFx(GameObject);
            Config.TransformConfig?.RefreshFx(GameObject);
            Config.TextConfig?.RefreshFx(GameObject);
            if (Config.TextEngineConfig != null && TextUpdater != null) {
                if (FxUtil.Changed(ref _lastText, Config.TextEngineConfig.Text.Value)) TextUpdater.Engine.Text = _lastText;
                TextUpdater.Engine.LocalTags = Config.TextEngineConfig.Text.LocalTags;
            }
            Config.MovingManConfig?.RefreshFx(GameObject);
            Config.ColorRangeConfig?.RefreshFx(GameObject);
            Config.CanvasConfig?.RefreshFx(GameObject);
            Config.HorizontalLayoutGroupConfig?.RefreshFx(GameObject);
            Config.VerticalLayoutGroupConfig?.RefreshFx(GameObject);
            Config.GridLayoutGroupConfig?.RefreshFx(GameObject);
#if !IL2CPP
            Config.GraphConfig?.RefreshFx(GameObject);
#endif
            Config.RainConfig?.RefreshFx(GameObject);
            Config.ImageConfig?.RefreshFx(GameObject);
            Config.MaskConfig?.RefreshFx(GameObject);
            Config.ShadowConfig?.RefreshFx(GameObject);
            Config.OutlineConfig?.RefreshFx(GameObject);
            Config.ContentSizeFitterConfig?.RefreshFx(GameObject);
#if !IL2CPP
            Config.BoxCollider2DConfig?.RefreshFx(GameObject);
            Config.Rigidbody2DConfig?.RefreshFx(GameObject);
#endif
            RefreshIfAvailable<MeshFilter>(Config.MeshFilterConfig);
            RefreshIfAvailable<MeshRenderer>(Config.MeshRendererConfig);
            RefreshIfAvailable<BoxCollider>(Config.BoxColliderConfig);
            RefreshIfAvailable<SphereCollider>(Config.SphereColliderConfig);
            RefreshIfAvailable<CapsuleCollider>(Config.CapsuleColliderConfig);
            RefreshIfAvailable<MeshCollider>(Config.MeshColliderConfig);
            RefreshIfAvailable<Rigidbody>(Config.RigidbodyConfig);
            RefreshIfAvailable<Light>(Config.LightConfig);
            bool rectMaskChanged = FxUtil.ApplyIfChanged(ref _lastHasRectMask2D, Config.HasRectMask2D.Value, _ => { });
            if (rectMaskChanged) {
                ApplyComponent();
                ApplyConfig();
            } else if (_lastHasRectMask2D && _rectMask != null) {
                if (FxUtil.Changed(ref _lastRectMask2DEnabled, Config.RectMask2DEnabled.Value)) _rectMask.enabled = _lastRectMask2DEnabled;
            }
        }
        if (resumed) {
            TextUpdater?.RenderNow();
        }

        // Child Fx values must continue ticking even when this object's own
        // settings have no Fx. Otherwise Fx-enabled descendants never update.
        RefreshChildren(resumed);

        // Last, so it never shows with the values from before.
        if (enabling) {
            _lastEnabled = true;
            GameObject.SetActive(true);
        }
    }

    private void RefreshChildren(bool resumed) {
        foreach (var child in Children) {
            child?.RefreshFx(resumed);
        }
    }

    public void ApplyComponent() {
        if (GameObject == null) {
            return;
        }

        // shortcut: dropping RectTransformConfig only stops managing it; the component
        // itself stays dormant (Unity won't remove the Transform). Re-adding the
        // config reuses or re-adds the component below.
        if (Config.RectTransformConfig != null && GameObject.GetComponent<RectTransform>() == null) {
            GameObject.AddComponent<RectTransform>();
        }
        RectTransform = GameObject.GetComponent<RectTransform>();
        EnsureComponent<CanvasGroup>(Config.CanvasGroupConfig != null);
        CanvasGroup = GameObject.GetComponent<CanvasGroup>();

        if (Config.TextConfig != null && Config.ImageConfig != null) {
            Config.ImageConfig = null;
        }

        bool tc = Config.TextConfig != null;

        if (tc) {
            Config.TextEngineConfig ??= OvTextSettings.FromLegacy(
                Config.TextConfig.Text
            );
        } else {
            Config.TextEngineConfig = null;
        }
        var tmp = EnsureComponent<TextMeshProUGUI>(tc);
        var updater = EnsureComponent<TextEngineUpdater>(tc);

        if (tc) {
            if (updater != null && tmp != null) {
                updater.Init(tmp);
                TextUpdater = updater;
            }
        } else {
            TextUpdater = null;
        }

        if (!tc) {
            Config.ColorRangeConfig = null;
        }
        var movingMan = EnsureComponent<MovingManComponent>(Config.MovingManConfig != null);
        var colorRange = EnsureComponent<ColorRangeComponent>(tc && Config.ColorRangeConfig != null);
        var nestedCanvas = EnsureComponent<Canvas>(Config.CanvasConfig != null);
        if (nestedCanvas != null) {
            O5Kit.Core.O5ColorSpace.Track(nestedCanvas, fallbackBgLuma: 0.30f);
        }
        EnsureComponent<HorizontalLayoutGroup>(Config.HorizontalLayoutGroupConfig != null);
        EnsureComponent<VerticalLayoutGroup>(Config.VerticalLayoutGroupConfig != null);
        EnsureComponent<GridLayoutGroup>(Config.GridLayoutGroupConfig != null);
#if !IL2CPP
        var graphComp = EnsureComponent<OvGraphComponent>(Config.GraphConfig != null);
        O5Kit.Behaviour.UnityUtils.InitInjectedMaskableGraphic(graphComp);
#endif
        EnsureComponent<OvRainComponent>(Config.RainConfig != null);
        var text = GameObject.GetComponent<TextMeshProUGUI>();
        movingMan?.Init(text, RectTransform);
        colorRange?.Init(text);
        EnsureComponent<Image>(Config.ImageConfig != null);
        EnsureComponent<ContentSizeFitter>(Config.ContentSizeFitterConfig != null);
        EnsureComponent<Mask>(Config.MaskConfig != null);
        // An outline is a shadow too, and ShadowSettings takes the first one: the outline is made again below.
        if (Config.ShadowConfig != null && FindExact<Shadow>() == null && FindExact<Outline>() is { } outline) {
            Object.DestroyImmediate(outline);
        }
        EnsureComponent<Shadow>(Config.ShadowConfig != null);

        _rectMask = EnsureComponent<RectMask2D>(Config.HasRectMask2D.Value);
        _rectMask?.enabled = Config.RectMask2DEnabled.Value;

        EnsureComponent<Outline>(Config.OutlineConfig != null);

#if !IL2CPP
        EnsureComponent<BoxCollider2D>(Config.BoxCollider2DConfig != null);
        EnsureComponent<Rigidbody2D>(Config.Rigidbody2DConfig != null);
#endif
        EnsureComponent<MeshFilter>(Config.MeshFilterConfig != null);
        EnsureComponent<MeshRenderer>(Config.MeshRendererConfig != null);
        EnsureComponent<BoxCollider>(Config.BoxColliderConfig != null);
        EnsureComponent<SphereCollider>(Config.SphereColliderConfig != null);
        EnsureComponent<CapsuleCollider>(Config.CapsuleColliderConfig != null);
        EnsureComponent<MeshCollider>(Config.MeshColliderConfig != null);
        EnsureComponent<Rigidbody>(Config.RigidbodyConfig != null);
        EnsureComponent<Light>(Config.LightConfig != null);
    }

#if ML && IL2CPP
    private static readonly HashSet<Type> _injectedComponents = [];
#endif

    // GetComponent also finds derived types: asking for a Shadow may give the Outline.
    private T FindExact<T>() where T : Component {
#if ML && IL2CPP
        // Stripped from the game; see EnsureComponent.
        if (Il2CppInterop.Runtime.Il2CppClassPointerStore<T>.NativeClassPtr == IntPtr.Zero) {
            return null;
        }
#endif
        var first = GameObject.GetComponent<T>();
        if (first == null || IsExact(first)) {
            return first;
        }
        foreach (var other in GameObject.GetComponents<T>()) {
            if (IsExact(other)) {
                return other;
            }
        }
        return null;
    }

#if ML && IL2CPP
    // The wrapper's .NET type is only what was asked for.
    private static bool IsExact<T>(T component) where T : Component =>
        component.ObjectClass == Il2CppInterop.Runtime.Il2CppClassPointerStore<T>.NativeClassPtr;
#else
    private static bool IsExact<T>(T component) where T : Component => component.GetType() == typeof(T);
#endif

    private T EnsureComponent<T>(bool enabled) where T : Component {
        if (GameObject == null) {
            return null;
        }

#if ML && IL2CPP
        // Only inject mod-defined components; stripped native Unity components have
        // NativeClassPtr == IntPtr.Zero and calling GetComponent/AddComponent<T>() on
        // them passes 0x20 to Class_FromIl2CppType_Hook and SIGABRTs.
        if (Il2CppInterop.Runtime.Il2CppClassPointerStore<T>.NativeClassPtr == IntPtr.Zero) {
            if (typeof(T).Assembly == typeof(OvObject).Assembly) {
                lock (_injectedComponents) {
                    if (_injectedComponents.Add(typeof(T))) {
                        try {
                            Il2CppInterop.Runtime.Injection.ClassInjector.RegisterTypeInIl2Cpp<T>();
                        } catch (Exception e) {
                            try {
                                Overlayer.Core.MainCore.Log.Err($"[OvObject] RegisterTypeInIl2Cpp<{typeof(T).Name}> failed: {e.GetType().Name}: {e.Message}");
                            } catch {
                            }
                        }
                    }
                }
            }
            if (Il2CppInterop.Runtime.Il2CppClassPointerStore<T>.NativeClassPtr == IntPtr.Zero) {
                return null;
            }
        }
#endif

        T comp = FindExact<T>();

        if (!enabled) {
            if (comp != null) {
                Object.Destroy(comp);
            }

            return null;
        }

        if (comp == null) {
#if ML && IL2CPP
            try {
                comp = GameObject.AddComponent<T>();
            } catch (Exception e) {
                try {
                    Overlayer.Core.MainCore.Log.Err($"[OvObject] AddComponent<{typeof(T).Name}> failed: {e.GetType().Name}: {e.Message}");
                } catch {
                }
                return null;
            }
#else
            comp = GameObject.AddComponent<T>();
#endif
        }

        return comp;
    }

    public void Attach(OvObject child) {
        if (child == null || child.GameObject == null) {
            return;
        }

        if (child == this) {
            return;
        }

        if (child.Parent == this) {
            return;
        }

        child.Parent?.Children.Remove(child);
        child.Parent = this;

        if (!Children.Contains(child)) {
            Children.Add(child);
        }

        child.GameObject.transform.SetParent(GameObject.transform, false);
        child.GameObject.transform.SetSiblingIndex(Children.Count - 1);
    }

    public void Detach() {
        if (Parent == null) {
            return;
        }

        var oldParent = Parent;
        Parent = null;
        oldParent.Children.Remove(this);

        if (GameObject != null && OverlayCore.Transform != null) {
            GameObject.transform.SetParent(OverlayCore.Transform, false);
        }
    }

    public void SetChildIndex(OvObject child, int index) {
        if (child == null || child.Parent != this) {
            return;
        }

        int currentIndex = Children.IndexOf(child);
        if (currentIndex < 0) {
            return;
        }

        Children.RemoveAt(currentIndex);

        index = O5Kit.Core.MathCompat.Clamp(index, 0, Children.Count);
        Children.Insert(index, child);

        for (int i = 0; i < Children.Count; i++) {
            Children[i].GameObject.transform.SetSiblingIndex(i);
        }
    }

    public void BringToFront(OvObject child) => SetChildIndex(child, Children.Count - 1);

    public void SendToBack(OvObject child) => SetChildIndex(child, 0);

    public JToken Serialize() {
        var json = new JObject {
            [nameof(Config)] = Config.Serialize()
        };

        if (Children != null && Children.Count > 0) {
            json[nameof(Children)] = new JArray(Children.Select(x => x.Serialize()));
        }

        return json;
    }

    public void Deserialize(JToken token) {
        if (token == null) {
            return;
        }

        if (token[nameof(Config)] != null) {
            Config.Deserialize(token[nameof(Config)]);
        }

        if (token[nameof(Children)] is JArray array) {
            for (int i = Children.Count - 1; i >= 0; i--) {
                Children[i].Dispose();
            }
            Children.Clear();

            foreach (var item in array) {
                var obj = new OvObject(bare: item[nameof(Config)]?[nameof(OvObjectSettings.RectTransformConfig)] == null);
                obj.Deserialize(item);

                Attach(obj);
                obj.ApplyComponent();
                obj.ApplyConfig();
            }
        }

        ApplyConfig();
    }

    internal void RefreshLayout() {
        ApplyComponent();
        ApplyConfig();

        foreach (var child in Children) {
            child.RefreshLayout();
        }
    }

    private bool HasLayout => RectTransform != null
        && (Config.HorizontalLayoutGroupConfig != null || Config.VerticalLayoutGroupConfig != null
            || Config.GridLayoutGroupConfig != null || Config.ContentSizeFitterConfig != null);

    /// <summary>
    /// Rebuilds the layouts in this tree, inner ones first, whose contents changed size since the last time,
    /// or all of them. Returns whether the contents changed.
    /// </summary>
    internal bool RebuildLayout(bool all, bool inLayout, ref bool rebuilt) {
        // Unity rebuilds what is enabled later by itself.
        if (GameObject == null || !_lastEnabled) {
            return false;
        }
        bool layout = HasLayout;
        inLayout |= layout;
        bool changed = all;
        foreach (var child in Children) {
            changed |= child.RebuildLayout(all, inLayout, ref rebuilt);
        }

        var text = TextUpdater != null ? TextUpdater.Tmp : null;
        if (text != null && Config.TextConfig != null) {
            changed |= Config.TextConfig.ApplyLateFont(text);
            if (inLayout) {
                changed |= FxUtil.Changed(ref _layoutTextSize, new Vector2(text.preferredWidth, text.preferredHeight));
            }
        }

        if (layout && changed) {
            LayoutRebuilder.ForceRebuildLayoutImmediate(RectTransform);
            rebuilt = true;
        }
        return changed;
    }

    public void Dispose() {
        for (int i = Children.Count - 1; i >= 0; i--) {
            Children[i].Dispose();
        }

        Children.Clear();

        Parent?.Children.Remove(this);
        Parent = null;

        try {
            IO.Fx.FxDisposal.DisposeDeep(Config);
        } catch {
        }

        if (GameObject != null) {
            GameObject.transform.SetParent(null);
            Object.Destroy(GameObject);
        }
    }

#if ML && IL2CPP
    [RegisterTypeInIl2Cpp]
#endif
    public class TextEngineUpdater
#if ML && IL2CPP
        (IntPtr ptr) : MonoBehaviour(ptr)
#else
        : MonoBehaviour
#endif
    {
        private static readonly List<WeakReference<TextEngineUpdater>> AllUpdaters = [];

        public TextMeshProUGUI Tmp;
        public TextEngineCore Engine;

        public void Awake() => AllUpdaters.Add(new WeakReference<TextEngineUpdater>(this));

        public void Init(TextMeshProUGUI tmp) {
            Tmp = tmp;
            Engine ??= new();
        }

        public void SetText(string text) {
            text ??= string.Empty;
            bool changed = Engine.Text != text;
            Engine.Text = text;
            // The layout that follows needs the text. While it compiles, the one from before stays.
            if (lastText == null || changed && Engine.State != TextEngineState.Compiling) {
                RenderNow();
            }
        }

        /// <summary>Shows the current text now instead of at this frame's <see cref="Update"/>.</summary>
        internal void RenderNow() {
            if (Tmp != null && Engine != null) {
                lastRenderedFrame = Time.frameCount;
                Apply(Engine.Get());
            }
        }

        internal void Flush() {
            if (Tmp != null && Engine != null) {
                Apply(Engine.Get());
                Tmp.ForceMeshUpdate();
            }
        }

        private static int renderedFrame = -1;
        private static readonly List<TextEngineUpdater> FrameUpdaters = [];
        private static readonly List<TextEngineCore> FrameEngines = [];
        private static string[] frameResults = new string[16];
        private int lastRenderedFrame = -1;
        private string lastText;
#if ML && IL2CPP
        private const int ReassertFrames = 60;
        private int assignedFrame;
#endif

        public void Update() {
            if (Tmp == null || Engine == null) {
                return;
            }

            int frame = Time.frameCount;
            if (renderedFrame != frame) {
                renderedFrame = frame;
                RenderAllActive(frame);
            }
            // Enabled after this frame's batch ran: render on its own.
            if (lastRenderedFrame != frame) {
                lastRenderedFrame = frame;
                Apply(Engine.Get());
            }
        }

        // All active overlays share one V8 transition for their JS tags per frame.
        private static void RenderAllActive(int frame) {
            FrameUpdaters.Clear();
            FrameEngines.Clear();
            foreach (var wr in AllUpdaters) {
                if (wr.TryGetTarget(out var updater) && updater != null && updater.isActiveAndEnabled
                    && updater.Tmp != null && updater.Engine != null) {
                    FrameUpdaters.Add(updater);
                    FrameEngines.Add(updater.Engine);
                }
            }
            if (frameResults.Length < FrameEngines.Count) frameResults = new string[FrameEngines.Count * 2];
            TextEngineCore.GetAll(FrameEngines, frameResults);
            for (int i = 0; i < FrameUpdaters.Count; i++) {
                FrameUpdaters[i].lastRenderedFrame = frame;
                FrameUpdaters[i].Apply(frameResults[i]);
                frameResults[i] = null;
            }
            FrameUpdaters.Clear();
            FrameEngines.Clear();
        }

        // Unchanged text keeps its memoized instance, so skip TMP's O(n) setter
        // compare. Something else may rewrite Tmp.text, hence the second check. On
        // IL2CPP the getter and setter both copy the string, so there the text is
        // set again about once a second instead.
        private void Apply(string text) {
#if ML && IL2CPP
            int frame = Time.frameCount;
            if (ReferenceEquals(text, lastText) && frame - assignedFrame is >= 0 and < ReassertFrames) {
                return;
            }
            assignedFrame = frame;
#else
            if (ReferenceEquals(text, lastText) && ReferenceEquals(Tmp.text, text)) {
                return;
            }
#endif
            lastText = text;
            Tmp.text = text;
        }

        public void OnDestroy() {
            Engine?.Dispose();
            AllUpdaters.RemoveAll(wr => !wr.TryGetTarget(out var u) || u == this);
        }

        private static int recompileRequested;

        /// <summary><see cref="RecompileAll"/> at the next frame, once for all requests until then. Safe on any thread.</summary>
        internal static void RequestRecompileAll() {
            if (Interlocked.Exchange(ref recompileRequested, 1) == 0) {
                Async.MainThread.Enqueue(static () => {
                    // Reset first: a request from now on may be about tags this run misses.
                    Interlocked.Exchange(ref recompileRequested, 0);
                    RecompileAll();
                });
            }
        }

        public static void RecompileAll() {
            foreach (var wr in AllUpdaters) {
                if (wr.TryGetTarget(out var updater)) {
                    updater.Engine?.ForceRecompile();
                }
            }
        }
    }
}
