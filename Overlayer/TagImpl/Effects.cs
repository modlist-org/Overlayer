using O5Kit.Core;
using Overlayer.Tag.Core;
using Overlayer.UI.Easing;
using Overlayer.Utility;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Overlayer.TagImpl;

public static class Effects {
    private sealed class AnimationState {
        internal double Previous;
        internal double Target;
        internal double StartedAt;
    }

    private sealed class AnimationStates {
        internal readonly Dictionary<string, AnimationState> Shared = [];
        // Go away with their tags: a text gets another set whenever those change.
        internal readonly ConditionalWeakTable<LocalTagSet, Dictionary<string, AnimationState>> Local = new();
    }

    private static readonly AnimationStates easedValues = new();
    private static readonly AnimationStates movingValues = new();

    private sealed class ColorRangeMemo {
        internal int ProgressBits;
        internal int MaxLength;
        internal int Rgba;
        internal string Result;
    }

    private static readonly object colorCacheLock = new();
    private static readonly Dictionary<string, (bool ok, Color color, bool hasAlpha)> parsedColors = [];
    private static readonly Dictionary<(string, string), ColorRangeMemo> colorRangeMemos = [];

    // A preset or an inline curve; ease args are strings so tags can carry curve(...) text.
    private readonly struct Ease(O5Ease preset, CustomEase custom) {
        public readonly O5Ease Preset = preset;
        public readonly CustomEase Custom = custom;

        public float Apply(float progress) => Custom != null ? Custom.Evaluate(progress) : EaseValue(progress, Preset);
    }

    private static readonly Dictionary<string, Ease> resolvedEases = [];
    private static int easeCacheVersion = -1;

    private static Ease ResolveEase(string ease) {
        if (string.IsNullOrWhiteSpace(ease)) {
            return new Ease(O5Ease.Linear, null);
        }
        int ver = EaseLibrary.Version;
        lock (resolvedEases) {
            if (easeCacheVersion != ver) {
                resolvedEases.Clear();
                easeCacheVersion = ver;
            }
            if (resolvedEases.TryGetValue(ease, out Ease cached)) {
                return cached;
            }
        }

        string s = ease.Trim();
        Ease resolved;
        if (s.Equals("null", StringComparison.OrdinalIgnoreCase)) {
            resolved = new Ease(O5Ease.Linear, null);
        } else if (Enum.TryParse(s, true, out O5Ease preset) && Enum.IsDefined(typeof(O5Ease), preset)) {
            resolved = new Ease(preset, null);
        } else if (CustomEase.TryParse(s, out CustomEase custom)) {
            resolved = new Ease(O5Ease.Linear, custom);
        } else if (EaseLibrary.TryGet(s, out string saved) && !string.IsNullOrWhiteSpace(saved)) {
            if (CustomEase.TryParse(saved, out CustomEase savedCustom)) {
                resolved = new Ease(O5Ease.Linear, savedCustom);
            } else if (Enum.TryParse(saved.Trim(), true, out O5Ease savedPreset) && Enum.IsDefined(typeof(O5Ease), savedPreset)) {
                resolved = new Ease(savedPreset, null);
            } else {
                resolved = new Ease(O5Ease.Linear, null);
            }
        } else {
            resolved = new Ease(O5Ease.Linear, null);
        }

        lock (resolvedEases) {
            if (easeCacheVersion != ver) {
                resolvedEases.Clear();
                easeCacheVersion = ver;
            }
            if (resolvedEases.Count >= 256) {
                resolvedEases.Clear();
            }
            resolvedEases[ease] = resolved;
        }
        return resolved;
    }

    internal static float EvaluateEase(string ease, float t) => ResolveEase(ease).Apply(Mathf.Clamp01(t));

    [Tag(TagType = TagType.ProcessFormat, Desc = "Smoothly follows a tag value with easing\nEx) {EasedValue:Combo} / {EasedValue(Combo,0,500,OutExpo)}\nargs are comma-separated: tag, digits, milliseconds, ease\nease: preset name, or curve(x,y;...) / lines(x,y;...) / mono(x,y;...) with x in 0..1\nanim(x,y,in,out;...): AnimationCurve keys with slopes\nEx) {EasedValue(Combo,0,500,curve(0,0;0.3,0.8;0.6,1.15;1,1))}")]
    public static double EasedValue(string tagName, int digits = -1, double speed = 500,
        string ease = "Linear") {
        if (!TryReadNumber(tagName, out double value)) {
            return 0;
        }

        AnimationState state = GetState(easedValues, tagName, value);
        double now = UnityEngine.Time.realtimeSinceStartup * 1000d;
        double current = Interpolate(state, now, speed, ResolveEase(ease));
        if (value != state.Target) {
            state.Previous = current;
            state.Target = value;
            state.StartedAt = now;
            current = state.Previous;
        }

        return digits < 0 ? current : Math.Round(current, digits);
    }

    [Tag]
    public static string ColorRange(string tagName, double minimum, double maximum, string minimumHex,
        string maximumHex, string ease = "Linear", int maxLength = -1) {
        if (!TryColorRangeProgress(tagName, minimum, maximum, ResolveEase(ease), out float progress)
            || !TryColor(minimumHex, out Color from, out bool fromAlpha)
            || !TryColor(maximumHex, out Color to, out bool toAlpha)) {
            return string.Empty;
        }

        // Same hex pair + progress + maxLength always yields the same string; reuse it.
        int progressBits;
        unsafe { progressBits = *(int*)&progress; }
        var memoKey = (minimumHex, maximumHex);
        lock (colorCacheLock) {
            if (colorRangeMemos.TryGetValue(memoKey, out ColorRangeMemo memo)
                && memo.ProgressBits == progressBits && memo.MaxLength == maxLength) {
                return memo.Result;
            }
        }

        Color color = Color.LerpUnclamped(from, to, progress);
        int rgba = ToRgba(color);
        lock (colorCacheLock) {
            if (colorRangeMemos.TryGetValue(memoKey, out ColorRangeMemo memo) && memo.Rgba == rgba && memo.MaxLength == maxLength) {
                memo.ProgressBits = progressBits;
                return memo.Result;
            }
        }
        string result = fromAlpha || toAlpha
#if ML && IL2CPP
            ? Overlayer.Compat.HtmlColor.ToHtmlStringRGBA(color)
            : Overlayer.Compat.HtmlColor.ToHtmlStringRGB(color);
#else
            ? ColorUtility.ToHtmlStringRGBA(color)
            : ColorUtility.ToHtmlStringRGB(color);
#endif
        result = maxLength < 0 || result.Length <= maxLength ? result : result[..maxLength];
        lock (colorCacheLock) {
            if (!colorRangeMemos.TryGetValue(memoKey, out ColorRangeMemo memo)) {
                if (colorRangeMemos.Count > 256) {
                    colorRangeMemos.Clear();
                }
                colorRangeMemos[memoKey] = memo = new ColorRangeMemo();
            }
            memo.ProgressBits = progressBits;
            memo.MaxLength = maxLength;
            memo.Rgba = rgba;
            memo.Result = result;
        }
        return result;
    }

    // The bytes ToHtmlString writes, so equal values mean equal text.
    private static int ToRgba(Color color) =>
        (ToByte(color.r) << 24) | (ToByte(color.g) << 16) | (ToByte(color.b) << 8) | ToByte(color.a);

#if ML && IL2CPP
    private static int ToByte(float channel) => Overlayer.Compat.HtmlColor.ToByte(channel);
#else
    private static int ToByte(float channel) => Mathf.Clamp(Mathf.RoundToInt(channel * 255f), 0, 255);
#endif

    private static bool TryColorRangeProgress(string tagName, double minimum, double maximum, Ease ease, out float progress) {
        progress = 0f;
        return TryReadNumber(tagName, out double value) && TryColorRangeProgress(value, minimum, maximum, ease, out progress);
    }

    private static bool TryColorRangeProgress(double value, double minimum, double maximum, Ease ease, out float progress) {
        progress = 0f;
        if (maximum <= minimum) {
            return true;
        }

        progress = ease.Apply(Mathf.Clamp01((float)((value - minimum) / (maximum - minimum))));
        return true;
    }

    [Tag]
    public static double MovingMan(string tagName, double startSize, double endSize, double defaultSize,
        double speed, bool invert = false, string ease = "OutExpo")
        => MovingMan(tagName, startSize, endSize, defaultSize, speed, invert, ResolveEase(ease));

    private static double MovingMan(string tagName, double startSize, double endSize, double defaultSize,
        double speed, bool invert, Ease ease) {
        if (!TryReadNumber(tagName, out double value)) {
            return defaultSize;
        }

        return MovingMan(GetState(movingValues, tagName, value), value, startSize, endSize, defaultSize, speed, invert, ease);
    }

    private static double MovingMan(AnimationState state, double value, double startSize, double endSize, double defaultSize,
        double speed, bool invert, Ease ease) {
        double now = UnityEngine.Time.realtimeSinceStartup * 1000d;
        if (value != state.Target) {
            state.Target = value;
            state.StartedAt = now;
        }

        if (speed <= 0 || now - state.StartedAt >= speed) {
            return defaultSize;
        }

        float progress = Mathf.Clamp01((float)((now - state.StartedAt) / speed));
        float eased = ease.Apply(invert ? 1f - progress : progress);
        return startSize + ((endSize - startSize) * eased);
    }

    /// <summary>
    /// The effect of one component. Names are looked up only when they, the tags or the saved eases change, not every frame.
    /// </summary>
    internal sealed class Bound {
        private string tagName;
        private NumberSource source;
        private object tags;
        private TagCore tag;
        // Shared by every component with this tag, as with the tag {MovingMan}.
        private AnimationState moving;
        private string easeName;
        private int easeVersion = -1;
        private Ease ease;

        public double MovingMan(string tagName, double startSize, double endSize, double defaultSize, double speed, bool invert, string ease) {
            if (!TryRead(tagName, out double value)) {
                return defaultSize;
            }
            moving ??= GetState(movingValues, tagName, value);
            return Effects.MovingMan(moving, value, startSize, endSize, defaultSize, speed, invert, Resolve(ease));
        }

        public bool TryColorRangeProgress(string tagName, double minimum, double maximum, string ease, out float progress) {
            progress = 0f;
            return TryRead(tagName, out double value)
                && Effects.TryColorRangeProgress(value, minimum, maximum, Resolve(ease), out progress);
        }

        private Ease Resolve(string name) {
            int version = EaseLibrary.Version;
            if (version != easeVersion || !string.Equals(name, easeName)) {
                ease = ResolveEase(name);
                easeName = name;
                easeVersion = version;
            }
            return ease;
        }

        private bool TryRead(string name, out double value) {
            value = 0;
            if (name == null) {
                return false;
            }
            if (!string.Equals(name, tagName)) {
                tagName = name;
                source = GetSource(name);
                moving = null;
                tags = null;
            }
            // Read before the tag, so a change in between only makes the next frame look again.
            object snapshot = TagManager.Snapshot;
            if (!ReferenceEquals(snapshot, tags)) {
                tag = null;
                if (source.Valid) {
                    TagManager.TryGet(source.Name, out tag);
                }
                tags = snapshot;
            }
            return tag != null && Effects.TryRead(source, tag, out value);
        }
    }

    private static AnimationState GetState(AnimationStates all, string key, double value) {
        // A text with its own tags (a HUD preview with made-up values) animates on its own.
        var states = LocalTagSet.Current is { } locals ? all.Local.GetOrCreateValue(locals) : all.Shared;
        if (!states.TryGetValue(key, out AnimationState state)) {
            state = new AnimationState {
                Previous = value,
                Target = value,
                StartedAt = UnityEngine.Time.realtimeSinceStartup * 1000d
            };
            states[key] = state;
        }

        return state;
    }

    private static double Interpolate(AnimationState state, double now, double speed, Ease ease) {
        if (speed <= 0) {
            return state.Target;
        }

        float progress = Mathf.Clamp01((float)((now - state.StartedAt) / speed));
        return state.Previous + ((state.Target - state.Previous) * ease.Apply(progress));
    }

    internal static float EaseValue(float progress, O5Ease ease) => ease switch {
        O5Ease.Linear => progress,
        O5Ease.InSine => 1f - Mathf.Cos(progress * (float)Math.PI * 0.5f),
        O5Ease.OutSine => Mathf.Sin(progress * (float)Math.PI * 0.5f),
        O5Ease.InOutSine => -(Mathf.Cos((float)Math.PI * progress) - 1f) * 0.5f,
        O5Ease.InQuad => progress * progress,
        O5Ease.OutQuad => 1f - ((1f - progress) * (1f - progress)),
        O5Ease.InOutQuad => progress < 0.5f ? 2f * progress * progress : 1f - (Mathf.Pow((-2f * progress) + 2f, 2f) / 2f),
        O5Ease.InCubic => progress * progress * progress,
        O5Ease.OutCubic => 1f - Mathf.Pow(1f - progress, 3f),
        O5Ease.InOutCubic => progress < 0.5f ? 4f * progress * progress * progress : 1f - (Mathf.Pow((-2f * progress) + 2f, 3f) / 2f),
        O5Ease.OutExpo => progress >= 1f ? 1f : 1f - Mathf.Pow(2f, -10f * progress),
        O5Ease.OutCirc => Mathf.Sqrt(1f - Mathf.Pow(progress - 1f, 2f)),
        O5Ease.OutBack => 1f + (2.70158f * Mathf.Pow(progress - 1f, 3f)) + (1.70158f * Mathf.Pow(progress - 1f, 2f)),
        O5Ease.InQuart => progress * progress * progress * progress,
        O5Ease.OutQuart => 1f - Mathf.Pow(1f - progress, 4f),
        O5Ease.InOutQuart => progress < 0.5f ? 8f * progress * progress * progress * progress : 1f - Mathf.Pow(-2f * progress + 2f, 4f) / 2f,
        O5Ease.InQuint => progress * progress * progress * progress * progress,
        O5Ease.OutQuint => 1f - Mathf.Pow(1f - progress, 5f),
        O5Ease.InOutQuint => progress < 0.5f ? 16f * progress * progress * progress * progress * progress : 1f - Mathf.Pow(-2f * progress + 2f, 5f) / 2f,
        O5Ease.InExpo => progress <= 0f ? 0f : Mathf.Pow(2f, 10f * progress - 10f),
        O5Ease.InOutExpo => progress <= 0f ? 0f : progress >= 1f ? 1f : progress < 0.5f ? Mathf.Pow(2f, 20f * progress - 10f) / 2f : (2f - Mathf.Pow(2f, -20f * progress + 10f)) / 2f,
        O5Ease.InCirc => 1f - Mathf.Sqrt(1f - progress * progress),
        O5Ease.InOutCirc => progress < 0.5f ? (1f - Mathf.Sqrt(1f - 4f * progress * progress)) / 2f : (Mathf.Sqrt(1f - Mathf.Pow(-2f * progress + 2f, 2f)) + 1f) / 2f,
        O5Ease.InBack => 2.70158f * progress * progress * progress - 1.70158f * progress * progress,
        O5Ease.InOutBack => progress < 0.5f ? 4f * progress * progress * ((3.59491f * 2f * progress) - 2.59491f) / 2f : (Mathf.Pow(2f * progress - 2f, 2f) * ((3.59491f * (2f * progress - 2f)) + 2.59491f) + 2f) / 2f,
        O5Ease.InElastic => progress <= 0f ? 0f : progress >= 1f ? 1f : -Mathf.Pow(2f, 10f * progress - 10f) * Mathf.Sin((10f * progress - 10.75f) * 2.0944f),
        O5Ease.OutElastic => progress <= 0f ? 0f : progress >= 1f ? 1f : Mathf.Pow(2f, -10f * progress) * Mathf.Sin((10f * progress - 0.75f) * 2.0944f) + 1f,
        O5Ease.InOutElastic => progress <= 0f ? 0f : progress >= 1f ? 1f : progress < 0.5f ? -(Mathf.Pow(2f, 20f * progress - 10f) * Mathf.Sin((20f * progress - 11.125f) * 1.39626f)) / 2f : Mathf.Pow(2f, -20f * progress + 10f) * Mathf.Sin((20f * progress - 11.125f) * 1.39626f) / 2f,
        O5Ease.InBounce => 1f - BounceOut(1f - progress),
        O5Ease.OutBounce => BounceOut(progress),
        O5Ease.InOutBounce => progress < 0.5f ? (1f - BounceOut(1f - 2f * progress)) / 2f : (1f + BounceOut(2f * progress - 1f)) / 2f,
        _ => progress
    };

    private static float BounceOut(float t) {
        const float n1 = 7.5625f;
        const float d1 = 2.75f;
        if (t < 1f / d1) {
            return n1 * t * t;
        }

        if (t < 2f / d1) {
            t -= 1.5f / d1;
            return n1 * t * t + 0.75f;
        }

        if (t < 2.5f / d1) {
            t -= 2.25f / d1;
            return n1 * t * t + 0.9375f;
        }

        t -= 2.625f / d1;
        return n1 * t * t + 0.984375f;
    }

    // Called every frame by effect tags and components: parse the tag
    // reference and normalize its arguments once, not per call.
    private sealed class NumberSource(bool valid, string name, string[] callArgs) {
        public readonly bool Valid = valid;
        public readonly string Name = name;
        public readonly string[] CallArgs = callArgs;
        public Binding Bound;
    }

    private sealed class Binding(TagCore tag, object[] args) {
        public readonly TagCore Tag = tag;
        // Integers convert to double exactly like their text parses.
        private readonly Func<double> number = ExprCore.IsNumeric(tag.ReturnType) && tag.ReturnType != typeof(float)
            ? tag.CreateReader<double>(args) : null;
        private readonly Func<float> single = tag.ReturnType == typeof(float) ? tag.CreateReader<float>(args) : null;
        private bool hasParsed;
        private float parsedFrom;
        private double parsed;

        public bool TryRead(out double value) {
            if (number != null) {
                value = number();
                return true;
            }
            if (single != null) {
                return TryParse(single(), out value);
            }
            if (Tag.IsO5Script && !Tag.IsStandIn) {
                value = 0;
                return Tag.Script.TryEvaluate(out value, out string text) && (text == null || double.TryParse(text, out value));
            }
            object result = Tag.InvokeNormalized(args);
            if (result is double d) {
                value = d;
                return true;
            }
            value = 0;
            return result != null && double.TryParse(result.ToString(), out value);
        }

        // 0.1f reads as 0.1, not 0.10000000149.
        private bool TryParse(float source, out double value) {
            lock (this) {
                if (hasParsed && source.Equals(parsedFrom)) {
                    value = parsed;
                    return true;
                }
                if (!double.TryParse(source.ToString(), out value)) {
                    return false;
                }
                (hasParsed, parsedFrom, parsed) = (true, source, value);
                return true;
            }
        }
    }

    private static readonly Dictionary<string, NumberSource> numberSources = [];

    private static bool TryReadNumber(string tagName, out double value) {
        value = 0;
        if (tagName == null) {
            return false;
        }

        var source = GetSource(tagName);
        return source.Valid && TagManager.TryGet(source.Name, out TagCore tag) && TryRead(source, tag, out value);
    }

    private static NumberSource GetSource(string tagName) {
        lock (numberSources) {
            if (!numberSources.TryGetValue(tagName, out var source)) {
                bool valid = TagArgParser.TrySplit(tagName, out string name, out string[] callArgs);
                source = new NumberSource(valid, name, callArgs);
                if (numberSources.Count >= 256) {
                    numberSources.Clear();
                }
                numberSources[tagName] = source;
            }
            return source;
        }
    }

    private static bool TryRead(NumberSource source, TagCore tag, out double value) {
        value = 0;
        try {
            var bound = source.Bound;
            if (bound == null || bound.Tag != tag) {
                object[] args = BuildArgs(tag, source.CallArgs);
                if (args == null) {
                    return false;
                }
                source.Bound = bound = new Binding(tag, tag.NormalizeForInvoke(args));
            }

            return bound.TryRead(out value);
        } catch {
            value = 0;
            return false;
        }
    }

    private static object[] BuildArgs(TagCore tag, string[] callArgs) {
        if (callArgs.Length == 0) {
            if (tag.RequiredParameterCount != 0) {
                return null;
            }
            var args = Array.Empty<object>();
            if (tag.Parameters.Length > 0) {
                args = new object[tag.Parameters.Length];
                for (int i = 0; i < args.Length; i++) {
                    args[i] = tag.Parameters[i].DefaultValue;
                }
            }
            return args;
        }
        return callArgs.Length < tag.RequiredParameterCount ? null : callArgs;
    }

    private static bool TryColor(string hex, out Color color, out bool hasAlpha) {
        color = default;
        hasAlpha = false;
        if (hex == null) {
            return false;
        }
        lock (colorCacheLock) {
            if (parsedColors.TryGetValue(hex, out var cached)) {
                (color, hasAlpha) = (cached.color, cached.hasAlpha);
                return cached.ok;
            }
        }
        string trimmed = hex.TrimStart(['#']);
        hasAlpha = trimmed.Length is 4 or 8;
        bool ok = trimmed.Length is 3 or 4 or 6 or 8
#if ML && IL2CPP
            && Overlayer.Compat.HtmlColor.TryParseHtmlString("#" + trimmed, out color);
#else
            && ColorUtility.TryParseHtmlString("#" + trimmed, out color);
#endif
        lock (colorCacheLock) {
            if (parsedColors.Count > 256) {
                parsedColors.Clear();
            }
            parsedColors[hex] = (ok, color, hasAlpha);
        }
        return ok;
    }
}
