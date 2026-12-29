using Newtonsoft.Json.Linq;
using Overlayer.Compat;
using Overlayer.IO.Fx;
using Overlayer.IO.Interface;
using Overlayer.IO.User;
using Overlayer.ModuleAPI;
using Overlayer.Package;
using UnityEngine;

#if ML && IL2CPP
using Il2CppTMPro;
#else
using TMPro;
#endif

namespace Overlayer.IO.UnityComponent.Impl;

public class TextMeshProUGUISettings : UnityComponentSettingsBase, ICopyable<TextMeshProUGUISettings> {
    public FxValue<string> Text = FxValue<string>.FromValue("Text");
    public FxValue<GradientColor> Color = new(new GradientColor(UnityEngine.Color.white, true));
    public FxValue<string> FontKey = FxValue<string>.FromValue((string)null);
    public FxValue<string> SpriteKey = FxValue<string>.FromValue((string)null);
    public FxValue<float> FontSize = new(48f);
    public FxValue<bool> RichText = new(true);
    public FxValue<TextAlignmentOptions> Alignment = new(TextAlignmentOptions.Center);
    public FxValue<int> TextWrappingMode = new(TmpCompat.Normal);
    public FxValue<float> LineSpacing = new(0f);
    public FxValue<float> CharacterSpacing = new(0f);
    public FxValue<float> WordSpacing = new(0f);
    public FxValue<bool> EnableOutline = new(false);
    public FxValue<GradientColor> OutlineColor = new(new GradientColor(UnityEngine.Color.black, true));
    public FxValue<float> OutlineWidth = new(0.05f);
    public FxValue<float> FaceDilate = new(0f);
    public FxValue<float> OutlineSoftness = new(0f);
    public FxValue<bool> EnableShadow = new(true);
    public FxValue<Color> ShadowColor = new(new Color(0f, 0f, 0f, 0.5f));
    public FxValue<Vector2> ShadowOffset = new(new Vector2(0.75f, -0.75f));
    public FxValue<float> ShadowDilate = new(1f);
    public FxValue<float> ShadowSoftness = new(0.5f);
    public FxValue<TextOverflowModes> OverFlowMode = new(TextOverflowModes.Overflow);
    public FxValue<bool> AutoSize = new(false);
    public FxValue<Vector2> FontSizeRange = new(new Vector2(16, 64));

    private GradientColor _lastColor = new(UnityEngine.Color.white, true);
    private string _lastFontKey;
    private string _lastSpriteKey;
    private float _lastFontSize = 48f;
    private bool _lastRichText = true;
    private TextAlignmentOptions _lastAlignment = TextAlignmentOptions.Center;
    private int _lastTextWrappingMode = TmpCompat.Normal;
    private float _lastLineSpacing;
    private float _lastCharacterSpacing;
    private float _lastWordSpacing;
    private bool _lastEnableOutline;
    private GradientColor _lastOutlineColor = new(UnityEngine.Color.black, true);
    private Texture2D _outlineGradientTex;
    private GradientColor _uploadedOutlineColor;
    private float _lastOutlineWidth = 0.05f;
    private float _lastFaceDilate;
    private float _lastOutlineSoftness;
    private bool _lastEnableShadow = true;
    private Color _lastShadowColor = new(0f, 0f, 0f, 0.5f);
    private Vector2 _lastShadowOffset = new(0.75f, -0.75f);
    private float _lastShadowDilate = 1f;
    private float _lastShadowSoftness = 0.5f;
    private TextOverflowModes _lastOverFlowMode = TextOverflowModes.Overflow;
    private bool _lastAutoSize;
    private Vector2 _lastFontSizeRange = new(16, 64);
    // Where the material values were written last; a new font brings another material.
    private TextMeshProUGUI _appliedTo;
    private Material _appliedMaterial;

    public override bool HasAnyFx => base.HasAnyFx
        || FxUtil.HasFx(Text)
        || FxUtil.HasFx(Color)
        || FxUtil.HasFx(FontKey)
        || FxUtil.HasFx(SpriteKey)
        || FxUtil.HasFx(FontSize)
        || FxUtil.HasFx(RichText)
        || FxUtil.HasFx(Alignment)
        || FxUtil.HasFx(TextWrappingMode)
        || FxUtil.HasFx(LineSpacing)
        || FxUtil.HasFx(CharacterSpacing)
        || FxUtil.HasFx(WordSpacing)
        || FxUtil.HasFx(EnableOutline)
        || FxUtil.HasFx(OutlineColor)
        || FxUtil.HasFx(OutlineWidth)
        || FxUtil.HasFx(FaceDilate)
        || FxUtil.HasFx(OutlineSoftness)
        || FxUtil.HasFx(EnableShadow)
        || FxUtil.HasFx(ShadowColor)
        || FxUtil.HasFx(ShadowOffset)
        || FxUtil.HasFx(ShadowDilate)
        || FxUtil.HasFx(ShadowSoftness)
        || FxUtil.HasFx(OverFlowMode)
        || FxUtil.HasFx(AutoSize)
        || FxUtil.HasFx(FontSizeRange);

    public override bool ToUnity(GameObject target) => ToUnity(target, true);

    /// <param name="includeText">False when a text engine writes the text.</param>
    internal bool ToUnity(GameObject target, bool includeText) {
        var com = target.GetComponent<TextMeshProUGUI>();
        if (com == null) {
            return false;
        }

        if (includeText) {
            com.text = Text.Value;
        }
        _lastFontKey = FontKey.Value;
        _lastSpriteKey = SpriteKey.Value;
        _lastColor = Color.Value;
        ReadMetrics();
        bool material = ReadMaterial();
        // Effects write some of these to the component, so it is compared and not the last values.
        // TMP's setters mark what a different value affects.
        ApplyAssets(com);
        ApplyColorValues(com);
        ApplyMetricValues(com);
        if (material || _appliedTo != com || _appliedMaterial == null || com.fontSharedMaterial != _appliedMaterial) {
            ApplyMaterialValues(com);
            com.UpdateMeshPadding();
            com.SetMaterialDirty();
            com.SetVerticesDirty();
            com.SetLayoutDirty();
        }
        ToUnity(com);

        return true;
    }

    /// <summary>True when the font this text should have became available only now; it is set then.</summary>
    internal bool ApplyLateFont(TextMeshProUGUI com) {
        var font = FindFont();
        return font != null && com.font != font && ToUnity(com.gameObject, false);
    }

    private bool ReadMetrics() {
        bool changed = FxUtil.Changed(ref _lastFontSize, FontSize.Value);
        changed |= FxUtil.Changed(ref _lastRichText, RichText.Value);
        changed |= FxUtil.Changed(ref _lastAlignment, Alignment.Value);
        changed |= FxUtil.Changed(ref _lastTextWrappingMode, TextWrappingMode.Value);
        changed |= FxUtil.Changed(ref _lastLineSpacing, LineSpacing.Value);
        changed |= FxUtil.Changed(ref _lastCharacterSpacing, CharacterSpacing.Value);
        changed |= FxUtil.Changed(ref _lastWordSpacing, WordSpacing.Value);
        changed |= FxUtil.Changed(ref _lastOverFlowMode, OverFlowMode.Value);
        changed |= FxUtil.Changed(ref _lastAutoSize, AutoSize.Value);
        changed |= FxUtil.Changed(ref _lastFontSizeRange, FontSizeRange.Value);
        return changed;
    }

    private bool ReadMaterial() {
        bool changed = FxUtil.Changed(ref _lastEnableOutline, EnableOutline.Value);
        changed |= FxUtil.Changed(ref _lastOutlineColor, OutlineColor.Value);
        changed |= FxUtil.Changed(ref _lastOutlineWidth, OutlineWidth.Value);
        changed |= FxUtil.Changed(ref _lastFaceDilate, FaceDilate.Value);
        changed |= FxUtil.Changed(ref _lastOutlineSoftness, OutlineSoftness.Value);
        changed |= FxUtil.Changed(ref _lastEnableShadow, EnableShadow.Value);
        changed |= FxUtil.Changed(ref _lastShadowColor, ShadowColor.Value);
        changed |= FxUtil.Changed(ref _lastShadowOffset, ShadowOffset.Value);
        changed |= FxUtil.Changed(ref _lastShadowDilate, ShadowDilate.Value);
        changed |= FxUtil.Changed(ref _lastShadowSoftness, ShadowSoftness.Value);
        return changed;
    }

    private TMP_FontAsset FindFont() =>
        !string.IsNullOrEmpty(_lastFontKey) && UserResourceManager.TryGetFont(_lastFontKey, out var keyed) && keyed != null
            ? keyed
            : TextFontProvider.Current;

    private void ApplyAssets(TextMeshProUGUI com) {
        var font = FindFont();
        if (font != null && com.font != font) {
            com.font = font;
        }
        // Named sprite asset first; otherwise fall back to the project's default.
        TMP_SpriteAsset sprites = Overlayer.Resource.ResourceManager.FindSpriteAsset(_lastSpriteKey);
        if (sprites == null && com.spriteAsset == null) {
            try {
                sprites = TMP_Settings.defaultSpriteAsset;
            } catch {
            }
        }
        if (sprites != null && com.spriteAsset != sprites) {
            com.spriteAsset = sprites;
        }
    }

    private void ApplyColorValues(TextMeshProUGUI com) {
        com.color = UnityEngine.Color.white;
        // These two always rebuild the mesh.
        VertexGradient gradient = _lastColor;
        var current = com.colorGradient;
        if (!current.topLeft.Equals(gradient.topLeft) || !current.topRight.Equals(gradient.topRight)
            || !current.bottomLeft.Equals(gradient.bottomLeft) || !current.bottomRight.Equals(gradient.bottomRight)) {
            com.colorGradient = gradient;
        }
        if (!com.enableVertexGradient) {
            com.enableVertexGradient = true;
        }
    }

    private void ApplyMetricValues(TextMeshProUGUI com) {
        com.fontSize = _lastFontSize;
        com.richText = _lastRichText;
        com.alignment = _lastAlignment;
        if (TmpCompat.GetWrappingMode(com) != _lastTextWrappingMode) {
            TmpCompat.SetWrappingMode(com, _lastTextWrappingMode);
        }
        com.lineSpacing = _lastLineSpacing;
        com.characterSpacing = _lastCharacterSpacing;
        com.wordSpacing = _lastWordSpacing;
        com.overflowMode = _lastOverFlowMode;
        com.enableAutoSizing = _lastAutoSize;
        com.fontSizeMin = Mathf.Min(_lastFontSizeRange.x, _lastFontSizeRange.y);
        com.fontSizeMax = Mathf.Max(_lastFontSizeRange.x, _lastFontSizeRange.y);
    }

    private void ApplyMaterialValues(TextMeshProUGUI com) {
        var mat = com.fontMaterial;
        if (mat != null && !_lastOutlineColor.SolidColor && !mat.HasProperty(ShaderUtilities.ID_OutlineTex)) {
            try {
                Shader sdf = Shader.Find("TextMeshPro/Distance Field");
                if (sdf != null) {
                    mat.shader = sdf;
                }
            } catch {
            }
        }
        float outlineWidth = _lastEnableOutline ? Mathf.Clamp01(_lastOutlineWidth) : 0f;
        bool outlineGradient = mat != null && !_lastOutlineColor.SolidColor && mat.HasProperty(ShaderUtilities.ID_OutlineTex);
        Color outlineBase = outlineGradient ? UnityEngine.Color.white : _lastOutlineColor.TL;
        Color appliedOutlineColor = _lastEnableOutline
            ? outlineBase
            : new Color(outlineBase.r, outlineBase.g, outlineBase.b, 0f);
        float outlineSoftness = _lastEnableOutline ? Mathf.Clamp01(_lastOutlineSoftness) : 0f;
        com.outlineColor = appliedOutlineColor;
        com.outlineWidth = outlineWidth;
        mat = com.fontMaterial;
        mat.SetColor(ShaderUtilities.ID_OutlineColor, appliedOutlineColor);
        if (mat.HasProperty(ShaderUtilities.ID_OutlineTex)) {
            mat.SetTexture(ShaderUtilities.ID_OutlineTex, outlineGradient ? OutlineGradientTexture() : Texture2D.whiteTexture);
            // Map per-character UV 0..1 onto the 2x2 texel centers so it matches the face vertex gradient.
            try {
                mat.SetTextureScale(ShaderUtilities.ID_OutlineTex, outlineGradient ? new Vector2(0.5f, 0.5f) : Vector2.one);
                mat.SetTextureOffset(ShaderUtilities.ID_OutlineTex, outlineGradient ? new Vector2(0.25f, 0.25f) : Vector2.zero);
            } catch {
                // Stripped runtimes lack these Material methods; the outline
                // gradient falls back to unscaled UVs.
            }
        }
        mat.SetFloat(ShaderUtilities.ID_OutlineWidth, outlineWidth);
        mat.SetFloat(ShaderUtilities.ID_FaceDilate, _lastFaceDilate);
        mat.SetFloat(ShaderUtilities.ID_OutlineSoftness, outlineSoftness);
        if (outlineWidth > 0f) {
            mat.EnableKeyword(ShaderUtilities.Keyword_Outline);
        } else {
            mat.DisableKeyword(ShaderUtilities.Keyword_Outline);
        }
        mat.SetColor(ShaderUtilities.ID_UnderlayColor, _lastEnableShadow
            ? _lastShadowColor
            : new Color(_lastShadowColor.r, _lastShadowColor.g, _lastShadowColor.b, 0f));
        mat.SetFloat(ShaderUtilities.ID_UnderlayOffsetX, _lastShadowOffset.x);
        mat.SetFloat(ShaderUtilities.ID_UnderlayOffsetY, _lastShadowOffset.y);
        mat.SetFloat(ShaderUtilities.ID_UnderlayDilate, Mathf.Clamp01(_lastShadowDilate));
        mat.SetFloat(ShaderUtilities.ID_UnderlaySoftness, Mathf.Clamp01(_lastShadowSoftness));
        if (_lastEnableShadow) {
            mat.EnableKeyword(ShaderUtilities.Keyword_Underlay);
        } else {
            mat.DisableKeyword(ShaderUtilities.Keyword_Underlay);
        }
        _appliedTo = com;
        _appliedMaterial = mat;
    }

    private Texture2D OutlineGradientTexture() {
        if (_outlineGradientTex == null) {
            _outlineGradientTex = new Texture2D(2, 2, TextureFormat.RGBA32, false) {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        } else if (_uploadedOutlineColor.Equals(_lastOutlineColor)) {
            return _outlineGradientTex;
        }
        _uploadedOutlineColor = _lastOutlineColor;
        // Row 0 is the bottom of the texture.
#if ML && IL2CPP
        _outlineGradientTex.SetPixels(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color>([
            _lastOutlineColor.BL, _lastOutlineColor.BR,
            _lastOutlineColor.TL, _lastOutlineColor.TR
        ]));
#else
        _outlineGradientTex.SetPixels([
            _lastOutlineColor.BL, _lastOutlineColor.BR,
            _lastOutlineColor.TL, _lastOutlineColor.TR
        ]);
#endif
        _outlineGradientTex.Apply();
        return _outlineGradientTex;
    }

    public override bool FromUnity(GameObject source) {
        var com = source.GetComponent<TextMeshProUGUI>();
        if (com == null) {
            return false;
        }

        Text.Value = com.text;
        Color.Value = com.colorGradient;
        FontKey.Value = UserResourceManager.Fnt.Keys.FirstOrDefault(key => !O5cpFormat.IsPackageKey(key) && UserResourceManager.Fnt.TryGet(key, out var font) && font == com.font);
        if (string.IsNullOrEmpty(FontKey.Value) && Overlayer.Resource.InternalResources.TryGetFontKey(com.font, out var internalFontKey)) {
            FontKey.Value = internalFontKey;
        }
        SpriteKey.Value = com.spriteAsset != null ? com.spriteAsset.name : null;
        FontSize.Value = com.fontSize;
        RichText.Value = com.richText;
        Alignment.Value = com.alignment;
        TextWrappingMode.Value = TmpCompat.GetWrappingMode(com);
        LineSpacing.Value = com.lineSpacing;
        CharacterSpacing.Value = com.characterSpacing;
        WordSpacing.Value = com.wordSpacing;
        var mat = com.fontMaterial;
        if (OutlineColor.Value.SolidColor) {
            OutlineColor.Value = new GradientColor(mat.GetColor(ShaderUtilities.ID_OutlineColor), true);
        }
        OutlineWidth.Value = mat.GetFloat(ShaderUtilities.ID_OutlineWidth);
        FaceDilate.Value = mat.GetFloat(ShaderUtilities.ID_FaceDilate);
        OutlineSoftness.Value = mat.GetFloat(ShaderUtilities.ID_OutlineSoftness);
        ShadowColor.Value = mat.GetColor(ShaderUtilities.ID_UnderlayColor);
        ShadowOffset.Value = new Vector2(
            mat.GetFloat(ShaderUtilities.ID_UnderlayOffsetX),
            mat.GetFloat(ShaderUtilities.ID_UnderlayOffsetY)
        );
        ShadowDilate.Value = mat.GetFloat(ShaderUtilities.ID_UnderlayDilate);
        ShadowSoftness.Value = mat.GetFloat(ShaderUtilities.ID_UnderlaySoftness);
        EnableShadow.Value = mat.IsKeywordEnabled(ShaderUtilities.Keyword_Underlay) && ShadowColor.Value.a > 0f;
        OverFlowMode.Value = com.overflowMode;
        EnableOutline.Value = OutlineWidth.Value > 0f && mat.IsKeywordEnabled(ShaderUtilities.Keyword_Outline);
        AutoSize.Value = com.enableAutoSizing;
        FontSizeRange.Value = new Vector2(com.fontSizeMin, com.fontSizeMax);
        _lastColor = Color.Value;
        _lastFontKey = FontKey.Value;
        _lastSpriteKey = SpriteKey.Value;
        _lastFontSize = FontSize.Value;
        _lastRichText = RichText.Value;
        _lastAlignment = Alignment.Value;
        _lastTextWrappingMode = TextWrappingMode.Value;
        _lastLineSpacing = LineSpacing.Value;
        _lastCharacterSpacing = CharacterSpacing.Value;
        _lastWordSpacing = WordSpacing.Value;
        _lastEnableOutline = EnableOutline.Value;
        _lastOutlineColor = OutlineColor.Value;
        _lastOutlineWidth = OutlineWidth.Value;
        _lastFaceDilate = FaceDilate.Value;
        _lastOutlineSoftness = OutlineSoftness.Value;
        _lastEnableShadow = EnableShadow.Value;
        _lastShadowColor = ShadowColor.Value;
        _lastShadowOffset = ShadowOffset.Value;
        _lastShadowDilate = ShadowDilate.Value;
        _lastShadowSoftness = ShadowSoftness.Value;
        _lastOverFlowMode = OverFlowMode.Value;
        _lastAutoSize = AutoSize.Value;
        _lastFontSizeRange = FontSizeRange.Value;
        FromUnity(com);

        return true;
    }

    public override void RefreshFx(GameObject target) {
        if (!HasAnyFx) {
            return;
        }

        var com = target.GetComponent<TextMeshProUGUI>();
        if (com == null) {
            return;
        }

        RefreshEnabled(com);
        bool asset = false;
        asset |= FxUtil.Changed(ref _lastFontKey, FontKey.Value);
        asset |= FxUtil.Changed(ref _lastSpriteKey, SpriteKey.Value);
        bool color = FxUtil.Changed(ref _lastColor, Color.Value);
        bool metrics = ReadMetrics();
        bool material = ReadMaterial();

        // A new font brings its own material, so everything is applied again.
        if (asset) {
            ApplyAssets(com);
            ApplyColorValues(com);
            ApplyMetricValues(com);
            ApplyMaterialValues(com);
        } else {
            if (color) ApplyColorValues(com);
            if (metrics) ApplyMetricValues(com);
            if (material) ApplyMaterialValues(com);
        }
        if (asset || material) {
            com.SetMaterialDirty();
        }
        if (asset || color || metrics || material) {
            com.SetVerticesDirty();
        }
        // Material changes can alter the mesh padding; layout-dirty makes TMP regenerate the mesh.
        if (asset || metrics || material) {
            com.SetLayoutDirty();
        }
    }

    public override JToken Serialize() {
        return SerializeComponent(new JObject {
            [nameof(Text)] = IOUtils.WriteFx(Text),
            [nameof(Color)] = IOUtils.WriteFx(Color),
            [nameof(FontKey)] = IOUtils.WriteFx(FontKey),
            [nameof(SpriteKey)] = IOUtils.WriteFx(SpriteKey),
            [nameof(FontSize)] = IOUtils.WriteFx(FontSize),
            [nameof(RichText)] = IOUtils.WriteFx(RichText),
            [nameof(Alignment)] = IOUtils.WriteFx(Alignment),
            [nameof(TextWrappingMode)] = IOUtils.WriteFx(TextWrappingMode),
            [nameof(LineSpacing)] = IOUtils.WriteFx(LineSpacing),
            [nameof(CharacterSpacing)] = IOUtils.WriteFx(CharacterSpacing),
            [nameof(WordSpacing)] = IOUtils.WriteFx(WordSpacing),
            [nameof(EnableOutline)] = IOUtils.WriteFx(EnableOutline),
            [nameof(OutlineColor)] = IOUtils.WriteFx(OutlineColor),
            [nameof(OutlineWidth)] = IOUtils.WriteFx(OutlineWidth),
            [nameof(FaceDilate)] = IOUtils.WriteFx(FaceDilate),
            [nameof(EnableShadow)] = IOUtils.WriteFx(EnableShadow),
            [nameof(ShadowColor)] = IOUtils.WriteFx(ShadowColor),
            [nameof(ShadowOffset)] = IOUtils.WriteFx(ShadowOffset),
            [nameof(ShadowDilate)] = IOUtils.WriteFx(ShadowDilate),
            [nameof(ShadowSoftness)] = IOUtils.WriteFx(ShadowSoftness),
            [nameof(OverFlowMode)] = IOUtils.WriteFx(OverFlowMode),
            [nameof(OutlineSoftness)] = IOUtils.WriteFx(OutlineSoftness),
            [nameof(AutoSize)] = IOUtils.WriteFx(AutoSize),
            [nameof(FontSizeRange)] = IOUtils.WriteFx(FontSizeRange)
        });
    }

    public override void Deserialize(JToken token) {
        DeserializeComponent(token);
        Text = IOUtils.ReadFx(token, nameof(Text), Text);
        Color = IOUtils.ReadFx(token, nameof(Color), Color);
        FontKey = IOUtils.ReadFx(token, nameof(FontKey), FontKey);
        FontSize = IOUtils.ReadFx(token, nameof(FontSize), FontSize);
        if (!FontSize.UseFx && Mathf.Approximately(FontSize.Value, 42f)) {
            FontSize.Value = 48f;
        }
        RichText = IOUtils.ReadFx(token, nameof(RichText), RichText);
        Alignment = IOUtils.ReadFx(token, nameof(Alignment), Alignment);
        TextWrappingMode = ReadWrappingMode(token, nameof(TextWrappingMode), TextWrappingMode);
        LineSpacing = IOUtils.ReadFx(token, nameof(LineSpacing), LineSpacing);
        CharacterSpacing = IOUtils.ReadFx(token, nameof(CharacterSpacing), CharacterSpacing);
        WordSpacing = IOUtils.ReadFx(token, nameof(WordSpacing), WordSpacing);
        EnableOutline = IOUtils.ReadFx(token, nameof(EnableOutline), EnableOutline);
        OutlineColor = IOUtils.ReadFx(token, nameof(OutlineColor), OutlineColor);
        OutlineWidth = IOUtils.ReadFx(token, nameof(OutlineWidth), OutlineWidth);
        if (!OutlineWidth.UseFx && Mathf.Approximately(OutlineWidth.Value, 0.2f)) {
            OutlineWidth.Value = 0.05f;
        }
        FaceDilate = IOUtils.ReadFx(token, nameof(FaceDilate), FaceDilate);
        EnableShadow = IOUtils.ReadFx(token, nameof(EnableShadow), EnableShadow);
        ShadowColor = IOUtils.ReadFx(token, nameof(ShadowColor), ShadowColor);
        ShadowOffset = IOUtils.ReadFx(token, nameof(ShadowOffset), ShadowOffset);
        if (!ShadowOffset.UseFx && ((Mathf.Approximately(ShadowOffset.Value.x, 0.5f)
                && Mathf.Approximately(ShadowOffset.Value.y, -0.5f))
            || (Mathf.Approximately(ShadowOffset.Value.x, 0.25f)
                && Mathf.Approximately(ShadowOffset.Value.y, -0.25f)))) {
            ShadowOffset.Value = new Vector2(0.75f, -0.75f);
        }
        ShadowDilate = IOUtils.ReadFx(token, nameof(ShadowDilate), ShadowDilate);
        ShadowSoftness = IOUtils.ReadFx(token, nameof(ShadowSoftness), ShadowSoftness);
        OverFlowMode = IOUtils.ReadFx(token, nameof(OverFlowMode), OverFlowMode);
        OutlineSoftness = IOUtils.ReadFx(token, nameof(OutlineSoftness), OutlineSoftness);
        AutoSize = IOUtils.ReadFx(token, nameof(AutoSize), AutoSize);
        FontKey = IOUtils.ReadFx(token, nameof(FontKey), FontKey);
        SpriteKey = IOUtils.ReadFx(token, nameof(SpriteKey), SpriteKey);
        FontSizeRange = IOUtils.ReadFx(token, nameof(FontSizeRange), FontSizeRange);
    }

    // Old files store the wrapping mode as an enum name ("Normal", "NoWrap", ...);
    // the field is now int-based for old-TMP compatibility, so migrate on read.
    private static FxValue<int> ReadWrappingMode(JToken token, string key, FxValue<int> fallback) {
        if (token is JObject obj && obj.TryGetValue(key, out var child)) {
            obj[key] = MigrateWrappingToken(child);
        }
        return IOUtils.ReadFx(token, key, fallback);
    }

    private static JToken MigrateWrappingToken(JToken child) {
        if (child is JValue value && value.Type == JTokenType.String) {
            return new JValue(TmpCompat.FromName(value.Value<string>(), TmpCompat.Normal));
        }
        if (child is JObject fx && fx.TryGetValue("Value", out var inner)
            && inner is JValue innerValue && innerValue.Type == JTokenType.String) {
            fx["Value"] = new JValue(TmpCompat.FromName(innerValue.Value<string>(), TmpCompat.Normal));
        }
        return child;
    }

    public TextMeshProUGUISettings Copy() {
        return new TextMeshProUGUISettings {
            ComponentEnabled = ComponentEnabled?.Copy(),
            Text = Text?.Copy(),
            Color = Color?.Copy(),
            FontKey = FontKey?.Copy(),
            SpriteKey = SpriteKey?.Copy(),
            FontSize = FontSize?.Copy(),
            RichText = RichText?.Copy(),
            Alignment = Alignment?.Copy(),
            TextWrappingMode = TextWrappingMode?.Copy(),
            LineSpacing = LineSpacing?.Copy(),
            CharacterSpacing = CharacterSpacing?.Copy(),
            WordSpacing = WordSpacing?.Copy(),
            EnableOutline = EnableOutline?.Copy(),
            OutlineColor = OutlineColor?.Copy(),
            OutlineWidth = OutlineWidth?.Copy(),
            FaceDilate = FaceDilate?.Copy(),
            EnableShadow = EnableShadow?.Copy(),
            ShadowColor = ShadowColor?.Copy(),
            ShadowOffset = ShadowOffset?.Copy(),
            ShadowDilate = ShadowDilate?.Copy(),
            ShadowSoftness = ShadowSoftness?.Copy(),
            OverFlowMode = OverFlowMode?.Copy(),
            OutlineSoftness = OutlineSoftness?.Copy(),
            AutoSize = AutoSize?.Copy(),
            FontSizeRange = FontSizeRange?.Copy()
        };
    }
}
