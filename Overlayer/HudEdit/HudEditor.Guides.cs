using O5Kit.Behaviour;
using O5Kit.Factory;
using Overlayer.Compat;
using Overlayer.Core;
using Overlayer.UI.Utility;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

#if ML && IL2CPP
using Il2CppTMPro;
#else
using TMPro;
#endif

namespace Overlayer.HudEdit;

// Rulers along the top and left of the free area, in screen pixels. Drag out of a ruler to
// make a guide line (top ruler: a horizontal one), drag a guide to move it, drag it back onto
// its ruler to remove it. Things snap to guides. Guides are kept as a fraction of the screen,
// so they stay in the same spot at another resolution.
internal static partial class HudEditor {
    private const float RulerPx = 22f;
    private const float GuideHitPx = 9f;

    private static readonly Color RulerColor = new(0.11f, 0.11f, 0.13f, 0.92f);
    private static readonly Color RulerTick = new(1f, 1f, 1f, 0.35f);
    private static readonly Color UserGuideColor = new(0.25f, 0.85f, 1f, 0.9f);

    private static RectTransform rulerLayer, rulerBars, rulerTop, rulerLeft, rulerCorner, guideLayer;
    private static CanvasGroup rulerBarsGroup;
    private static O5Kit.Control.O5Button rulersButton;
    private static TextMeshProUGUI guideLabel;
    private static readonly List<(RectTransform Rect, TextMeshProUGUI Label, bool Vertical, int Pixel)> rulerTicks = [];
    // Where pixel 0 falls on each ruler, and what the ticks were last built and placed for.
    private static (int Width, int Height, float Scale) ticksBuilt;
    private static (float Top, float Left) ticksPlaced;

    // A guide line on screen: which guide it shows, and where it was last put.
    private sealed class GuideView {
        public RectTransform Rect, Line;
        public int Index = -2;
        public bool Vertical;
        public float Local = float.NaN, Span, Scale;
    }

    private static readonly List<GuideView> guideViews = [];

    // The guides as numbers (a fraction of the screen), parsed again only when their text changes.
    private static readonly List<(string Text, bool Valid, bool Vertical, float At)> parsedGuides = [];

    // The guide being dragged: from a ruler (index -1) or an existing one; Vertical = an x line.
    private static int guideDragIndex = -2;
    private static bool guideDragVertical;
    private static Vector2 guideDragPos;

    private static bool RulersShown => MainCore.Conf.HudRulers.Value;

    private static List<string> GuideList => MainCore.Conf.HudGuides.Value ??= [];

    // "x0.5" = a vertical line half way across, "y0.25" = a horizontal line a quarter up.
    private static bool TryGuide(int index, out bool vertical, out float screen) {
        string s = GuideList[index];
        while (parsedGuides.Count <= index) {
            parsedGuides.Add(default);
        }
        var guide = parsedGuides[index];
        if (guide.Text == null || guide.Text != s) {
            float f = 0f;
            bool valid = s.Length > 1 && s[0] is 'x' or 'y'
                && float.TryParse(s.Substring(1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f);
            parsedGuides[index] = guide = (s, valid, s.Length > 1 && s[0] == 'x', f);
        }
        vertical = guide.Vertical;
        screen = guide.At * (vertical ? Screen.width : Screen.height);
        return guide.Valid;
    }

    private static string GuideString(bool vertical, float screen)
        => (vertical ? "x" : "y") + (screen / (vertical ? Screen.width : Screen.height)).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Screen positions of the guides (x lines, y lines), for snapping.</summary>
    private static void GuideLines(List<float> xs, List<float> ys) {
        if (!RulersShown) {
            return;
        }
        for (int i = 0; i < GuideList.Count; i++) {
            if (TryGuide(i, out bool vertical, out float at)) {
                (vertical ? xs : ys).Add(at);
            }
        }
    }

    private static void BuildRulers() {
        rulerLayer = NewRect("Rulers", root);
        Stretch(rulerLayer);
        guideLayer = NewRect("Guides", rulerLayer);
        Stretch(guideLayer);

        rulerBars = NewRect("RulerBars", rulerLayer);
        Stretch(rulerBars);
        rulerBarsGroup = rulerBars.gameObject.AddComponent<CanvasGroup>();

        rulerTop = Band("RulerTop", false);
        rulerTop.anchorMin = new Vector2(0f, 1f);
        rulerTop.anchorMax = Vector2.one;
        rulerTop.pivot = new Vector2(0.5f, 1f);
        rulerLeft = Band("RulerLeft", true);
        rulerLeft.anchorMin = Vector2.zero;
        rulerLeft.anchorMax = new Vector2(0f, 1f);
        rulerLeft.pivot = new Vector2(0f, 0.5f);
        rulerCorner = NewImage("RulerCorner", rulerBars, RulerColor).rectTransform;
        rulerCorner.anchorMin = rulerCorner.anchorMax = rulerCorner.pivot = new Vector2(0f, 1f);
        rulerCorner.anchoredPosition = Vector2.zero;
        rulerCorner.sizeDelta = new Vector2(RulerPx, RulerPx);

        guideLabel = O5Factory.ControlText(O5KitAdapters.Ctx, rulerLayer, 13f, true);
        guideLabel.rectTransform.anchorMin = guideLabel.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
        guideLabel.rectTransform.sizeDelta = new Vector2(80f, 20f);
        guideLabel.color = UserGuideColor;
        guideLabel.raycastTarget = false;
        guideLabel.gameObject.SetActive(false);
        ApplyRulerLayout();
    }

    private static RectTransform Band(string name, bool vertical) {
        var band = NewImage(name, rulerBars, RulerColor);
        band.raycastTarget = true;
        band.gameObject.AddComponent<RectMask2D>();
        UnityUtils.AddEvents(band.gameObject.AddComponent<EventTrigger>(),
            // Dragging out of the top ruler makes a horizontal line, out of the left one a vertical line.
            (EventTriggerType.BeginDrag, e => BeginGuideDrag(-1, vertical, UnityUtils.AsPointerEventData(e))),
            (EventTriggerType.Drag, e => DragGuide(UnityUtils.AsPointerEventData(e))),
            (EventTriggerType.EndDrag, e => EndGuideDrag(UnityUtils.AsPointerEventData(e))));
        return band.rectTransform;
    }

    // Rulers sit flush along the top and left edges of the screen.
    private static void ApplyRulerLayout() {
        if (rulerLayer == null) {
            return;
        }
        rulerLayer.gameObject.SetActive(RulersShown);
        rulerTop.offsetMin = new Vector2(RulerPx, -RulerPx);
        rulerTop.offsetMax = Vector2.zero;
        rulerLeft.offsetMin = Vector2.zero;
        rulerLeft.offsetMax = new Vector2(RulerPx, -RulerPx);
    }

    private static void ToggleRulers() {
        MainCore.Conf.HudRulers.Value = !RulersShown;
        MainCore.ConfMgr.RequestSave();
        UpdateRulersButton();
        ApplyPanelLayout();
    }

    private static void UpdateRulersButton() {
        if (rulersButton == null) {
            return;
        }
        rulersButton.NormalColor = RulersShown ? O5KitAdapters.Ctx.Theme.ObjectButton : UiStyle.Ghost;
        rulersButton.UpdateVisual(true);
    }

    // ---- dragging guides ----

    private static void BeginGuideDrag(int index, bool vertical, PointerEventData e) {
        if (e == null || e.button != PointerEventData.InputButton.Left) {
            return;
        }
        guideDragIndex = index;
        guideDragVertical = vertical;
        guideDragPos = e.position;
    }

    private static void DragGuide(PointerEventData e) {
        if (guideDragIndex < -1 || e == null) {
            return;
        }
        guideDragPos = e.position;
        // Shift: whole tens of pixels.
        if (Shift) {
            guideDragPos = new Vector2(Mathf.Round(guideDragPos.x / 10f) * 10f, Mathf.Round(guideDragPos.y / 10f) * 10f);
        }
    }

    private static void EndGuideDrag(PointerEventData e) {
        if (guideDragIndex < -1) {
            return;
        }
        int index = guideDragIndex;
        guideDragIndex = -2;
        Vector2 at = guideDragPos;
        // Dropped back on its ruler (or off the screen): gone.
        bool remove = OverRuler(guideDragVertical ? rulerLeft : rulerTop, at)
            || at.x < 0f || at.y < 0f || at.x > Screen.width || at.y > Screen.height;
        var before = GuideList.ToList();
        var list = GuideList;
        if (index >= 0 && index < list.Count) {
            list.RemoveAt(index);
        }
        if (!remove) {
            list.Add(GuideString(guideDragVertical, guideDragVertical ? at.x : at.y));
        }
        var after = list.ToList();
        if (before.SequenceEqual(after)) {
            return;
        }
        void Set(List<string> guides) {
            MainCore.Conf.HudGuides.Value = guides.ToList();
            MainCore.ConfMgr.RequestSave();
        }
        Set(after);
        undo.Push(new ActionCommand(() => Set(before), () => Set(after)));
    }

    private static bool OverRuler(RectTransform ruler, Vector2 screen)
        => ruler != null && RectTransformUtility.RectangleContainsScreenPoint(ruler, screen, null);

    // ---- drawing ----

    private static void RenderRulers() {
        if (rulerLayer == null || !RulersShown) {
            return;
        }
        // Ticks every 50 px, numbers every 100.
        var built = (Screen.width, Screen.height, UiScale);
        bool rebuilt = rulerTicks.Count == 0 || built != ticksBuilt;
        if (rebuilt) {
            ticksBuilt = built;
            BuildTicks();
        }
        // Any layout change that moves the ticks moves pixel 0 too.
        RectTransformUtility.ScreenPointToLocalPointInRectangle(rulerTop, Vector2.zero, null, out var top);
        RectTransformUtility.ScreenPointToLocalPointInRectangle(rulerLeft, Vector2.zero, null, out var left);
        var origin = (top.x, left.y);
        if (rebuilt || origin != ticksPlaced) {
            ticksPlaced = origin;
            foreach (var (rect, _, vertical, px) in rulerTicks) {
                var band = vertical ? rulerLeft : rulerTop;
                RectTransformUtility.ScreenPointToLocalPointInRectangle(band, vertical ? new Vector2(0f, px) : new Vector2(px, 0f), null, out var local);
                rect.anchoredPosition = vertical ? new Vector2(0f, local.y) : new Vector2(local.x, 0f);
            }
        }

        var lines = GuideList;
        while (guideViews.Count < lines.Count + 1) {
            guideViews.Add(NewGuideView(guideViews.Count));
        }
        int used = 0;
        for (int i = 0; i < lines.Count; i++) {
            if (i == guideDragIndex || !TryGuide(i, out bool vertical, out float at)) {
                continue;
            }
            PlaceGuide(guideViews[used++], vertical, at, i);
        }
        // The one being dragged (new or moved).
        if (guideDragIndex >= -1) {
            float at = guideDragVertical ? guideDragPos.x : guideDragPos.y;
            PlaceGuide(guideViews[used++], guideDragVertical, at, guideDragIndex);
            guideLabel.gameObject.SetActive(true);
            guideLabel.text = Mathf.RoundToInt(at).ToString();
            guideLabel.rectTransform.anchoredPosition = ToLocal(guideDragPos + new Vector2(30f, 16f) * UiScale);
        } else {
            Show(guideLabel.rectTransform, false);
        }
        for (int i = used; i < guideViews.Count; i++) {
            Show(guideViews[i].Rect, false);
        }
    }

    private static void BuildTicks() {
        foreach (var t in rulerTicks) {
            if (t.Rect != null) {
                UnityEngine.Object.Destroy(t.Rect.gameObject);
            }
        }
        rulerTicks.Clear();
        void Add(bool vertical, int px) {
            bool major = px % 100 == 0;
            var band = vertical ? rulerLeft : rulerTop;
            var tick = NewRect("Tick", band);
            tick.anchorMin = tick.anchorMax = vertical ? new Vector2(1f, 0.5f) : new Vector2(0.5f, 0f);
            tick.pivot = vertical ? new Vector2(1f, 0.5f) : new Vector2(0.5f, 0f);
            float pxWidth = Mathf.Max(1f, 1.25f / UiScale);
            tick.sizeDelta = vertical ? new Vector2(major ? 8f : 4f, pxWidth) : new Vector2(pxWidth, major ? 8f : 4f);
            tick.gameObject.AddComponent<Image>().color = RulerTick;
            tick.GetComponent<Image>().raycastTarget = false;
            TextMeshProUGUI label = null;
            if (major) {
                label = O5Factory.ControlText(O5KitAdapters.Ctx, tick, 10f, true);
                label.raycastTarget = false;
                label.color = UiStyle.Caption;
                label.text = px.ToString();
                label.enableWordWrapping = false;
                var r = label.rectTransform;
                r.anchorMin = r.anchorMax = vertical ? new Vector2(0f, 0.5f) : new Vector2(0.5f, 1f);
                r.sizeDelta = new Vector2(40f, 14f);
                if (vertical) {
                    // Numbers run up the left ruler.
                    r.localEulerAngles = new Vector3(0f, 0f, 90f);
                    r.anchoredPosition = new Vector2(-8f, 0f);
                    label.alignment = TextAlignmentOptions.Center;
                } else {
                    r.pivot = new Vector2(0f, 1f);
                    r.anchoredPosition = new Vector2(3f, 12f);
                    label.alignment = TextAlignmentOptions.TopLeft;
                }
            }
            rulerTicks.Add((tick, label, vertical, px));
        }
        for (int x = 0; x <= Screen.width; x += 50) {
            Add(false, x);
        }
        for (int y = 0; y <= Screen.height; y += 50) {
            Add(true, y);
        }
    }

    private static GuideView NewGuideView(int n) {
        var hit = NewImage("Guide" + n, guideLayer, Color.clear);
        hit.raycastTarget = true;
        var line = NewImage("Line", hit.rectTransform, UserGuideColor);
        Stretch(line.rectTransform);
        var rect = hit.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        var view = new GuideView { Rect = rect, Line = line.rectTransform };
        UnityUtils.AddEvents(hit.gameObject.AddComponent<EventTrigger>(),
            (EventTriggerType.BeginDrag, e => {
                if (view.Index >= -1) {
                    BeginGuideDrag(view.Index, view.Vertical, UnityUtils.AsPointerEventData(e));
                }
            }),
            (EventTriggerType.Drag, e => DragGuide(UnityUtils.AsPointerEventData(e))),
            (EventTriggerType.EndDrag, e => EndGuideDrag(UnityUtils.AsPointerEventData(e))));
        return view;
    }

    private static void PlaceGuide(GuideView view, bool vertical, float screen, int index) {
        view.Index = index;
        Show(view.Rect, true);
        Vector2 point = ToLocal(vertical ? new Vector2(screen, 0f) : new Vector2(0f, screen));
        float local = vertical ? point.x : point.y;
        float span = vertical ? root.rect.height : root.rect.width;
        float scale = UiScale;
        if (view.Vertical == vertical && view.Local == local && view.Span == span && view.Scale == scale) {
            return;
        }
        view.Vertical = vertical;
        view.Local = local;
        view.Span = span;
        view.Scale = scale;
        var rect = view.Rect;
        rect.anchoredPosition = vertical ? new Vector2(local, 0f) : new Vector2(0f, local);
        rect.sizeDelta = vertical ? new Vector2(GuideHitPx, span) : new Vector2(span, GuideHitPx);
        var line = view.Line;
        line.anchorMin = vertical ? new Vector2(0.5f, 0f) : new Vector2(0f, 0.5f);
        line.anchorMax = vertical ? new Vector2(0.5f, 1f) : new Vector2(1f, 0.5f);
        float pxWidth = 1f / scale;
        line.sizeDelta = vertical ? new Vector2(pxWidth, 0f) : new Vector2(0f, pxWidth);
        line.anchoredPosition = Vector2.zero;
    }

    private static void DestroyRulers() {
        rulerLayer = rulerBars = rulerTop = rulerLeft = rulerCorner = guideLayer = null;
        rulerBarsGroup = null;
        guideLabel = null;
        rulersButton = null;
        rulerTicks.Clear();
        guideViews.Clear();
        guideDragIndex = -2;
    }
}
