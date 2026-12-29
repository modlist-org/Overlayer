using Overlayer.IO.UnityComponent.Impl;
using Overlayer.Overlay;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

#if ML && IL2CPP
using Il2CppTMPro;
#else
using TMPro;
#endif

namespace Overlayer.HudEdit;

// One editable HUD piece: an object (at any depth) inside an overlay canvas.
internal sealed class HudElement {
    public OvCanvas Canvas { get; private set; }
    public readonly OvObject Object;
    public readonly RectTransform Rect;
    public readonly RectTransformSettings Config;
    private readonly LockKind lockKind;
    public int Depth { get; private set; }
    /// <summary>Locked with the lock toggle (can't be picked on screen).</summary>
    public bool UserLocked { get; private set; }

    // Looked up again on every collect, and when one of them got destroyed.
    private TextMeshProUGUI text;
    private Graphic graphic;
    private TextMeshProUGUI graphicText;
    private Mask mask;
    private MeshRenderer mesh;
    private OvRainComponent rain;
    private ContentSizeFitter fitter;

    private enum LockKind { None, Package, User, Layout }

    private HudElement(OvCanvas canvas, OvObject obj, LockKind lockKind, int depth, bool userLocked) {
        UserLocked = userLocked;
        Canvas = canvas;
        Object = obj;
        Rect = obj.RectTransform;
        Config = obj.Config.RectTransformConfig;
        this.lockKind = lockKind;
        Depth = depth;
        RefreshComponents();
    }

    private void RefreshComponents() {
        var go = Object.GameObject;
        text = go.GetComponent<TextMeshProUGUI>();
        graphic = go.GetComponent<Graphic>();
        graphicText = O5Kit.Behaviour.UnityUtils.TryCastComponent<TextMeshProUGUI>(graphic);
        mask = go.GetComponent<Mask>();
        mesh = O5Kit.Behaviour.UnityUtils.SafeGetComponent<MeshRenderer>(go);
        rain = go.GetComponent<OvRainComponent>();
        fitter = go.GetComponent<ContentSizeFitter>();
    }

    // ---- per-frame cache ----

    // Between BeginRead and EndRead (the editor's own tick) each element's box and visibility are
    // worked out once. Edits made through an element drop them. Everywhere else (clicks, menu
    // actions, undo) objects can change in any way between two reads, so those always read live.
    private static bool reading;
    private static int version;
    private static readonly Dictionary<OvObject, HudElement> byObject = [];

    internal static void BeginRead() {
        version++;
        reading = true;
    }

    internal static void EndRead() => reading = false;

    /// <summary>Something moved, resized or changed: the next read looks again.</summary>
    internal static void Invalidate() => version++;

    internal static bool IsReading => reading;

    [Flags]
    private enum Known { None = 0, Alive = 1, Visible = 2, Own = 4, Content = 8 }

    private int cachedVersion = -1;
    private Known known;
    private bool alive, visible, contentAny;
    private Vector2 contentMin, contentMax;
    private readonly Vector3[] own = new Vector3[4];

    // True when the value has to be worked out (and is then taken as known).
    private bool Needs(Known what) {
        if (cachedVersion != version) {
            cachedVersion = version;
            known = Known.None;
        }
        if ((known & what) != 0) {
            return false;
        }
        known |= what;
        return true;
    }

    public string Name => Object.GameObject != null ? Object.GameObject.name : "?";
    public bool IsAlive {
        get {
            if (!reading) {
                return AliveNow;
            }
            if (Needs(Known.Alive)) {
                alive = AliveNow;
            }
            return alive;
        }
    }

    private bool AliveNow => Rect != null && Object.GameObject != null && Object.GameObject.activeInHierarchy;

    public bool Locked => lockKind != LockKind.None;
    /// <summary>Placed by its parent's layout group: can't be moved, but can change order.</summary>
    public bool LayoutDriven => lockKind == LockKind.Layout;
    /// <summary>Nothing about it can change (a layout group only takes its position).</summary>
    public bool ReadOnly => Locked && !LayoutDriven;
    public string LockReason => lockKind switch {
        LockKind.Package => HudEditor.Tr("HUD_LOCK_PACKAGE", "Installed package (read-only)"),
        LockKind.User => HudEditor.Tr("HUD_LOCK_USER", "Locked"),
        LockKind.Layout => HudEditor.Tr("HUD_LOCK_LAYOUT", "Positioned by a layout group"),
        _ => null,
    };

    // A tag/JS expression owns the value; dragging would fight it every frame.
    public bool CanMove => !Locked && !Config.AnchoredPosition.UseFx;
    public bool CanScale => !Locked && !Config.Scale.UseFx;
    public bool CanRotate => !Locked && !Config.Rotation.UseFx;
    // Width / height: not for groups (their box is their children) or sizes a fitter sets.
    public bool CanResizeX => CanResize(0);
    public bool CanResizeY => CanResize(1);

    internal bool IsFitterDriven(int axis) {
        var f = reading ? fitter : Object.GameObject.GetComponent<ContentSizeFitter>();
        return f != null && f.enabled
            && (axis == 0 ? f.horizontalFit : f.verticalFit) != ContentSizeFitter.FitMode.Unconstrained;
    }

    internal void SyncFittedLayout() {
        if (IsFitterDriven(0) || IsFitterDriven(1)) {
            LayoutRebuilder.ForceRebuildLayoutImmediate(Rect);
            Invalidate();
        }
    }

    internal void RefreshTextBounds() {
        if (text != null && text.enabled && !string.IsNullOrEmpty(text.text)) {
            text.ForceMeshUpdate();
            Invalidate();
        }
    }

    private bool CanResize(int axis) => !Locked && !Config.SizeDelta.UseFx && !IsGroup && !IsFitterDriven(axis);

    public struct State {
        public Vector2 Position;
        public Vector3 Scale;
        public float Rotation;
        public Vector2 Size;
        public Vector2 AnchorMin;
        public Vector2 AnchorMax;
        public Vector2 Pivot;
    }

    public bool CanAnchor => !Locked && !Config.AnchorMin.UseFx && !Config.AnchorMax.UseFx && !Config.Pivot.UseFx;

    public State Capture() => new() {
        Position = Config.AnchoredPosition.StaticValue,
        Scale = Config.Scale.StaticValue,
        Rotation = Config.Rotation.StaticValue,
        Size = Config.SizeDelta.StaticValue,
        AnchorMin = Config.AnchorMin.StaticValue,
        AnchorMax = Config.AnchorMax.StaticValue,
        Pivot = Config.Pivot.StaticValue,
    };

    public void Apply(State state) {
        if (CanAnchor) {
            Config.AnchorMin.StaticValue = state.AnchorMin;
            Config.AnchorMax.StaticValue = state.AnchorMax;
            Config.Pivot.StaticValue = state.Pivot;
        }
        if (CanMove) {
            Config.AnchoredPosition.StaticValue = state.Position;
        }
        if (CanScale) {
            Config.Scale.StaticValue = state.Scale;
        }
        if (CanRotate) {
            Config.Rotation.StaticValue = state.Rotation;
        }
        if (!Locked && !Config.SizeDelta.UseFx) {
            bool writeX = !IsFitterDriven(0);
            bool writeY = !IsFitterDriven(1);
            if (writeX || writeY) {
                Config.SizeDelta.StaticValue = new Vector2(
                    writeX ? state.Size.x : Config.SizeDelta.StaticValue.x,
                    writeY ? state.Size.y : Config.SizeDelta.StaticValue.y);
            }
        }
        Config.ToUnity(Object.GameObject);
        Invalidate();
    }

    // Moves by a screen-space offset, converted into the parent's local space.
    public Vector2 ScreenToParentDelta(Vector2 screenDelta) {
        var parent = Rect.parent;
        return parent == null ? screenDelta : (Vector2)parent.InverseTransformVector(new Vector3(screenDelta.x, screenDelta.y, 0f));
    }

    /// <summary>
    /// True when this object actually renders something visible on its own (not an empty container,
    /// disabled/fully-transparent Graphic, empty TMP text, or stencil-only Mask).
    /// </summary>
    public static bool IsVisiblyRendered(OvObject obj) {
        if (obj?.GameObject == null) {
            return false;
        }
        if (obj.GameObject.GetComponent<OvRainComponent>() != null) {
            return true;
        }
        var mesh = O5Kit.Behaviour.UnityUtils.SafeGetComponent<MeshRenderer>(obj.GameObject);
        if (mesh != null && mesh.enabled) {
            return true;
        }
        var graphic = obj.GameObject.GetComponent<Graphic>();
        if (graphic == null || !graphic.enabled || graphic.color.a <= 0.001f) {
            return false;
        }
        if (O5Kit.Behaviour.UnityUtils.TryCastComponent<TextMeshProUGUI>(graphic) is { } tmp && string.IsNullOrWhiteSpace(tmp.text)) {
            return false;
        }
        var mask = obj.GameObject.GetComponent<Mask>();
        if (mask != null && mask.enabled && !mask.showMaskGraphic) {
            return false;
        }
        return true;
    }

    public bool HasVisibleRender {
        get {
            if (!reading) {
                return IsVisiblyRendered(Object);
            }
            if (Needs(Known.Visible)) {
                visible = VisibleNow();
            }
            return visible;
        }
    }

    // IsVisiblyRendered with the components at hand.
    private bool VisibleNow() {
        if (Object.GameObject == null) {
            return false;
        }
        if (Gone(graphic) || Gone(text) || Gone(mask) || Gone(mesh) || Gone(rain)) {
            RefreshComponents();
        }
        if (rain != null || (mesh != null && mesh.enabled)) {
            return true;
        }
        if (graphic == null || !graphic.enabled || graphic.color.a <= 0.001f) {
            return false;
        }
        if (graphicText != null && string.IsNullOrWhiteSpace(graphicText.text)) {
            return false;
        }
        return mask == null || !mask.enabled || mask.showMaskGraphic;
    }

    // Had one, but it was destroyed since (as opposed to never having one).
    private static bool Gone(Component component) => component is not null && component == null;

    /// <summary>
    /// Holds children and renders nothing itself. Never blocks clicks on its children
    /// (selectable from the canvas tree or right-click context menu).
    /// </summary>
    public bool IsGroup => Object.Children.Count > 0 && !HasVisibleRender;

    public void GetScreenCorners(Vector3[] corners) {
        if (reading) {
            // A group's box comes from its children, unless it has text (even if that is see-through).
            if (OwnCorners() || !IsGroup || !ContentBounds()) {
                Array.Copy(own, corners, 4);
            } else {
                SetBox(corners, contentMin, contentMax);
            }
            return;
        }
        if (TextCorners(Rect, text, corners)) {
            return;
        }
        // Nothing drawn of its own (a group): its box is what its children show, so a
        // full-screen layout group doesn't cover the whole screen for picking and snapping.
        if (IsGroup && ContentBounds(Object, out Vector2 min, out Vector2 max)) {
            SetBox(corners, min, max);
            return;
        }
        O5Kit.Behaviour.UnityUtils.GetWorldCornersSafe(Rect, corners);
    }

    private static void SetBox(Vector3[] corners, Vector2 min, Vector2 max) {
        corners[0] = new Vector3(min.x, min.y);
        corners[1] = new Vector3(min.x, max.y);
        corners[2] = new Vector3(max.x, max.y);
        corners[3] = new Vector3(max.x, min.y);
    }

    private bool ownIsText;

    // What the object itself takes up (cached): its text, else its rect. True when it's the text.
    private bool OwnCorners() {
        if (Needs(Known.Own)) {
            ownIsText = TextCorners(Rect, text, own);
            if (!ownIsText) {
                O5Kit.Behaviour.UnityUtils.GetWorldCornersSafe(Rect, own);
            }
        }
        return ownIsText;
    }

    // The box of everything visible under this object (cached): each child's own is reused by
    // every group above it, so a frame visits an object once however deep it sits.
    private bool ContentBounds() {
        if (!Needs(Known.Content)) {
            return contentAny;
        }
        var min = new Vector2(float.MaxValue, float.MaxValue);
        var max = new Vector2(float.MinValue, float.MinValue);
        bool any = false;
        foreach (var child in Object.Children) {
            if (child == null) {
                continue;
            }
            if (!byObject.TryGetValue(child, out var el)) {
                // Not collected (yet): a new object, or one without a rect.
                any |= AddLive(child, ref min, ref max);
                continue;
            }
            if (!el.IsAlive) {
                continue;
            }
            if (el.HasVisibleRender) {
                el.OwnCorners();
                Grow(el.own, ref min, ref max);
                any = true;
            }
            if (child.Children.Count > 0 && el.ContentBounds()) {
                min = Vector2.Min(min, el.contentMin);
                max = Vector2.Max(max, el.contentMax);
                any = true;
            }
        }
        contentMin = min;
        contentMax = max;
        return contentAny = any;
    }

    private static void Grow(Vector3[] points, ref Vector2 min, ref Vector2 max) {
        for (int i = 0; i < 4; i++) {
            min = Vector2.Min(min, points[i]);
            max = Vector2.Max(max, points[i]);
        }
    }

    private static bool TextCorners(RectTransform rect, TextMeshProUGUI tmp, Vector3[] corners) {
        if (tmp == null || !tmp.enabled || string.IsNullOrEmpty(tmp.text)) {
            return false;
        }
        Bounds b = tmp.textBounds;
        if (b.size.x <= 0.01f || b.size.y <= 0.01f) {
            return false;
        }
        Vector3 min = b.min, max = b.max;
        corners[0] = rect.TransformPoint(new Vector3(min.x, min.y, 0f));
        corners[1] = rect.TransformPoint(new Vector3(min.x, max.y, 0f));
        corners[2] = rect.TransformPoint(new Vector3(max.x, max.y, 0f));
        corners[3] = rect.TransformPoint(new Vector3(max.x, min.y, 0f));
        return true;
    }

    private static readonly Vector3[] scratch = new Vector3[4];

    // Screen box of everything visible under (and including) obj; groups add up their children.
    private static bool ContentBounds(OvObject obj, out Vector2 min, out Vector2 max) {
        min = new Vector2(float.MaxValue, float.MaxValue);
        max = new Vector2(float.MinValue, float.MinValue);
        bool any = false;
        foreach (var child in obj.Children) {
            any |= AddLive(child, ref min, ref max);
        }
        return any;
    }

    private static bool AddLive(OvObject child, ref Vector2 min, ref Vector2 max) {
        if (child?.GameObject == null || !child.GameObject.activeInHierarchy || child.RectTransform == null) {
            return false;
        }
        bool any = false;
        if (IsVisiblyRendered(child)) {
            if (!TextCorners(child.RectTransform, child.GameObject.GetComponent<TextMeshProUGUI>(), scratch)) {
                O5Kit.Behaviour.UnityUtils.GetWorldCornersSafe(child.RectTransform, scratch);
            }
            Grow(scratch, ref min, ref max);
            any = true;
        }
        if (child.Children.Count > 0 && ContentBounds(child, out var cMin, out var cMax)) {
            min = Vector2.Min(min, cMin);
            max = Vector2.Max(max, cMax);
            any = true;
        }
        return any;
    }

    public Vector2 ScreenPivot => Rect.position;

    /// <summary>Resizes the rect to the visible text (keeps the pivot in place).</summary>
    public bool FitToText() {
        if (text == null || Config.SizeDelta.UseFx) {
            return false;
        }
        text.ForceMeshUpdate();
        Vector2 size = text.GetPreferredValues(text.text);
        if (size.x <= 0f || size.y <= 0f) {
            return false;
        }
        Config.SizeDelta.StaticValue = new Vector2(Mathf.Ceil(size.x), Mathf.Ceil(size.y));
        Config.ToUnity(Object.GameObject);
        Invalidate();
        return true;
    }

    internal static bool IsPackage(OvCanvas canvas) => canvas.IsPackage;

    /// <summary>The collected element of an object, or null.</summary>
    internal static HudElement Of(OvObject obj) => obj != null && byObject.TryGetValue(obj, out var el) ? el : null;

    /// <summary>Forgets every element (the editor closed).</summary>
    internal static void Forget() {
        byObject.Clear();
        Invalidate();
    }

    // Depth-first, parents before children: later entries draw on top. An object keeps its element
    // while its lock stays the same, so undo entries and the selection stay valid.
    public static List<HudElement> Collect() {
        var list = new List<HudElement>(byObject.Count);
        anyLocks = Core.MainCore.Conf.HudLocked.Value?.Count > 0;
        foreach (var canvas in OverlayCore.Canvases) {
            if (canvas?.GameObject == null || !canvas.GameObject.activeInHierarchy) {
                continue;
            }
            LockKind canvasLock = IsPackage(canvas) ? LockKind.Package : LockKind.None;
            foreach (var obj in canvas.OvObjects) {
                Add(list, canvas, obj, canvasLock, 0);
            }
        }
        byObject.Clear();
        foreach (var el in list) {
            byObject[el.Object] = el;
        }
        Invalidate();
        return list;
    }

    // Working out an object's lock name is slow; most of the time nothing is locked.
    private static bool anyLocks;

    private static void Add(List<HudElement> list, OvCanvas canvas, OvObject obj, LockKind inheritedLock, int depth) {
        if (obj?.GameObject == null || !obj.GameObject.activeInHierarchy) {
            return;
        }
        if (obj.RectTransform != null && obj.Config?.RectTransformConfig != null) {
            var parent = obj.GameObject.transform.parent;
            bool layoutDriven = parent != null && parent.GetComponent<LayoutGroup>() != null;
            bool userLocked = anyLocks && HudEditor.IsUserLocked(canvas, obj);
            LockKind reason = inheritedLock != LockKind.None ? inheritedLock : userLocked ? LockKind.User : layoutDriven ? LockKind.Layout : LockKind.None;
            bool pickLocked = userLocked || inheritedLock == LockKind.User;
            if (byObject.TryGetValue(obj, out var el) && el.lockKind == reason) {
                el.Canvas = canvas;
                el.Depth = depth;
                el.UserLocked = pickLocked;
                el.RefreshComponents();
            } else {
                el = new HudElement(canvas, obj, reason, depth, pickLocked);
            }
            list.Add(el);
            // A locked object's children are locked with it.
            if (userLocked && inheritedLock == LockKind.None) {
                inheritedLock = LockKind.User;
            }
        }
        foreach (var child in obj.Children) {
            Add(list, canvas, child, inheritedLock, depth + 1);
        }
    }

    // ---- structure ----

    /// <summary>
    /// Changes whenever <see cref="Collect"/> would find something else: objects added, removed,
    /// moved, shown or hidden, or components that decide how an element looks and is laid out.
    /// Allocation-free, so it can run every frame.
    /// </summary>
    internal static ulong StructureHash() {
        ulong h = 14695981039346656037UL;
        Mix(ref h, Core.MainCore.Conf.HudLocked.Value?.Count ?? 0);
        foreach (var canvas in OverlayCore.Canvases) {
            if (canvas?.GameObject == null || !canvas.GameObject.activeInHierarchy) {
                continue;
            }
            Mix(ref h, Id(canvas));
            Mix(ref h, canvas.OvObjects.Count);
            foreach (var obj in canvas.OvObjects) {
                AddStructure(ref h, obj);
            }
        }
        return h;
    }

    private static void AddStructure(ref ulong h, OvObject obj) {
        // Parents are active here, so the object's own switch decides.
        if (obj?.GameObject == null || !obj.GameObject.activeSelf) {
            Mix(ref h, 0);
            return;
        }
        Mix(ref h, Id(obj));
        var c = obj.Config;
        if (c != null) {
            Mix(ref h, (c.TextConfig != null ? 1 : 0) | (c.ImageConfig != null ? 2 : 0) | (c.MaskConfig != null ? 4 : 0)
                | (c.RainConfig != null ? 8 : 0) | (c.GraphConfig != null ? 16 : 0) | (c.MeshRendererConfig != null ? 32 : 0)
                | (c.ContentSizeFitterConfig != null ? 64 : 0) | (c.RectTransformConfig != null ? 128 : 0)
                | (c.HorizontalLayoutGroupConfig != null ? 256 : 0) | (c.VerticalLayoutGroupConfig != null ? 512 : 0)
                | (c.GridLayoutGroupConfig != null ? 1024 : 0));
        }
        Mix(ref h, obj.Children.Count);
        foreach (var child in obj.Children) {
            AddStructure(ref h, child);
        }
    }

    internal static void Mix(ref ulong hash, int value) => hash = unchecked((hash ^ (uint)value) * 1099511628211UL);

    internal static int Id(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
}
