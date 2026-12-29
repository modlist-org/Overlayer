using Overlayer.Tween;
using Overlayer.IO.Fx;
using Overlayer.Compat;
using O5Kit.Core;
using Overlayer.IO.UnityComponent.Impl;
using Overlayer.IO.UnityComponent;
using Overlayer.IO.Overlay;
using Overlayer.IO.User;
using Overlayer.Overlay;
using Overlayer.Package;
using O5Kit.Input;
using Overlayer.Core;
using Overlayer.Resource;
using Overlayer.Tag.Diagnostics;
using Overlayer.TextEngine.Core;
using Overlayer.TextEngine.Highlight;
using O5Kit.Factory;
using O5Kit.Control;
using Overlayer.UI.Easing;
using Overlayer.UI.Objects.Impl;
using Overlayer.UI.Utility;
using Overlayer.Utility;
using O5Kit.Behaviour;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Rendering;

#if ML && IL2CPP
using Il2CppTMPro;
#else
using TMPro;
#endif

namespace Overlayer.UI.Overlay;

internal sealed class OvInspectorBuilder(
    RectTransform content,
    List<O5Object> controls,
    Action apply,
    Action save,
    Action rebuild,
    Action hierarchyChanged,
    List<(RectTransform Card, UnityComponentSettingsBase Settings)> componentCards = null
) {
    private enum AnchorMode { Custom = -1, Min, Middle, Max, Stretch }

    private readonly RectTransform content = content;
    private readonly List<O5Object> controls = controls;
    private readonly Action apply = apply;
    private readonly Action save = save;
    private readonly Action rebuild = rebuild;
    private readonly Action hierarchyChanged = hierarchyChanged;
    private string componentKey;

    public void BuildCanvas(OvCanvas canvas, Action<string> nameChanged) {
        var (_, identity) = Card("Canvas", false);
        Input(identity, "Canvas Name", null, canvas.Config.Name.Value, value => {
            canvas.Config.Name.Value = value;
            canvas.ApplyConfig();
            nameChanged(value);
        }, "canvas_name", hierarchyChanged, () => canvas.Config.Name.Value);

        var group = canvas.Config.CanvasGroupConfig;
        FxSlider(identity, "Opacity", group.Alpha, 1f, 0f, 1f, "canvas_alpha");
        FxToggle(identity, "Interactable", group.Interactable, false, "canvas_interactable");
        FxToggle(identity, "Blocks Raycasts", group.BlocksRaycasts, true, "canvas_raycast");
        FxToggle(identity, "Ignore Parent Groups", group.IgnoreParentGroups, false, "canvas_ignore_parent");

        var (_, rendering) = Card("Rendering", false);
        var canvasCfg = canvas.Config.CanvasConfig;
        FxEnum(rendering, "Render Mode", canvasCfg.RenderMode, RenderMode.ScreenSpaceOverlay, "canvas_render_mode");
        FxIntSlider(rendering, "Sorting Order", canvasCfg.SortingOrder, 32760, -32768f, 32767f, "canvas_sort");
        FxToggle(rendering, "Override Sorting", canvasCfg.OverrideSorting, true, "canvas_override_sorting");
        FxToggle(rendering, "Pixel Perfect", canvasCfg.PixelPerfect, false, "canvas_pixel_perfect");
        FxToggle(rendering, "Graphic Raycaster", canvas.Config.GraphicRaycasterConfig.Enabled, true, "canvas_graphic_raycast");

        var (_, scaling) = Card("Scaling", false);
        var scale = canvas.Config.CanvasScalerConfig;
        FxEnum(scaling, "Scale Mode", scale.UiScaleMode, CanvasScaler.ScaleMode.ScaleWithScreenSize, "canvas_scale_mode");
        FxVector2(scaling, "Reference", scale.ReferenceResolution, new Vector2(1920, 1080), 1f, 8192f, "canvas_reference", "F0");
        FxSlider(scaling, "Match Width / Height", scale.MatchWidthOrHeight, 0.5f, 0f, 1f, "canvas_match");
        FxSlider(scaling, "Scale Factor", scale.ScaleFactor, 1f, 0.01f, 10f, "canvas_scale_factor");

        BuildCanvasRectTransform(canvas);
        RememberShape(canvas.Config);
    }

    public void BuildObject(OvObject obj) {
        var (_, identity) = Card("Object", false);
        Input(identity, "Object Name", null, obj.Config.Name.Value, value => {
            obj.Config.Name.Value = value;
            apply();
        }, "obj_name", hierarchyChanged, () => obj.Config.Name.Value);
        FxToggle(identity, "Visible", obj.Config.Enabled, true, "obj_visible");

        var group = obj.Config.CanvasGroupConfig;
        if (group != null) {
            FxSlider(identity, "Opacity", group.Alpha, 1f, 0f, 1f, "obj_alpha");
            FxToggle(identity, "Interactable", group.Interactable, false, "obj_interactable");
            FxToggle(identity, "Blocks Raycasts", group.BlocksRaycasts, false, "obj_raycast");
        }

        BuildTransform(obj);

        if (obj.Config.TextConfig != null) {
            BuildText(obj, obj.Config.TextConfig);
        }
        if (obj.Config.CanvasConfig != null) {
            BuildCanvasComponent(obj, obj.Config.CanvasConfig);
        }
        if (obj.Config.HorizontalLayoutGroupConfig != null) {
            BuildHorizontalLayoutGroup(obj, obj.Config.HorizontalLayoutGroupConfig);
        }
        if (obj.Config.VerticalLayoutGroupConfig != null) {
            BuildVerticalLayoutGroup(obj, obj.Config.VerticalLayoutGroupConfig);
        }
        if (obj.Config.GridLayoutGroupConfig != null) {
            BuildGridLayoutGroup(obj, obj.Config.GridLayoutGroupConfig);
        }
        if (obj.Config.MovingManConfig != null) {
            BuildMovingMan(obj, obj.Config.MovingManConfig);
        }
        if (obj.Config.ColorRangeConfig != null) {
            BuildColorRange(obj, obj.Config.ColorRangeConfig);
        }
        if (obj.Config.GraphConfig != null) {
            BuildGraph(obj, obj.Config.GraphConfig);
        }
        if (obj.Config.RainConfig != null) {
            BuildRain(obj, obj.Config.RainConfig);
        }
        if (obj.Config.ImageConfig != null) {
            BuildImage(obj, obj.Config.ImageConfig);
        }
        if (obj.Config.ContentSizeFitterConfig != null) {
            BuildContentSizeFitter(obj, obj.Config.ContentSizeFitterConfig);
        }
        if (obj.Config.ShadowConfig != null) {
            BuildShadow(obj, obj.Config.ShadowConfig);
        }
        if (obj.Config.OutlineConfig != null) {
            BuildOutline(obj, obj.Config.OutlineConfig);
        }
        if (obj.Config.MaskConfig != null) {
            BuildMask(obj, obj.Config.MaskConfig);
        }
        if (obj.Config.HasRectMask2D.Value) {
            componentKey = "RECT_MASK_2D";
            bool shown = obj.Config.RectMask2DEnabled.Value;
            fits.Add(() => obj.Config.RectMask2DEnabled.Value == shown);
            var (_, rectMask) = O5Factory.Card(O5KitAdapters.Ctx, content, InspectorLabel("Rect Mask 2D"), shown, value => {
                shown = value;
                obj.Config.RectMask2DEnabled.Value = value;
                ApplyAndSave();
            }, () => {
                obj.Config.HasRectMask2D.Value = false;
                obj.Config.RectMask2DEnabled.Value = true;
                RefreshComponents(obj);
            });
            Label(rectMask, InspectorText(
                "COMPONENT_RECT_MASK_2D_DESCRIPTION",
                InspectorText("INSPECTOR_RECT_MASK_DESCRIPTION", "Clips child graphics to this object's rectangle.")));
            FxToggle(rectMask, "Enabled Fx", obj.Config.RectMask2DEnabled, true, "rect_mask_enabled");
        }
#if !IL2CPP
        if (obj.Config.BoxCollider2DConfig != null) {
            BuildBoxCollider2D(obj, obj.Config.BoxCollider2DConfig);
        }
        if (obj.Config.Rigidbody2DConfig != null) {
            BuildRigidbody2D(obj, obj.Config.Rigidbody2DConfig);
        }
#endif
        if (obj.Config.MeshFilterConfig != null) {
            BuildMeshFilter(obj, obj.Config.MeshFilterConfig);
        }
        if (obj.Config.MeshRendererConfig != null) {
            BuildMeshRenderer(obj, obj.Config.MeshRendererConfig);
        }
        if (obj.Config.BoxColliderConfig != null) {
            BuildBoxCollider(obj, obj.Config.BoxColliderConfig);
        }
        if (obj.Config.SphereColliderConfig != null) {
            BuildSphereCollider(obj, obj.Config.SphereColliderConfig);
        }
        if (obj.Config.CapsuleColliderConfig != null) {
            BuildCapsuleCollider(obj, obj.Config.CapsuleColliderConfig);
        }
        if (obj.Config.MeshColliderConfig != null) {
            BuildMeshCollider(obj, obj.Config.MeshColliderConfig);
        }
        if (obj.Config.RigidbodyConfig != null) {
            BuildRigidbody(obj, obj.Config.RigidbodyConfig);
        }
        if (obj.Config.LightConfig != null) {
            BuildLight(obj, obj.Config.LightConfig);
        }

        BuildAddComponent(obj);
        var target = obj.GameObject;
        bool rectMask2D = obj.Config.HasRectMask2D.Value;
        fits.Add(() => obj.GameObject == target && obj.Config.HasRectMask2D.Value == rectMask2D);
        RememberShape(obj.Config);
    }

    private void BuildTransform(OvObject obj) {
        RectTransformSettings cfg = obj.Config.RectTransformConfig;
        if (cfg == null) {
            BuildTransform3D(obj);
            return;
        }
        bool threeD = MainCore.Conf.Enable3DFeatures.Value;
        var (_, basic) = threeD
            ? Card("Rect Transform", true, () => {
                obj.Config.RectTransformConfig = null;
                obj.Config.TransformConfig ??= new TransformSettings();
                RefreshComponents(obj);
            })
            : Card("Rect Transform", false);
        Action refreshPositionFields = null;
        Action refreshPivotFields = null;
        RectTransform rectLayout = CompactRow(basic, 96f, 6f);
        rectLayout.GetComponent<LayoutElement>().preferredHeight = -1f;
        rectLayout.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
        rectLayout.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
        Action refreshAnchor = AnchorPresetControl(rectLayout, obj, () => {
            refreshPositionFields?.Invoke();
            refreshPivotFields?.Invoke();
        });
        refreshPositionFields = () => { };
        FxBlock(rectLayout, "Position", cfg.AnchoredPosition,
            group => refreshPositionFields = BuildRectPositionFields(group, obj), "rect_position_xy");
        // Fields show the RectTransform as it is, so a change from anywhere (MovingMan, a script,
        // a layout) shows up and lights the change bar. Locked while a known driver owns them.
        bool FitX() => obj.Config.ContentSizeFitterConfig?.ComponentEnabled.Value == true
            && obj.Config.ContentSizeFitterConfig.HorizontalFit.Value != ContentSizeFitter.FitMode.Unconstrained;
        bool FitY() => obj.Config.ContentSizeFitterConfig?.ComponentEnabled.Value == true
            && obj.Config.ContentSizeFitterConfig.VerticalFit.Value != ContentSizeFitter.FitMode.Unconstrained;
        bool SizeDriven() => FitX() || FitY() || ParentLayoutSizes(obj, 0) || ParentLayoutSizes(obj, 1)
            || MovingManDrives(obj, MovingManTarget.SizeDeltaX | MovingManTarget.SizeDeltaY);
        bool RotationXYDriven() => MovingManDrives(obj, MovingManTarget.RotationX | MovingManTarget.RotationY);
        bool RotationZDriven() => MovingManDrives(obj, MovingManTarget.RotationZ);
        bool ScaleDriven() => MovingManDrives(obj, MovingManTarget.ScaleX | MovingManTarget.ScaleY | MovingManTarget.ScaleZ);
        bool PositionZDriven() => MovingManDrives(obj, MovingManTarget.PositionZ);
        float Shown(Func<RectTransform, float> actual, float setting) => Alive(obj) ? actual(obj.RectTransform) : setting;
        // Euler angles don't read back uniquely: keep the set angles while the rotation is the same.
        Vector3 ShownEuler() {
            var set = new Vector3(cfg.RotationXY.Value.x, cfg.RotationXY.Value.y, cfg.Rotation.Value);
            if (!Alive(obj) || Quaternion.Angle(Quaternion.Euler(set), obj.RectTransform.localRotation) < 0.01f) {
                return set;
            }
            var e = obj.RectTransform.localEulerAngles;
            return new Vector3(SignedAngle(e.x), SignedAngle(e.y), SignedAngle(e.z));
        }
        FxNumericRow(basic, "Size", cfg.SizeDelta, [
            ("X", 200f, () => Shown(r => r.sizeDelta.x, cfg.SizeDelta.Value.x), value => { var v = cfg.SizeDelta.Value; v.x = value; cfg.SizeDelta.Value = v; refreshPositionFields(); }, "rect_size_x"),
            ("Y", 200f, () => Shown(r => r.sizeDelta.y, cfg.SizeDelta.Value.y), value => { var v = cfg.SizeDelta.Value; v.y = value; cfg.SizeDelta.Value = v; refreshPositionFields(); }, "rect_size_y")
        ], "F1", "rect_size", SizeDriven);
        FxFloatRow(basic, "Position", cfg.AnchoredPositionZ, 0f, "Z", "rect_position_z", "F1",
            () => Shown(r => r.anchoredPosition3D.z, cfg.AnchoredPositionZ.Value), PositionZDriven);
        FxNumericRow(basic, "Rotation XY", cfg.RotationXY, [
            ("X", 0f, () => ShownEuler().x, value => { var v = cfg.RotationXY.Value; v.x = value; cfg.RotationXY.Value = v; }, "rect_rotation_x"),
            ("Y", 0f, () => ShownEuler().y, value => { var v = cfg.RotationXY.Value; v.y = value; cfg.RotationXY.Value = v; }, "rect_rotation_y")
        ], "F1", "rect_rotation_xy", RotationXYDriven);
        FxFloatRow(basic, "Rotation Z", cfg.Rotation, 0f, "Z", "rect_rotation_z", "F1", () => ShownEuler().z, RotationZDriven);
        FxNumericRow3(basic, "Scale", cfg.Scale, [
            ("X", 1f, () => Shown(r => r.localScale.x, cfg.Scale.Value.x), value => { var v = cfg.Scale.Value; v.x = value; cfg.Scale.Value = v; }, "rect_scale_x"),
            ("Y", 1f, () => Shown(r => r.localScale.y, cfg.Scale.Value.y), value => { var v = cfg.Scale.Value; v.y = value; cfg.Scale.Value = v; }, "rect_scale_y"),
            ("Z", 1f, () => Shown(r => r.localScale.z, cfg.Scale.Value.z), value => { var v = cfg.Scale.Value; v.z = value; cfg.Scale.Value = v; }, "rect_scale_z")
        ], "F2", "rect_scale", ScaleDriven);
        refreshPivotFields = FxNumericRow(basic, "Pivot", cfg.Pivot, [
            ("X", 0.5f, () => cfg.Pivot.Value.x, value => { var v = cfg.Pivot.Value; v.x = value; cfg.Pivot.Value = v; }, "rect_pivot_x"),
            ("Y", 0.5f, () => cfg.Pivot.Value.y, value => { var v = cfg.Pivot.Value; v.y = value; cfg.Pivot.Value = v; }, "rect_pivot_y")
        ], "F2", "rect_pivot");

        var (_, anchors) = Card("Anchors", false);
        FxNumericRow(anchors, "Min", cfg.AnchorMin, [
            ("X", 0f, () => cfg.AnchorMin.Value.x, value => { var v = cfg.AnchorMin.Value; v.x = value; cfg.AnchorMin.Value = v; refreshAnchor(); refreshPositionFields(); }, "transform_anchor_min_x"),
            ("Y", 0f, () => cfg.AnchorMin.Value.y, value => { var v = cfg.AnchorMin.Value; v.y = value; cfg.AnchorMin.Value = v; refreshAnchor(); refreshPositionFields(); }, "transform_anchor_min_y")
        ], "F2", "transform_anchor_min");
        FxNumericRow(anchors, "Max", cfg.AnchorMax, [
            ("X", 1f, () => cfg.AnchorMax.Value.x, value => { var v = cfg.AnchorMax.Value; v.x = value; cfg.AnchorMax.Value = v; refreshAnchor(); refreshPositionFields(); }, "transform_anchor_max_x"),
            ("Y", 1f, () => cfg.AnchorMax.Value.y, value => { var v = cfg.AnchorMax.Value; v.y = value; cfg.AnchorMax.Value = v; refreshAnchor(); refreshPositionFields(); }, "transform_anchor_max_y")
        ], "F2", "transform_anchor_max");
    }

    private void BuildCanvasRectTransform(OvCanvas canvas) {
        RectTransformSettings cfg = canvas.Config.RectTransformConfig;
        var (_, basic) = Card("Rect Transform", false);
        Action refreshPositionFields = null;
        Action refreshPivotFields = null;
        RectTransform rectLayout = CompactRow(basic, 96f, 6f);
        rectLayout.GetComponent<LayoutElement>().preferredHeight = -1f;
        rectLayout.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
        rectLayout.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
        Action refreshAnchor = AnchorPresetControl(rectLayout, cfg, canvas.RectTransform, () => {
            refreshPositionFields?.Invoke();
            refreshPivotFields?.Invoke();
        });
        refreshPositionFields = () => { };
        FxBlock(rectLayout, "Position", cfg.AnchoredPosition,
            group => refreshPositionFields = BuildRectPositionFields(group, cfg), "canvas_rect_position_xy");
        FxNumericRow(basic, "Size", cfg.SizeDelta, [
            ("X", 200f, () => cfg.SizeDelta.Value.x, value => { var v = cfg.SizeDelta.Value; v.x = value; cfg.SizeDelta.Value = v; refreshPositionFields(); }, "canvas_rect_size_x"),
            ("Y", 200f, () => cfg.SizeDelta.Value.y, value => { var v = cfg.SizeDelta.Value; v.y = value; cfg.SizeDelta.Value = v; refreshPositionFields(); }, "canvas_rect_size_y")
        ], "F1", "canvas_rect_size");
        FxFloatRow(basic, "Position", cfg.AnchoredPositionZ, 0f, "Z", "canvas_rect_position_z", "F1");
        FxNumericRow(basic, "Rotation XY", cfg.RotationXY, [
            ("X", 0f, () => cfg.RotationXY.Value.x, value => { var v = cfg.RotationXY.Value; v.x = value; cfg.RotationXY.Value = v; }, "canvas_rect_rotation_x"),
            ("Y", 0f, () => cfg.RotationXY.Value.y, value => { var v = cfg.RotationXY.Value; v.y = value; cfg.RotationXY.Value = v; }, "canvas_rect_rotation_y")
        ], "F1", "canvas_rect_rotation_xy");
        FxFloatRow(basic, "Rotation Z", cfg.Rotation, 0f, "Z", "canvas_rect_rotation_z", "F1");
        FxNumericRow3(basic, "Scale", cfg.Scale, [
            ("X", 1f, () => cfg.Scale.Value.x, value => { var v = cfg.Scale.Value; v.x = value; cfg.Scale.Value = v; }, "canvas_rect_scale_x"),
            ("Y", 1f, () => cfg.Scale.Value.y, value => { var v = cfg.Scale.Value; v.y = value; cfg.Scale.Value = v; }, "canvas_rect_scale_y"),
            ("Z", 1f, () => cfg.Scale.Value.z, value => { var v = cfg.Scale.Value; v.z = value; cfg.Scale.Value = v; }, "canvas_rect_scale_z")
        ], "F2", "canvas_rect_scale");
        refreshPivotFields = FxNumericRow(basic, "Pivot", cfg.Pivot, [
            ("X", 0.5f, () => cfg.Pivot.Value.x, value => { var v = cfg.Pivot.Value; v.x = value; cfg.Pivot.Value = v; }, "canvas_rect_pivot_x"),
            ("Y", 0.5f, () => cfg.Pivot.Value.y, value => { var v = cfg.Pivot.Value; v.y = value; cfg.Pivot.Value = v; }, "canvas_rect_pivot_y")
        ], "F2", "canvas_rect_pivot");

        var (_, anchors) = Card("Anchors", false);
        FxNumericRow(anchors, "Min", cfg.AnchorMin, [
            ("X", 0f, () => cfg.AnchorMin.Value.x, value => { var v = cfg.AnchorMin.Value; v.x = value; cfg.AnchorMin.Value = v; refreshAnchor(); refreshPositionFields(); }, "canvas_transform_anchor_min_x"),
            ("Y", 0f, () => cfg.AnchorMin.Value.y, value => { var v = cfg.AnchorMin.Value; v.y = value; cfg.AnchorMin.Value = v; refreshAnchor(); refreshPositionFields(); }, "canvas_transform_anchor_min_y")
        ], "F2", "canvas_transform_anchor_min");
        FxNumericRow(anchors, "Max", cfg.AnchorMax, [
            ("X", 1f, () => cfg.AnchorMax.Value.x, value => { var v = cfg.AnchorMax.Value; v.x = value; cfg.AnchorMax.Value = v; refreshAnchor(); refreshPositionFields(); }, "canvas_transform_anchor_max_x"),
            ("Y", 1f, () => cfg.AnchorMax.Value.y, value => { var v = cfg.AnchorMax.Value; v.y = value; cfg.AnchorMax.Value = v; refreshAnchor(); refreshPositionFields(); }, "canvas_transform_anchor_max_y")
        ], "F2", "canvas_transform_anchor_max");
    }

    private void BuildText(OvObject obj, TextMeshProUGUISettings cfg) {
        OvTextSettings textCfg = obj.Config.TextEngineConfig ??= OvTextSettings.FromLegacy(cfg.Text.Value);
        var (_, card) = ComponentCard("Text", cfg, () => {
            obj.Config.TextConfig = null;
            obj.Config.TextEngineConfig = null;
            obj.Config.ColorRangeConfig = null;
            RefreshComponents(obj);
        });
        string shownText = textCfg.Text.Value;
        fits.Add(() => (textCfg.Text.Value ?? string.Empty) == (shownText ?? string.Empty));
        CodeEditor(card, "Text", "text", shownText, value => {
            shownText = value;
            textCfg.Text.Value = value;
            cfg.Text.Value = value;
            apply();
        }, () => obj.TextUpdater?.Engine);
        FontDropDown(card, cfg);
        SpriteAssetDropDown(card, cfg);
        bool SizeDriven() => MovingManDrives(obj, MovingManTarget.TextSize);
        // The text's real size (MovingMan, a script ...), except with Auto Size, where TMP reports
        // the fitted size rather than the one set here.
        TMP_Text CurrentText() => obj.GameObject != null ? obj.GameObject.GetComponent<TMP_Text>() : null;
        TMP_Text tmpText = CurrentText();
        fits.Add(() => tmpText == CurrentText());
        FxSlider(card, "Font Size", cfg.FontSize, 48f, 1f, 512f, "text_size", "F1",
            () => tmpText != null && !cfg.AutoSize.Value ? tmpText.fontSize : cfg.FontSize.Value,
            SizeDriven);
        FxToggle(card, "Rich Text", cfg.RichText, true, "text_rich");
        FxToggle(card, "Auto Size", cfg.AutoSize, false, "text_auto_size");
        FxVector2(card, "Font Range", cfg.FontSizeRange, new Vector2(16, 64), 1f, 512f, "text_font_range", "F1");
        FxBlock(card, "Alignment", cfg.Alignment, g => {
            var picker = new AlignPicker(g, InspectorLabel("Alignment"), () => cfg.Alignment.Value, value => {
                cfg.Alignment.Value = value;
                ApplyAndSave();
            });
            Live(() => cfg.Alignment.Value, _ => picker.Refresh());
        }, "text_alignment");
        FxWrapping(card, cfg);
        FxEnum(card, "Overflow", cfg.OverFlowMode, TextOverflowModes.Overflow, "text_overflow");
        FxSlider(card, "Line Spacing", cfg.LineSpacing, 0f, -100f, 100f, "text_line_spacing", "F1");
        FxSlider(card, "Character Spacing", cfg.CharacterSpacing, 0f, -100f, 100f, "text_char_spacing", "F1");
        FxSlider(card, "Word Spacing", cfg.WordSpacing, 0f, -100f, 100f, "text_word_spacing", "F1");
        FxGradient(card, cfg.Color, Color.white, "text_color_fx");
        FxToggle(card, "Material Outline", cfg.EnableOutline, false, "text_outline");
        FxSlider(card, "Outline Width", cfg.OutlineWidth, 0.05f, 0f, 0.25f, "text_outline_width");
        FxSlider(card, "Outline Softness", cfg.OutlineSoftness, 0f, 0f, 1f, "text_outline_softness");
        FxSlider(card, "Face Dilate", cfg.FaceDilate, 0f, -1f, 1f, "text_face_dilate");
        FxGradient(card, cfg.OutlineColor, Color.black, "text_outline_color", "Outline");
        FxToggle(card, "Material Shadow", cfg.EnableShadow, true, "text_shadow");
        FxVector2(card, "Shadow Offset", cfg.ShadowOffset, new Vector2(0.75f, -0.75f), -1f, 1f, "text_shadow_offset", "F2");
        FxSlider(card, "Shadow Dilate", cfg.ShadowDilate, 1f, 0f, 1f, "text_shadow_dilate");
        FxSlider(card, "Shadow Softness", cfg.ShadowSoftness, 0.5f, 0f, 1f, "text_shadow_softness");
        FxColor(card, "Shadow", cfg.ShadowColor, new Color(0f, 0f, 0f, 0.5f), "text_shadow_color");
    }

    private void BuildImage(OvObject obj, ImageSettings cfg) {
        var (_, card) = ComponentCard("Image", cfg, () => {
            obj.Config.ImageConfig = null;
            RefreshComponents(obj);
        });

        SpriteDropDown(card, cfg.SpriteKey);
        FxColor(card, "Color", cfg.Color, Color.white, "image_color");
        FxToggle(card, "Raycast Target", cfg.RaycastTarget, true, "image_raycast");
        RectTransform preserveAspectRow = null;
        RectTransform useSpriteMeshRow = null;
        RectTransform fillCenterRow = null;
        RectTransform pixelsPerUnitRow = null;
        RectTransform fillMethodRow = null;
        RectTransform fillAmountRow = null;
        RectTransform fillOriginRow = null;
        RectTransform fillClockwiseRow = null;
        var shownType = cfg.Type.Value;
        FxEnum(card, "Image Type", cfg.Type, Image.Type.Simple, "image_type", () => {
            RefreshImageTypeOptions(cfg.Type.Value);
            ApplyAndSave();
        });
        preserveAspectRow = FxToggle(card, "Preserve Aspect", cfg.PreserveAspect, false, "image_aspect");
        useSpriteMeshRow = FxToggle(card, "Use Sprite Mesh", cfg.UseSpriteMesh, false, "image_sprite_mesh");
        fillCenterRow = FxToggle(card, "Fill Center", cfg.FillCenter, true, "image_fill_center");
        pixelsPerUnitRow = FxSlider(card, "Pixels Per Unit", cfg.PixelsPerUnitMultiplier, 1f, 0f, 10f, "image_pixels_per_unit", "F2", true, false, value => Math.Max(0d, value));
        fillMethodRow = FxEnum(card, "Fill Method", cfg.FillMethod, Image.FillMethod.Horizontal, "image_fill_method", () => {
            cfg.FillOrigin.Value = 0;
            ApplyAndSave();
            rebuild();
        });
        fillAmountRow = FxSlider(card, "Fill Amount", cfg.FillAmount, 1f, 0f, 1f, "image_fill_amount");
        cfg.FillOrigin.Value = Mathf.Clamp(cfg.FillOrigin.Value, 0, cfg.FillMethod.Value is Image.FillMethod.Horizontal or Image.FillMethod.Vertical ? 1 : 3);
        fillOriginRow = CreateFillOriginRow();
        fillClockwiseRow = FxToggle(card, "Fill Clockwise", cfg.FillClockwise, true, "image_fill_clockwise");

        RectTransform CreateFillOriginRow() => cfg.FillMethod.Value switch {
            Image.FillMethod.Horizontal => FxEnumMapped(
                card, "Fill Origin", cfg.FillOrigin, (int)Image.OriginHorizontal.Left, "image_fill_origin",
                v => (Image.OriginHorizontal)v, v => (int)v
            ),
            Image.FillMethod.Vertical => FxEnumMapped(
                card, "Fill Origin", cfg.FillOrigin, (int)Image.OriginVertical.Bottom, "image_fill_origin",
                v => (Image.OriginVertical)v, v => (int)v
            ),
            Image.FillMethod.Radial90 => FxEnumMapped(
                card, "Fill Origin", cfg.FillOrigin, (int)Image.Origin90.BottomLeft, "image_fill_origin",
                v => (Image.Origin90)v, v => (int)v
            ),
            Image.FillMethod.Radial180 => FxEnumMapped(
                card, "Fill Origin", cfg.FillOrigin, (int)Image.Origin180.Bottom, "image_fill_origin",
                v => (Image.Origin180)v, v => (int)v
            ),
            _ => FxEnumMapped(
                card, "Fill Origin", cfg.FillOrigin, (int)Image.Origin360.Bottom, "image_fill_origin",
                v => (Image.Origin360)v, v => (int)v
            )
        };

        void RefreshImageTypeOptions(Image.Type type) {
            shownType = type;
            bool simple = type == Image.Type.Simple;
            bool slicedOrTiled = type is Image.Type.Sliced or Image.Type.Tiled;
            bool filled = type == Image.Type.Filled;

            preserveAspectRow.gameObject.SetActive(simple || filled);
            useSpriteMeshRow.gameObject.SetActive(simple);
            fillCenterRow.gameObject.SetActive(slicedOrTiled);
            pixelsPerUnitRow.gameObject.SetActive(slicedOrTiled);
            fillMethodRow.gameObject.SetActive(filled);
            fillAmountRow.gameObject.SetActive(filled);
            fillOriginRow.gameObject.SetActive(filled);
            fillClockwiseRow.gameObject.SetActive(filled && cfg.FillMethod.Value is not Image.FillMethod.Horizontal and not Image.FillMethod.Vertical);
        }

        RefreshImageTypeOptions(cfg.Type.Value);
        // The fill rows are made for one method.
        var method = cfg.FillMethod.Value;
        fits.Add(() => cfg.Type.Value == shownType && cfg.FillMethod.Value == method);
    }

    private void BuildMovingMan(OvObject obj, MovingManSettings cfg) {
        var (_, card) = ComponentCard("Moving Man", cfg, () => {
            obj.Config.MovingManConfig = null;
            RefreshComponents(obj);
        });

        FxInput(card, "Target Tag", cfg.TagName, null, "moving_man_tag");
        MovingManTargets(card, cfg);
        FxDoubleSlider(card, "Start Value", cfg.StartSize, 30, -10000f, 10000f, "moving_man_start", "F1");
        FxDoubleSlider(card, "End Value", cfg.EndSize, 80, -10000f, 10000f, "moving_man_end", "F1");
        FxDoubleSlider(card, "Default Value", cfg.DefaultSize, 30, -10000f, 10000f, "moving_man_default", "F1");
        FxDoubleSlider(card, "Speed", cfg.Speed, 800, 0f, 10000f, "moving_man_speed", "F0");
        FxToggle(card, "Invert", cfg.Invert, false, "moving_man_invert");
        FxEase(card, cfg.Ease, O5Ease.OutExpo, "moving_man_ease");
    }

    private void MovingManTargets(Transform parent, MovingManSettings cfg) {
        FxBlock(parent, "Target", cfg.Target, group => {
            string label = InspectorLabel("Target");
            MovingManTarget[] values = [.. Enum.GetValues(typeof(MovingManTarget))
                .Cast<MovingManTarget>()
                .Where(value => value != MovingManTarget.None)];
            var row = O5Factory.Row(O5KitAdapters.Ctx, group, 50f);
            var dropdown = O5Factory.MultiDropDown(O5KitAdapters.Ctx, row, "moving_man_target", new O5MultiDropdownOptions<MovingManTarget> { DefaultValue = MovingManTarget.TextSize, Value = cfg.Target.Value, Values = values, Display = value => $"{label}: {value}", Summary = value => $"{label}: {MovingManTargetSummary(value, values)}", OnChanged = newValue => {
                    cfg.Target.Value = newValue;
                    ApplyAndSave();
                } });
            Track(dropdown);
            fits.Add(() => dropdown.Value == cfg.Target.Value);
        }, "moving_man_target", dropdown: true);
    }

    private static string MovingManTargetSummary(MovingManTarget value, IReadOnlyList<MovingManTarget> values) {
        if (value == MovingManTarget.None) {
            return "None";
        }

        string[] selected = [.. values
            .Where(option => value.HasFlag(option))
            .Select(option => option.ToString())];
        return selected.Length <= 2
            ? string.Join(", ", selected)
            : $"{selected.Length} selected";
    }





    private void BuildCanvasComponent(OvObject obj, CanvasSettings cfg) {
        var (_, card) = ComponentCard("Canvas", cfg, () => {
            obj.Config.CanvasConfig = null;
            RefreshComponents(obj);
        });

        FxEnum(card, "Render Mode", cfg.RenderMode, RenderMode.ScreenSpaceOverlay, "canvas_render_mode");
        FxIntSlider(card, "Sorting Order", cfg.SortingOrder, 32760, -32768f, 32767f, "canvas_sort");
        FxToggle(card, "Override Sorting", cfg.OverrideSorting, true, "canvas_override_sorting");
        FxToggle(card, "Pixel Perfect", cfg.PixelPerfect, false, "canvas_pixel_perfect");
    }

    private void BuildHorizontalLayoutGroup(OvObject obj, HorizontalLayoutGroupSettings cfg) {
        var (_, card) = ComponentCard("Horizontal Layout Group", cfg, () => {
            obj.Config.HorizontalLayoutGroupConfig = null;
            RefreshComponents(obj);
        });

        BuildLayoutGroupCommon(card, cfg.Spacing, cfg.PaddingH, cfg.PaddingV, cfg.ChildAlignment,
            cfg.ChildControlWidth, cfg.ChildControlHeight,
            cfg.ChildForceExpandWidth, cfg.ChildForceExpandHeight, "h_layout");
        FxToggle(card, "Child Scale Width", cfg.ChildScaleWidth, false, "h_layout_scale_w");
        FxToggle(card, "Child Scale Height", cfg.ChildScaleHeight, false, "h_layout_scale_h");
        FxToggle(card, "Reverse Arrangement", cfg.ReverseArrangement, false, "h_layout_reverse");
    }

    private void BuildVerticalLayoutGroup(OvObject obj, VerticalLayoutGroupSettings cfg) {
        var (_, card) = ComponentCard("Vertical Layout Group", cfg, () => {
            obj.Config.VerticalLayoutGroupConfig = null;
            RefreshComponents(obj);
        });

        BuildLayoutGroupCommon(card, cfg.Spacing, cfg.PaddingH, cfg.PaddingV, cfg.ChildAlignment,
            cfg.ChildControlWidth, cfg.ChildControlHeight,
            cfg.ChildForceExpandWidth, cfg.ChildForceExpandHeight, "v_layout");
        FxToggle(card, "Child Scale Width", cfg.ChildScaleWidth, false, "v_layout_scale_w");
        FxToggle(card, "Child Scale Height", cfg.ChildScaleHeight, false, "v_layout_scale_h");
        FxToggle(card, "Reverse Arrangement", cfg.ReverseArrangement, false, "v_layout_reverse");
    }

    private void BuildLayoutGroupCommon(Transform card, FxValue<float> spacing, FxValue<Vector2> paddingH, FxValue<Vector2> paddingV, FxValue<TextAnchor> alignment, FxValue<bool> controlW, FxValue<bool> controlH, FxValue<bool> expandW, FxValue<bool> expandH, string id) {
        FxSlider(card, "Spacing", spacing, 0f, 0f, 200f, $"{id}_spacing", "F1");
        FxVector2(card, "Padding H", paddingH, Vector2.zero, 0f, 500f, $"{id}_pad_h", "F0");
        FxVector2(card, "Padding V", paddingV, Vector2.zero, 0f, 500f, $"{id}_pad_v", "F0");
        FxEnum(card, "Child Alignment", alignment, TextAnchor.UpperLeft, $"{id}_align");
        FxToggle(card, "Control Child Width", controlW, true, $"{id}_control_w");
        FxToggle(card, "Control Child Height", controlH, true, $"{id}_control_h");
        FxToggle(card, "Expand Child Width", expandW, true, $"{id}_expand_w");
        FxToggle(card, "Expand Child Height", expandH, true, $"{id}_expand_h");
    }

    private void BuildGridLayoutGroup(OvObject obj, GridLayoutGroupSettings cfg) {
        var (_, card) = ComponentCard("Grid Layout Group", cfg, () => {
            obj.Config.GridLayoutGroupConfig = null;
            RefreshComponents(obj);
        });

        FxVector2(card, "Padding H", cfg.PaddingH, Vector2.zero, 0f, 500f, "grid_layout_pad_h", "F0");
        FxVector2(card, "Padding V", cfg.PaddingV, Vector2.zero, 0f, 500f, "grid_layout_pad_v", "F0");
        FxVector2(card, "Cell Size", cfg.CellSize, new Vector2(100f, 100f), 1f, 2000f, "grid_layout_cell", "F0");
        FxVector2(card, "Spacing", cfg.Spacing, Vector2.zero, 0f, 500f, "grid_layout_spacing", "F0");
        FxEnum(card, "Start Corner", cfg.StartCorner, GridLayoutGroup.Corner.UpperLeft, "grid_layout_corner");
        FxEnum(card, "Start Axis", cfg.StartAxis, GridLayoutGroup.Axis.Horizontal, "grid_layout_axis");
        FxEnum(card, "Child Alignment", cfg.ChildAlignment, TextAnchor.UpperLeft, "grid_layout_align");
        FxEnum(card, "Constraint", cfg.Constraint, GridLayoutGroup.Constraint.Flexible, "grid_layout_constraint");
        FxIntSlider(card, "Constraint Count", cfg.ConstraintCount, 2, 1, 20, "grid_layout_constraint_count", "F0");
    }

    private void BuildGraph(OvObject obj, GraphSettings cfg) {
        var (_, card) = ComponentCard("Graph", cfg, () => {
            obj.Config.GraphConfig = null;
            RefreshComponents(obj);
        });

        Label(card, "JS function f(t), t is seconds. Window only changes the view, old data is kept.");
        var jsLanguage = new CodeEditorLanguage {
            Highlight = JsSyntaxHighlighter.GetSpans,
            Diagnose = null,
            TagCompletion = false,
            LabelSuffix = "js expression"
        };
        string shownCode = cfg.JsCode.Value;
        fits.Add(() => (cfg.JsCode.Value ?? string.Empty) == (shownCode ?? string.Empty));
        CodeEditor(card, "f(t)", "graph_code", shownCode, value => {
            shownCode = value;
            cfg.JsCode.Value = value;
            ApplyAndSave();
        }, null, jsLanguage);

        FxSlider(card, "Window (s)", cfg.Window, 10f, 1f, 60f, "graph_window", "F1");
        FxIntSlider(card, "Samples", cfg.Samples, 120, 8, 1000, "graph_samples", "F0");
        FxSlider(card, "Min", cfg.Min, 0f, -1000f, 1000f, "graph_min", "F1");
        FxSlider(card, "Max", cfg.Max, 100f, -1000f, 1000f, "graph_max", "F1");
        FxToggle(card, "Auto Scale", cfg.AutoScale, false, "graph_autoscale");
        FxColor(card, "Line Color", cfg.LineColor, Color.white, "graph_line_color");
        FxSlider(card, "Thickness", cfg.Thickness, 2f, 1f, 10f, "graph_thickness", "F1");
        FxToggle(card, "Axes", cfg.ShowAxes, true, "graph_axes");
        FxToggle(card, "Grid", cfg.ShowGrid, false, "graph_grid");
        FxToggle(card, "Fill", cfg.ShowFill, false, "graph_fill");
        FxColor(card, "Fill Color", cfg.FillColor, new Color(1f, 1f, 1f, 0.25f), "graph_fill_color");
    }

    private void BuildRain(OvObject obj, RainSettings cfg) {
        var (_, card) = ComponentCard("Rain", cfg, () => {
            obj.Config.RainConfig = null;
            RefreshComponents(obj);
        });

        Label(card, "Trail grows while Active is true and flies off when it turns false. Use F on Active for a condition, e.g. IsSkyHookKeyHeld(\"Q\").");
        FxToggle(card, "Active", cfg.Active, true, "rain_active");
        FxSlider(card, "Speed", cfg.Speed, 400f, 0f, 3000f, "rain_speed", "F0");
        FxSlider(card, "Length", cfg.Length, 400f, 0f, 3000f, "rain_length", "F0");
        FxSlider(card, "Width (0 = object)", cfg.Width, 0f, 0f, 1000f, "rain_width", "F0");
        FxVector2(card, "Offset", cfg.Offset, Vector2.zero, -2000f, 2000f, "rain_offset", "F1");
        FxSlider(card, "Fade In", cfg.FadeIn, 0f, 0f, 1000f, "rain_fade_in", "F0");
        FxSlider(card, "Fade Out", cfg.FadeOut, 100f, 0f, 1000f, "rain_fade_out", "F0");
        FxGradient(card, cfg.Color, Color.white, "rain_color", "Color");
        SpriteDropDown(card, cfg.SpriteKey, "rain_sprite");
        FxIntSlider(card, "Max Trails", cfg.MaxTrails, 32, 1, 256, "rain_max_trails", "F0");
    }

    private void BuildColorRange(OvObject obj, ColorRangeSettings cfg) {
        var (_, card) = ComponentCard("Color Range", cfg, () => {
            obj.Config.ColorRangeConfig = null;
            RefreshComponents(obj);
        });

        FxInput(card, "Target Tag", cfg.TagName, null, "color_range_tag");
        FxDoubleSlider(card, "Minimum", cfg.Minimum, 0, -10000f, 10000f, "color_range_min", "F2");
        FxDoubleSlider(card, "Maximum", cfg.Maximum, 100, -10000f, 10000f, "color_range_max", "F2");
        FxGradient(card, cfg.MinimumColor, Color.black, "color_range_min_fx");
        FxGradient(card, cfg.MaximumColor, Color.white, "color_range_max_fx");
        FxEase(card, cfg.Ease, O5Ease.Linear, "color_range_ease");
    }

    private void BuildContentSizeFitter(OvObject obj, ContentSizeFitterSettings cfg) {
        var (_, card) = ComponentCard("Content Size Fitter", cfg, () => {
            obj.Config.ContentSizeFitterConfig = null;
            RefreshComponents(obj);
        }, () => RefreshDrivenLayout(obj));
        FxEnum(card, "Horizontal Fit", cfg.HorizontalFit, ContentSizeFitter.FitMode.PreferredSize, "content_size_horizontal", () => RefreshDrivenLayout(obj));
        FxEnum(card, "Vertical Fit", cfg.VerticalFit, ContentSizeFitter.FitMode.PreferredSize, "content_size_vertical", () => RefreshDrivenLayout(obj));
    }

    private void BuildShadow(OvObject obj, ShadowSettings cfg) {
        var (_, card) = ComponentCard("Shadow", cfg, () => {
            obj.Config.ShadowConfig = null;
            RefreshComponents(obj);
        });
        FxVector2(card, "Distance", cfg.EffectDistance, new Vector2(6, -6), -100f, 100f, "shadow_distance", "F1");
        FxColor(card, "Color", cfg.EffectColor, Color.black, "shadow_color");
        FxToggle(card, "Use Graphic Alpha", cfg.UseGraphicAlpha, true, "shadow_alpha");
    }

    private void BuildOutline(OvObject obj, OutlineSettings cfg) {
        var (_, card) = ComponentCard("Outline", cfg, () => {
            obj.Config.OutlineConfig = null;
            RefreshComponents(obj);
        });
        FxVector2(card, "Distance", cfg.EffectDistance, new Vector2(1, -1), -100f, 100f, "outline_distance", "F1");
        FxColor(card, "Color", cfg.EffectColor, Color.red, "outline_color");
        FxToggle(card, "Use Graphic Alpha", cfg.UseGraphicAlpha, true, "outline_alpha");
    }
    private void BuildMask(OvObject obj, MaskSettings cfg) {
        var (_, card) = ComponentCard("Mask", cfg, () => {
            obj.Config.MaskConfig = null;
            RefreshComponents(obj);
        });
        FxToggle(card, "Show Mask Graphic", cfg.ShowMaskGraphic, true, "mask_graphic");
    }

#if !IL2CPP
    private void BuildBoxCollider2D(OvObject obj, BoxCollider2DSettings cfg) {
        var (_, card) = ComponentCard("Box Collider 2D", cfg, () => {
            obj.Config.BoxCollider2DConfig = null;
            RefreshComponents(obj);
        });

        FxVector2(card, "Size", cfg.Size, Vector2.one, 0f, 1024f, "box_collider_size", "F1");
        FxVector2(card, "Offset", cfg.Offset, Vector2.zero, -1024f, 1024f, "box_collider_offset", "F1");
        FxToggle(card, "Is Trigger", cfg.IsTrigger, false, "box_collider_trigger");
        FxToggle(card, "Used By Effector", cfg.UsedByEffector, false, "box_collider_effector");
        FxCompositeOperation(card, cfg);
        FxSlider(card, "Edge Radius", cfg.EdgeRadius, 0f, 0f, 100f, "box_collider_edge_radius", "F2");
    }

    private void BuildRigidbody2D(OvObject obj, Rigidbody2DSettings cfg) {
        var (_, card) = ComponentCard("Rigidbody 2D", cfg, () => {
            obj.Config.Rigidbody2DConfig = null;
            RefreshComponents(obj);
        });

        FxEnum(card, "Body Type", cfg.BodyType, RigidbodyType2D.Dynamic, "rigidbody2d_body_type");
        FxToggle(card, "Simulated", cfg.Simulated, true, "rigidbody2d_simulated");
        FxToggle(card, "Use Auto Mass", cfg.UseAutoMass, false, "rigidbody2d_auto_mass");
        FxSlider(card, "Mass", cfg.Mass, 1f, 0.01f, 1000f, "rigidbody2d_mass", "F2");
        FxSlider(card, "Linear Damping", cfg.LinearDamping, 0f, 0f, 100f, "rigidbody2d_linear_damping", "F2");
        FxSlider(card, "Angular Damping", cfg.AngularDamping, 0.05f, 0f, 100f, "rigidbody2d_angular_damping", "F2");
        FxSlider(card, "Gravity Scale", cfg.GravityScale, 1f, -100f, 100f, "rigidbody2d_gravity_scale", "F2");
        FxEnum(card, "Collision Detection", cfg.CollisionDetectionMode, CollisionDetectionMode2D.Discrete, "rigidbody2d_collision");
        FxEnum(card, "Sleep Mode", cfg.SleepMode, RigidbodySleepMode2D.StartAwake, "rigidbody2d_sleep_mode");
        FxEnum(card, "Interpolation", cfg.Interpolation, RigidbodyInterpolation2D.None, "rigidbody2d_interpolation");
        FxEnum(card, "Constraints", cfg.Constraints, RigidbodyConstraints2D.None, "rigidbody2d_constraints");
        FxToggle(card, "Freeze Rotation", cfg.FreezeRotation, false, "rigidbody2d_freeze_rotation");
    }
#endif

    private void BuildTransform3D(OvObject obj) {
        TransformSettings cfg = obj.Config.TransformConfig;
        if (cfg == null) {
            return;
        }
        var (_, basic) = Card("Transform", false);
        var placeBtn = O5Factory.Button(O5KitAdapters.Ctx, basic, "transform_place_in_front", new O5ButtonOptions { Text = InspectorLabel("Place In Front Of Camera"), OnClick = () => {
            var cam = MainCore.Cam.Camera;
            if (cam == null || obj.GameObject == null) {
                return;
            }
            obj.GameObject.transform.position = cam.transform.position + cam.transform.forward * 2f;
            obj.Config.TransformConfig.FromUnity(obj.GameObject);
            ApplyAndSave();
            rebuild();
        } });
        Track(placeBtn);
        FxNumericRow3(basic, "Position", cfg.LocalPosition, [
            ("X", 0f, () => cfg.LocalPosition.Value.x, value => { var v = cfg.LocalPosition.Value; v.x = value; cfg.LocalPosition.Value = v; }, "transform_position_x"),
            ("Y", 0f, () => cfg.LocalPosition.Value.y, value => { var v = cfg.LocalPosition.Value; v.y = value; cfg.LocalPosition.Value = v; }, "transform_position_y"),
            ("Z", 0f, () => cfg.LocalPosition.Value.z, value => { var v = cfg.LocalPosition.Value; v.z = value; cfg.LocalPosition.Value = v; }, "transform_position_z")
        ], "F2", "transform_position");
        FxNumericRow3(basic, "Rotation", cfg.LocalEulerAngles, [
            ("X", 0f, () => cfg.LocalEulerAngles.Value.x, value => { var v = cfg.LocalEulerAngles.Value; v.x = value; cfg.LocalEulerAngles.Value = v; }, "transform_rotation_x"),
            ("Y", 0f, () => cfg.LocalEulerAngles.Value.y, value => { var v = cfg.LocalEulerAngles.Value; v.y = value; cfg.LocalEulerAngles.Value = v; }, "transform_rotation_y"),
            ("Z", 0f, () => cfg.LocalEulerAngles.Value.z, value => { var v = cfg.LocalEulerAngles.Value; v.z = value; cfg.LocalEulerAngles.Value = v; }, "transform_rotation_z")
        ], "F1", "transform_rotation");
        FxNumericRow3(basic, "Scale", cfg.LocalScale, [
            ("X", 1f, () => cfg.LocalScale.Value.x, value => { var v = cfg.LocalScale.Value; v.x = value; cfg.LocalScale.Value = v; }, "transform_scale_x"),
            ("Y", 1f, () => cfg.LocalScale.Value.y, value => { var v = cfg.LocalScale.Value; v.y = value; cfg.LocalScale.Value = v; }, "transform_scale_y"),
            ("Z", 1f, () => cfg.LocalScale.Value.z, value => { var v = cfg.LocalScale.Value; v.z = value; cfg.LocalScale.Value = v; }, "transform_scale_z")
        ], "F2", "transform_scale");
    }

    private void BuildMeshFilter(OvObject obj, MeshFilterSettings cfg) {
        var (_, card) = Card("Mesh Filter", true, () => {
            obj.Config.MeshFilterConfig = null;
            RefreshComponents(obj);
        });
        FxEnum(card, "Mesh", cfg.MeshType, PrimitiveType.Cube, "mesh_filter_type");
    }

    private void BuildMeshRenderer(OvObject obj, MeshRendererSettings cfg) {
        var (_, card) = ComponentCard("Mesh Renderer", cfg, () => {
            obj.Config.MeshRendererConfig = null;
            RefreshComponents(obj);
        });
        FxEnum(card, "Cast Shadows", cfg.CastShadows, ShadowCastingMode.On, "mesh_renderer_shadows");
        FxToggle(card, "Receive Shadows", cfg.ReceiveShadows, true, "mesh_renderer_receive");
    }

    private void BuildBoxCollider(OvObject obj, BoxColliderSettings cfg) {
        var (_, card) = ComponentCard("Box Collider", cfg, () => {
            obj.Config.BoxColliderConfig = null;
            RefreshComponents(obj);
        });
        FxNumericRow3(card, "Center", cfg.Center, [
            ("X", 0f, () => cfg.Center.Value.x, value => { var v = cfg.Center.Value; v.x = value; cfg.Center.Value = v; }, "box_collider3d_center_x"),
            ("Y", 0f, () => cfg.Center.Value.y, value => { var v = cfg.Center.Value; v.y = value; cfg.Center.Value = v; }, "box_collider3d_center_y"),
            ("Z", 0f, () => cfg.Center.Value.z, value => { var v = cfg.Center.Value; v.z = value; cfg.Center.Value = v; }, "box_collider3d_center_z")
        ], "F2", "box_collider3d_center");
        FxNumericRow3(card, "Size", cfg.Size, [
            ("X", 1f, () => cfg.Size.Value.x, value => { var v = cfg.Size.Value; v.x = value; cfg.Size.Value = v; }, "box_collider3d_size_x"),
            ("Y", 1f, () => cfg.Size.Value.y, value => { var v = cfg.Size.Value; v.y = value; cfg.Size.Value = v; }, "box_collider3d_size_y"),
            ("Z", 1f, () => cfg.Size.Value.z, value => { var v = cfg.Size.Value; v.z = value; cfg.Size.Value = v; }, "box_collider3d_size_z")
        ], "F2", "box_collider3d_size");
        FxToggle(card, "Is Trigger", cfg.IsTrigger, false, "box_collider3d_trigger");
    }

    private void BuildSphereCollider(OvObject obj, SphereColliderSettings cfg) {
        var (_, card) = ComponentCard("Sphere Collider", cfg, () => {
            obj.Config.SphereColliderConfig = null;
            RefreshComponents(obj);
        });
        FxNumericRow3(card, "Center", cfg.Center, [
            ("X", 0f, () => cfg.Center.Value.x, value => { var v = cfg.Center.Value; v.x = value; cfg.Center.Value = v; }, "sphere_collider_center_x"),
            ("Y", 0f, () => cfg.Center.Value.y, value => { var v = cfg.Center.Value; v.y = value; cfg.Center.Value = v; }, "sphere_collider_center_y"),
            ("Z", 0f, () => cfg.Center.Value.z, value => { var v = cfg.Center.Value; v.z = value; cfg.Center.Value = v; }, "sphere_collider_center_z")
        ], "F2", "sphere_collider_center");
        FxSlider(card, "Radius", cfg.Radius, 0.5f, 0f, 100f, "sphere_collider_radius", "F2");
        FxToggle(card, "Is Trigger", cfg.IsTrigger, false, "sphere_collider_trigger");
    }

    private void BuildCapsuleCollider(OvObject obj, CapsuleColliderSettings cfg) {
        var (_, card) = ComponentCard("Capsule Collider", cfg, () => {
            obj.Config.CapsuleColliderConfig = null;
            RefreshComponents(obj);
        });
        FxNumericRow3(card, "Center", cfg.Center, [
            ("X", 0f, () => cfg.Center.Value.x, value => { var v = cfg.Center.Value; v.x = value; cfg.Center.Value = v; }, "capsule_collider_center_x"),
            ("Y", 0f, () => cfg.Center.Value.y, value => { var v = cfg.Center.Value; v.y = value; cfg.Center.Value = v; }, "capsule_collider_center_y"),
            ("Z", 0f, () => cfg.Center.Value.z, value => { var v = cfg.Center.Value; v.z = value; cfg.Center.Value = v; }, "capsule_collider_center_z")
        ], "F2", "capsule_collider_center");
        FxSlider(card, "Radius", cfg.Radius, 0.5f, 0f, 100f, "capsule_collider_radius", "F2");
        FxSlider(card, "Height", cfg.Height, 2f, 0f, 100f, "capsule_collider_height", "F2");
        FxIntSlider(card, "Direction", cfg.Direction, 1, 0, 2, "capsule_collider_direction", "F0");
        FxToggle(card, "Is Trigger", cfg.IsTrigger, false, "capsule_collider_trigger");
    }

    private void BuildMeshCollider(OvObject obj, MeshColliderSettings cfg) {
        var (_, card) = ComponentCard("Mesh Collider", cfg, () => {
            obj.Config.MeshColliderConfig = null;
            RefreshComponents(obj);
        });
        FxToggle(card, "Convex", cfg.Convex, false, "mesh_collider_convex");
        FxToggle(card, "Is Trigger", cfg.IsTrigger, false, "mesh_collider_trigger");
    }

    private void BuildRigidbody(OvObject obj, RigidbodySettings cfg) {
        var (_, card) = Card("Rigidbody", true, () => {
            obj.Config.RigidbodyConfig = null;
            RefreshComponents(obj);
        });
        FxSlider(card, "Mass", cfg.Mass, 1f, 0.01f, 1000f, "rigidbody_mass", "F2");
        FxSlider(card, "Drag", cfg.Drag, 0f, 0f, 100f, "rigidbody_drag", "F2");
        FxSlider(card, "Angular Drag", cfg.AngularDrag, 0.05f, 0f, 100f, "rigidbody_angular_drag", "F2");
        FxToggle(card, "Use Gravity", cfg.UseGravity, true, "rigidbody_gravity");
        FxToggle(card, "Is Kinematic", cfg.IsKinematic, false, "rigidbody_kinematic");
    }

    private void BuildLight(OvObject obj, LightSettings cfg) {
        var (_, card) = ComponentCard("Light", cfg, () => {
            obj.Config.LightConfig = null;
            RefreshComponents(obj);
        });
        FxEnum(card, "Type", cfg.Type, LightType.Point, "light_type");
        FxColor(card, "Color", cfg.Color, Color.white, "light_color");
        FxSlider(card, "Intensity", cfg.Intensity, 1f, 0f, 10f, "light_intensity", "F2");
        FxSlider(card, "Range", cfg.Range, 10f, 0f, 100f, "light_range", "F1");
        FxSlider(card, "Spot Angle", cfg.SpotAngle, 30f, 1f, 179f, "light_spot_angle", "F1");
    }

    private void BuildAddComponent(OvObject obj) {
        var options = new List<string> { "Add Component..." };
        if (obj.Config.TextConfig == null && obj.Config.ImageConfig == null) {
            options.Add("Text");
            options.Add("Image");
        }
        if (obj.Config.MovingManConfig == null) {
            options.Add("Moving Man");
        }

        if (obj.Config.TextConfig != null && obj.Config.ColorRangeConfig == null) {
            options.Add("Color Range");
        }

#if !IL2CPP
        if (obj.Config.GraphConfig == null) {
            options.Add("Graph");
        }
#endif

        if (obj.Config.CanvasConfig == null) {
            options.Add("Canvas");
        }

        if (obj.Config.HorizontalLayoutGroupConfig == null
            && obj.Config.VerticalLayoutGroupConfig == null
            && obj.Config.GridLayoutGroupConfig == null) {
            options.Add("Horizontal Layout Group");
            options.Add("Vertical Layout Group");
            options.Add("Grid Layout Group");
        }

        if (obj.Config.RainConfig == null) {
            options.Add("Rain");
        }

        if (obj.Config.ShadowConfig == null) {
            options.Add("Shadow");
        }

        if (obj.Config.OutlineConfig == null) {
            options.Add("Outline");
        }

        if (obj.Config.MaskConfig == null) {
            options.Add("Mask");
        }

        if (obj.Config.ContentSizeFitterConfig == null) {
            options.Add("Content Size Fitter");
        }

        if (!obj.Config.HasRectMask2D.Value) {
            options.Add("Rect Mask 2D");
        }
#if !IL2CPP
        if (obj.Config.BoxCollider2DConfig == null) {
            options.Add("Box Collider 2D");
        }

        if (obj.Config.Rigidbody2DConfig == null) {
            options.Add("Rigidbody 2D");
        }
#endif
        if (MainCore.Conf.Enable3DFeatures.Value) {
            if (obj.Config.MeshFilterConfig == null) {
                options.Add("Mesh Filter");
            }
            if (obj.Config.MeshRendererConfig == null) {
                options.Add("Mesh Renderer");
            }
            if (obj.Config.BoxColliderConfig == null) {
                options.Add("Box Collider");
            }
            if (obj.Config.SphereColliderConfig == null) {
                options.Add("Sphere Collider");
            }
            if (obj.Config.CapsuleColliderConfig == null) {
                options.Add("Capsule Collider");
            }
            if (obj.Config.MeshColliderConfig == null) {
                options.Add("Mesh Collider");
            }
            if (obj.Config.RigidbodyConfig == null) {
                options.Add("Rigidbody");
            }
            if (obj.Config.LightConfig == null) {
                options.Add("Light");
            }
            if (obj.Config.RectTransformConfig == null) {
                options.Add("Rect Transform");
            }
        }
        if (options.Count == 1) {
            return;
        }

        var row = O5Factory.Row(O5KitAdapters.Ctx, content, 50f);
        var dropdown = O5Factory.DropDown(O5KitAdapters.Ctx, row, "add_component", new O5DropdownOptions<string> { DefaultValue = options[0], Value = options[0], Values = options, ShowIndexIndicator = false, Display = ComponentDisplayLabel, OnChanged = selected => {
            switch (selected) {
                case "Text":
                    obj.Config.RectTransformConfig ??= new RectTransformSettings();
                    obj.Config.CanvasGroupConfig ??= new CanvasGroupSettings();
                    obj.Config.TextConfig = new TextMeshProUGUISettings();
                    obj.Config.TextEngineConfig = new OvTextSettings();
                    break;
                case "Image":
                    obj.Config.RectTransformConfig ??= new RectTransformSettings();
                    obj.Config.CanvasGroupConfig ??= new CanvasGroupSettings();
                    obj.Config.ImageConfig = new ImageSettings();
                    break;
                case "Moving Man":
                    obj.Config.MovingManConfig = new MovingManSettings();
                    break;
                case "Color Range":
                    obj.Config.ColorRangeConfig = new ColorRangeSettings();
                    break;
                case "Graph":
                    obj.Config.GraphConfig = new GraphSettings();
                    break;
                case "Canvas":
                    obj.Config.CanvasConfig = new CanvasSettings();
                    break;
                case "Horizontal Layout Group":
                    obj.Config.HorizontalLayoutGroupConfig = new HorizontalLayoutGroupSettings();
                    break;
                case "Vertical Layout Group":
                    obj.Config.VerticalLayoutGroupConfig = new VerticalLayoutGroupSettings();
                    break;
                case "Grid Layout Group":
                    obj.Config.GridLayoutGroupConfig = new GridLayoutGroupSettings();
                    break;
                case "Rain":
                    obj.Config.RainConfig = new RainSettings();
                    break;
                case "Shadow":
                    obj.Config.ShadowConfig = new ShadowSettings();
                    break;
                case "Outline":
                    obj.Config.OutlineConfig = new OutlineSettings();
                    break;
                case "Mask":
                    obj.Config.MaskConfig = new MaskSettings();
                    break;
                case "Content Size Fitter":
                    obj.Config.ContentSizeFitterConfig = new ContentSizeFitterSettings();
                    break;
                case "Rect Mask 2D":
                    obj.Config.HasRectMask2D.Value = true;
                    obj.Config.RectMask2DEnabled.Value = true;
                    break;
#if !IL2CPP
                case "Box Collider 2D":
                    obj.Config.BoxCollider2DConfig = new BoxCollider2DSettings();
                    break;
                case "Rigidbody 2D":
                    obj.Config.Rigidbody2DConfig = new Rigidbody2DSettings();
                    break;
#endif
                case "Mesh Filter":
                    obj.Config.MeshFilterConfig = new MeshFilterSettings();
                    break;
                case "Mesh Renderer":
                    obj.Config.MeshRendererConfig = new MeshRendererSettings();
                    break;
                case "Box Collider":
                    obj.Config.BoxColliderConfig = new BoxColliderSettings();
                    break;
                case "Sphere Collider":
                    obj.Config.SphereColliderConfig = new SphereColliderSettings();
                    break;
                case "Capsule Collider":
                    obj.Config.CapsuleColliderConfig = new CapsuleColliderSettings();
                    break;
                case "Mesh Collider":
                    obj.Config.MeshColliderConfig = new MeshColliderSettings();
                    break;
                case "Rigidbody":
                    obj.Config.RigidbodyConfig = new RigidbodySettings();
                    break;
                case "Light":
                    obj.Config.LightConfig = new LightSettings();
                    break;
                case "Rect Transform":
                    obj.Config.RectTransformConfig = new RectTransformSettings();
                    obj.Config.TransformConfig = null;
                    break;
                default:
                    return;
            }
            RefreshComponents(obj);
        } });
        Track(dropdown);
    }

    private static string InspectorText(string key, string fallback) => MainCore.Tr.Get(key, fallback);

    private string ComponentText(string key, string fallback) =>
        InspectorText($"COMPONENT_{componentKey}_{key}", InspectorText($"INSPECTOR_{key}", fallback));

    private string InspectorLabel(string label) {
        if (string.IsNullOrEmpty(label)) {
            return label;
        }

        string key = label
            .Replace(" / ", "_")
            .Replace(" ", "_")
            .Replace(".", string.Empty)
            .ToUpperInvariant();
        return componentKey == null
            ? InspectorText($"INSPECTOR_{key}", label)
            : ComponentText(key, label);
    }

    private string ComponentDisplayLabel(string label) {
        if (string.IsNullOrEmpty(label) || label == "Add Component...") {
            return InspectorLabel(label);
        }

        string key = label
            .Replace(" / ", "_")
            .Replace(" ", "_")
            .Replace(".", string.Empty)
            .ToUpperInvariant();
        return InspectorText($"COMPONENT_{key}", InspectorText($"INSPECTOR_{key}", label));
    }

    private (RectTransform Card, RectTransform Content) Card(string title, bool removable, Action remove = null) {
        componentKey = null;
        return O5Factory.Card(O5KitAdapters.Ctx, content, InspectorLabel(title), true, null, remove, removable, showActiveToggle: false);
    }

    private (RectTransform Card, RectTransform Content) ComponentCard(
        string title,
        UnityComponentSettingsBase settings,
        Action remove,
        Action enabledChanged = null
    ) {
        componentKey = title.Replace(" ", "_").ToUpperInvariant();
        bool shown = settings.ComponentEnabled.Value;
        fits.Add(() => settings.ComponentEnabled.Value == shown);
        var built = O5Factory.Card(O5KitAdapters.Ctx, content, InspectorText($"COMPONENT_{componentKey}", InspectorText($"INSPECTOR_{componentKey}", title)), shown, value => {
            shown = value;
            settings.ComponentEnabled.Value = value;
            if (enabledChanged == null) {
                ApplyAndSave();
            } else {
                enabledChanged();
            }
        }, remove);
        componentCards?.Add((built.Item1, settings));
        return built;
    }

    private void Input(Transform parent, string label, string defaultValue, string value, Action<string> changed, string id, Action finished = null, Func<string> live = null) {
        label = InspectorLabel(label);
        var row = O5Factory.Row(O5KitAdapters.Ctx, parent, 50f);
        var input = O5Factory.Input(O5KitAdapters.Ctx, row, id, new O5InputOptions { DefaultValue = defaultValue, Value = value, OnChanged = changed, Placeholder = label, OnEndEdit = _ => {
            finished?.Invoke();
            save();
        } });
        Track(input);
        if (live != null) {
            LiveInput(input, live);
        }
    }

    /// <summary>The tag-expression code editor on its own (HUD editor text box). Returns its input
    /// field; edits go to <paramref name="changed"/>, and the builder's save runs on end edit.</summary>
    internal O5InputField BuildTagCodeEditor(Transform parent, string label, string id, string value, Action<string> changed) {
        int before = controls.Count;
        CodeEditor(parent, label, id, value, changed, null);
        for (int i = controls.Count - 1; i >= before; i--) {
            if (controls[i] is O5InputField field) {
                return field;
            }
        }
        return null;
    }

    private sealed class CodeEditorLanguage {
        public Func<string, TagSyntaxSpan[]> Highlight;
        public Func<string, (CompileDiagnostic[] Diagnostics, TextEngineState State)?> Diagnose;
        public bool TagCompletion = true;
        public string LabelSuffix = "tag expression";
        public bool InlineFillButton = true;
    }

    private Action CodeEditor(
        Transform parent,
        string label,
        string id,
        string value,
        Action<string> changed,
        Func<TextEngineCore> getEngine,
        CodeEditorLanguage language = null
    ) {
        const float editorHeight = 132f;
        const float diagnosticsLineHeight = 20f;
        var row = O5Factory.Row(O5KitAdapters.Ctx, parent, editorHeight + 28f);
        var rowLayout = row.GetComponent<LayoutElement>();
        TextMeshProUGUI lineNumbers = null;
        string displayedText = value ?? string.Empty;
        string diagnosticsKey = null;
        int? hoverGeometryKey = null;
        bool? hoverComposing = null;
        CompileDiagnostic[] displayedDiagnostics = [];
        bool diagnosticsCompiling = false;
        bool lineNumbersDirty = true;
        int lineNumbersGeometryKey = 0;
        language ??= new CodeEditorLanguage {
            Highlight = TagSyntaxHighlighter.GetSpans,
            Diagnose = null,
            TagCompletion = true,
            LabelSuffix = "tag expression"
        };
        TagSyntaxSpan[] syntaxSpans = language.Highlight(displayedText);

        void OnTextChanged(string text) {
            displayedText = text ?? string.Empty;
            syntaxSpans = language.Highlight(displayedText);
            diagnosticsKey = null;
            lineNumbersDirty = true;
            changed(text);
        }

        string combinedPlaceholder = $"{label} / {language.LabelSuffix}";
        string placeholder = InspectorLabel(combinedPlaceholder);
        if (placeholder == combinedPlaceholder) {
            placeholder = $"{InspectorLabel(label)} / {InspectorLabel(language.LabelSuffix)}";
        }
        var input = O5Factory.Input(O5KitAdapters.Ctx, row, id, new O5InputOptions { Value = value, OnChanged = OnTextChanged, Placeholder = placeholder, OnEndEdit = _ => save(), Multiline = true, Monospace = true, FieldFactory = UICodeInputField.Attach });
        var codeInput = UICodeInputField.From(input.InputField);

        const float gutterWidth = 44f;
        var text = input.InputField.textComponent;
        text.fontSize = 16f;
        text.characterSpacing = 0f;
        text.lineSpacing = 4f;
        TmpCompat.SetWrappingMode(text, TmpCompat.Normal);

        input.Placeholder.fontSize = 16f;
        input.Placeholder.characterSpacing = 0f;
        TmpCompat.SetWrappingMode(input.Placeholder, TmpCompat.Normal);

        RectTransform viewport = input.InputField.textViewport;
        Vector2 viewportMin = viewport.offsetMin;
        Vector2 viewportMax = viewport.offsetMax;
        float diagnosticsHeight = 28f;
        Vector2 baseViewportMin = viewportMin;
        viewportMin.y += diagnosticsHeight;
        viewport.offsetMin = new Vector2(viewportMin.x + gutterWidth + 10f, viewportMin.y);

        var diagnosticsObj = new GameObject("Diagnostics");
        diagnosticsObj.transform.SetParent(input.InputField.transform, false);
        var diagnosticsRect = diagnosticsObj.AddComponent<RectTransform>();
        diagnosticsRect.anchorMin = Vector2.zero;
        diagnosticsRect.anchorMax = new Vector2(1f, 0f);
        diagnosticsRect.pivot = new Vector2(0.5f, 0f);
        diagnosticsRect.offsetMin = new Vector2(12f, 8f);
        diagnosticsRect.offsetMax = new Vector2(-12f, 8f + diagnosticsHeight);
        var diagnosticsBg = diagnosticsObj.AddComponent<Image>();
        diagnosticsBg.color = new Color(0f, 0f, 0f, 0.14f);
        diagnosticsBg.raycastTarget = false;

        var diagnosticsText = O5Factory.ControlText(O5KitAdapters.Ctx, diagnosticsObj.transform, 24f, true);
        diagnosticsText.font = text.font;
        diagnosticsText.fontSize = 13f;
        diagnosticsText.characterSpacing = 0f;
        diagnosticsText.alignment = TextAlignmentOptions.TopLeft;
        diagnosticsText.verticalAlignment = VerticalAlignmentOptions.Top;
        TmpCompat.SetNoWrap(diagnosticsText);
        diagnosticsText.overflowMode = TextOverflowModes.Overflow;
        diagnosticsText.color = new Color(1f, 1f, 1f, 0.42f);
        diagnosticsText.raycastTarget = false;
        diagnosticsText.rectTransform.offsetMin = new Vector2(8f, 0f);
        diagnosticsText.rectTransform.offsetMax = new Vector2(-8f, 0f);

        var gutterObj = new GameObject("LineNumberGutter");
        gutterObj.transform.SetParent(input.InputField.transform, false);
        gutterObj.transform.SetAsFirstSibling();
        var gutterRect = gutterObj.AddComponent<RectTransform>();
        gutterRect.anchorMin = new Vector2(0f, 0f);
        gutterRect.anchorMax = new Vector2(0f, 1f);
        gutterRect.pivot = new Vector2(0f, 0.5f);
        gutterRect.offsetMin = new Vector2(viewportMin.x, viewportMin.y);
        gutterRect.offsetMax = new Vector2(viewportMin.x + gutterWidth, viewportMax.y);
        var gutterImage = gutterObj.AddComponent<Image>();
        gutterImage.color = new Color(0f, 0f, 0f, 0.16f);
        gutterImage.raycastTarget = false;
        gutterObj.AddComponent<RectMask2D>();

        var separatorObj = new GameObject("Separator");
        separatorObj.transform.SetParent(gutterObj.transform, false);
        var separatorRect = separatorObj.AddComponent<RectTransform>();
        separatorRect.anchorMin = new Vector2(1f, 0f);
        separatorRect.anchorMax = Vector2.one;
        separatorRect.pivot = new Vector2(1f, 0.5f);
        separatorRect.sizeDelta = new Vector2(1f, 0f);
        var separator = separatorObj.AddComponent<Image>();
        separator.color = new Color(1f, 1f, 1f, 0.1f);
        separator.raycastTarget = false;

        lineNumbers = O5Factory.ControlText(O5KitAdapters.Ctx, gutterObj.transform, 24f, true);
        lineNumbers.name = "LineNumbers";
        lineNumbers.font = text.font;
        lineNumbers.fontSize = text.fontSize;
        lineNumbers.characterSpacing = 0f;
        lineNumbers.lineSpacing = text.lineSpacing;
        lineNumbers.alignment = TextAlignmentOptions.TopRight;
        lineNumbers.verticalAlignment = VerticalAlignmentOptions.Top;
        TmpCompat.SetNoWrap(lineNumbers);
        lineNumbers.color = new Color(1f, 1f, 1f, 0.28f);
        lineNumbers.raycastTarget = false;
        var numbersRect = lineNumbers.rectTransform;
        numbersRect.anchorMin = Vector2.zero;
        numbersRect.anchorMax = Vector2.one;
        numbersRect.pivot = text.rectTransform.pivot;
        numbersRect.offsetMin = new Vector2(4f, 0f);
        numbersRect.offsetMax = new Vector2(-8f, 0f);

        var follower = gutterObj.AddComponent<UILineNumberGutter>();
        follower.Source = text.rectTransform;
        follower.LineNumbers = numbersRect;

        ICodeCompletion completionPopup;
        JsCompletionPopup jsTextPopup = null;
        if (language.TagCompletion) {
            var tagPopup = new TagCompletionPopup(codeInput, text);
            jsTextPopup = new JsCompletionPopup(codeInput, text, true);
            codeInput.HandleKey = key => tagPopup.HandleKey(key) || jsTextPopup.HandleKey(key);
            completionPopup = new CompositeCompletion(tagPopup, jsTextPopup);
        } else {
            var jsPopup = new JsCompletionPopup(codeInput, text);
            codeInput.HandleKey = jsPopup.HandleKey;
            completionPopup = jsPopup;
        }
        codeInput.IsCompletionActive = () => completionPopup.IsActive;

        var diagnosticHoverRoot = new GameObject("DiagnosticHoverTargets");
        diagnosticHoverRoot.transform.SetParent(text.transform, false);
        var diagnosticHoverRect = diagnosticHoverRoot.AddComponent<RectTransform>();
        diagnosticHoverRect.anchorMin = Vector2.zero;
        diagnosticHoverRect.anchorMax = Vector2.one;
        diagnosticHoverRect.pivot = text.rectTransform.pivot;
        diagnosticHoverRect.offsetMin = Vector2.zero;
        diagnosticHoverRect.offsetMax = Vector2.zero;

        string hoverTipKey = null;
        bool textComposing = false;

        void PollDiagnosticHover() {
            string tip = null;
            string key = null;
            if (!textComposing && !diagnosticsCompiling && displayedDiagnostics.Length > 0
                && RectTransformUtility.RectangleContainsScreenPoint(
                    text.rectTransform, O5Input.MousePosition, null)) {
                if (text.havePropertiesChanged) {
                    text.ForceMeshUpdate();
                }
                int charIndex = TMP_TextUtilities.FindIntersectingCharacter(
                    text, O5Input.MousePosition, null, true);

                if (charIndex >= 0 && charIndex < text.textInfo.characterCount) {
                    int stringIndex = text.textInfo.characterInfo[charIndex].index;
                    CompileDiagnostic[] covering = [.. displayedDiagnostics
                        .Where(d => {
                            int start = MathCompat.Clamp(d.Context.Index, 0, displayedText.Length);
                            int end = MathCompat.Clamp(start + Math.Max(1, d.Context.Length), start, displayedText.Length);
                            return stringIndex >= start && stringIndex < end;
                        })
                        .OrderByDescending(d => d.Severity)];

                    if (covering.Length > 0) {
                        tip = string.Join("\n", covering.Select(d =>
                            $"{InspectorText("INSPECTOR_LINE", "Line")} {GetLine(displayedText, d.Context.Index) + 1} [{d.Severity}] {FormatDiagnostic(d)}"));
                        key = string.Join("|", covering.Select(d => d.ToString()));
                    }
                }
            }

            if (key == hoverTipKey) {
                return;
            }

            hoverTipKey = key;
            if (key == null) {
                O5KitAdapters.Ctx.Tooltip.Hide();
            } else {
                O5KitAdapters.Ctx.Tooltip.Show(tip);
            }
        }

        controls.Add(new O5Watcher(O5KitAdapters.Ctx, id + "_diaghover", text.rectTransform, PollDiagnosticHover));

        // Runs every LateUpdate for every visible code field, so the mesh rebuild and the
        // recolor are skipped unless the text, its geometry, or the highlight inputs changed.
        Vector3 meshLayoutKey = default;
        TagSyntaxKind?[] highlightKinds = null;
        string highlightSource = null;
        TagSyntaxSpan[] highlightSpans = null;
        int highlightGeometryKey = 0;
        Color32 highlightPlain = default;
        HighlightProbe highlightProbe = HighlightProbe.None;

        codeInput.AfterLabelUpdate = (sourceText, composing) => {
            textComposing = composing;
            // Scrolled out of the panel: catches up when it is back, everything stays marked dirty.
            if (!composing && IsClippedAway(gutterImage)) {
                completionPopup?.Refresh(false);
                return;
            }
            // Text set from outside without a change callback (e.g. the HUD editor swapping
            // selections): resync the highlight source so colors match what is shown.
            if (!composing && (codeInput.text ?? string.Empty) != displayedText) {
                displayedText = codeInput.text ?? string.Empty;
                syntaxSpans = language.Highlight(displayedText);
                diagnosticsKey = null;
                lineNumbersDirty = true;
            }
            int geometryKey = BuildTextGeometryKey(sourceText, ref meshLayoutKey);
            if (!composing && (lineNumbersDirty || geometryKey != lineNumbersGeometryKey)) {
                lineNumbersDirty = false;
                lineNumbersGeometryKey = geometryKey;
                UpdateLineNumbers(lineNumbers, displayedText, displayedDiagnostics, sourceText);
            }
            bool hoverRebuilt = false;
            if (hoverGeometryKey != geometryKey || hoverComposing != composing) {
                hoverGeometryKey = geometryKey;
                hoverComposing = composing;
                hoverRebuilt = true;
                RebuildDiagnosticHoverTargets(
                    diagnosticHoverRect,
                    sourceText,
                    displayedText,
                    composing || diagnosticsCompiling ? [] : displayedDiagnostics
                );
            }

            string source = composing ? null : displayedText;
            TagSyntaxSpan[] spans = composing ? [] : syntaxSpans;
            bool dirty = hoverRebuilt;
            if (highlightKinds == null || !ReferenceEquals(source, highlightSource) || !ReferenceEquals(spans, highlightSpans)) {
                highlightSource = source;
                highlightSpans = spans;
                highlightKinds = BuildSyntaxKinds(source, spans);
                dirty = true;
            }

            Color32 plain = sourceText.color;
            if (dirty || geometryKey != highlightGeometryKey || !SameColor(plain, highlightPlain)
                || !highlightProbe.IsIntact(sourceText)) {
                highlightGeometryKey = geometryKey;
                highlightPlain = plain;
                highlightProbe = ApplySyntaxHighlighting(sourceText, highlightKinds);
            }
            completionPopup?.Refresh(composing);
        };

        void SetDiagnosticsHeight(int diagnosticCount) {
            int lines = Math.Max(1, diagnosticCount);
            diagnosticsHeight = (lines * diagnosticsLineHeight) + 8f;
            float rowHeight = editorHeight + diagnosticsHeight;
            rowLayout.minHeight = rowHeight;
            rowLayout.preferredHeight = rowHeight;

            diagnosticsRect.offsetMax = new Vector2(-12f, 8f + diagnosticsHeight);
            viewportMin = baseViewportMin;
            viewportMin.y += diagnosticsHeight;
            viewport.offsetMin = new Vector2(viewportMin.x + gutterWidth + 10f, viewportMin.y);
            gutterRect.offsetMin = new Vector2(viewportMin.x, viewportMin.y);
        }

        // What the diagnostics were last built from: unchanged means nothing to redo (this runs
        // every frame per code field, and rebuilding allocates and may re-parse the source).
        object stampEngine = null;
        string stampText = null;
        long stampGeneration = -1;
        TextEngineState stampState = TextEngineState.Idle;

        void RefreshDiagnostics() {
            var engine = getEngine?.Invoke();
            var baseState = engine?.State ?? TextEngineState.Idle;
            long generation = engine?.Generation ?? -1;
            if (diagnosticsKey != null && ReferenceEquals(engine, stampEngine) && ReferenceEquals(displayedText, stampText)
                && generation == stampGeneration && baseState == stampState) {
                return;
            }
            stampEngine = engine;
            stampText = displayedText;
            stampGeneration = generation;
            stampState = baseState;
            var custom = language.Diagnose?.Invoke(displayedText);
            TextEngineState state;
            CompileDiagnostic[] diagnostics;
            if (custom.HasValue) {
                diagnostics = custom.Value.Diagnostics;
                state = custom.Value.State;
                diagnosticsCompiling = false;
            } else {
                if (baseState == TextEngineState.Compiling) {
                    if (!diagnosticsCompiling) {
                        diagnosticsCompiling = true;
                        hoverGeometryKey = null;
                    }
                    return;
                }

                diagnosticsCompiling = false;
                diagnostics = baseState is TextEngineState.Ready or TextEngineState.Error
                    ? engine.GetDiagnostics()
                    : [];
                state = baseState;
            }
            string key = BuildDiagnosticsKey(state, diagnostics, displayedText);
            bool diagnosticsChanged = key != diagnosticsKey;

            if (diagnosticsChanged) {
                diagnosticsKey = key;
                displayedDiagnostics = diagnostics;
                syntaxSpans = language.Highlight(displayedText);
                hoverGeometryKey = null;
                SetDiagnosticsHeight(diagnostics.Length);
                lineNumbersDirty = true;
                UpdateDiagnosticsBar(diagnosticsText, state, diagnostics, displayedText);
            }
        }

        O5ColorPicker hexPicker = null;
        RectTransform hexAnchor = null;
        int hexStart = 0;
        int hexLength = 0;
        bool hexLower = false;
        bool hexAlpha = false;

        void OnHexPicked(Color color) {
            string source = codeInput.text ?? string.Empty;
            if (hexStart + hexLength > source.Length) {
                return;
            }

            string hex = hexAlpha || color.a < 1f
#if ML && IL2CPP
                ? Overlayer.Compat.HtmlColor.ToHtmlStringRGBA(color)
                : Overlayer.Compat.HtmlColor.ToHtmlStringRGB(color);
#else
                ? ColorUtility.ToHtmlStringRGBA(color)
                : ColorUtility.ToHtmlStringRGB(color);
#endif
            if (hexLower) {
                hex = hex.ToLowerInvariant();
            }

            codeInput.text = source[..hexStart] + hex + source[(hexStart + hexLength)..];
            hexLength = hex.Length;
        }

        codeInput.OnDoubleClick = () => {
            string source = codeInput.text ?? string.Empty;
            if (!TryFindHexColor(source, codeInput.stringPosition, out int start, out int length)
#if ML && IL2CPP
                || !Overlayer.Compat.HtmlColor.TryParseHtmlString("#" + source.Substring(start, length), out Color color)) {
#else
                || !ColorUtility.TryParseHtmlString("#" + source.Substring(start, length), out Color color)) {
#endif
                return;
            }

            string hex = source.Substring(start, length);
            hexStart = start;
            hexLength = length;
            hexLower = hex.Any(char.IsLower);
            hexAlpha = length is 4 or 8;

            if (hexPicker == null) {
                var anchorObj = new GameObject("HexColorPickerAnchor");
                anchorObj.transform.SetParent(input.InputField.transform, false);
                hexAnchor = anchorObj.AddComponent<RectTransform>();
                hexAnchor.anchorMin = hexAnchor.anchorMax = hexAnchor.pivot = new Vector2(0f, 1f);
                hexAnchor.sizeDelta = Vector2.one;
                var anchorGroup = anchorObj.AddComponent<CanvasGroup>();
                anchorGroup.alpha = 0f;
                anchorGroup.interactable = false;
                anchorGroup.blocksRaycasts = false;
                hexPicker = O5Factory.ColorPicker(O5KitAdapters.Ctx, hexAnchor, id + "_hexpick", new O5ColorPickerOptions { CanvasRect = UICore.CanvasObj.GetComponent<RectTransform>(), CanvasCamera = UICore.Canvas ? UICore.Canvas.worldCamera : null, Value = color, OnChanged = OnHexPicked, OnComplete = _ => save() });
                controls.Add(hexPicker);
            }

            // Popup opens just below the clicked point.
            RectTransformUtility.ScreenPointToWorldPointInRectangle(hexAnchor, O5Input.MousePosition, null, out Vector3 world);
            hexAnchor.position = world;
            hexAnchor.anchoredPosition -= new Vector2(0f, 24f);
            hexPicker.Set(color, false);
            hexPicker.SetExpanded(true);
        };

        RefreshDiagnostics();
        controls.Add(new O5Watcher(O5KitAdapters.Ctx, id + "_diagnostics", diagnosticsRect, RefreshDiagnostics));

        // Fill-window mode moves the row onto the mod panel and leaves a same-height slot
        // behind so the inspector layout doesn't jump; exiting puts it back into the slot.
        RectTransform fillOverlay = null;
        RectTransform rowSlot = null;

        void SetFillWindow(bool on) {
            if (on == (fillOverlay != null)) {
                return;
            }

            if (on) {
                fillOverlay = new GameObject("CodeEditorFill").AddComponent<RectTransform>();
                // The HUD editor hides Overlayer's panel: fill its screen instead.
                fillOverlay.SetParent(HudEdit.HudEditor.FillHost ?? UICore.Panel, false);
                fillOverlay.SetAsLastSibling();
                fillOverlay.anchorMin = Vector2.zero;
                fillOverlay.anchorMax = Vector2.one;
                fillOverlay.offsetMin = Vector2.zero;
                fillOverlay.offsetMax = Vector2.zero;
                var overlayBg = fillOverlay.gameObject.AddComponent<Image>();
                overlayBg.color = UIColors.PanelBG;
                overlayBg.raycastTarget = true;

                rowSlot = new GameObject("CodeEditorSlot").AddComponent<RectTransform>();
                rowSlot.SetParent(row.parent, false);
                rowSlot.SetSiblingIndex(row.GetSiblingIndex());
                var slotLayout = rowSlot.gameObject.AddComponent<LayoutElement>();
                slotLayout.minHeight = rowLayout.minHeight;
                slotLayout.preferredHeight = rowLayout.preferredHeight;

                row.SetParent(fillOverlay, false);
                row.anchorMin = Vector2.zero;
                row.anchorMax = Vector2.one;
                row.offsetMin = new Vector2(16f, 16f);
                row.offsetMax = new Vector2(-16f, -60f);

                var exit = FillWindowButton(fillOverlay, () => SetFillWindow(false), id + "_fill_exit", true);
                exit.Rect.anchorMin = exit.Rect.anchorMax = exit.Rect.pivot = Vector2.one;
                exit.Rect.anchoredPosition = new Vector2(-16f, -12f);
                exit.Rect.sizeDelta = new Vector2(36f, 36f);
            } else {
                if (rowSlot != null) {
                    row.SetParent(rowSlot.parent, false);
                    row.SetSiblingIndex(rowSlot.GetSiblingIndex());
                    rowSlot.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(rowSlot.gameObject);
                }
                // If the slot is gone the inspector was torn down, so the row goes with the overlay.
                UnityEngine.Object.Destroy(fillOverlay.gameObject);
                fillOverlay = null;
                rowSlot = null;
            }
        }

        var fillWatcher = new O5Watcher(O5KitAdapters.Ctx, id + "_fill_watch", diagnosticsRect, () => {
            if (fillOverlay != null
                && (rowSlot == null || !rowSlot.gameObject.activeInHierarchy || O5Input.GetKeyDown(KeyCode.Escape))) {
                SetFillWindow(false);
            }
        });
        fillWatcher.OnDisposed += () => SetFillWindow(false);
        controls.Add(fillWatcher);

        if (language.InlineFillButton) {
            diagnosticsText.rectTransform.offsetMax = new Vector2(-34f, 0f);
            var fill = FillWindowButton(diagnosticsObj.transform, () => SetFillWindow(fillOverlay == null), id + "_fill", false);
            fill.Rect.anchorMin = fill.Rect.anchorMax = fill.Rect.pivot = new Vector2(1f, 1f);
            fill.Rect.anchoredPosition = new Vector2(-2f, -2f);
            fill.Rect.sizeDelta = new Vector2(24f, 24f);
            fill.Icon.rectTransform.offsetMin = new Vector2(5f, 5f);
            fill.Icon.rectTransform.offsetMax = new Vector2(-5f, -5f);
        }
        Track(input);
        return () => SetFillWindow(fillOverlay == null);
    }

    private O5Button FillWindowButton(Transform parent, Action onClick, string id, bool active) {
        var button = O5Factory.Button(O5KitAdapters.Ctx, parent, id, new O5ButtonOptions { Icon = MainCore.Icons.Get(UIIcon.Expand), OnClick = onClick, IconPadding = 4f });
        button.NormalColor = active ? UIColors.FxOn : UIColors.FxOff;
        button.Icon.color = Color.white;
        button.Icon.rectTransform.offsetMin = new Vector2(9f, 9f);
        button.Icon.rectTransform.offsetMax = new Vector2(-9f, -9f);
        button.UpdateVisual(true);
        controls.Add(button);
        return button;
    }

    // Finds a hex color (3/4/6/8 digits) around position. Without a leading '#', only 6/8 digit
    // tokens that mix digits and letters or are all-uppercase count, so words like "Add" or numbers are skipped.
    private static bool TryFindHexColor(string source, int position, out int start, out int length) {
        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        start = MathCompat.Clamp(position, 0, source.Length);
        int end = start;
        while (start > 0 && Uri.IsHexDigit(source[start - 1])) {
            start--;
        }
        while (end < source.Length && Uri.IsHexDigit(source[end])) {
            end++;
        }

        length = end - start;
        if (length is not (3 or 4 or 6 or 8) || (end < source.Length && IsWordChar(source[end]))) {
            return false;
        }

        if (start > 0 && source[start - 1] == '#') {
            return true;
        }

        if (length < 6 || (start > 0 && IsWordChar(source[start - 1]))) {
            return false;
        }

        string hex = source.Substring(start, length);
        return hex.Any(char.IsLetter) && (hex.Any(char.IsDigit) || hex == hex.ToUpperInvariant());
    }

    internal static void UpdateLineNumbers(
        TextMeshProUGUI lineNumbers,
        string value,
        CompileDiagnostic[] diagnostics = null,
        TMP_Text layout = null
    ) {
        if (lineNumbers == null) {
            return;
        }

        value ??= string.Empty;
        int count = 1;
        foreach (char c in value) {
            if (c == '\n') {
                count++;
            }
        }

        var severities = new CompileSeverity?[count];
        foreach (var diagnostic in diagnostics ?? []) {
            int line = GetLine(value, diagnostic.Context.Index);
            if (line < 0 || line >= count) {
                continue;
            }

            if (!severities[line].HasValue || diagnostic.Severity > severities[line].Value) {
                severities[line] = diagnostic.Severity;
            }
        }

        string Number(int i) => severities[i] switch {
            CompileSeverity.Error => $"<color=#E2676D>{i + 1}</color>",
            CompileSeverity.Warning => $"<color=#FFE591>{i + 1}</color>",
            CompileSeverity.Info => $"<color=#96B7FF>{i + 1}</color>",
            _ => (i + 1).ToString()
        };

        // Wrapped continuation lines get a blank gutter entry so numbers stay on their source line.
        var labels = new List<string>(count);
        int logical = 0;
        if (layout != null) {
            var info = layout.textInfo;
            for (int i = 0; i < info.lineCount && logical < count; i++) {
                int ci = info.lineInfo[i].firstCharacterIndex;
                int start = ci >= 0 && ci < info.characterCount ? info.characterInfo[ci].index : -1;
                bool startsLine = i == 0 || (start > 0 && start <= value.Length && value[start - 1] == '\n');
                labels.Add(startsLine ? Number(logical++) : string.Empty);
            }
        }
        while (logical < count) {
            labels.Add(Number(logical++));
        }

        lineNumbers.text = string.Join("\n", labels);
    }

    private static void UpdateDiagnosticsBar(
        TextMeshProUGUI label,
        TextEngineState state,
        CompileDiagnostic[] diagnostics,
        string source
    ) {
        if (state == TextEngineState.Compiling) {
            label.text = InspectorText("INSPECTOR_CHECKING", "Checking...");
            label.color = new Color(1f, 1f, 1f, 0.42f);
            return;
        }

        if (diagnostics.Length == 0) {
            label.text = InspectorText("INSPECTOR_NO_PROBLEMS", "No problems");
            label.color = new Color(0.588f, 1f, 0.569f, 0.62f);
            return;
        }

        label.text = string.Join("\n", diagnostics
            .OrderBy(d => d.Context.Index)
            .ThenByDescending(d => d.Severity)
            .Select(d => $"<color={SeverityColor(d.Severity)}>L{GetLine(source, d.Context.Index) + 1}  [{d.Severity}]  {FormatDiagnostic(d)}</color>"));
        label.color = Color.white;
    }

    private static void RebuildDiagnosticHoverTargets(
        RectTransform root,
        TMP_Text sourceText,
        string source,
        CompileDiagnostic[] diagnostics
    ) {
        if (root.childCount > 0) {
            O5KitAdapters.Ctx.Tooltip.Hide();
        }
        for (int i = root.childCount - 1; i >= 0; i--) {
            UnityEngine.Object.Destroy(root.GetChild(i).gameObject);
        }

        if (diagnostics == null || diagnostics.Length == 0) {
            return;
        }

        sourceText.ForceMeshUpdate();
        IGrouping<(int Index, int Length), CompileDiagnostic>[] groups = [.. diagnostics
            .GroupBy(d => (d.Context.Index, d.Context.Length))];

        float rootWidth = root.rect.width;
        float rootHeight = root.rect.height;
        float boundMinX = -root.pivot.x * rootWidth;
        float boundMaxX = boundMinX + rootWidth;
        float boundMinY = -root.pivot.y * rootHeight;
        float boundMaxY = boundMinY + rootHeight;

        foreach (var group in groups) {
            int start = MathCompat.Clamp(group.Key.Index, 0, source.Length);
            int end = MathCompat.Clamp(start + Math.Max(1, group.Key.Length), start, source.Length);
            Color underlineColor = SeverityUnityColor(group.Max(d => d.Severity));
            var characters = sourceText.textInfo.characterInfo
                .Take(sourceText.textInfo.characterCount)
                .Where(c => c.index >= start && c.index < end && c.isVisible)
                .GroupBy(c => c.lineNumber);

            foreach (var line in characters) {
                float left = Math.Max(boundMinX, line.Min(c => c.bottomLeft.x) - 2f);
                float right = Math.Min(boundMaxX, line.Max(c => c.topRight.x) + 2f);
                float bottom = Math.Max(boundMinY, line.Min(c => c.descender) - 3f);
                float top = Math.Min(boundMaxY, line.Max(c => c.ascender) + 2f);

                if (right <= left || top <= bottom) {
                    continue;
                }

                var target = new GameObject("DiagnosticUnderline");
                target.transform.SetParent(root, false);
                var rect = target.AddComponent<RectTransform>();
                rect.anchorMin = root.pivot;
                rect.anchorMax = root.pivot;
                rect.pivot = Vector2.zero;
                rect.anchoredPosition = new Vector2(left, bottom);
                rect.sizeDelta = new Vector2(right - left, top - bottom);

                var underline = new GameObject("Underline");
                underline.transform.SetParent(target.transform, false);
                var underlineRect = underline.AddComponent<RectTransform>();
                underlineRect.anchorMin = new Vector2(0f, 0f);
                underlineRect.anchorMax = new Vector2(1f, 0f);
                underlineRect.pivot = new Vector2(0.5f, 0.5f);
                underlineRect.anchoredPosition = new Vector2(0f, 3f);
                underlineRect.sizeDelta = new Vector2(0f, 2f);
                var underlineImage = underline.AddComponent<Image>();
                underlineImage.color = underlineColor;
                underlineImage.raycastTarget = false;
            }
        }
    }

    /// <summary>Whether a mask around <paramref name="graphic"/> hides all of it.</summary>
    internal static bool IsClippedAway(Graphic graphic) => graphic != null && graphic.canvasRenderer.cull;

    // layoutKey = (width, height, canvas scale) of the last forced rebuild.
    // ponytail: other TMP dirtying (reparenting, animated properties) isn't tracked; HighlightProbe
    // repaints on the next frame if that wipes the colors.
    // The key only samples the first and last character: the callers know when the text itself
    // changed, and anything else that moves characters (size, font, wrapping) moves the last one.
    internal static int BuildTextGeometryKey(TMP_Text text, ref Vector3 layoutKey) {
        Rect layoutRect = text.rectTransform.rect;
        Vector3 currentLayout = new(layoutRect.width, layoutRect.height, text.canvas ? text.canvas.scaleFactor : 1f);
        if (text.havePropertiesChanged || currentLayout != layoutKey) {
            layoutKey = currentLayout;
            text.ForceMeshUpdate();
        }
        unchecked {
            int hash = 17;
            Rect rect = text.rectTransform.rect;
            var info = text.textInfo;
            int count = info.characterCount;
            hash = (hash * 31) + rect.width.GetHashCode();
            hash = (hash * 31) + rect.height.GetHashCode();
            hash = (hash * 31) + count;
            hash = (hash * 31) + info.lineCount;
            if (count > 0) {
                var characters = info.characterInfo;
                hash = (hash * 31) + characters[0].origin.GetHashCode();
                hash = (hash * 31) + characters[0].baseLine.GetHashCode();
                hash = (hash * 31) + characters[count - 1].xAdvance.GetHashCode();
                hash = (hash * 31) + characters[count - 1].baseLine.GetHashCode();
            }
            return hash;
        }
    }

    private static TagSyntaxKind?[] BuildSyntaxKinds(string source, TagSyntaxSpan[] spans)
        => TagSyntaxHighlighter.BuildSyntaxKinds(source, spans);

    internal static HighlightProbe ApplySyntaxHighlighting(TMP_Text text, TagSyntaxKind?[] kinds) {
        HighlightProbe probe = HighlightProbe.None;
        Color32 plain = text.color;
        var textInfo = text.textInfo;
        var characters = textInfo.characterInfo;
        int count = textInfo.characterCount;
        for (int i = 0; i < count; i++) {
            var character = characters[i];
            if (!character.isVisible) {
                continue;
            }

            Color32 color = character.index >= 0 && character.index < kinds.Length && kinds[character.index].HasValue
                ? SyntaxColor(kinds[character.index].Value)
                : plain;
            int material = character.materialReferenceIndex;
            int vertex = character.vertexIndex;
            var colors = textInfo.meshInfo[material].colors32;
            colors[vertex] = color;
            colors[vertex + 1] = color;
            colors[vertex + 2] = color;
            colors[vertex + 3] = color;
            if (probe.Material < 0 && !SameColor(color, plain)) {
                probe = new HighlightProbe(material, vertex, color);
            }
        }
        text.UpdateVertexData(TMP_VertexDataUpdateFlags.Colors32);
        return probe;
    }

    internal static bool SameColor(Color32 a, Color32 b)
        => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

    // One highlighted vertex remembered after recoloring. A mesh rebuild resets every vertex to the
    // plain color, so if this one lost its color the highlight has to be reapplied.
    // With nothing highlighted a rebuild produces the same colors, so there is nothing to check.
    internal readonly struct HighlightProbe(int material, int vertex, Color32 color) {
        public static readonly HighlightProbe None = new(-1, 0, default);
        public readonly int Material = material;
        private readonly int vertex = vertex;
        private readonly Color32 color = color;

        public bool IsIntact(TMP_Text text) {
            if (Material < 0) {
                return true;
            }

            var meshInfo = text.textInfo.meshInfo;
            if (Material >= meshInfo.Length) {
                return false;
            }

            var colors = meshInfo[Material].colors32;
            return colors != null && vertex < colors.Length && SameColor(colors[vertex], color);
        }
    }

    private static Color32 SyntaxColor(TagSyntaxKind kind) {
        uint c = TagSyntaxHighlighter.GetColorRgba(kind);
        return new Color32((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);
    }

    private static string SeverityColor(CompileSeverity severity) => severity switch {
        CompileSeverity.Error => "#E2676D",
        CompileSeverity.Warning => "#FFE591",
        _ => "#96B7FF"
    };

    private static Color SeverityUnityColor(CompileSeverity severity) => severity switch {
        CompileSeverity.Error => UIColors.SoftRed,
        CompileSeverity.Warning => UIColors.ObjectActiveMathWarn,
        _ => UIColors.ObjectActive
    };

    private static string FormatDiagnostic(CompileDiagnostic diagnostic) {
        object[] data = diagnostic.Data ?? [];
        string Data(int index, string fallback = "?")
            => index < data.Length && data[index] != null ? data[index].ToString() : fallback;
        string ArgumentNumber() => data.Length > 0 && data[0] is int index
            ? (index + 1).ToString()
            : Data(0);

        return diagnostic.Id switch {
            DiagnosticId.TagNotFound => FormatMissingTag(diagnostic),
            DiagnosticId.ArgConvertFail => string.Format(InspectorText("INSPECTOR_DIAG_ARG_CONVERT", "Argument {0} ('{1}') cannot convert to {2}"), ArgumentNumber(), Data(1), Data(2)),
            DiagnosticId.ArgTooFew => string.Format(InspectorText("INSPECTOR_DIAG_ARG_TOO_FEW", "Expected at least {0} arguments; got {1}"), Data(0), Data(1)),
            DiagnosticId.ArgTooMany => string.Format(InspectorText("INSPECTOR_DIAG_ARG_TOO_MANY", "Expected at most {0} arguments; got {1}"), Data(0), Data(1)),
            DiagnosticId.FormatFail => string.Format(InspectorText("INSPECTOR_DIAG_FORMAT", "Invalid format '{0}'"), Data(0)),
            DiagnosticId.JsOnlyBlocked => string.Format(InspectorText("INSPECTOR_DIAG_JSONLY", "Tag '{0}' is only available in JavaScript"), Data(0)),
            DiagnosticId.AdvancedTagException => Data(0, InspectorText("INSPECTOR_DIAG_ADVANCED_TAG", "Advanced tag failed")),
            DiagnosticId.JsError => Data(0, "JavaScript error"),
            DiagnosticId.LegacyJsExprDeprecated => InspectorText("INSPECTOR_DIAG_JSEXPR_DEPRECATED", "{JSExpr} tag is deprecated. Write expressions directly inside braces (e.g. {1 + 2})"),
            DiagnosticId.InternalError => InspectorText("INSPECTOR_DIAG_INTERNAL", "Internal compiler error"),
            _ => diagnostic.Id.ToString()
        };
    }

    private static string FormatMissingTag(CompileDiagnostic diagnostic) {
        string name = diagnostic.Data?.Length > 0 && diagnostic.Data[0] != null
            ? diagnostic.Data[0].ToString()
            : diagnostic.Context.TagName;
        string suggestion = diagnostic.Data?.Length > 1 && diagnostic.Data[1] != null
            ? diagnostic.Data[1].ToString()
            : null;
        return suggestion == null
            ? string.Format(InspectorText("INSPECTOR_DIAG_TAG_NOT_FOUND", "Tag '{0}' not found"), name)
            : string.Format(InspectorText("INSPECTOR_DIAG_TAG_SUGGESTION", "Tag '{0}' not found. Did you mean '{1}'?"), name, suggestion);
    }

    private static int GetLine(string source, int index) {
        source ??= string.Empty;
        int limit = MathCompat.Clamp(index, 0, source.Length);
        int line = 0;
        for (int i = 0; i < limit; i++) {
            if (source[i] == '\n') {
                line++;
            }
        }
        return line;
    }

    private static string BuildDiagnosticsKey(
        TextEngineState state,
        CompileDiagnostic[] diagnostics,
        string source
    ) => $"{state}|{source?.GetHashCode() ?? 0}|{string.Join("|", diagnostics.Select(d => d.ToString()))}";

    private RectTransform Slider(Transform parent, string label, double defaultValue, double min, double max, double value, Action<double> changed, string id, string format = "F2") => Slider(parent, label, defaultValue, min, max, value, changed, id, format, true, false, null);

    private RectTransform Slider(Transform parent, string label, double defaultValue, double min, double max, double value, Action<double> changed, string id, string format, bool clampDrag, bool clampInput, Func<double, double> filter = null, Func<double> live = null, Func<bool> driven = null) {
        label = InspectorLabel(label);
        var row = O5Factory.Row(O5KitAdapters.Ctx, parent, 50f);
        var slider = O5Factory.Slider(O5KitAdapters.Ctx, row, id, new O5SliderOptions { DefaultValue = defaultValue, Min = min, Max = max, Value = value, Format = format, Label = label, ClampDrag = clampDrag, ClampInput = clampInput, DragFilter = filter, InputFilter = filter, OnChanged = newValue => {
            changed(newValue);
            apply();
        }, OnComplete = _ => save() });
        Track(slider);
        if (live != null) {
            LiveSlider(slider, live);
        }
        if (driven != null) {
            LiveLock([slider], driven);
        }
        return row;
    }

    private RectTransform Toggle(Transform parent, string label, bool defaultValue, bool value, Action<bool> changed, string id, Func<bool> live = null) {
        label = InspectorLabel(label);
        var row = O5Factory.Row(O5KitAdapters.Ctx, parent, 50f);
        var toggle = O5Factory.Toggle(O5KitAdapters.Ctx, row, id, new O5ToggleOptions { DefaultValue = defaultValue, Value = value, OnChanged = newValue => {
            changed(newValue);
            ApplyAndSave();
        }, Text = label });
        Track(toggle);
        if (live != null) {
            LiveToggle(toggle, live);
        }
        return row;
    }

    private RectTransform EnumDropDown<T>(Transform parent, string label, T defaultValue, T value, Action<T> changed, string id, Action completed = null, Func<T> live = null) where T : struct, Enum {
        label = InspectorLabel(label);
        T[] values = [.. Enum.GetValues(typeof(T)).Cast<T>()];
        var row = O5Factory.Row(O5KitAdapters.Ctx, parent, 50f);
        var dropdown = O5Factory.DropDown(O5KitAdapters.Ctx, row, id, new O5DropdownOptions<T> { DefaultValue = defaultValue, Value = value, Values = values, Display = option => $"{label}: {option}", OnChanged = newValue => {
            changed(newValue);
            if (completed == null) {
                ApplyAndSave();
            } else {
                completed();
            }
        } });
        Track(dropdown);
        if (live != null) {
            LiveDropdown(dropdown, live);
        }
        return row;
    }

    private static (IFxValue Value, float Height)? transitioningFx;

    private RectTransform FxBlock<T>(Transform parent, string label, FxValue<T> fx, Action<Transform> staticUI, string id, bool dropdown = false) {
        var group = CompactRow(parent, 50f, 6f);
        group.GetComponent<LayoutElement>().flexibleWidth = 1f;
        group.GetComponent<LayoutElement>().minWidth = 0f;
        group.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
        group.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
        group.GetComponent<LayoutElement>().preferredHeight = -1f;
        var editor = VerticalGroup(group, 0f);
        editor.GetComponent<LayoutElement>().minWidth = 0f;
        Action toggleFillWindow = null;
        if (fx.UseFx) {
            toggleFillWindow = JsCodeEditor(editor, label, id + "_fx", fx);
        } else {
            staticUI(editor);
        }
        if (dropdown && !fx.UseFx) {
            foreach (var rect in editor.GetComponentsInChildren<RectTransform>(true)) {
                if (rect.name != "Bg" || (rect.parent.name != "Dropdown" && rect.parent.name != "MultiDropdown")) continue;
                rect.sizeDelta = new Vector2(0f, 50f);
                rect.anchoredPosition = Vector2.zero;
            }
        }
        foreach (var image in editor.GetComponentsInChildren<Image>(true)) {
            if (image.color.Equals(UIColors.ObjectBG)) image.color = UIColors.FxField;
        }
        var fade = group.gameObject.AddComponent<CanvasGroup>();
        O5Seq transition = null;
        bool switching = false;
        var buttonSlot = O5Factory.Row(O5KitAdapters.Ctx, group, 50f);
        var slotLayout = buttonSlot.GetComponent<LayoutElement>();
        slotLayout.minWidth = 36f;
        slotLayout.preferredWidth = 36f;
        slotLayout.flexibleWidth = 0f;
        slotLayout.flexibleHeight = 0f;
        var button = O5Factory.Button(O5KitAdapters.Ctx, buttonSlot, id + "_use_fx", new O5ButtonOptions { Icon = MainCore.Icons.Get(UIIcon.F), OnClick = () => {
            if (switching) return;
            switching = true;
            fade.interactable = false;
            transition?.Kill();
            float previousHeight = group.rect.height;
            transition = O5Seq.New()
                .Join(done => fade.TFade(0f, 0.1f, O5Ease.InSine, done))
                .Join(done => editor.TScale(new Vector3(0.985f, 0.985f, 1f), 0.1f, O5Ease.InQuad, done))
                .OnComplete(() => {
                    fx.UseFx = !fx.UseFx;
                    UISound.PlayFxToggle(fx.UseFx);
                    if (fx.UseFx) fx.EnsureEngine();
                    ApplyAndSave();
                    transitioningFx = (fx, previousHeight);
                    group.gameObject.SetActive(false);
                    rebuild();
                }).Play();
        }, IconPadding = 4f });
        button.Rect.anchorMin = new Vector2(0f, 1f);
        button.Rect.anchorMax = new Vector2(1f, 1f);
        button.Rect.pivot = new Vector2(0.5f, 1f);
        button.Rect.anchoredPosition = Vector2.zero;
        button.Rect.sizeDelta = new Vector2(0f, 50f);
        var width = button.Rect.gameObject.AddComponent<LayoutElement>();
        width.minWidth = 36f;
        width.preferredWidth = 36f;
        width.flexibleWidth = 0f;
        width.minHeight = 50f;
        width.preferredHeight = 50f;
        button.NormalColor = fx.UseFx ? UIColors.FxOn : UIColors.FxOff;
        button.Icon.color = Color.white;
        button.Icon.rectTransform.offsetMin = new Vector2(8f, 10f);
        button.Icon.rectTransform.offsetMax = new Vector2(-8f, -10f);
        button.UpdateVisual(true);
        if (toggleFillWindow != null) {
            slotLayout.minHeight = slotLayout.preferredHeight = 50f + 6f + 36f;
            var fill = FillWindowButton(buttonSlot, toggleFillWindow, id + "_fill", false);
            fill.Rect.anchorMin = new Vector2(0f, 1f);
            fill.Rect.anchorMax = new Vector2(1f, 1f);
            fill.Rect.pivot = new Vector2(0.5f, 1f);
            fill.Rect.anchoredPosition = new Vector2(0f, -56f);
            fill.Rect.sizeDelta = new Vector2(0f, 36f);
        }
        if (transitioningFx is { } pending && ReferenceEquals(pending.Value, fx)) {
            transitioningFx = null;
            LayoutRebuilder.ForceRebuildLayoutImmediate(group);
            float targetHeight = Mathf.Max(50f, LayoutUtility.GetPreferredHeight(group));
            var size = group.GetComponent<LayoutElement>();
            size.minHeight = 0f;
            size.preferredHeight = Mathf.Max(50f, pending.Height);
            var transitionMask = group.gameObject.AddComponent<RectMask2D>();
            fade.alpha = 0f;
            fade.interactable = false;
            switching = true;
            editor.localScale = new Vector3(0.985f, 0.985f, 1f);
            transition = O5Seq.New()
                .Join(done => O5KitAdapters.Ctx.Tween.TweenFloat(
                    () => size.preferredHeight,
                    height => {
                        size.preferredHeight = height;
                        LayoutRebuilder.MarkLayoutForRebuild(group);
                    }, targetHeight, 0.24f, done, O5Ease.OutCubic))
                .Join(done => fade.TFade(1f, 0.2f, O5Ease.OutSine, done))
                .Join(done => editor.TScale(Vector3.one, 0.24f, O5Ease.OutCubic, done))
                .OnComplete(() => {
                    size.minHeight = 50f;
                    size.preferredHeight = -1f;
                    transitionMask.enabled = false;
                    fade.interactable = true;
                    switching = false;
                    LayoutRebuilder.MarkLayoutForRebuild(group);
                }).Play();
        }
        button.OnDisposed += () => {
            transition?.Kill();
        };
        controls.Add(button);
        return group;
    }

    private RectTransform FxSlider(Transform parent, string label, FxValue<float> fx, float defaultValue, float min, float max, string id, string format = "F2", Func<float> shown = null, Func<bool> driven = null) {
        Func<double> live = shown == null ? () => fx.Value : () => shown();
        return FxBlock(parent, label, fx, g => Slider(g, label, defaultValue, min, max, live(), value => fx.Value = (float)value, id, format, true, false, null, live, driven), id);
    }

    private RectTransform FxSlider(Transform parent, string label, FxValue<float> fx, float defaultValue, float min, float max, string id, string format, bool clampDrag, bool clampInput, Func<double, double> filter = null) {
        return FxBlock(parent, label, fx, g => Slider(g, label, defaultValue, min, max, fx.Value, value => fx.Value = (float)value, id, format, clampDrag, clampInput, filter, () => fx.Value), id);
    }

    private RectTransform FxIntSlider(Transform parent, string label, FxValue<int> fx, int defaultValue, float min, float max, string id, string format = "F0") {
        return FxBlock(parent, label, fx, g => Slider(g, label, defaultValue, min, max, fx.Value, value => fx.Value = Mathf.RoundToInt((float)value), id, format, true, false, null, () => fx.Value), id);
    }

    private RectTransform FxDoubleSlider(Transform parent, string label, FxValue<double> fx, double defaultValue, float min, float max, string id, string format = "F1") {
        return FxBlock(parent, label, fx, g => Slider(g, label, defaultValue, min, max, fx.Value, value => fx.Value = value, id, format, true, false, null, () => fx.Value), id);
    }

    private RectTransform FxToggle(Transform parent, string label, FxValue<bool> fx, bool defaultValue, string id) {
        return FxBlock(parent, label, fx, g => Toggle(g, label, defaultValue, fx.Value, value => fx.Value = value, id, () => fx.Value), id);
    }

    private RectTransform FxInput(Transform parent, string label, FxValue<string> fx, string defaultValue, string id, Action<string> onChanged = null, Action finished = null) {
        return FxBlock(parent, label, fx, g => Input(g, label, defaultValue, fx.Value, value => {
            fx.Value = value;
            onChanged?.Invoke(value);
        }, id, finished, () => fx.Value), id);
    }

    private RectTransform FxEnum<T>(Transform parent, string label, FxValue<T> fx, T defaultValue, string id, Action completed = null) where T : struct, Enum {
        return FxBlock(parent, label, fx, g => EnumDropDown(g, label, defaultValue, fx.Value, value => fx.Value = value, id, completed, () => fx.Value), id, dropdown: true);
    }

    private RectTransform FxEnumMapped<TEnum>(Transform parent, string label, FxValue<int> fx, int defaultValue, string id, Func<int, TEnum> toEnum, Func<TEnum, int> fromEnum, Action completed = null) where TEnum : struct, Enum {
        return FxBlock(parent, label, fx, g => EnumDropDown(g, label, toEnum(defaultValue), toEnum(fx.Value), value => fx.Value = fromEnum(value), id, completed, () => toEnum(fx.Value)), id, dropdown: true);
    }

    private RectTransform FxEase(Transform parent, FxValue<string> fx, O5Ease defaultValue, string id) {
        const string customOption = "\0custom";
        string label = InspectorLabel("Ease");

        var savedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new List<string>();
        void RebuildOptions() {
            savedNames.Clear();
            options.Clear();
            foreach (var entry in EaseLibrary.Entries) {
                string name = entry?.Name?.Trim();
                if (string.IsNullOrEmpty(name) || name.Equals("null", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                if (Enum.TryParse(name, true, out O5Ease ep) && Enum.IsDefined(typeof(O5Ease), ep)) {
                    continue;
                }
                if (savedNames.Add(name)) {
                    options.Add(name);
                }
            }
            options.AddRange(Enum.GetNames(typeof(O5Ease)));
            options.Add(customOption);
        }
        RebuildOptions();

        string ResolveSelection(out string customText, out bool custom) {
            string raw = fx.StaticValue?.Trim();
            customText = string.Empty;
            custom = false;
            if (string.IsNullOrEmpty(raw) || raw.Equals("null", StringComparison.OrdinalIgnoreCase)) {
                return nameof(O5Ease.Linear);
            }
            if (Enum.TryParse(raw, true, out O5Ease enumVal) && Enum.IsDefined(typeof(O5Ease), enumVal)) {
                return enumVal.ToString();
            }
            if (options.FirstOrDefault(o => savedNames.Contains(o) && string.Equals(o, raw, StringComparison.OrdinalIgnoreCase)) is string savedMatch) {
                return savedMatch;
            }
            if (CustomEase.TryParse(raw, out _)) {
                customText = raw;
                custom = true;
                return customOption;
            }
            return nameof(O5Ease.Linear);
        }

        string currentOption = ResolveSelection(out string customValue, out bool isCustom);

        static string NormalizeCustomEase(string text) {
            string t = text?.Trim();
            return string.IsNullOrEmpty(t) || t.Equals("null", StringComparison.OrdinalIgnoreCase)
                ? nameof(O5Ease.Linear)
                : t;
        }

        return FxBlock(parent, "Ease", fx, group => {
            var row = O5Factory.Row(O5KitAdapters.Ctx, group, 50f);
            var customRow = O5Factory.Row(O5KitAdapters.Ctx, group, 50f);
            O5InputField customInput = null;
            var dropdown = O5Factory.DropDown(O5KitAdapters.Ctx, row, id, new O5DropdownOptions<string> {
                DefaultValue = defaultValue.ToString(),
                Value = currentOption,
                Values = options,
                Display = option => option == customOption
                    ? $"{label}: {InspectorText("INSPECTOR_CUSTOM_DOTS", "Custom...")}"
                    : savedNames.Contains(option)
                        ? $"{label}: {option} ({InspectorText("INSPECTOR_CUSTOM", "Custom")})"
                        : $"{label}: {option}",
                OnChanged = selected => {
                    bool custom = selected == customOption;
                    customRow.gameObject.SetActive(custom);
                    if (custom) {
                        fx.Value = NormalizeCustomEase(customInput?.Value);
                        ApplyAndSave();
                    } else {
                        fx.Value = string.IsNullOrWhiteSpace(selected) || selected.Equals("null", StringComparison.OrdinalIgnoreCase)
                            ? nameof(O5Ease.Linear)
                            : selected;
                        ApplyAndSave();
                    }
                    LayoutRebuilder.MarkLayoutForRebuild(group.GetComponent<RectTransform>());
                }
            });
            Track(dropdown);
            Action refreshCurves = UI.Easing.EaseDropdownCurveHelper.Attach(
                dropdown,
                option => option == customOption ? null : option,
                Track
            );

            customInput = O5Factory.Input(O5KitAdapters.Ctx, customRow, id + "_custom", new O5InputOptions {
                Value = customValue,
                Placeholder = "curve(0,0;1,1)",
                Monospace = true,
                OnChanged = text => {
                    fx.Value = NormalizeCustomEase(text);
                    apply();
                },
                OnEndEdit = text => {
                    fx.Value = NormalizeCustomEase(text);
                    ApplyAndSave();
                }
            });
            Track(customInput);
            customRow.gameObject.SetActive(isCustom);

            void OnEaseChanged() {
                if (dropdown.IsDisposed || !dropdown.Rect) {
                    return;
                }
                RebuildOptions();
                string selectedOption = ResolveSelection(out string customText, out bool custom);
                dropdown.SetValues(options, false);
                dropdown.Set(selectedOption, false);
                if (customRow) {
                    customRow.gameObject.SetActive(custom);
                }
                if (custom && customInput != null && !customInput.IsDisposed && !customInput.InputField.isFocused) {
                    customInput.Set(customText, false);
                }
                refreshCurves?.Invoke();
            }

            fits.Add(() => dropdown.Value == ResolveSelection(out string text, out bool custom)
                && (!custom || customInput.Value == text));

            EaseLibrary.Changed += OnEaseChanged;
            dropdown.OnDisposed += () => EaseLibrary.Changed -= OnEaseChanged;
        }, id, dropdown: true);
    }

    private RectTransform FxWrapping(Transform parent, TextMeshProUGUISettings cfg) {
        string[] options = ["NoWrap", "Normal", "PreserveWhitespace", "PreserveWhitespaceNoWrap"];
        return FxBlock(parent, "Wrapping", cfg.TextWrappingMode, g => {
            string label = InspectorLabel("Wrapping");
            int current = Math.Min(Math.Max(cfg.TextWrappingMode.Value, TmpCompat.NoWrap), TmpCompat.PreserveWhitespaceNoWrap);
            var row = O5Factory.Row(O5KitAdapters.Ctx, g, 50f);
            var dropdown = O5Factory.DropDown(O5KitAdapters.Ctx, row, "text_wrapping", new O5DropdownOptions<string> { DefaultValue = TmpCompat.ToName(TmpCompat.Normal), Value = TmpCompat.ToName(current), Values = options, Display = option => $"{label}: {option}", OnChanged = selected => {
                    cfg.TextWrappingMode.Value = TmpCompat.FromName(selected, TmpCompat.Normal);
                    ApplyAndSave();
                } });
            Track(dropdown);
            LiveDropdown(dropdown, () => TmpCompat.ToName(Math.Min(Math.Max(cfg.TextWrappingMode.Value, TmpCompat.NoWrap), TmpCompat.PreserveWhitespaceNoWrap)));
        }, "text_wrapping", dropdown: true);
    }

#if !IL2CPP
    private void FxCompositeOperation(Transform parent, BoxCollider2DSettings cfg) {
        if (!ColliderCompat.HasCompositeOperation) {
            Label(parent, InspectorText("INSPECTOR_COMPOSITE_UNSUPPORTED",
                "Composite Operation is not supported on this Unity version."));
            return;
        }
        string[] options = ["None", "Merge", "Intersect", "Difference", "Flip"];
        FxBlock(parent, "Composite Operation", cfg.CompositeOperation, g => {
            string label = InspectorLabel("Composite Operation");
            int current = Math.Min(Math.Max(cfg.CompositeOperation.Value,
                ColliderCompat.CompositeNone), ColliderCompat.CompositeFlip);
            var row = O5Factory.Row(O5KitAdapters.Ctx, g, 50f);
            var dropdown = O5Factory.DropDown(O5KitAdapters.Ctx, row, "box_collider_composite", new O5DropdownOptions<string> { DefaultValue = ColliderCompat.CompositeToName(ColliderCompat.CompositeNone), Value = ColliderCompat.CompositeToName(current), Values = options, Display = option => $"{label}: {option}", OnChanged = selected => {
                    cfg.CompositeOperation.Value = ColliderCompat.CompositeFromName(selected, ColliderCompat.CompositeNone);
                    ApplyAndSave();
                } });
            Track(dropdown);
            LiveDropdown(dropdown, () => ColliderCompat.CompositeToName(Math.Min(Math.Max(cfg.CompositeOperation.Value,
                ColliderCompat.CompositeNone), ColliderCompat.CompositeFlip)));
        }, "box_collider_composite", dropdown: true);
    }
#endif

    private RectTransform FxVector2(Transform parent, string label, FxValue<Vector2> fx, Vector2 defaults, float min, float max, string id, string format = "F2") {
        return FxBlock(parent, label, fx, g => NumericPropertyRow(g, label, [
            ("X", defaults.x, () => fx.StaticValue.x, value => {
                var vector = fx.StaticValue;
                vector.x = Mathf.Clamp(value, min, max);
                fx.StaticValue = vector;
            }, id + "_x"),
            ("Y", defaults.y, () => fx.StaticValue.y, value => {
                var vector = fx.StaticValue;
                vector.y = Mathf.Clamp(value, min, max);
                fx.StaticValue = vector;
            }, id + "_y")
        ], format), id);
    }

    private RectTransform FxColor(Transform parent, string label, FxValue<Color> fx, Color defaults, string id) {
        return FxBlock(parent, label, fx, g => ColorSliders(g, label, defaults, () => fx.Value, value => fx.Value = value, id), id);
    }

    private RectTransform FxGradient(Transform parent, FxValue<GradientColor> fx, Color defaults, string idPrefix, string label = "Gradient") {
        return FxBlock(parent, label, fx, g => {
            Toggle(g, "Gradient", false, !fx.Value.SolidColor, value => {
                var color = fx.Value;
                color.SolidColor = !value;
                fx.Value = color;
                ApplyAndSave();
                rebuild();
            }, idPrefix);
            bool solid = fx.Value.SolidColor;
            fits.Add(() => fx.Value.SolidColor == solid);
            if (solid) {
                ColorSliders(g, "Color", defaults, () => fx.Value.TL, value => {
                    var color = fx.Value;
                    color.TL = value;
                    fx.Value = color;
                }, idPrefix + "_solid");
            } else {
                GradientColorSliders(g, () => fx.Value, value => fx.Value = value, idPrefix, defaults);
            }
        }, idPrefix);
    }

    private Action JsCodeEditor<T>(Transform parent, string label, string id, FxValue<T> fx) {
        var language = new CodeEditorLanguage {
            Highlight = JsSyntaxHighlighter.GetSpans,
            Diagnose = source => (GetFxDiagnostics(fx, source), TextEngineState.Ready),
            TagCompletion = false,
            LabelSuffix = "js expression",
            InlineFillButton = false
        };
        string shown = fx.Expression;
        fits.Add(() => (fx.Expression ?? string.Empty) == (shown ?? string.Empty));
        return CodeEditor(parent, label, id, shown, value => {
            shown = value;
            fx.Expression = value;
            apply();
        }, null, language);
    }

    private static CompileDiagnostic[] GetFxDiagnostics<T>(FxValue<T> fx, string source) {
        if (string.IsNullOrWhiteSpace(source)) {
            return [];
        }

        var targetType = typeof(T);
        if (targetType == typeof(string)) {
            return [];
        }

        string clean = FxValue.SanitizeJsExpression(source);
        string check = FxValue.WrapJsBlock(clean);
        string jsError = MainCore.V8?.GetFxCompileError(check);
        if (jsError == null && MainCore.V8 != null) {
            string runtimeError = MainCore.V8.GetFxRuntimeError(check);
            if (runtimeError == null) {
                return [];
            }

            return [MakeJsErrorDiagnostic(source, runtimeError, null)];
        }

        bool fallbackOk = targetType.IsEnum
            ? FxValue.TryConvertEnum(targetType, clean.Trim())
            : IsFxArrayForm(targetType)
                ? FxValue.TryConvertRegistered(targetType, clean)
                : FxValue.TryConvertScalar(targetType, clean);

        if (fallbackOk) {
            return [];
        }

        int? errorIndex = null;
        if (!JsSyntaxHighlighter.TryParse(check, out int parsedIndex) && parsedIndex >= 0) {
            errorIndex = Math.Max(0, parsedIndex - FxValue.JsBlockPrefixLength);
        }

        return [MakeJsErrorDiagnostic(source, jsError ?? "Invalid expression.", errorIndex)];
    }

    private static bool IsFxArrayForm(Type type) {
        return type == typeof(Vector2)
            || type == typeof(Vector3)
            || type == typeof(Vector4)
            || type == typeof(Rect)
            || type == typeof(Quaternion)
            || type == typeof(Color)
            || type == typeof(GradientColor);
    }

    private static CompileDiagnostic MakeJsErrorDiagnostic(string source, string message, int? errorIndex) {
        source ??= string.Empty;
        int index = 0;
        int length = Math.Max(1, source.Length);
        if (errorIndex.HasValue && errorIndex.Value >= 0) {
            index = Math.Min(errorIndex.Value, source.Length);
            int lineEnd = source.IndexOf('\n', index);
            if (lineEnd < 0) {
                lineEnd = source.Length;
            }

            length = Math.Max(1, lineEnd - index);
        } else {
            var match = System.Text.RegularExpressions.Regex.Match(
                message ?? string.Empty, @"[Ll]ine\s+(\d+)|\((\d+)\s*[:,]\s*\d+\)");
            if (match.Success) {
                var group = match.Groups[1].Success ? match.Groups[1] : match.Groups[2];
                if (int.TryParse(group.Value, out int lineOneBased)) {
                    int line = Math.Max(0, lineOneBased - 1);
                    index = 0;
                    for (int i = 0; i < line && index < source.Length; i++) {
                        int newline = source.IndexOf('\n', index);
                        index = newline < 0 ? source.Length : newline + 1;
                    }

                    int lineEnd = source.IndexOf('\n', index);
                    if (lineEnd < 0) {
                        lineEnd = source.Length;
                    }

                    index = Math.Min(index, source.Length);
                    length = Math.Max(1, lineEnd - index);
                }
            }
        }

        return new CompileDiagnostic(
            DiagnosticId.JsError,
            CompileSeverity.Error,
            new DiagnosticContext(null, index, length),
            [message]);
    }

    private void FxSwitch<T>(Transform parent, string label, FxValue<T> fx, string id) {
        FxBlock(parent, label, fx, group => Label(group, InspectorLabel(label)), id);
    }

    private Action FxNumericRow(
        Transform parent,
        string label,
        FxValue<Vector2> fx,
        (string Label, float Default, Func<float> Get, Action<float> Set, string Id)[] fields,
        string format,
        string id,
        Func<bool> driven = null
    ) {
        Action refresh = () => { };
        FxBlock(parent, label, fx, group => refresh = NumericPropertyRow(group, label, fields, format, driven), id);
        return refresh;
    }

    private Action FxNumericRow3(
        Transform parent,
        string label,
        FxValue<Vector3> fx,
        (string Label, float Default, Func<float> Get, Action<float> Set, string Id)[] fields,
        string format,
        string id,
        Func<bool> driven = null
    ) {
        Action refresh = () => { };
        FxBlock(parent, label, fx, group => refresh = NumericPropertyRow(group, label, fields, format, driven), id);
        return refresh;
    }

    private void FxFloatRow(Transform parent, string label, FxValue<float> fx, float defaultValue, string fieldLabel, string id, string format, Func<float> shown = null, Func<bool> driven = null) {
        FxBlock(parent, label, fx, group => {
            NumericPropertyRow(group, label, [
                (fieldLabel, defaultValue, shown ?? (() => fx.Value), value => fx.Value = value, id)
            ], format, driven);
        }, id);
    }

    private void Vector2Sliders(Transform parent, string label, Vector2 defaults, float min, float max, Func<Vector2> get, Action<Vector2> set, string id, string format = "F2") {
        Slider(parent, $"{label} X", defaults.x, min, max, get().x, value => set(new Vector2((float)value, get().y)), id + "_x", format, true, false, null, () => get().x);
        Slider(parent, $"{label} Y", defaults.y, min, max, get().y, value => set(new Vector2(get().x, (float)value)), id + "_y", format, true, false, null, () => get().y);
    }

    private Action NumericPropertyRow(
        Transform parent,
        string label,
        (string Label, float Default, Func<float> Get, Action<float> Set, string Id)[] fields,
        string format,
        Func<bool> driven = null
    ) {
        RectTransform row = CompactRow(parent, 44f, 6f);
        FixedLabel(row, InspectorLabel(label), 66f);
        var numericFields = new List<(O5Slider Field, Func<float> Get)>();
        foreach (var field in fields) {
            numericFields.Add(NumericField(row, field.Label, field.Default, field.Get, field.Set, field.Id, format));
        }
        if (driven != null) {
            LiveLock([.. numericFields.Select(f => (O5Object)f.Field)], driven);
        }

        void RefreshValues() {
            foreach (var field in numericFields) {
                SetDisplayedValue(field.Field, field.Get());
            }
        }

        RefreshValues();
        return RefreshValues;
    }

    private (O5Slider Field, Func<float> Get) NumericField(
        Transform parent,
        string label,
        float defaultValue,
        Func<float> get,
        Action<float> set,
        string id,
        string format
    ) {
        label = InspectorLabel(label);
        int decimals = 0;
        if (format.Length > 1 && (format[0] == 'F' || format[0] == 'f')) {
            int.TryParse(format[1..], out decimals);
        }
        var field = O5Factory.Slider(O5KitAdapters.Ctx, parent, id, new O5SliderOptions { DefaultValue = defaultValue, Min = -1d, Max = 1d, Value = get(), Format = format, Label = label, ClampDrag = false, ClampInput = false, OnChanged = value => {
                set((float)value);
                apply();
            }, OnComplete = _ => save(), ShowFill = false, DragStep = Math.Pow(10d, -decimals), BlockHoverWhileDragging = true });
        var element = field.Rect.gameObject.GetComponent<LayoutElement>();
        element.preferredHeight = element.minHeight = 44f;
        element.minWidth = 100f;
        element.flexibleWidth = 1f;
        Track(field);
        LiveSlider(field, () => get());
        return (field, get);
    }

    private static RectTransform CompactRow(Transform parent, float height, float spacing) {
        RectTransform row = O5Factory.Row(O5KitAdapters.Ctx, parent, height);
        var layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = spacing;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;
        return row;
    }

    private static RectTransform VerticalGroup(Transform parent, float spacing) {
        GameObject groupObject = new("VerticalGroup");
        groupObject.transform.SetParent(parent, false);
        RectTransform rect = groupObject.AddComponent<RectTransform>();
        var element = groupObject.AddComponent<LayoutElement>();
        element.minWidth = 220f;
        element.flexibleWidth = 1f;
        var layout = groupObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = spacing;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        return rect;
    }

    private static TextMeshProUGUI FixedLabel(Transform parent, string text, float width) {
        TextMeshProUGUI label = O5Factory.ControlText(O5KitAdapters.Ctx, parent, 24f, true);
        label.text = text;
        label.fontSize = 14f;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        var element = label.gameObject.AddComponent<LayoutElement>();
        element.minWidth = width;
        element.preferredWidth = width;
        element.flexibleWidth = 0f;
        return label;
    }

    private Action BuildRectPositionFields(Transform parent, OvObject obj) {
        RectTransformSettings cfg = obj.Config.RectTransformConfig;
        bool Alive() => obj != null && obj.GameObject != null && obj.RectTransform != null;
        bool StretchX() => !Mathf.Approximately(cfg.AnchorMin.Value.x, cfg.AnchorMax.Value.x);
        bool StretchY() => !Mathf.Approximately(cfg.AnchorMin.Value.y, cfg.AnchorMax.Value.y);
        bool DrivenX() => obj.Config.ContentSizeFitterConfig?.ComponentEnabled.Value == true
            && obj.Config.ContentSizeFitterConfig.HorizontalFit.Value != ContentSizeFitter.FitMode.Unconstrained;
        bool DrivenY() => obj.Config.ContentSizeFitterConfig?.ComponentEnabled.Value == true
            && obj.Config.ContentSizeFitterConfig.VerticalFit.Value != ContentSizeFitter.FitMode.Unconstrained;
        // MovingMan moves / resizes the RectTransform itself, like the fitter resizes it.
        // Shown as the RectTransform is (any outside change appears); locked while a known driver
        // (MovingMan, the fitter, a parent layout group) owns the axis.
        bool MovedX() => MovingManDrives(obj, MovingManTarget.PositionX) || ParentLayoutPlaces(obj);
        bool MovedY() => MovingManDrives(obj, MovingManTarget.PositionY) || ParentLayoutPlaces(obj);
        bool SizedX() => DrivenX() || MovingManDrives(obj, MovingManTarget.SizeDeltaX) || ParentLayoutSizes(obj, 0);
        bool SizedY() => DrivenY() || MovingManDrives(obj, MovingManTarget.SizeDeltaY) || ParentLayoutSizes(obj, 1);
        float PositionX() => Alive() ? obj.RectTransform.anchoredPosition.x : cfg.AnchoredPosition.Value.x;
        float PositionY() => Alive() ? obj.RectTransform.anchoredPosition.y : cfg.AnchoredPosition.Value.y;
        float SizeX() => Alive() ? obj.RectTransform.sizeDelta.x : cfg.SizeDelta.Value.x;
        float SizeY() => Alive() ? obj.RectTransform.sizeDelta.y : cfg.SizeDelta.Value.y;
        float Left() => Alive() ? obj.RectTransform.offsetMin.x : cfg.GetOffsetMin(0);
        float Right() => Alive() ? -obj.RectTransform.offsetMax.x : -cfg.GetOffsetMax(0);
        float Top() => Alive() ? -obj.RectTransform.offsetMax.y : -cfg.GetOffsetMax(1);
        float Bottom() => Alive() ? obj.RectTransform.offsetMin.y : cfg.GetOffsetMin(1);

        RectTransform fields = VerticalGroup(parent, 8f);
        var firstRow = CompactRow(fields, 44f, 6f);
        var secondRow = CompactRow(fields, 44f, 6f);
        var (Field, Get) = NumericField(firstRow, "", 0f, () => StretchX() ? Left() : PositionX(), value => {
            if (StretchX()) {
                cfg.SetOffsetMin(0, value);
            } else {
                var v = cfg.AnchoredPosition.Value;
                v.x = value;
                cfg.AnchoredPosition.Value = v;
            }
        }, "transform_rect_x1", "F1");
        var firstY = NumericField(firstRow, "", 0f, () => StretchY() ? Top() : PositionY(), value => {
            if (StretchY()) {
                cfg.SetOffsetMax(1, -value);
            } else {
                var v = cfg.AnchoredPosition.Value;
                v.y = value;
                cfg.AnchoredPosition.Value = v;
            }
        }, "transform_rect_y1", "F1");
        var secondX = NumericField(secondRow, "", 200f, () => StretchX() ? Right() : SizeX(), value => {
            if (StretchX()) {
                cfg.SetOffsetMax(0, -value);
            } else {
                var v = cfg.SizeDelta.Value;
                v.x = value;
                cfg.SizeDelta.Value = v;
            }
        }, "transform_rect_x2", "F1");
        var secondY = NumericField(secondRow, "", 200f, () => StretchY() ? Bottom() : SizeY(), value => {
            if (StretchY()) {
                cfg.SetOffsetMin(1, value);
            } else {
                var v = cfg.SizeDelta.Value;
                v.y = value;
                cfg.SizeDelta.Value = v;
            }
        }, "transform_rect_y2", "F1");

        void RefreshValues() {
            if (!Alive()) {
                return;
            }

            Field.Label.text = InspectorLabel(StretchX() ? "Left" : "Pos X");
            SetDisplayedValue(Field, Get());
            secondX.Field.Label.text = InspectorLabel(StretchX() ? "Right" : "Width");
            SetDisplayedValue(secondX.Field, secondX.Get());
            firstY.Field.Label.text = InspectorLabel(StretchY() ? "Top" : "Pos Y");
            SetDisplayedValue(firstY.Field, firstY.Get());
            secondY.Field.Label.text = InspectorLabel(StretchY() ? "Bottom" : "Height");
            SetDisplayedValue(secondY.Field, secondY.Get());
        }

        bool drivenX = DrivenX();
        bool drivenY = DrivenY();
        bool posFx = cfg.AnchoredPosition.UseFx;
        bool sizeFx = cfg.SizeDelta.UseFx;
        // Which fields something else is setting right now (re-checked live: MovingMan can be
        // switched on, retargeted or the anchors stretched while the panel is open).
        (bool, bool, bool, bool) Locks() => (
            (StretchX() ? SizedX() || MovedX() : MovedX()) || posFx || (StretchX() && sizeFx),
            (StretchX() ? SizedX() || MovedX() : SizedX()) || sizeFx || (StretchX() && posFx),
            (StretchY() ? SizedY() || MovedY() : MovedY()) || posFx || (StretchY() && sizeFx),
            (StretchY() ? SizedY() || MovedY() : SizedY()) || sizeFx || (StretchY() && posFx));
        void ApplyLocks((bool, bool, bool, bool) locks) {
            Field.SetBlocked(locks.Item1, true);
            secondX.Field.SetBlocked(locks.Item2, true);
            firstY.Field.SetBlocked(locks.Item3, true);
            secondY.Field.SetBlocked(locks.Item4, true);
        }
        ApplyLocks(Locks());
        Live(Locks, ApplyLocks);
        RefreshValues();

        bool alive = Alive();
        fits.Add(() => Alive() == alive);
        if (alive) {
            controls.Add(new O5Watcher(O5KitAdapters.Ctx, "rect_transform_driven", fields, RefreshValues));
        }
        return RefreshValues;
    }

    private Action BuildRectPositionFields(Transform parent, RectTransformSettings cfg) {
        bool StretchX() => !Mathf.Approximately(cfg.AnchorMin.Value.x, cfg.AnchorMax.Value.x);
        bool StretchY() => !Mathf.Approximately(cfg.AnchorMin.Value.y, cfg.AnchorMax.Value.y);
        float PositionX() => cfg.AnchoredPosition.Value.x;
        float PositionY() => cfg.AnchoredPosition.Value.y;
        float SizeX() => cfg.SizeDelta.Value.x;
        float SizeY() => cfg.SizeDelta.Value.y;
        float Left() => cfg.GetOffsetMin(0);
        float Right() => -cfg.GetOffsetMax(0);
        float Top() => -cfg.GetOffsetMax(1);
        float Bottom() => cfg.GetOffsetMin(1);

        RectTransform fields = VerticalGroup(parent, 8f);
        var firstRow = CompactRow(fields, 44f, 6f);
        var secondRow = CompactRow(fields, 44f, 6f);
        var (Field, Get) = NumericField(firstRow, "", 0f, () => StretchX() ? Left() : PositionX(), value => {
            if (StretchX()) {
                cfg.SetOffsetMin(0, value);
            } else {
                var v = cfg.AnchoredPosition.Value;
                v.x = value;
                cfg.AnchoredPosition.Value = v;
            }
        }, "transform_rect_x1", "F1");
        var firstY = NumericField(firstRow, "", 0f, () => StretchY() ? Top() : PositionY(), value => {
            if (StretchY()) {
                cfg.SetOffsetMax(1, -value);
            } else {
                var v = cfg.AnchoredPosition.Value;
                v.y = value;
                cfg.AnchoredPosition.Value = v;
            }
        }, "transform_rect_y1", "F1");
        var secondX = NumericField(secondRow, "", 200f, () => StretchX() ? Right() : SizeX(), value => {
            if (StretchX()) {
                cfg.SetOffsetMax(0, -value);
            } else {
                var v = cfg.SizeDelta.Value;
                v.x = value;
                cfg.SizeDelta.Value = v;
            }
        }, "transform_rect_x2", "F1");
        var secondY = NumericField(secondRow, "", 200f, () => StretchY() ? Bottom() : SizeY(), value => {
            if (StretchY()) {
                cfg.SetOffsetMin(1, value);
            } else {
                var v = cfg.SizeDelta.Value;
                v.y = value;
                cfg.SizeDelta.Value = v;
            }
        }, "transform_rect_y2", "F1");

        void RefreshValues() {
            Field.Label.text = InspectorLabel(StretchX() ? "Left" : "Pos X");
            SetDisplayedValue(Field, Get());
            secondX.Field.Label.text = InspectorLabel(StretchX() ? "Right" : "Width");
            SetDisplayedValue(secondX.Field, secondX.Get());
            firstY.Field.Label.text = InspectorLabel(StretchY() ? "Top" : "Pos Y");
            SetDisplayedValue(firstY.Field, firstY.Get());
            secondY.Field.Label.text = InspectorLabel(StretchY() ? "Bottom" : "Height");
            SetDisplayedValue(secondY.Field, secondY.Get());
        }

        bool posFx = cfg.AnchoredPosition.UseFx;
        bool sizeFx = cfg.SizeDelta.UseFx;
        Field.SetBlocked(posFx || (StretchX() && sizeFx), true);
        secondX.Field.SetBlocked(sizeFx || (StretchX() && posFx), true);
        firstY.Field.SetBlocked(posFx || (StretchY() && sizeFx), true);
        secondY.Field.SetBlocked(sizeFx || (StretchY() && posFx), true);
        // The labels and locks follow the stretch.
        var stretch = (StretchX(), StretchY());
        fits.Add(() => stretch == (StretchX(), StretchY()));
        RefreshValues();
        if (posFx || sizeFx) {
            controls.Add(new O5Watcher(O5KitAdapters.Ctx, "rect_transform_driven", fields, RefreshValues));
        }
        return RefreshValues;
    }

    private static void SetDisplayedValue(O5Slider field, double value) {
        if ((float)field.Value != (float)value) {
            field.Set(value, false);
        }
    }

    private Action AnchorPresetControl(Transform parent, OvObject obj, Action positionFieldsChanged) {
        RectTransformSettings cfg = obj.Config.RectTransformConfig;
        RectTransform buttonRow = O5Factory.Row(O5KitAdapters.Ctx, parent, 66f);
        var buttonLayout = buttonRow.GetComponent<LayoutElement>();
        buttonLayout.minWidth = 66f;
        buttonLayout.preferredWidth = 66f;
        buttonLayout.flexibleWidth = 0f;
        buttonLayout.minHeight = 66f;
        buttonLayout.preferredHeight = 66f;
        buttonLayout.flexibleHeight = 0f;
        var summary = O5Factory.Button(O5KitAdapters.Ctx, buttonRow, "transform_anchor_presets", new O5ButtonOptions { Text = string.Empty });
        summary.Label.gameObject.SetActive(false);
        summary.Rect.anchorMin = new Vector2(0f, 0.5f);
        summary.Rect.anchorMax = new Vector2(0f, 0.5f);
        summary.Rect.pivot = new Vector2(0f, 0.5f);
        summary.Rect.anchoredPosition = Vector2.zero;
        summary.Rect.sizeDelta = new Vector2(66f, 66f);
        controls.Add(summary);

        GameObject summaryGraphic = AddAnchorGraphic(summary.Rect, ModeForAxis(cfg, 0), ModeForAxis(cfg, 1), false, false, 42f);
        TextMeshProUGUI horizontalLabel = AddAnchorHeader(summary.Rect, true, ModeAbbrev(ModeForAxis(cfg, 0), false));
        TextMeshProUGUI verticalLabel = AddAnchorHeader(summary.Rect, false, ModeAbbrev(ModeForAxis(cfg, 1), true));
        summary.Rect.AddToolTip(O5KitAdapters.Ctx, () => AnchorCellName(ModeForAxis(cfg, 0), ModeForAxis(cfg, 1)));
        summary.ValueProbe = () => $"{ModeForAxis(cfg, 0)}|{ModeForAxis(cfg, 1)}";

        RectTransform popup = CreateAnchorPopup(UICore.Canvas.transform);
        RectTransform blocker = CreatePopupBlocker(UICore.Canvas.transform);
        CanvasGroup popupCanvas = popup.gameObject.AddComponent<CanvasGroup>();
        blocker.gameObject.SetActive(false);
        ITweenHandle popupTween = null;
        summary.OnDisposed += () => {
            popupTween?.Kill();
            if (popup != null) {
                UnityEngine.Object.Destroy(popup.gameObject);
            }

            if (blocker != null) {
                UnityEngine.Object.Destroy(blocker.gameObject);
            }
        };
        popup.gameObject.SetActive(false);
        bool open = false;
        float lastClickTime = -1f;

        void ClosePopup() {
            if (!open) {
                return;
            }

            open = false;
            popupTween?.Kill();
            popupCanvas.interactable = false;
            popupCanvas.blocksRaycasts = false;
            popupTween = PlayPopupAnimation(popup, popupCanvas, false).OnComplete(() => {
                if (open) {
                    return;
                }

                popup.gameObject.SetActive(false);
                blocker.gameObject.SetActive(false);
            });
        }

        void OpenPopup() {
            open = true;
            popupTween?.Kill();
            popup.gameObject.SetActive(true);
            popup.localScale = new Vector3(0.96f, 0.96f, 1f);
            popupCanvas.alpha = 0f;
            popupCanvas.interactable = true;
            popupCanvas.blocksRaycasts = true;
            blocker.gameObject.SetActive(true);
            blocker.SetSiblingIndex(blocker.parent.childCount - 1);
            popup.SetSiblingIndex(popup.parent.childCount - 1);
            popupTween = PlayPopupAnimation(popup, popupCanvas, true);
        }

        void RefreshPopupPosition() {
            if (!open) {
                return;
            }

            RectTransform canvasRect = UICore.Canvas.GetComponent<RectTransform>();
            Vector3 corner = summary.Rect.TransformPoint(new Vector3(summary.Rect.rect.xMin, summary.Rect.rect.yMin, 0f));
            Vector2 position = canvasRect.InverseTransformPoint(corner);
            float minX = canvasRect.rect.xMin + 8f;
            float maxX = canvasRect.rect.xMax - popup.rect.width - 8f;
            float minY = canvasRect.rect.yMin + popup.rect.height + 8f;
            float maxY = canvasRect.rect.yMax - 8f;
            position.x = maxX >= minX ? Mathf.Clamp(position.x, minX, maxX) : minX;
            position.y = maxY >= minY ? Mathf.Clamp(position.y, minY, maxY) : maxY;
            popup.anchoredPosition = position;
        }

        controls.Add(new O5Watcher(O5KitAdapters.Ctx, "transform_anchor_popup", summary.Rect, RefreshPopupPosition));

        var gameObjectOvent = blocker.gameObject.AddComponent<OventHandler>();
        gameObjectOvent.OnClick += button => {
            if (button == UnityEngine.EventSystems.PointerEventData.InputButton.Left) {
                ClosePopup();
            }
        };

        var selections = new List<(AnchorMode H, AnchorMode V, Image Image)>();
        var presetGraphics = new List<(RectTransform Parent, AnchorMode H, AnchorMode V, bool Header, GameObject Graphic)>();
        Transform table = popup.Find("Table");
        TextMeshProUGUI modifierHelp = popup.Find("ModifierHelp").GetComponent<TextMeshProUGUI>();
        AnchorMode[] horizontalModes = [AnchorMode.Custom, AnchorMode.Min, AnchorMode.Middle, AnchorMode.Max, AnchorMode.Stretch];
        AnchorMode[] verticalModes = [AnchorMode.Custom, AnchorMode.Max, AnchorMode.Middle, AnchorMode.Min, AnchorMode.Stretch];
        bool lastShift = false;
        bool lastAlt = false;

        var shownModes = (H: ModeForAxis(cfg, 0), V: ModeForAxis(cfg, 1));
        void RefreshSummary() {
            shownModes = (ModeForAxis(cfg, 0), ModeForAxis(cfg, 1));
            UnityEngine.Object.Destroy(summaryGraphic);
            summaryGraphic = AddAnchorGraphic(summary.Rect, ModeForAxis(cfg, 0), ModeForAxis(cfg, 1), false, false, 42f);
            horizontalLabel.text = ModeAbbrev(ModeForAxis(cfg, 0), false);
            verticalLabel.text = ModeAbbrev(ModeForAxis(cfg, 1), true);
            foreach (var cell in selections) {
                bool selected = (cell.H == AnchorMode.Custom || cell.H == ModeForAxis(cfg, 0))
                    && (cell.V == AnchorMode.Custom || cell.V == ModeForAxis(cfg, 1));
                Color color = Color.white;
                color.a = selected ? (cell.H == AnchorMode.Custom || cell.V == AnchorMode.Custom ? 0.55f : 1f) : 0f;
                cell.Image.color = color;
            }
        }

        void RefreshModifierGraphics(bool force = false) {
            bool shift = O5Input.GetKey(KeyCode.LeftShift) || O5Input.GetKey(KeyCode.RightShift);
            bool alt = O5Input.GetKey(KeyCode.LeftAlt) || O5Input.GetKey(KeyCode.RightAlt);
            if (!force && shift == lastShift && alt == lastAlt) {
                return;
            }

            lastShift = shift;
            lastAlt = alt;

            for (int i = 0; i < presetGraphics.Count; i++) {
                var item = presetGraphics[i];
                UnityEngine.Object.Destroy(item.Graphic);
                GameObject graphic = AddAnchorGraphic(item.Parent, item.H, item.V, shift, alt, item.Header ? 34f : 40f);
                PositionAnchorGraphic(graphic, item.H, item.V);
                presetGraphics[i] = (item.Parent, item.H, item.V, item.Header, graphic);
            }

            modifierHelp.text = AnchorModifierHelp(shift, alt);
        }

        for (int y = 0; y < verticalModes.Length; y++) {
            for (int x = 0; x < horizontalModes.Length; x++) {
                AnchorMode horizontal = horizontalModes[x];
                AnchorMode vertical = verticalModes[y];
                if (x == 0 && y == 0) {
                    CreateAnchorTableBlank(table);
                    continue;
                }

                var cell = O5Factory.Button(O5KitAdapters.Ctx, table, $"transform_anchor_{x}_{y}", new O5ButtonOptions { Text = string.Empty });
                cell.Label.gameObject.SetActive(false);
                Track(cell);
                bool header = x == 0 || y == 0;
                cell.NormalColor = header
                    ? UIColors.AnchorCellHeader
                    : UIColors.AnchorCell;
                cell.Background.color = cell.NormalColor;
                Image selection = AddSelection(cell.Rect);
                selections.Add((horizontal, vertical, selection));
                GameObject graphic = AddAnchorGraphic(cell.Rect, horizontal, vertical, false, false, header ? 34f : 40f);
                PositionAnchorGraphic(graphic, horizontal, vertical);
                presetGraphics.Add((cell.Rect, horizontal, vertical, header, graphic));
                if (header) {
                    AddTableHeader(cell.Rect, x == 0, x == 0 ? ModeAbbrev(vertical, true) : ModeAbbrev(horizontal, false));
                }

                cell.Rect.AddToolTip(O5KitAdapters.Ctx, AnchorCellName(horizontal, vertical));
                cell.OnClick = () => {
                    if (obj == null || obj.GameObject == null || obj.RectTransform == null) {
                        return;
                    }

                    bool setPivot = O5Input.GetKey(KeyCode.LeftShift) || O5Input.GetKey(KeyCode.RightShift);
                    bool setPosition = O5Input.GetKey(KeyCode.LeftAlt) || O5Input.GetKey(KeyCode.RightAlt);
                    ApplyAnchorModes(obj, horizontal, vertical, setPivot, setPosition);
                    apply();
                    Canvas.ForceUpdateCanvases();
                    LayoutRebuilder.ForceRebuildLayoutImmediate(obj.RectTransform);
                    positionFieldsChanged();
                    save();
                    RefreshSummary();

                    float now = Time.unscaledTime;
                    if (now - lastClickTime < 0.35f) {
                        ClosePopup();
                    }
                    lastClickTime = now;
                };
            }
        }

        summary.OnClick = () => {
            if (open) {
                ClosePopup();
            } else {
                OpenPopup();
                RefreshPopupPosition();
            }
            RefreshSummary();
            if (open) {
                RefreshModifierGraphics(true);
            }
        };
        summary.Rect.GetComponent<OventHandler>().OnDisabled += ClosePopup;
        popup.gameObject.GetComponent<OventHandler>().OnDisabled = () => {
            if (open) {
                ClosePopup();
            }
        };
        popup.gameObject.GetComponent<OventHandler>().OnHoverUpdate = () => RefreshModifierGraphics();
        RefreshSummary();
        // Anchors changed elsewhere (not through this popup): redraw and light the change bar.
        liveSyncs.Add(() => {
            if (summary.IsDisposed || shownModes == (ModeForAxis(cfg, 0), ModeForAxis(cfg, 1))) {
                return;
            }
            RefreshSummary();
            summary.FlashExternalChange();
        });
        EnsureLiveWatcher();
        return RefreshSummary;
    }

    private Action AnchorPresetControl(Transform parent, RectTransformSettings cfg, RectTransform targetTransform, Action positionFieldsChanged) {
        RectTransform buttonRow = O5Factory.Row(O5KitAdapters.Ctx, parent, 66f);
        var buttonLayout = buttonRow.GetComponent<LayoutElement>();
        buttonLayout.minWidth = 66f;
        buttonLayout.preferredWidth = 66f;
        buttonLayout.flexibleWidth = 0f;
        buttonLayout.minHeight = 66f;
        buttonLayout.preferredHeight = 66f;
        buttonLayout.flexibleHeight = 0f;
        var summary = O5Factory.Button(O5KitAdapters.Ctx, buttonRow, "transform_anchor_presets", new O5ButtonOptions { Text = string.Empty });
        summary.Label.gameObject.SetActive(false);
        summary.Rect.anchorMin = new Vector2(0f, 0.5f);
        summary.Rect.anchorMax = new Vector2(0f, 0.5f);
        summary.Rect.pivot = new Vector2(0f, 0.5f);
        summary.Rect.anchoredPosition = Vector2.zero;
        summary.Rect.sizeDelta = new Vector2(66f, 66f);
        controls.Add(summary);

        GameObject summaryGraphic = AddAnchorGraphic(summary.Rect, ModeForAxis(cfg, 0), ModeForAxis(cfg, 1), false, false, 42f);
        TextMeshProUGUI horizontalLabel = AddAnchorHeader(summary.Rect, true, ModeAbbrev(ModeForAxis(cfg, 0), false));
        TextMeshProUGUI verticalLabel = AddAnchorHeader(summary.Rect, false, ModeAbbrev(ModeForAxis(cfg, 1), true));
        summary.Rect.AddToolTip(O5KitAdapters.Ctx, () => AnchorCellName(ModeForAxis(cfg, 0), ModeForAxis(cfg, 1)));
        summary.ValueProbe = () => $"{ModeForAxis(cfg, 0)}|{ModeForAxis(cfg, 1)}";

        RectTransform popup = CreateAnchorPopup(UICore.Canvas.transform);
        RectTransform blocker = CreatePopupBlocker(UICore.Canvas.transform);
        CanvasGroup popupCanvas = popup.gameObject.AddComponent<CanvasGroup>();
        blocker.gameObject.SetActive(false);
        ITweenHandle popupTween = null;
        summary.OnDisposed += () => {
            popupTween?.Kill();
            if (popup != null) {
                UnityEngine.Object.Destroy(popup.gameObject);
            }

            if (blocker != null) {
                UnityEngine.Object.Destroy(blocker.gameObject);
            }
        };
        popup.gameObject.SetActive(false);
        bool open = false;
        float lastClickTime = -1f;

        void ClosePopup() {
            if (!open) {
                return;
            }

            open = false;
            popupTween?.Kill();
            popupCanvas.interactable = false;
            popupCanvas.blocksRaycasts = false;
            popupTween = PlayPopupAnimation(popup, popupCanvas, false).OnComplete(() => {
                if (open) {
                    return;
                }

                popup.gameObject.SetActive(false);
                blocker.gameObject.SetActive(false);
            });
        }

        void OpenPopup() {
            open = true;
            popupTween?.Kill();
            popup.gameObject.SetActive(true);
            popup.localScale = new Vector3(0.96f, 0.96f, 1f);
            popupCanvas.alpha = 0f;
            popupCanvas.interactable = true;
            popupCanvas.blocksRaycasts = true;
            blocker.gameObject.SetActive(true);
            blocker.SetSiblingIndex(blocker.parent.childCount - 1);
            popup.SetSiblingIndex(popup.parent.childCount - 1);
            popupTween = PlayPopupAnimation(popup, popupCanvas, true);
        }

        void RefreshPopupPosition() {
            if (!open) {
                return;
            }

            RectTransform canvasRect = UICore.Canvas.GetComponent<RectTransform>();
            Vector3 corner = summary.Rect.TransformPoint(new Vector3(summary.Rect.rect.xMin, summary.Rect.rect.yMin, 0f));
            Vector2 position = canvasRect.InverseTransformPoint(corner);
            float minX = canvasRect.rect.xMin + 8f;
            float maxX = canvasRect.rect.xMax - popup.rect.width - 8f;
            float minY = canvasRect.rect.yMin + popup.rect.height + 8f;
            float maxY = canvasRect.rect.yMax - 8f;
            position.x = maxX >= minX ? Mathf.Clamp(position.x, minX, maxX) : minX;
            position.y = maxY >= minY ? Mathf.Clamp(position.y, minY, maxY) : maxY;
            popup.anchoredPosition = position;
        }

        controls.Add(new O5Watcher(O5KitAdapters.Ctx, "transform_anchor_popup", summary.Rect, RefreshPopupPosition));

        var gameObjectOvent = blocker.gameObject.AddComponent<OventHandler>();
        gameObjectOvent.OnClick += button => {
            if (button == UnityEngine.EventSystems.PointerEventData.InputButton.Left) {
                ClosePopup();
            }
        };

        var selections = new List<(AnchorMode H, AnchorMode V, Image Image)>();
        var presetGraphics = new List<(RectTransform Parent, AnchorMode H, AnchorMode V, bool Header, GameObject Graphic)>();
        Transform table = popup.Find("Table");
        TextMeshProUGUI modifierHelp = popup.Find("ModifierHelp").GetComponent<TextMeshProUGUI>();
        AnchorMode[] horizontalModes = [AnchorMode.Custom, AnchorMode.Min, AnchorMode.Middle, AnchorMode.Max, AnchorMode.Stretch];
        AnchorMode[] verticalModes = [AnchorMode.Custom, AnchorMode.Max, AnchorMode.Middle, AnchorMode.Min, AnchorMode.Stretch];
        bool lastShift = false;
        bool lastAlt = false;

        var shownModes = (H: ModeForAxis(cfg, 0), V: ModeForAxis(cfg, 1));
        void RefreshSummary() {
            shownModes = (ModeForAxis(cfg, 0), ModeForAxis(cfg, 1));
            UnityEngine.Object.Destroy(summaryGraphic);
            summaryGraphic = AddAnchorGraphic(summary.Rect, ModeForAxis(cfg, 0), ModeForAxis(cfg, 1), false, false, 42f);
            horizontalLabel.text = ModeAbbrev(ModeForAxis(cfg, 0), false);
            verticalLabel.text = ModeAbbrev(ModeForAxis(cfg, 1), true);
            foreach (var cell in selections) {
                bool selected = (cell.H == AnchorMode.Custom || cell.H == ModeForAxis(cfg, 0))
                    && (cell.V == AnchorMode.Custom || cell.V == ModeForAxis(cfg, 1));
                Color color = Color.white;
                color.a = selected ? (cell.H == AnchorMode.Custom || cell.V == AnchorMode.Custom ? 0.55f : 1f) : 0f;
                cell.Image.color = color;
            }
        }

        void RefreshModifierGraphics(bool force = false) {
            bool shift = O5Input.GetKey(KeyCode.LeftShift) || O5Input.GetKey(KeyCode.RightShift);
            bool alt = O5Input.GetKey(KeyCode.LeftAlt) || O5Input.GetKey(KeyCode.RightAlt);
            if (!force && shift == lastShift && alt == lastAlt) {
                return;
            }

            lastShift = shift;
            lastAlt = alt;

            for (int i = 0; i < presetGraphics.Count; i++) {
                var item = presetGraphics[i];
                UnityEngine.Object.Destroy(item.Graphic);
                GameObject graphic = AddAnchorGraphic(item.Parent, item.H, item.V, shift, alt, item.Header ? 34f : 40f);
                PositionAnchorGraphic(graphic, item.H, item.V);
                presetGraphics[i] = (item.Parent, item.H, item.V, item.Header, graphic);
            }

            modifierHelp.text = AnchorModifierHelp(shift, alt);
        }

        for (int y = 0; y < verticalModes.Length; y++) {
            for (int x = 0; x < horizontalModes.Length; x++) {
                AnchorMode horizontal = horizontalModes[x];
                AnchorMode vertical = verticalModes[y];
                if (x == 0 && y == 0) {
                    CreateAnchorTableBlank(table);
                    continue;
                }

                var cell = O5Factory.Button(O5KitAdapters.Ctx, table, $"transform_anchor_{x}_{y}", new O5ButtonOptions { Text = string.Empty });
                cell.Label.gameObject.SetActive(false);
                Track(cell);
                bool header = x == 0 || y == 0;
                cell.NormalColor = header
                    ? UIColors.AnchorCellHeader
                    : UIColors.AnchorCell;
                cell.Background.color = cell.NormalColor;
                Image selection = AddSelection(cell.Rect);
                selections.Add((horizontal, vertical, selection));
                GameObject graphic = AddAnchorGraphic(cell.Rect, horizontal, vertical, false, false, header ? 34f : 40f);
                PositionAnchorGraphic(graphic, horizontal, vertical);
                presetGraphics.Add((cell.Rect, horizontal, vertical, header, graphic));
                if (header) {
                    AddTableHeader(cell.Rect, x == 0, x == 0 ? ModeAbbrev(vertical, true) : ModeAbbrev(horizontal, false));
                }

                cell.Rect.AddToolTip(O5KitAdapters.Ctx, AnchorCellName(horizontal, vertical));
                cell.OnClick = () => {
                    bool setPivot = O5Input.GetKey(KeyCode.LeftShift) || O5Input.GetKey(KeyCode.RightShift);
                    bool setPosition = O5Input.GetKey(KeyCode.LeftAlt) || O5Input.GetKey(KeyCode.RightAlt);
                    ApplyAnchorModes(cfg, targetTransform, horizontal, vertical, setPivot, setPosition);
                    apply();
                    Canvas.ForceUpdateCanvases();
                    LayoutRebuilder.ForceRebuildLayoutImmediate(targetTransform);
                    positionFieldsChanged();
                    save();
                    RefreshSummary();

                    float now = Time.unscaledTime;
                    if (now - lastClickTime < 0.35f) {
                        ClosePopup();
                    }
                    lastClickTime = now;
                };
            }
        }

        summary.OnClick = () => {
            if (open) {
                ClosePopup();
            } else {
                OpenPopup();
                RefreshPopupPosition();
            }
            RefreshSummary();
            if (open) {
                RefreshModifierGraphics(true);
            }
        };
        summary.Rect.GetComponent<OventHandler>().OnDisabled += ClosePopup;
        popup.gameObject.GetComponent<OventHandler>().OnDisabled = () => {
            if (open) {
                ClosePopup();
            }
        };
        popup.gameObject.GetComponent<OventHandler>().OnHoverUpdate = () => RefreshModifierGraphics();
        RefreshSummary();
        // Anchors changed elsewhere (not through this popup): redraw and light the change bar.
        liveSyncs.Add(() => {
            if (summary.IsDisposed || shownModes == (ModeForAxis(cfg, 0), ModeForAxis(cfg, 1))) {
                return;
            }
            RefreshSummary();
            summary.FlashExternalChange();
        });
        EnsureLiveWatcher();
        return RefreshSummary;
    }

    private static void ApplyAnchorModes(RectTransformSettings cfg, RectTransform targetTransform, AnchorMode horizontal, AnchorMode vertical, bool setPivot, bool setPosition) {
        Vector2 parentSize = O5Kit.Behaviour.UnityUtils.AsRectTransform(targetTransform.parent)?.rect.size ?? new Vector2(1920f, 1080f);
        Vector2 visibleSize = targetTransform.rect.size;
        ApplyAnchorModeForAxis(cfg, 0, horizontal, parentSize.x, visibleSize.x, setPivot, setPosition);
        ApplyAnchorModeForAxis(cfg, 1, vertical, parentSize.y, visibleSize.y, setPivot, setPosition);
    }

    private static O5Seq PlayPopupAnimation(RectTransform popup, CanvasGroup canvas, bool opening) {
        O5Seq sequence = O5Seq.New()
            .Join(done => popup.TScale(opening ? Vector3.one : new Vector3(0.96f, 0.96f, 1f), 0.2f, O5Ease.OutBack, done))
            .Join(done => canvas.TFade(opening ? 1f : 0f, 0.16f, O5Ease.OutSine, done))
            .Play();
        return sequence;
    }

    private static RectTransform CreatePopupBlocker(Transform parent) {
        GameObject blockerObject = new("AnchorPopupBlocker");
        blockerObject.transform.SetParent(parent, false);
        RectTransform blocker = blockerObject.AddComponent<RectTransform>();
        blocker.anchorMin = Vector2.zero;
        blocker.anchorMax = Vector2.one;
        blocker.offsetMin = Vector2.zero;
        blocker.offsetMax = Vector2.zero;
        Image image = blockerObject.AddComponent<Image>();
        image.color = Color.clear;
        return blocker;
    }

    private static RectTransform CreateAnchorPopup(Transform parent) {
        GameObject popupObject = new("AnchorPresetPopup");
        popupObject.transform.SetParent(parent, false);
        RectTransform popup = popupObject.AddComponent<RectTransform>();
        popup.anchorMin = new Vector2(0.5f, 0.5f);
        popup.anchorMax = new Vector2(0.5f, 0.5f);
        popup.pivot = new Vector2(0f, 1f);
        popup.anchoredPosition = Vector2.zero;
        popup.sizeDelta = new Vector2(320f, 352f);
        popupObject.AddComponent<OventHandler>();
        Image background = popup.gameObject.AddComponent<Image>();
        background.color = O5Kit.Core.O5Palette.WithAlpha(UIColors.SurfaceOpaque, 0.98f);

        var vertical = popup.gameObject.AddComponent<VerticalLayoutGroup>();
        vertical.padding = new RectOffset { left = 10, right = 10, top = 8, bottom = 8 };
        vertical.spacing = 3f;
        vertical.childControlWidth = true;
        vertical.childControlHeight = true;
        vertical.childForceExpandWidth = true;
        vertical.childForceExpandHeight = false;

        TextMeshProUGUI title = O5Factory.ControlText(O5KitAdapters.Ctx, popup, 24f, true);
        title.text = InspectorText("INSPECTOR_ANCHOR_PRESETS", "Anchor Presets");
        title.font = O5KitAdapters.Ctx.Fonts.Medium;
        title.fontSize = 18f;
        title.gameObject.AddComponent<LayoutElement>().preferredHeight = 23f;

        TextMeshProUGUI help = O5Factory.ControlText(O5KitAdapters.Ctx, popup, 24f, true);
        help.name = "ModifierHelp";
        help.text = AnchorModifierHelp(false, false);
        help.fontSize = 12f;
        help.color = new Color(1f, 1f, 1f, 0.55f);
        help.gameObject.AddComponent<LayoutElement>().preferredHeight = 20f;

        GameObject separator = new("Separator");
        separator.transform.SetParent(popup, false);
        separator.AddComponent<RectTransform>();
        separator.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.18f);
        separator.AddComponent<LayoutElement>().preferredHeight = 1f;

        GameObject table = new("Table");
        table.transform.SetParent(popup, false);
        table.AddComponent<RectTransform>();
        var grid = table.AddComponent<GridLayoutGroup>();
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = 5;
        grid.cellSize = new Vector2(50f, 50f);
        grid.spacing = new Vector2(5f, 5f);
        grid.childAlignment = TextAnchor.UpperCenter;
        table.AddComponent<LayoutElement>().preferredHeight = 270f;

        return popup;
    }

    private static void CreateAnchorTableBlank(Transform parent) {
        GameObject blank = new("CurrentModeCorner");
        blank.transform.SetParent(parent, false);
        blank.AddComponent<RectTransform>();
        blank.AddComponent<LayoutElement>();
    }

    private static Image AddSelection(RectTransform parent) {
        GameObject selectionObject = new("Selection");
        selectionObject.transform.SetParent(parent, false);
        RectTransform rect = selectionObject.AddComponent<RectTransform>();
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(2f, 2f);
        rect.offsetMax = new Vector2(-2f, -2f);
        Image image = selectionObject.AddComponent<Image>();
        image.sprite = MainCore.Spr.Get(UISliceSprite.CircleOutline128O32P1024);
        image.type = Image.Type.Sliced;
        image.raycastTarget = false;
        return image;
    }

    private static void PositionAnchorGraphic(GameObject graphic, AnchorMode horizontal, AnchorMode vertical) {
        RectTransform rect = graphic.GetComponent<RectTransform>();
        rect.anchoredPosition = new Vector2(
            horizontal == AnchorMode.Custom ? 7f : 0f,
            vertical == AnchorMode.Custom ? -6f : 0f
        );
    }

    private static GameObject AddAnchorGraphic(RectTransform parent, AnchorMode horizontal, AnchorMode vertical, bool showPivot, bool alignPosition, float size) {
        GameObject root = new("AnchorGraphic");
        root.transform.SetParent(parent, false);
        RectTransform frame = root.AddComponent<RectTransform>();
        frame.anchorMin = new Vector2(0.5f, 0.5f);
        frame.anchorMax = new Vector2(0.5f, 0.5f);
        frame.sizeDelta = new Vector2(size, size);

        Color parentColor = new(1f, 1f, 1f, 0.7f);
        float edge = size * 0.5f;
        AddGraphicLine(frame, "Top", new Vector2(0f, edge), new Vector2(size, 1f), parentColor);
        AddGraphicLine(frame, "Bottom", new Vector2(0f, -edge), new Vector2(size, 1f), parentColor);
        AddGraphicLine(frame, "Left", new Vector2(-edge, 0f), new Vector2(1f, size), parentColor);
        AddGraphicLine(frame, "Right", new Vector2(edge, 0f), new Vector2(1f, size), parentColor);

        if (horizontal == AnchorMode.Custom && vertical == AnchorMode.Custom) {
            return root;
        }

        float innerSize = size * 0.5f;
        Vector2 objectSize = new(horizontal == AnchorMode.Stretch ? size - 4f : innerSize, vertical == AnchorMode.Stretch ? size - 4f : innerSize);
        Vector2 objectPosition = new(ModePosition(horizontal, size), ModePosition(vertical, size));
        if (!alignPosition) {
            objectPosition = Vector2.zero;
        }

        GameObject objectGraphic = new("Self");
        objectGraphic.transform.SetParent(frame, false);
        RectTransform objectRect = objectGraphic.AddComponent<RectTransform>();
        objectRect.anchorMin = new Vector2(0.5f, 0.5f);
        objectRect.anchorMax = new Vector2(0.5f, 0.5f);
        objectRect.anchoredPosition = objectPosition;
        objectRect.sizeDelta = objectSize;
        Color selfColor = new(0.9f, 0.9f, 0.9f, 0.95f);
        AddGraphicOutline(objectRect, selfColor);

        Color simpleColor = new(1f, 0.22f, 0.22f, 1f);
        Color stretchColor = new(0.1f, 0.85f, 1f, 1f);
        if (horizontal != AnchorMode.Custom) {
            float x = ModePosition(horizontal, size, true);
            if (horizontal == AnchorMode.Stretch) {
                AddStretchArrow(frame, true, stretchColor, size);
            } else {
                AddGraphicLine(frame, "HorizontalAnchor", new Vector2(x, 0f), new Vector2(1f, size - 2f), simpleColor);
            }
        }
        if (vertical != AnchorMode.Custom) {
            float y = ModePosition(vertical, size, true);
            if (vertical == AnchorMode.Stretch) {
                AddStretchArrow(frame, false, stretchColor, size);
            } else {
                AddGraphicLine(frame, "VerticalAnchor", new Vector2(0f, y), new Vector2(size - 2f, 1f), simpleColor);
            }
        }

        Color cornerColor = new(1f, 0.72f, 0.05f, 1f);
        if (horizontal != AnchorMode.Custom && vertical != AnchorMode.Custom) {
            foreach (float x in AnchorPositions(horizontal, size)) {
                foreach (float y in AnchorPositions(vertical, size)) {
                    AddGraphicLine(frame, "AnchorCorner", new Vector2(x, y), new Vector2(3f, 3f), cornerColor);
                }
            }
        }

        if (showPivot && horizontal != AnchorMode.Custom && vertical != AnchorMode.Custom) {
            Vector2 pivotPosition = objectPosition + new Vector2(
                PivotOffset(horizontal, objectSize.x),
                PivotOffset(vertical, objectSize.y)
            );
            AddGraphicLine(frame, "Pivot", pivotPosition, new Vector2(5f, 2f), stretchColor);
            AddGraphicLine(frame, "Pivot", pivotPosition, new Vector2(2f, 5f), stretchColor);
        }
        return root;
    }

    private static TextMeshProUGUI AddAnchorHeader(RectTransform parent, bool horizontal, string value) {
        TextMeshProUGUI label = O5Factory.ControlText(O5KitAdapters.Ctx, parent, 24f, true);
        label.text = value;
        label.fontSize = 11f;
        label.color = new Color(1f, 1f, 1f, 0.55f);
        label.alignment = horizontal ? TextAlignmentOptions.Bottom : TextAlignmentOptions.MidlineLeft;
        if (horizontal) {
            label.rectTransform.offsetMin = new Vector2(0f, 2f);
        } else {
            label.rectTransform.offsetMin = new Vector2(6f, 0f);
        }

        label.raycastTarget = false;
        return label;
    }

    private static void AddTableHeader(RectTransform parent, bool vertical, string value) {
        TextMeshProUGUI label = O5Factory.ControlText(O5KitAdapters.Ctx, parent, 24f, true);
        label.text = value;
        label.fontSize = 10f;
        label.color = new Color(1f, 1f, 1f, 0.85f);
        label.alignment = vertical ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.Top;
        label.rectTransform.offsetMin = new Vector2(3f, 3f);
        label.rectTransform.offsetMax = new Vector2(-3f, -3f);
        label.raycastTarget = false;
    }

    private static void AddGraphicOutline(RectTransform frame, Color color) {
        Vector2 size = frame.sizeDelta;
        AddGraphicLine(frame, "Top", new Vector2(0f, size.y * 0.5f), new Vector2(size.x, 1f), color);
        AddGraphicLine(frame, "Bottom", new Vector2(0f, size.y * -0.5f), new Vector2(size.x, 1f), color);
        AddGraphicLine(frame, "Left", new Vector2(size.x * -0.5f, 0f), new Vector2(1f, size.y), color);
        AddGraphicLine(frame, "Right", new Vector2(size.x * 0.5f, 0f), new Vector2(1f, size.y), color);
    }

    private static void AddStretchArrow(RectTransform parent, bool horizontal, Color color, float size) {
        Vector2 lineSize = horizontal ? new Vector2(size * 0.45f, 1f) : new Vector2(1f, size * 0.45f);
        AddGraphicLine(parent, "Stretch", Vector2.zero, lineSize, color);
        float end = size * 0.225f;
        if (horizontal) {
            AddGraphicLine(parent, "Arrow", new Vector2(-end, 0f), new Vector2(2f, 5f), color);
            AddGraphicLine(parent, "Arrow", new Vector2(end, 0f), new Vector2(2f, 5f), color);
        } else {
            AddGraphicLine(parent, "Arrow", new Vector2(0f, -end), new Vector2(5f, 2f), color);
            AddGraphicLine(parent, "Arrow", new Vector2(0f, end), new Vector2(5f, 2f), color);
        }
    }

    private static IEnumerable<float> AnchorPositions(AnchorMode mode, float size) {
        if (mode == AnchorMode.Stretch) {
            return [size * -0.5f, size * 0.5f];
        }

        return [ModePosition(mode, size, true)];
    }

    private static float Axis(Vector2 v, int axis) => axis == 0 ? v.x : v.y;

    private static void SetAxis(ref Vector2 v, int axis, float value) {
        if (axis == 0) {
            v.x = value;
        } else {
            v.y = value;
        }
    }

    private static float ModePosition(AnchorMode mode, float size, bool edge = false) {        float range = edge ? size * 0.5f : size * 0.25f;
        return mode switch { AnchorMode.Min => -range, AnchorMode.Max => range, _ => 0f };
    }

    private static float PivotOffset(AnchorMode mode, float size) => mode switch { AnchorMode.Min => size * -0.5f, AnchorMode.Max => size * 0.5f, _ => 0f };

    private static AnchorMode ModeForAxis(RectTransformSettings cfg, int axis) {
        float min = Axis(cfg.AnchorMin.Value, axis);
        float max = Axis(cfg.AnchorMax.Value, axis);
        if (Mathf.Approximately(min, 0f) && Mathf.Approximately(max, 0f)) {
            return AnchorMode.Min;
        }

        if (Mathf.Approximately(min, 0.5f) && Mathf.Approximately(max, 0.5f)) {
            return AnchorMode.Middle;
        }

        if (Mathf.Approximately(min, 1f) && Mathf.Approximately(max, 1f)) {
            return AnchorMode.Max;
        }

        if (Mathf.Approximately(min, 0f) && Mathf.Approximately(max, 1f)) {
            return AnchorMode.Stretch;
        }

        return AnchorMode.Custom;
    }

    private static string ModeAbbrev(AnchorMode mode, bool vertical) => mode switch {
        AnchorMode.Min => vertical ? "B" : "L",
        AnchorMode.Middle => vertical ? "M" : "C",
        AnchorMode.Max => vertical ? "T" : "R",
        AnchorMode.Stretch => "S",
        _ => "*"
    };

    private static string ModeName(AnchorMode mode, bool vertical) => mode switch {
        AnchorMode.Min => InspectorText(vertical ? "INSPECTOR_ANCHOR_BOTTOM" : "INSPECTOR_ANCHOR_LEFT", vertical ? "bottom" : "left"),
        AnchorMode.Middle => InspectorText("INSPECTOR_ANCHOR_MIDDLE", "middle"),
        AnchorMode.Max => InspectorText(vertical ? "INSPECTOR_ANCHOR_TOP" : "INSPECTOR_ANCHOR_RIGHT", vertical ? "top" : "right"),
        AnchorMode.Stretch => InspectorText("INSPECTOR_ANCHOR_STRETCH", "stretch"),
        _ => InspectorText("INSPECTOR_ANCHOR_CUSTOM", "custom")
    };

    private static string AnchorCellName(AnchorMode horizontal, AnchorMode vertical) {
        if (horizontal == AnchorMode.Custom) {
            return $"{InspectorText("INSPECTOR_ANCHOR_VERTICAL", "Vertical")}: {ModeName(vertical, true)}";
        }

        if (vertical == AnchorMode.Custom) {
            return $"{InspectorText("INSPECTOR_ANCHOR_HORIZONTAL", "Horizontal")}: {ModeName(horizontal, false)}";
        }

        return $"{ModeName(horizontal, false)} / {ModeName(vertical, true)}";
    }

    private static string AnchorModifierHelp(bool shift, bool alt) {
        string shiftText = InspectorText("INSPECTOR_ANCHOR_SHIFT", "Shift: Also set pivot");
        string altText = InspectorText("INSPECTOR_ANCHOR_ALT", "Alt: Also set position");
        return $"{(shift ? "<color=#FFCC44>" : "")}{shiftText}{(shift ? "</color>" : "")}     {(alt ? "<color=#FFCC44>" : "")}{altText}{(alt ? "</color>" : "")}";
    }

    private static void ApplyAnchorModes(OvObject obj, AnchorMode horizontal, AnchorMode vertical, bool setPivot, bool setPosition) {
        RectTransformSettings cfg = obj.Config.RectTransformConfig;
        Vector2 parentSize = O5Kit.Behaviour.UnityUtils.AsRectTransform(obj.RectTransform.parent)?.rect.size ?? new Vector2(1920f, 1080f);
        Vector2 visibleSize = obj.RectTransform.rect.size;
        ApplyAnchorModeForAxis(cfg, 0, horizontal, parentSize.x, visibleSize.x, setPivot, setPosition);
        ApplyAnchorModeForAxis(cfg, 1, vertical, parentSize.y, visibleSize.y, setPivot, setPosition);
    }

    private static void ApplyAnchorModeForAxis(RectTransformSettings cfg, int axis, AnchorMode mode, float parentSize, float visibleSize, bool setPivot, bool setPosition) {
        if (mode == AnchorMode.Custom) {
            return;
        }

        float oldMin = Axis(cfg.AnchorMin.Value, axis);
        float oldMax = Axis(cfg.AnchorMax.Value, axis);
        float oldPivot = Axis(cfg.Pivot.Value, axis);
        float newMin = mode == AnchorMode.Stretch ? 0f : mode switch { AnchorMode.Min => 0f, AnchorMode.Middle => 0.5f, _ => 1f };
        float newMax = mode == AnchorMode.Stretch ? 1f : newMin;
        float oldReference = Mathf.Lerp(oldMin, oldMax, oldPivot);
        float newReference = Mathf.Lerp(newMin, newMax, oldPivot);

        var anchoredPosition = cfg.AnchoredPosition.Value;
        SetAxis(ref anchoredPosition, axis, Axis(anchoredPosition, axis) + (oldReference - newReference) * parentSize);
        cfg.AnchoredPosition.Value = anchoredPosition;
        var sizeDelta = cfg.SizeDelta.Value;
        SetAxis(ref sizeDelta, axis, Axis(sizeDelta, axis) + (oldMax - oldMin - (newMax - newMin)) * parentSize);
        cfg.SizeDelta.Value = sizeDelta;
        var anchorMin = cfg.AnchorMin.Value;
        SetAxis(ref anchorMin, axis, newMin);
        cfg.AnchorMin.Value = anchorMin;
        var anchorMax = cfg.AnchorMax.Value;
        SetAxis(ref anchorMax, axis, newMax);
        cfg.AnchorMax.Value = anchorMax;

        if (setPivot) {
            float newPivot = mode switch { AnchorMode.Min => 0f, AnchorMode.Max => 1f, _ => 0.5f };
            float rectSize = (parentSize * (newMax - newMin)) + Axis(cfg.SizeDelta.Value, axis);
            anchoredPosition = cfg.AnchoredPosition.Value;
            SetAxis(ref anchoredPosition, axis, Axis(anchoredPosition, axis) + (newPivot - oldPivot) * rectSize);
            cfg.AnchoredPosition.Value = anchoredPosition;
            var pivot = cfg.Pivot.Value;
            SetAxis(ref pivot, axis, newPivot);
            cfg.Pivot.Value = pivot;
        }

        if (setPosition) {
            anchoredPosition = cfg.AnchoredPosition.Value;
            SetAxis(ref anchoredPosition, axis, 0f);
            cfg.AnchoredPosition.Value = anchoredPosition;
            sizeDelta = cfg.SizeDelta.Value;
            SetAxis(ref sizeDelta, axis, mode == AnchorMode.Stretch ? 0f : visibleSize);
            cfg.SizeDelta.Value = sizeDelta;
        }
    }

    private static void AddGraphicLine(RectTransform parent, string name, Vector2 position, Vector2 size, Color color) {
        GameObject lineObject = new(name);
        lineObject.transform.SetParent(parent, false);
        RectTransform rect = lineObject.AddComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        Image image = lineObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
    }

    private void SpriteDropDown(Transform parent, FxValue<string> spriteKey, string id = "image_sprite") {
        const string none = "None";
        var folders = UserResourceManager.Config.Data.ImageFolders;
        List<string> BuildOptions() {
            List<string> opts = [.. UserResourceManager.Spr.Keys
                .Concat(UserResourceManager.Spr.MissingKeys)
                .Distinct(StringComparer.Ordinal)
                .Where(key => !O5cpFormat.IsPackageKey(key))
                .OrderBy(key => UserResourceSettings.FolderOf(folders, key), StringComparer.OrdinalIgnoreCase)
                .ThenBy(key => key, StringComparer.OrdinalIgnoreCase)];
            if (MainCore.Conf.ShowInternalImages.Value) {
                opts.AddRange(Overlayer.Resource.InternalResources.ImageKeys);
            }
            if (!string.IsNullOrEmpty(spriteKey.Value) && !opts.Contains(spriteKey.Value)) {
                opts.Insert(0, spriteKey.Value);
            }
            opts.Insert(0, none);
            return opts;
        }

        string current = string.IsNullOrEmpty(spriteKey.Value) ? none : spriteKey.Value;
        FxBlock(parent, "Sprite", spriteKey, group => {
            var row = O5Factory.Row(O5KitAdapters.Ctx, group, 50f);
            var dropdown = O5Factory.DropDown(O5KitAdapters.Ctx, row, id, new O5DropdownOptions<string> { DefaultValue = none, Value = current, Values = BuildOptions(), Display = option => $"{InspectorLabel("Sprite")}: {FormatResourceOption(option, none, folders, UserResourceManager.IsMissingImage)}", OnChanged = selected => {
                spriteKey.Value = selected == none ? null : selected;
                ApplyAndSave();
            } });
            Track(dropdown);
            void OnResourcesChanged() {
                if (dropdown.IsDisposed || !dropdown.Rect) {
                    return;
                }
                string cur = string.IsNullOrEmpty(spriteKey.Value) ? none : spriteKey.Value;
                dropdown.SetValues(BuildOptions(), false);
                dropdown.Set(cur, false);
            }
            fits.Add(() => dropdown.Value == (string.IsNullOrEmpty(spriteKey.Value) ? none : spriteKey.Value));
            UserResourceManager.Changed += OnResourcesChanged;
            dropdown.OnDisposed += () => UserResourceManager.Changed -= OnResourcesChanged;
        }, id, dropdown: true);
    }

    private void SpriteAssetDropDown(Transform parent, TextMeshProUGUISettings cfg) {
        const string none = "Default";
        List<string> BuildOptions() {
            List<string> opts = Overlayer.Resource.ResourceManager.SpriteAssetNames();
            try {
                if (Overlayer.IO.User.Impl.UserSpriteAsset.HasSprites() && !opts.Contains(Overlayer.IO.User.Impl.UserSpriteAsset.AssetKey)) {
                    opts.Insert(0, Overlayer.IO.User.Impl.UserSpriteAsset.AssetKey);
                }
            } catch {
            }
            if (!string.IsNullOrEmpty(cfg.SpriteKey.Value) && !opts.Contains(cfg.SpriteKey.Value)) {
                opts.Insert(0, cfg.SpriteKey.Value);
            }
            opts.Insert(0, none);
            return opts;
        }

        string current = string.IsNullOrEmpty(cfg.SpriteKey.Value) ? none : cfg.SpriteKey.Value;
        FxBlock(parent, "Sprite Asset", cfg.SpriteKey, group => {
            var row = O5Factory.Row(O5KitAdapters.Ctx, group, 50f);
            var dropdown = O5Factory.DropDown(O5KitAdapters.Ctx, row, "text_sprite_asset", new O5DropdownOptions<string> { DefaultValue = none, Value = current, Values = BuildOptions(), Display = option => $"{InspectorLabel("Sprite Asset")}: {(option == none ? InspectorLabel(option) : option)}", OnChanged = selected => {
                cfg.SpriteKey.Value = selected == none ? null : selected;
                ApplyAndSave();
            } });
            Track(dropdown);
            void OnResourcesChanged() {
                if (dropdown.IsDisposed || !dropdown.Rect) {
                    return;
                }
                string cur = string.IsNullOrEmpty(cfg.SpriteKey.Value) ? none : cfg.SpriteKey.Value;
                dropdown.SetValues(BuildOptions(), false);
                dropdown.Set(cur, false);
            }
            fits.Add(() => dropdown.Value == (string.IsNullOrEmpty(cfg.SpriteKey.Value) ? none : cfg.SpriteKey.Value));
            UserResourceManager.Changed += OnResourcesChanged;
            dropdown.OnDisposed += () => UserResourceManager.Changed -= OnResourcesChanged;
        }, "text_sprite_asset", dropdown: true);
    }

    private void FontDropDown(Transform parent, TextMeshProUGUISettings cfg) {
        const string none = "Default";
        var folders = UserResourceManager.Config.Data.FontFolders;
        List<string> BuildOptions() {
            List<string> opts = [.. UserResourceManager.Fnt.Keys
                .Concat(UserResourceManager.Fnt.MissingKeys)
                .Distinct(StringComparer.Ordinal)
                .Where(key => !O5cpFormat.IsPackageKey(key))
                .OrderBy(key => UserResourceSettings.FolderOf(folders, key), StringComparer.OrdinalIgnoreCase)
                .ThenBy(key => key, StringComparer.OrdinalIgnoreCase)];
            if (MainCore.Conf.ShowInternalFonts.Value) {
                opts.AddRange(Overlayer.Resource.InternalResources.FontKeys);
            }
            if (!string.IsNullOrEmpty(cfg.FontKey.Value) && !opts.Contains(cfg.FontKey.Value)) {
                opts.Insert(0, cfg.FontKey.Value);
            }
            opts.Insert(0, none);
            return opts;
        }

        string current = string.IsNullOrEmpty(cfg.FontKey.Value) ? none : cfg.FontKey.Value;
        FxBlock(parent, "Font", cfg.FontKey, group => {
            var row = O5Factory.Row(O5KitAdapters.Ctx, group, 50f);
            var dropdown = O5Factory.DropDown(O5KitAdapters.Ctx, row, "text_font", new O5DropdownOptions<string> { DefaultValue = none, Value = current, Values = BuildOptions(), Display = option => $"{InspectorLabel("Font")}: {FormatResourceOption(option, none, folders, UserResourceManager.IsMissingFont)}", OnChanged = selected => {
                cfg.FontKey.Value = selected == none ? null : selected;
                ApplyAndSave();
            } });
            Track(dropdown);
            void OnResourcesChanged() {
                if (dropdown.IsDisposed || !dropdown.Rect) {
                    return;
                }
                string cur = string.IsNullOrEmpty(cfg.FontKey.Value) ? none : cfg.FontKey.Value;
                dropdown.SetValues(BuildOptions(), false);
                dropdown.Set(cur, false);
            }
            fits.Add(() => dropdown.Value == (string.IsNullOrEmpty(cfg.FontKey.Value) ? none : cfg.FontKey.Value));
            UserResourceManager.Changed += OnResourcesChanged;
            dropdown.OnDisposed += () => UserResourceManager.Changed -= OnResourcesChanged;
        }, "text_font", dropdown: true);
    }

    private string FormatResourceOption(string option, string none, Dictionary<string, string> folders, Func<string, bool> isMissing) {
        if (option == none) {
            return InspectorLabel(option);
        }
        string name = Overlayer.Resource.InternalResources.IsInternalKey(option)
            ? Overlayer.Resource.InternalResources.DisplayName(option)
            : UserResourceSettings.FullName(folders, option);
        if (isMissing(option)) {
            name += $" ({MainCore.Tr.Get("RESOURCE_MISSING_SHORT", "Missing")})";
        }
        return name;
    }

    private void ColorSliders(Transform parent, string label, Color defaults, Func<Color> get, Action<Color> set, string id) {
        RectTransform row = O5Factory.Row(O5KitAdapters.Ctx, parent, 50f);
        O5ColorPicker picker = O5Factory.ColorPicker(O5KitAdapters.Ctx, row, id, new O5ColorPickerOptions { CanvasRect = UICore.CanvasObj.GetComponent<RectTransform>(), CanvasCamera = UICore.Canvas ? UICore.Canvas.worldCamera : null, DefaultValue = defaults, Value = get(), OnChanged = value => {
            set(value);
            apply();
        }, OnComplete = _ => save(), Label = InspectorLabel(label) });
        Track(picker);
        LiveColor(picker, get);
    }

    private GameObject GradientColorSliders(
        Transform parent,
        Func<GradientColor> get,
        Action<GradientColor> set,
        string idPrefix,
        Color defaults
    ) {
        GameObject gridObject = new("GradientCorners");
        gridObject.transform.SetParent(parent, false);
        RectTransform grid = gridObject.AddComponent<RectTransform>();
        var gridLayout = gridObject.AddComponent<VerticalLayoutGroup>();
        gridLayout.spacing = 6f;
        gridLayout.childControlWidth = true;
        gridLayout.childControlHeight = true;
        gridLayout.childForceExpandWidth = true;
        gridLayout.childForceExpandHeight = false;

        GradientColorRow(grid, defaults, "Top Left", () => get().TL, value => {
            GradientColor color = get();
            color.TL = value;
            set(color);
        }, idPrefix + "_top_left", "Top Right", () => get().TR, value => {
            GradientColor color = get();
            color.TR = value;
            set(color);
        }, idPrefix + "_top_right");
        GradientColorRow(grid, defaults, "Bottom Left", () => get().BL, value => {
            GradientColor color = get();
            color.BL = value;
            set(color);
        }, idPrefix + "_bottom_left", "Bottom Right", () => get().BR, value => {
            GradientColor color = get();
            color.BR = value;
            set(color);
        }, idPrefix + "_bottom_right");
        return gridObject;
    }

    private void GradientColorRow(
        Transform parent,
        Color defaults,
        string leftLabel,
        Func<Color> leftGet,
        Action<Color> leftSet,
        string leftId,
        string rightLabel,
        Func<Color> rightGet,
        Action<Color> rightSet,
        string rightId
    ) {
        GameObject rowObject = new("TextGradientRow");
        rowObject.transform.SetParent(parent, false);
        RectTransform row = rowObject.AddComponent<RectTransform>();
        var rowLayout = rowObject.AddComponent<HorizontalLayoutGroup>();
        rowLayout.spacing = 6f;
        rowLayout.childControlWidth = true;
        rowLayout.childControlHeight = true;
        rowLayout.childForceExpandWidth = true;
        rowLayout.childForceExpandHeight = true;

        ColorSliders(row, leftLabel, defaults, leftGet, leftSet, leftId);
        ColorSliders(row, rightLabel, defaults, rightGet, rightSet, rightId);
    }

    private void Label(Transform parent, string text) {
        var row = O5Factory.Row(O5KitAdapters.Ctx, parent, 34f);
        var label = O5Factory.ControlText(O5KitAdapters.Ctx, row, 24f, true);
        label.text = text;
        label.fontSize = 16f;
        label.color = new Color(1f, 1f, 1f, 0.55f);
    }

    private void Track(O5Object control) {
        control.Rect.offsetMax = Vector2.zero;
        controls.Add(control);
    }

    // ---- live values ----
    // Fields follow their setting while shown: a change made elsewhere (dragging in the HUD
    // editor, undo, a script ...) shows at once, and the control lights its change bar.

    private readonly List<Action> liveSyncs = [];
    private O5Watcher liveWatcher;

    /// <summary>Calls <paramref name="show"/> whenever <paramref name="get"/> returns something new.</summary>
    private void Live<T>(Func<T> get, Action<T> show) {
        T last;
        try {
            last = get();
        } catch {
            return;
        }
        liveSyncs.Add(() => {
            T now = get();
            if (EqualityComparer<T>.Default.Equals(now, last)) {
                return;
            }
            last = now;
            show(now);
        });
        EnsureLiveWatcher();
    }

    private void EnsureLiveWatcher() {
        if (liveWatcher == null) {
            liveWatcher = new O5Watcher(O5KitAdapters.Ctx, "inspector_live", content, RunLive);
            controls.Add(liveWatcher);
        }
    }

    private void RunLive() {
        // Hidden (another page, closed window): nothing to show; it catches up once visible.
        if (content == null || !content.gameObject.activeInHierarchy) {
            return;
        }
        for (int i = 0; i < liveSyncs.Count; i++) {
            try {
                liveSyncs[i]();
            } catch {
            }
        }
    }

    // ---- refreshing in place ----
    // The controls hold on to the settings they were made for, so they stay good only while those
    // are the same objects (undo or paste can swap them) with the same ƒ switches. What a control
    // doesn't follow live has a check in fits.

    private static readonly object FxOnMark = new(), FxOffMark = new();
    private static readonly Dictionary<Type, System.Reflection.FieldInfo[]> settingFields = [];
    private readonly List<Func<bool>> fits = [];
    private readonly List<object> shape = [];
    private object shapeRoot;

    /// <summary>Shows the current values in the controls already made. False when they no longer
    /// fit <paramref name="root"/> (the object's or canvas's settings): build again.</summary>
    public bool TryRefresh(object root) {
        try {
            int at = 0;
            if (!ReferenceEquals(root, shapeRoot) || !WalkShape(root, ref at, 0, false) || at != shape.Count) {
                return false;
            }
            foreach (var fit in fits) {
                if (!fit()) {
                    return false;
                }
            }
        } catch {
            return false;
        }
        RunLive();
        return true;
    }

    private void RememberShape(object root) {
        // These only change what the lists offer.
        bool threeD = MainCore.Conf.Enable3DFeatures.Value;
        bool images = MainCore.Conf.ShowInternalImages.Value;
        bool fonts = MainCore.Conf.ShowInternalFonts.Value;
        fits.Add(() => MainCore.Conf.Enable3DFeatures.Value == threeD
            && MainCore.Conf.ShowInternalImages.Value == images && MainCore.Conf.ShowInternalFonts.Value == fonts);
        int at = 0;
        shape.Clear();
        shapeRoot = WalkShape(root, ref at, 0, true) ? root : null;
    }

    // Goes through the settings in a fixed order, either noting each one down or comparing it.
    private bool WalkShape(object value, ref int at, int depth, bool record) {
        if (!Step(value, ref at, record)) {
            return false;
        }
        if (value is IFxValue fx) {
            return Step(fx.UseFx ? FxOnMark : FxOffMark, ref at, record);
        }
        if (value == null || depth > 8) {
            return value == null;
        }
        foreach (var field in SettingFields(value.GetType())) {
            if (!WalkShape(field.GetValue(value), ref at, depth + 1, record)) {
                return false;
            }
        }
        return true;
    }

    private bool Step(object value, ref int at, bool record) {
        if (record) {
            shape.Add(value);
            at++;
            return true;
        }
        return at < shape.Count && ReferenceEquals(shape[at++], value);
    }

    private static System.Reflection.FieldInfo[] SettingFields(Type type) {
        if (!settingFields.TryGetValue(type, out var fields)) {
            settingFields[type] = fields = [.. type
                .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Where(f => !f.FieldType.IsValueType && f.FieldType.Namespace?.StartsWith("Overlayer.IO", StringComparison.Ordinal) == true)];
        }
        return fields;
    }

    // ---- driven values ----
    // Something other than the settings sets these at runtime (MovingMan, a content size fitter):
    // the field shows the component's real value, follows it, and stays locked meanwhile.

    private static bool MovingManDrives(OvObject obj, MovingManTarget targets) {
        var mm = obj?.Config.MovingManConfig;
        return mm != null && mm.ComponentEnabled.Value && (mm.Target.Value & targets) != 0;
    }

    private static bool Alive(OvObject obj) => obj != null && obj.GameObject != null && obj.RectTransform != null;

    // A parent layout group places its children (and sizes them when it controls that axis).
    private static bool ParentLayoutPlaces(OvObject obj) {
        var parent = obj?.Parent?.Config;
        return parent != null && (parent.HorizontalLayoutGroupConfig?.ComponentEnabled.Value == true
            || parent.VerticalLayoutGroupConfig?.ComponentEnabled.Value == true
            || parent.GridLayoutGroupConfig?.ComponentEnabled.Value == true);
    }

    private static bool ParentLayoutSizes(OvObject obj, int axis) {
        var parent = obj?.Parent?.Config;
        if (parent == null) {
            return false;
        }
        if (parent.GridLayoutGroupConfig?.ComponentEnabled.Value == true) {
            return true;
        }
        var h = parent.HorizontalLayoutGroupConfig;
        if (h?.ComponentEnabled.Value == true && (axis == 0 ? h.ChildControlWidth.Value : h.ChildControlHeight.Value)) {
            return true;
        }
        var v = parent.VerticalLayoutGroupConfig;
        return v?.ComponentEnabled.Value == true && (axis == 0 ? v.ChildControlWidth.Value : v.ChildControlHeight.Value);
    }

    // Euler angles read back as 0..360; settings usually hold -180..180.
    private static float SignedAngle(float angle) {
        angle %= 360f;
        if (angle > 180f) {
            angle -= 360f;
        } else if (angle <= -180f) {
            angle += 360f;
        }
        return angle;
    }

    /// <summary>Locks <paramref name="fields"/> while <paramref name="driven"/> holds (re-checked live).</summary>
    private void LiveLock(IReadOnlyList<O5Object> fields, Func<bool> driven) {
        void Apply(bool locked) {
            foreach (var field in fields) {
                if (!field.IsDisposed) {
                    field.SetBlocked(locked, true);
                }
            }
        }
        bool now = false;
        try {
            now = driven();
        } catch {
        }
        if (now) {
            Apply(true);
        }
        Live(driven, Apply);
    }

    private void LiveSlider(O5Slider slider, Func<double> get) {
        // Any change, even below the shown decimals; the slider itself tells real changes from
        // its own value coming back.
        Live(get, value => {
            if (!slider.IsDisposed && (float)slider.Value != (float)value) {
                slider.Set(value, false);
            }
        });
    }

    private void LiveToggle(O5Toggle toggle, Func<bool> get) {
        Live(get, value => {
            if (!toggle.IsDisposed && toggle.Value != value) {
                toggle.Set(value, false);
            }
        });
    }

    private void LiveDropdown<T>(O5Dropdown<T> dropdown, Func<T> get) {
        Live(get, value => {
            if (!dropdown.IsDisposed && !EqualityComparer<T>.Default.Equals(dropdown.Value, value)) {
                dropdown.Set(value, false);
            }
        });
    }

    private void LiveInput(O5InputField input, Func<string> get) {
        Live(get, value => {
            // Never under the caret.
            if (!input.IsDisposed && !input.InputField.isFocused && input.Value != (value ?? string.Empty)) {
                input.Set(value ?? string.Empty, false);
            }
        });
    }

    private void LiveColor(O5ColorPicker picker, Func<Color> get) {
        Live(get, value => {
            if (!picker.IsDisposed && !SameColor(picker.Value, value)) {
                picker.Set(value, false);
            }
        });
    }

    private void ApplyAndSave() {
        apply();
        save();
    }

    private void RefreshDrivenLayout(OvObject obj) {
        if (obj == null || obj.GameObject == null || obj.RectTransform == null) {
            return;
        }

        obj.ApplyConfig();
        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(obj.RectTransform);
        Canvas.ForceUpdateCanvases();
        save();
        rebuild();
    }

    private void RefreshComponents(OvObject obj) {
        obj.ApplyComponent();
        obj.ApplyConfig();
        save();
        rebuild();
    }
}
