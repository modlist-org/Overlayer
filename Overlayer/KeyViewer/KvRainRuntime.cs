using Newtonsoft.Json.Linq;
using O5Kit.Core;
using Overlayer.Core;
using Overlayer.IO.User;
using Overlayer.Overlay;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace Overlayer.KeyViewer;

/// <summary>Persists the original KeyViewer rain configuration and installs the runtime renderer.</summary>
public static class KvRainStore {
    private static string Folder => Path.Combine(MainCore.Paths.ModulePath, "KeyViewer", "Rain");

    public static void SaveAndAttach(OvCanvas canvas, KvProfile profile, string sourcePath,
        bool importImages, Dictionary<string, string> refMap, bool includeCountText) {
        if (canvas == null || profile == null) return;
        var entries = new JArray();
        string prefix = canvas.Config.Name.Value;
        for (int i = 0; i < profile.Keys.Count; i++) {
            var key = profile.Keys[i];
            if (!key.RainEnabled) continue;
            var images = ResolveRainImages(key.RainToken, key.DisplayName, sourcePath, importImages, refMap, prefix);
            bool tall = includeCountText && key.EnableCountText;
            entries.Add(new JObject {
                ["Index"] = i,
                ["Code"] = key.IsDummy ? string.Empty : key.Code,
                ["Size"] = new JArray(100f * key.KeyScale.Released.x, (tall ? 150f : 100f) * key.KeyScale.Released.y),
                ["Rain"] = key.RainToken.DeepClone(),
                ["Images"] = images
            });
        }

        string path = SidecarPath(canvas.Config.Name.Value);
        if (entries.Count == 0) {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            return;
        }
        Directory.CreateDirectory(Folder);
        IO.Utility.AtomicFile.WriteAllText(path, new JObject {
            ["KeySpacing"] = profile.KeySpacing,
            ["Entries"] = entries
        }.ToString());
        Attach(canvas, path);
    }

    public static void AttachExisting(IEnumerable<OvCanvas> canvases) {
        if (canvases == null) return;
        foreach (var canvas in canvases) {
            if (canvas == null) continue;
            string path = SidecarPath(canvas.Config.Name.Value);
            Attach(canvas, path);
        }
    }

    private static void Attach(OvCanvas canvas, string path) {
        if (!File.Exists(path) || canvas.OvObjects.Count == 0) return;
        try {
            var root = JObject.Parse(File.ReadAllText(path));
            if (root["Entries"] is not JArray entries) return;
            float spacing = ReadFloat(root["KeySpacing"], 10f);
            var viewer = canvas.OvObjects[0];
            foreach (var entry in entries.OfType<JObject>()) {
                int index = ReadInt(entry["Index"], -1);
                if (index < 0 || index >= viewer.Children.Count) continue;
                var key = viewer.Children[index];
                var controller = key.GameObject.GetComponent<KvRainController>();
                if (controller == null) controller = key.GameObject.AddComponent<KvRainController>();
                controller.Initialize(entry, spacing);
            }
        } catch (Exception e) {
            MainCore.Log.Wrn($"[KeyViewer] Could not restore rain for '{canvas.Config.Name.Value}': {e.Message}");
        }
    }

    private static JArray ResolveRainImages(JObject rain, string keyName, string sourcePath,
        bool importImages, Dictionary<string, string> refMap, string prefix) {
        var images = new JArray();
        if (rain?["RainImages"] is not JArray source) return images;
        foreach (var item in source.OfType<JObject>()) {
            int count = Math.Max(0, ReadInt(item["Count"], 0));
            string raw = item["Image"]?.Value<string>();
            string spriteKey = ResolveRainSprite(raw, keyName, sourcePath, importImages, refMap, prefix);
            for (int i = 0; i < count; i++) {
                images.Add(new JObject {
                    ["SpriteKey"] = spriteKey ?? string.Empty,
                    ["Roundness"] = ReadFloat(item["Roundness"], 0f)
                });
            }
        }
        return images;
    }

    private static string ResolveRainSprite(string raw, string keyName, string sourcePath,
        bool importImages, Dictionary<string, string> refMap, string prefix) {
        if (!importImages || string.IsNullOrWhiteSpace(raw)) return null;
        try {
            string file = KvPath.FileName(raw);
            string normalized = KvPath.Normalize(raw);
            if (refMap != null
                && (refMap.TryGetValue(normalized, out var refKey)
                    || refMap.TryGetValue(file, out refKey))) return refKey;
            string path = KvPath.Expand(raw, sourcePath);
            if (!File.Exists(path)) return null;
            return KvResources.ImportImageBytes(prefix,
                keyName + "_Rain_" + KvPath.FileNameWithoutExtension(file), File.ReadAllBytes(path), null);
        } catch {
            return null;
        }
    }

    public static void MoveSidecar(string oldCanvasName, string newCanvasName) {
        try {
            string oldPath = SidecarPath(oldCanvasName);
            string newPath = SidecarPath(newCanvasName);
            if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return;
            if (!File.Exists(oldPath) || File.Exists(newPath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(newPath));
            File.Move(oldPath, newPath);
        } catch { }
    }

    private static string SidecarPath(string canvasName) {
        var invalid = Path.GetInvalidFileNameChars();
        string safe = canvasName ?? "KeyViewer";
        foreach (char c in invalid) safe = safe.Replace(c, '_');
        return Path.Combine(Folder, safe + ".json");
    }

    internal static float ReadFloat(JToken token, float fallback) {
        try { return token?.Value<float>() ?? fallback; } catch { return fallback; }
    }

    internal static int ReadInt(JToken token, int fallback) {
        try { return token?.Value<int>() ?? fallback; } catch { return fallback; }
    }
}

#if ML && IL2CPP
[MelonLoader.RegisterTypeInIl2Cpp]
public sealed class KvRainController : MonoBehaviour {
    public KvRainController(IntPtr ptr) : base(ptr) { }
#else
public sealed class KvRainController : MonoBehaviour {
#endif
    private sealed class Particle {
        public RectTransform Rect;
        public Image Image;
        public KvRainGradient Gradient;
        public bool Active;
        public bool Stretching;
        public Vector2 Position;
        public Vector2 Size;
        public Vector2 StartOffset, TargetOffset;
        public Vector3 StartScale, TargetScale, StartRotation, TargetRotation;
        public Color StartColor, TargetColor;
        public float StyleStart;
        public EaseSet Eases;
        // Own buffers, rewritten in place. TargetGradient points at the shared config: read only.
        public readonly KvGColor StartGradient = new KvGColor();
        public readonly KvGColor CurrentGradient = new KvGColor();
        public KvGColor TargetGradient;
        // Every animation has reached its end, so only the position still changes.
        public bool StyleSettled;
    }

    private struct RainSprite {
        public string Key;
        public Sprite Source, Rounded;
    }

    private readonly struct EaseSet(KvEase offset, KvEase scale, KvEase rotation, KvEase color) {
        public readonly O5Ease Offset = KeyViewerInput.ParseEase(offset.Type), Scale = KeyViewerInput.ParseEase(scale.Type),
            Rotation = KeyViewerInput.ParseEase(rotation.Type), Color = KeyViewerInput.ParseEase(color.Type);
        public readonly float OffsetDuration = offset.Duration, ScaleDuration = scale.Duration,
            RotationDuration = rotation.Duration, ColorDuration = color.Duration;
        public readonly float Longest = Math.Max(Math.Max(offset.Duration, scale.Duration), Math.Max(rotation.Duration, color.Duration));
    }

    private RectTransform keyRect;
    private RectTransform maskRect;
    private RectMask2D mask;
    private Image maskImage;
    private readonly List<Particle> pool = new();
    private readonly Stack<Particle> free = new();
    private RainSprite[] sprites = [];
    private EaseSet releasedEases, pressedEases;
    private string keyCode;
    private Vector2 keySize;
    private float spacing;
    private int poolSize;
    private float speedReleased, speedPressed;
    private float lengthReleased, lengthPressed;
    private int softnessReleased, softnessPressed;
    private float roundness;
    private string direction = "Up";
    private string displayMode = "Sequential";
    private string maskPivot = "MiddleCenter";
    private string maskAnchor = "MiddleCenter";
    private KvMotion2 rainOffset = new KvMotion2(Vector2.zero);
    private KvMotion2 rainScale = new KvMotion2(Vector2.one);
    private KvMotion3 rainRotation = new KvMotion3(Vector3.zero);
    private KvMotionColor rainColor = new KvMotionColor();
    private int nextSprite;
    private bool previousPressed;
    private bool initialized;
    private MotionArguments maskOffsetX, maskOffsetY;
    // The setter makes every child recalculate its clipping, even for the same value.
    private int maskSoftness;
    private Vector2 maskSize = new(float.NaN, float.NaN);
    // The last requested position and what the transform made of it.
    private Vector3 maskTarget = new(float.NaN, float.NaN), maskPlaced;

    // KV_EaseScalar takes strings; made once, not every frame.
    private readonly struct MotionArguments(string slot, float released, float pressed, KvEase releasedEase, KvEase pressedEase) {
        private readonly string slot = slot;
        private readonly string released = Text(released), pressed = Text(pressed);
        private readonly string releasedDuration = Text(releasedEase.Duration), pressedDuration = Text(pressedEase.Duration);
        private readonly string releasedEase = releasedEase.Type, pressedEase = pressedEase.Type;
        private readonly bool constant = released == pressed;
        private readonly float value = released;

        private static string Text(float value) => value.ToString("R", CultureInfo.InvariantCulture);

        public float Evaluate(string keyCode) => constant ? value : (float)KeyViewerInput.EaseScalar(keyCode, slot, released, pressed,
            pressedDuration, pressedEase, releasedDuration, releasedEase);
    }

    public void Initialize(JObject entry, float keySpacing) {
        if (initialized || entry == null) return;
        keyRect = transform as RectTransform;
        if (keyRect == null || entry["Rain"] is not JObject rainData) return;
        spacing = keySpacing;
        keyCode = entry["Code"]?.Value<string>() ?? string.Empty;
        // KeyViewer derives rain geometry from the live key size (100x100/150
        // scaled by the key's own scale). Read it live so stale sidecars or
        // manual inspector edits can never desync the rain start; the sidecar
        // Size stays as a fallback for degenerate (zero-scale) key rects.
        Vector2 ks = keyRect.localScale;
        bool tall = transform.Find("CountText") != null;
        Vector2 live = new Vector2(100f * ks.x, (tall ? 150f : 100f) * ks.y);
        if (live.x != 0f && live.y != 0f) {
            keySize = live;
        } else if (entry["Size"] is JArray size && size.Count >= 2) {
            keySize = new Vector2(size[0].Value<float>(), size[1].Value<float>());
        } else if (transform.Find("Background") is RectTransform bgRect) {
            // Sidecars predating the persisted Size: fall back to the
            // background artwork instead of the (zero-size) key rect.
            keySize = bgRect.rect.size;
        } else {
            keySize = new Vector2(100f, 100f);
        }

        direction = CanonicalDirection(rainData["Direction"]?.Value<string>());
        poolSize = Math.Max(0, KvRainStore.ReadInt(rainData["PoolSize"], 32));
        roundness = KvRainStore.ReadFloat(rainData["Roundness"], 0f);
        displayMode = rainData["ImageDisplayMode"]?.Value<string>() ?? "Sequential";
        (speedReleased, speedPressed) = ReadPair(rainData["Speed"], 400f);
        (lengthReleased, lengthPressed) = ReadPair(rainData["Length"], 400f);
        (softnessReleased, softnessPressed) = ReadIntPair(rainData["Softness"], 100);

        var objConfig = rainData["ObjectConfig"];
        var vec = objConfig?["VectorConfig"];
        if (vec != null) {
            rainOffset = KvMotion2.FromToken(vec["Offset"], Vector2.zero);
            rainScale = KvMotion2.FromToken(vec["Scale"], Vector2.one);
            rainRotation = KvMotion3.FromToken(vec["Rotation"], Vector3.zero);
            maskPivot = vec["Pivot"]?.Value<string>() ?? maskPivot;
            maskAnchor = vec["Anchor"]?.Value<string>() ?? maskAnchor;
        }
        rainColor = ReadColorMotion(objConfig?["Color"]);
        maskOffsetX = new MotionArguments("rain.mask.offset.x", rainOffset.Released.x, rainOffset.Pressed.x,
            rainOffset.ReleasedEase, rainOffset.PressedEase);
        maskOffsetY = new MotionArguments("rain.mask.offset.y", rainOffset.Released.y, rainOffset.Pressed.y,
            rainOffset.ReleasedEase, rainOffset.PressedEase);

        releasedEases = new EaseSet(rainOffset.ReleasedEase, rainScale.ReleasedEase, rainRotation.ReleasedEase, rainColor.ReleasedEase);
        pressedEases = new EaseSet(rainOffset.PressedEase, rainScale.PressedEase, rainRotation.PressedEase, rainColor.PressedEase);

        if (entry["Images"] is JArray images) {
            sprites = images.OfType<JObject>().Select(item => new RainSprite { Key = item["SpriteKey"]?.Value<string>() ?? string.Empty }).ToArray();
        }
        if (string.Equals(displayMode, "Random", StringComparison.OrdinalIgnoreCase)) {
            for (int i = sprites.Length - 1; i > 0; i--) {
                int j = UnityEngine.Random.Range(0, i + 1);
                (sprites[i], sprites[j]) = (sprites[j], sprites[i]);
            }
        }
        // Rounding a sprite is slow: do it now instead of on the first press.
        for (int i = 0; i < sprites.Length; i++) ResolveSprite(i);

        CreateMask();
        for (int i = 0; i < poolSize; i++) pool.Add(CreateParticle(i));
        for (int i = poolSize - 1; i >= 0; i--) free.Push(pool[i]);
        previousPressed = false;
        initialized = true;
        UpdateMask(false);
    }

    private void CreateMask() {
        var go = new GameObject("KeyViewer Rain Mask");
        go.transform.SetParent(keyRect, false);
        go.transform.SetAsFirstSibling();
        maskRect = go.AddComponent<RectTransform>();
        // Moving rain then rebuilds only this canvas, not the key's. It keeps its place in
        // the hierarchy's draw order as long as overrideSorting stays off.
        O5ColorSpace.Track(go.AddComponent<Canvas>(), fallbackBgLuma: 0.30f);
        SetMaskAnchor();
        maskImage = go.AddComponent<Image>();
        maskImage.color = new Color(1f, 1f, 1f, 0f);
        maskImage.raycastTarget = false;
        mask = go.AddComponent<RectMask2D>();
    }

    private Particle CreateParticle(int index) {
        var go = new GameObject("KeyViewer Rain " + index);
        go.transform.SetParent(maskRect, false);
        var rect = go.AddComponent<RectTransform>();
        var image = go.AddComponent<Image>();
        image.raycastTarget = false;
        image.color = rainColor.Released.TopLeft.ToUnity();
        image.type = Image.Type.Simple;
        var gradient = go.AddComponent<KvRainGradient>();
        gradient.Set(rainColor.Released);
        // Unused rain only turns its image off: toggling the whole object costs more.
        image.enabled = false;
        var particle = new Particle {
            Rect = rect,
            Image = image,
            Gradient = gradient,
            StartOffset = rainOffset.Released,
            TargetOffset = rainOffset.Released,
            StartScale = new Vector3(rainScale.Released.x, rainScale.Released.y, 1f),
            TargetScale = new Vector3(rainScale.Released.x, rainScale.Released.y, 1f),
            StartRotation = rainRotation.Released,
            TargetRotation = rainRotation.Released,
            StartColor = rainColor.Released.TopLeft.ToUnity(),
            TargetColor = rainColor.Released.TopLeft.ToUnity(),
            TargetGradient = rainColor.Released
        };
        LerpGradient(rainColor.Released, rainColor.Released, 0f, particle.StartGradient);
        return particle;
    }

    private void Update() {
        if (!initialized || keyRect == null) return;
        bool pressed = !string.IsNullOrEmpty(keyCode) && KeyViewerInput.IsKeyHeld(keyCode);
        if (!pressed && !previousPressed && free.Count == pool.Count) return;
        UpdateMask(pressed);
        if (pressed != previousPressed) {
            if (pressed) Spawn(pressed);
            else {
                foreach (var particle in pool) {
                    if (particle.Active && particle.Stretching) {
                        particle.Stretching = false;
                        SetStyle(particle, false);
                    }
                }
            }
            previousPressed = pressed;
        }

        float deltaTime = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        float speed = pressed ? speedPressed : speedReleased;
        for (int i = pool.Count - 1; i >= 0; i--) {
            var particle = pool[i];
            if (!particle.Active) continue;
            if (!IsVisible(particle)) {
                particle.Active = false;
                particle.Image.enabled = false;
                free.Push(particle);
                continue;
            }

            float travel = deltaTime * speed;
            Vector2 delta = DirectionDelta(travel);
            if (particle.Stretching) {
                particle.Size += new Vector2(Mathf.Abs(delta.x), Mathf.Abs(delta.y));
                particle.Position += delta * 0.5f;
                particle.Rect.sizeDelta = particle.Size;
            } else {
                particle.Position += delta;
            }
            UpdateStyle(particle);
        }
    }

    private void Spawn(bool pressed) {
        // Mirrors EnsurePool.Get: grow past PoolSize when everything is alive.
        Particle particle;
        if (free.Count > 0) {
            particle = free.Pop();
        } else {
            particle = CreateParticle(pool.Count);
            pool.Add(particle);
        }
        particle.Active = true;
        particle.Stretching = true;
        particle.Image.sprite = NextSprite();
        particle.Image.enabled = true;
        particle.Size = InitialSize(pressed);
        particle.Position = InitialPosition(pressed);
        particle.Rect.sizeDelta = particle.Size;
        particle.StyleStart = Time.unscaledTime;
        SetStyle(particle, true);
        UpdateStyle(particle);
    }

    private Sprite NextSprite() {
        if (sprites.Length == 0) return null;
        int index = nextSprite;
        nextSprite = (index + 1) % sprites.Length;
        return ResolveSprite(index);
    }

    // Rounds again only when the user resource behind the key was replaced or unloaded.
    private Sprite ResolveSprite(int index) {
        ref var slot = ref sprites[index];
        Sprite source = UserResourceManager.Spr.TryGet(slot.Key, out var value) ? value.sprite : null;
        if (slot.Rounded == null || !ReferenceEquals(source, slot.Source)) {
            slot.Source = source;
            slot.Rounded = KvRainSpriteCache.Get(source, roundness);
        }
        return slot.Rounded;
    }

    private void UpdateMask(bool pressed) {
        int soft = pressed ? softnessPressed : softnessReleased;
        float width = keySize.x;
        float height = keySize.y;
        Vector2 maskScale = pressed ? rainScale.Pressed : rainScale.Released;
        Vector2 maskOffset = new Vector2(maskOffsetX.Evaluate(keyCode), maskOffsetY.Evaluate(keyCode));
        if (direction == "Up" || direction == "Down") {
            SetMaskSize(new Vector2(
                maskScale.x > 0f ? keySize.x * maskScale.x : keySize.x,
                soft + (pressed ? lengthPressed : lengthReleased)));
            if (soft != maskSoftness) mask.softness = new Vector2Int(0, soft);
            float y = direction == "Up" ? height / 2f - soft + spacing : -(height / 2f - soft + spacing);
            // KeyViewer assigns the mask world position (offset + key world
            // position), not a parent-space position, so rotated or scaled
            // keys place the mask identically.
            SetMaskPosition(keyRect.position + new Vector3(0f + maskOffset.x, y + maskOffset.y, 0f));
        } else {
            SetMaskSize(new Vector2(
                soft + (pressed ? lengthPressed : lengthReleased),
                maskScale.y > 0f ? keySize.y * maskScale.y : keySize.y));
            if (soft != maskSoftness) mask.softness = new Vector2Int(soft, 0);
            float x = direction == "Right" ? width / 2f - soft + spacing : -(width / 2f - soft + spacing);
            SetMaskPosition(keyRect.position + new Vector3(x + maskOffset.x, 0f + maskOffset.y, 0f));
        }
        maskSoftness = soft;
    }

    private void SetMaskSize(Vector2 size) {
        if (size.Equals(maskSize)) return;
        maskSize = size;
        maskRect.sizeDelta = size;
    }

    // Reads the position back: a rotated or scaled key moves the mask without changing the target.
    private void SetMaskPosition(Vector3 target) {
        if (target.Equals(maskTarget) && maskRect.position.Equals(maskPlaced)) return;
        maskRect.position = maskTarget = target;
        maskPlaced = maskRect.position;
    }

    private static string CanonicalDirection(string raw) {
        // KeyViewer Direction enums serialize canonically, but accept any
        // casing; anything unparseable falls back to Up like a fresh config.
        if (string.Equals(raw, "Down", StringComparison.OrdinalIgnoreCase)) return "Down";
        if (string.Equals(raw, "Left", StringComparison.OrdinalIgnoreCase)) return "Left";
        if (string.Equals(raw, "Right", StringComparison.OrdinalIgnoreCase)) return "Right";
        if (string.Equals(raw, "Up", StringComparison.OrdinalIgnoreCase)) return "Up";
        return "Up";
    }

    private void SetMaskAnchor() {
        switch (direction) {
            case "Down":
                maskRect.anchorMin = maskRect.anchorMax = new Vector2(0.5f, 1f);
                maskRect.pivot = new Vector2(0.5f, 1f);
                break;
            case "Left":
                maskRect.anchorMin = maskRect.anchorMax = new Vector2(1f, 0.5f);
                maskRect.pivot = new Vector2(1f, 0.5f);
                break;
            case "Right":
                maskRect.anchorMin = maskRect.anchorMax = new Vector2(0f, 0.5f);
                maskRect.pivot = new Vector2(0f, 0.5f);
                break;
            default:
                maskRect.anchorMin = maskRect.anchorMax = new Vector2(0.5f, 0f);
                maskRect.pivot = new Vector2(0.5f, 0f);
                break;
        }

        if (maskPivot != "MiddleCenter") maskRect.pivot = PivotValue(maskPivot, maskRect.pivot);
        if (maskAnchor != "MiddleCenter") SetAnchor(maskAnchor);
    }

    private Vector2 InitialSize(bool pressed) {
        Vector2 scale = pressed ? rainScale.Pressed : rainScale.Released;
        float sx = scale.x;
        float sy = scale.y;
        if (direction == "Up" || direction == "Down") {
            return new Vector2(sx > 0f ? keySize.x * sx : keySize.x, 0f);
        }
        return new Vector2(0f, sy > 0f ? keySize.y * sy : keySize.y);
    }

    private Vector2 InitialPosition(bool pressed) {
        int softness = pressed ? softnessPressed : softnessReleased;
        if (direction == "Up") return new Vector2(0f, -maskRect.sizeDelta.y / 2f + softness);
        if (direction == "Down") return new Vector2(0f, maskRect.sizeDelta.y / 2f - softness);
        if (direction == "Left") return new Vector2(maskRect.sizeDelta.x / 2f - softness, 0f);
        return new Vector2(-maskRect.sizeDelta.x / 2f + softness, 0f);
    }

    private bool IsVisible(Particle p) {
        float length = previousPressed ? lengthPressed : lengthReleased;
        if (direction == "Up") return p.Position.y - p.Size.y <= length;
        if (direction == "Down") return -p.Position.y - p.Size.y <= length;
        if (direction == "Left") return -p.Position.x - p.Size.x <= length;
        return p.Position.x - p.Size.x <= length;
    }

    private Vector2 DirectionDelta(float distance) {
        if (direction == "Down") return new Vector2(0f, -distance);
        if (direction == "Left") return new Vector2(-distance, 0f);
        if (direction == "Right") return new Vector2(distance, 0f);
        return new Vector2(0f, distance);
    }

    private void SetAnchor(string anchor) {
        switch (anchor) {
            case "TopLeft": SetAnchors(new Vector2(0, 1), new Vector2(0, 1)); break;
            case "TopCenter": SetAnchors(new Vector2(.5f, 1), new Vector2(.5f, 1)); break;
            case "TopRight": SetAnchors(new Vector2(1, 1), new Vector2(1, 1)); break;
            case "MiddleLeft": SetAnchors(new Vector2(0, .5f), new Vector2(0, .5f)); break;
            case "MiddleRight": SetAnchors(new Vector2(1, .5f), new Vector2(1, .5f)); break;
            case "BottomLeft": SetAnchors(Vector2.zero, Vector2.zero); break;
            case "BottomCenter": SetAnchors(new Vector2(.5f, 0), new Vector2(.5f, 0)); break;
            case "BottomRight": SetAnchors(new Vector2(1f, 0), new Vector2(1f, 0)); break;
            case "HorizontalStretchTop": SetAnchors(new Vector2(0, 1), Vector2.one); break;
            case "HorizontalStretchMiddle": SetAnchors(new Vector2(0, .5f), new Vector2(1, .5f)); break;
            case "HorizontalStretchBottom": SetAnchors(Vector2.zero, new Vector2(1, 0)); break;
            case "VerticalStretchLeft": SetAnchors(Vector2.zero, new Vector2(0, 1)); break;
            case "VerticalStretchCenter": SetAnchors(new Vector2(.5f, 0), new Vector2(.5f, 1)); break;
            case "VerticalStretchRight": SetAnchors(new Vector2(1, 0), Vector2.one); break;
            case "FullStretch": SetAnchors(Vector2.zero, Vector2.one); break;
        }
        // Raw flag values resolve exactly like the original switch; anything
        // else (including "None") leaves the direction anchors untouched.
        // NOTE: MiddleCenter intentionally has no case above, mirroring the
        // original extension (no case → anchors untouched).
        if (!string.IsNullOrEmpty(anchor) && int.TryParse(anchor.Trim(), out int flags)
            && (flags == 17 || flags == 18 || flags == 20 || flags == 33 || flags == 34 || flags == 36
                || flags == 65 || flags == 66 || flags == 68 || flags == 24 || flags == 40 || flags == 72
                || flags == 129 || flags == 130 || flags == 132 || flags == 136)) {
            KvImporter.KvAnchorToMinMax(flags, out Vector2 min, out Vector2 max);
            SetAnchors(min, max);
        }
    }

    private void SetAnchors(Vector2 min, Vector2 max) {
        maskRect.anchorMin = min;
        maskRect.anchorMax = max;
    }

    private static Vector2 PivotValue(string pivot, Vector2 fallback) {
        // NOTE: MiddleCenter intentionally absent, mirroring the original
        // (it skips the override entirely, keeping the direction pivot).
        var table = new Dictionary<string, Vector2>(StringComparer.OrdinalIgnoreCase) {
            ["TopLeft"] = new Vector2(0, 1), ["TopCenter"] = new Vector2(.5f, 1), ["TopRight"] = Vector2.one,
            ["MiddleLeft"] = new Vector2(0, .5f), ["MiddleRight"] = new Vector2(1, .5f),
            ["BottomLeft"] = Vector2.zero, ["BottomCenter"] = new Vector2(.5f, 0), ["BottomRight"] = new Vector2(1, 0),
        };
        if (!string.IsNullOrEmpty(pivot) && table.TryGetValue(pivot.Trim(), out var named)) return named;
        // Raw flag values (e.g. "None"/"0") follow GetPivot: unlisted combos
        // collapse to zero, exactly like the original default branch.
        if (string.Equals(pivot?.Trim(), "None", StringComparison.OrdinalIgnoreCase)) return Vector2.zero;
        if (!string.IsNullOrEmpty(pivot) && int.TryParse(pivot.Trim(), out int flags)) return KvImporter.MapPivot(flags);
        return fallback;
    }

    private void SetStyle(Particle particle, bool pressed) {
        float now = Time.unscaledTime;
        var current = CurrentStyle(particle, now);
        LerpGradient(particle.StartGradient, particle.TargetGradient, ColorProgress(particle, now), particle.StartGradient);
        particle.StartOffset = current.offset;
        particle.StartScale = current.scale;
        particle.StartRotation = current.rotation;
        particle.StartColor = current.color;
        particle.TargetOffset = pressed ? rainOffset.Pressed : rainOffset.Released;
        var scale = pressed ? rainScale.Pressed : rainScale.Released;
        particle.TargetScale = new Vector3(scale.x, scale.y, 1f);
        particle.TargetRotation = pressed ? rainRotation.Pressed : rainRotation.Released;
        var color = pressed ? rainColor.Pressed : rainColor.Released;
        particle.TargetColor = color.TopLeft.ToUnity();
        particle.TargetGradient = color;
        particle.StyleStart = now;
        particle.StyleSettled = false;
        particle.Eases = pressed ? pressedEases : releasedEases;
    }

    private (Vector2 offset, Vector3 scale, Vector3 rotation, Color color) CurrentStyle(Particle particle, float now) {
        return (
            Vector2.Lerp(particle.StartOffset, particle.TargetOffset, Progress(now, particle.Eases.OffsetDuration, particle.Eases.Offset, particle.StyleStart)),
            Vector3.Lerp(particle.StartScale, particle.TargetScale, Progress(now, particle.Eases.ScaleDuration, particle.Eases.Scale, particle.StyleStart)),
            Vector3.Lerp(particle.StartRotation, particle.TargetRotation, Progress(now, particle.Eases.RotationDuration, particle.Eases.Rotation, particle.StyleStart)),
            Color.Lerp(particle.StartColor, particle.TargetColor, ColorProgress(particle, now))
        );
    }

    private static float ColorProgress(Particle particle, float now) =>
        Progress(now, particle.Eases.ColorDuration, particle.Eases.Color, particle.StyleStart);

    private void UpdateStyle(Particle particle) {
        // KeyViewer never adds the rain ObjectConfig offset to the particle
        // position (it only drives the mask), so Position goes through raw.
        particle.Rect.anchoredPosition = particle.Position;
        if (particle.StyleSettled) return;
        float now = Time.unscaledTime;
        var style = CurrentStyle(particle, now);
        particle.StyleSettled = now - particle.StyleStart >= particle.Eases.Longest;
        particle.Rect.localScale = style.scale;
        particle.Rect.localRotation = Quaternion.Euler(style.rotation);
        // Unity rebuilds the mesh itself when the size, sprite or color changes, so
        // only a changing gradient has to ask for it.
        LerpGradient(particle.StartGradient, particle.TargetGradient, ColorProgress(particle, now), particle.CurrentGradient);
        if (particle.CurrentGradient.GradientEnabled) particle.Gradient.Set(particle.CurrentGradient);
        particle.Image.color = particle.CurrentGradient.GradientEnabled ? Color.white : style.color;
    }

    private static float Progress(float now, float duration, O5Ease ease, float start) {
        if (duration <= 0f) return 1f;
        return KeyViewerInput.EvaluateEase(ease, Mathf.Clamp01((now - start) / duration));
    }

    // result may be a or b itself. Imported gradients share one KvColor between corners, so the
    // values are copied and never the corner objects.
    private static void LerpGradient(KvGColor a, KvGColor b, float t, KvGColor result) {
        Lerp(a.TopLeft, b.TopLeft, t, result.TopLeft);
        Lerp(a.TopRight, b.TopRight, t, result.TopRight);
        Lerp(a.BottomLeft, b.BottomLeft, t, result.BottomLeft);
        Lerp(a.BottomRight, b.BottomRight, t, result.BottomRight);
        result.GradientEnabled = a.GradientEnabled || b.GradientEnabled;
    }

    private static void Lerp(KvColor a, KvColor b, float t, KvColor result) {
        result.R = Mathf.Lerp(a.R, b.R, t);
        result.G = Mathf.Lerp(a.G, b.G, t);
        result.B = Mathf.Lerp(a.B, b.B, t);
        result.A = Mathf.Lerp(a.A, b.A, t);
    }

    private static (float released, float pressed) ReadPair(JToken node, float fallback) {
        float released = KvRainStore.ReadFloat(node?["Released"], fallback);
        float pressed = KvRainStore.ReadFloat(node?["Pressed"], released);
        return (released, pressed);
    }

    private static (int released, int pressed) ReadIntPair(JToken node, int fallback) {
        int released = KvRainStore.ReadInt(node?["Released"], fallback);
        int pressed = KvRainStore.ReadInt(node?["Pressed"], released);
        return (released, pressed);
    }

    private static KvMotionColor ReadColorMotion(JToken token) {
        var motion = new KvMotionColor();
        if (token == null) return motion;
        motion.Released = token["Released"] != null ? KvGColor.FromToken(token["Released"]) : motion.Released;
        motion.Pressed = token["Pressed"] != null ? KvGColor.FromToken(token["Pressed"]) : motion.Released;
        motion.PressedEase = KvEase.FromToken(token, "Pressed");
        motion.ReleasedEase = KvEase.FromToken(token, "Released");
        return motion;
    }
}

#if ML && IL2CPP
[MelonLoader.RegisterTypeInIl2Cpp]
#endif
public sealed class KvRainGradient : BaseMeshEffect {
#if ML && IL2CPP
    public KvRainGradient(IntPtr ptr) : base(ptr) { }
#endif
    private KvGColor color = new KvGColor();

    public void Set(KvGColor value) {
        color = value ?? new KvGColor();
        if (graphic != null) graphic.SetVerticesDirty();
    }

    public override void ModifyMesh(VertexHelper vh) {
        if (!IsActive() || vh == null || !color.GradientEnabled) return;
        Rect rect = graphic.rectTransform.rect;
        float width = Mathf.Max(rect.width, 0.0001f);
        float height = Mathf.Max(rect.height, 0.0001f);
        Color topLeft = color.TopLeft.ToUnity(), topRight = color.TopRight.ToUnity();
        Color bottomLeft = color.BottomLeft.ToUnity(), bottomRight = color.BottomRight.ToUnity();
        UIVertex vertex = default;
        for (int i = 0; i < vh.currentVertCount; i++) {
            vh.PopulateUIVertex(ref vertex, i);
            float x = Mathf.Clamp01((vertex.position.x - rect.xMin) / width);
            float y = Mathf.Clamp01((vertex.position.y - rect.yMin) / height);
            Color tint = Color.Lerp(Color.Lerp(bottomLeft, bottomRight, x), Color.Lerp(topLeft, topRight, x), y);
            vertex.color = new Color32(
                (byte)(vertex.color.r * tint.r),
                (byte)(vertex.color.g * tint.g),
                (byte)(vertex.color.b * tint.b),
                (byte)(vertex.color.a * tint.a));
            vh.SetUIVertex(vertex, i);
        }
    }
}

internal static class KvRainSpriteCache {
    // By source instance (0: none) and roundness in thousandths.
    private static readonly Dictionary<long, Sprite> sprites = new();
    // Sources that cannot be read: retrying throws again on every call.
    private static readonly HashSet<long> failed = new();
    private static readonly List<Texture2D> textures = new();

    public static Sprite Get(Sprite source, float roundness) {
        if (roundness <= 0f) return source;
        long key = ((long)(source != null ? source.GetInstanceID() : 0) << 32) | (uint)Mathf.RoundToInt(roundness * 1000f);
        if (failed.Contains(key)) return source;
        if (sprites.TryGetValue(key, out var cached) && cached != null) return cached;
        try {
            int width = source != null ? Mathf.Max(1, Mathf.RoundToInt(source.rect.width)) : 100;
            int height = source != null ? Mathf.Max(1, Mathf.RoundToInt(source.rect.height)) : 100;
            Color[] pixels;
            if (source != null) {
                Rect sr = source.rect;
                pixels = source.texture.GetPixels(Mathf.RoundToInt(sr.x), Mathf.RoundToInt(sr.y), width, height);
            } else {
                pixels = Enumerable.Repeat(Color.white, width * height).ToArray();
            }

            float radius = Mathf.Clamp(roundness * 90f, 0f, Mathf.Min(width, height) * 0.5f);
            // Only the corner squares can be cut.
            int corner = Mathf.CeilToInt(radius);
            const int samples = 4;
            for (int y = 0; y < height; y++) {
                if (y >= corner && y < height - corner) continue;
                for (int x = 0; x < width; x++) {
                    if (x >= corner && x < width - corner) continue;
                    int coverage = 0;
                    for (int sy = 0; sy < samples; sy++) {
                        for (int sx = 0; sx < samples; sx++) {
                            if (InsideRoundedRect(x + (sx + .5f) / samples, y + (sy + .5f) / samples,
                                width * .5f, height * .5f, width * .5f, height * .5f, radius)) coverage++;
                        }
                    }
                    int i = y * width + x;
                    pixels[i].a *= (float)coverage / (samples * samples);
                }
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true) {
                name = "KeyViewerRuntimeRainRoundness",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            textures.Add(texture);
            var rect = new Rect(0, 0, width, height);
            var pivot = source != null ? source.pivot / new Vector2(width, height) : new Vector2(.5f, .5f);
            float ppu = source != null ? source.pixelsPerUnit : 100f;
            Vector4 border = source != null ? source.border : new Vector4(15, 15, 15, 15);
            var generated = Sprite.Create(texture, rect, pivot, ppu, 0, SpriteMeshType.FullRect, border, false);
            generated.name = "KeyViewerRuntimeRainRoundnessSprite";
            sprites[key] = generated;
            return generated;
        } catch {
            failed.Add(key);
            return source;
        }
    }

    private static bool InsideRoundedRect(float x, float y, float centerX, float centerY, float halfX, float halfY, float radius) {
        float qx = Mathf.Abs(x - centerX) - (halfX - radius);
        float qy = Mathf.Abs(y - centerY) - (halfY - radius);
        float outsideX = Mathf.Max(qx, 0f);
        float outsideY = Mathf.Max(qy, 0f);
        float distance = Mathf.Sqrt(outsideX * outsideX + outsideY * outsideY)
            + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius;
        return distance <= 0f;
    }

    public static void Dispose() {
        foreach (var sprite in sprites.Values) if (sprite != null) UnityEngine.Object.Destroy(sprite);
        foreach (var texture in textures) if (texture != null) UnityEngine.Object.Destroy(texture);
        sprites.Clear();
        failed.Clear();
        textures.Clear();
    }
}
