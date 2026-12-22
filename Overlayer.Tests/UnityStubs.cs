// The few Unity/O5Kit types the linked Fx, effect and KeyViewer sources touch,
// so their real code runs in tests without game DLLs.
namespace UnityEngine {
    public struct Vector2(float x, float y) : IEquatable<Vector2> {
        public float x = x, y = y;
        public static Vector2 zero => default;
        public readonly bool Equals(Vector2 other) => x.Equals(other.x) && y.Equals(other.y);
    }

    public struct Vector3(float x, float y, float z) : IEquatable<Vector3> {
        public float x = x, y = y, z = z;
        public static Vector3 zero => default;
        public readonly bool Equals(Vector3 other) => x.Equals(other.x) && y.Equals(other.y) && z.Equals(other.z);
    }

    public struct Vector4(float x, float y, float z, float w) {
        public float x = x, y = y, z = z, w = w;
        public static Vector4 zero => default;
    }

    public struct Rect(float x, float y, float width, float height) {
        public float x = x, y = y, width = width, height = height;
        public static Rect zero => default;
    }

    public struct Quaternion(float x, float y, float z, float w) {
        public float x = x, y = y, z = z, w = w;
        public static Quaternion identity => new(0f, 0f, 0f, 1f);
        public static Quaternion Euler(float x, float y, float z) => new(x, y, z, 0f);
    }

    public struct Color(float r, float g, float b, float a = 1f) : IEquatable<Color> {
        public float r = r, g = g, b = b, a = a;
        public static Color white => new(1f, 1f, 1f);
        public static Color black => new(0f, 0f, 0f);
        public static Color LerpUnclamped(Color a, Color b, float t) =>
            new(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);
        public readonly bool Equals(Color other) => r.Equals(other.r) && g.Equals(other.g) && b.Equals(other.b) && a.Equals(other.a);
        public static Color operator +(Color a, Color b) => new(a.r + b.r, a.g + b.g, a.b + b.b, a.a + b.a);
        public static Color operator -(Color a, Color b) => new(a.r - b.r, a.g - b.g, a.b - b.b, a.a - b.a);
        public static Color operator *(Color a, Color b) => new(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);
    }

    public struct Color32 {
        public byte r, g, b, a;
        public static implicit operator Color32(Color c) => new() { r = Byte(c.r), g = Byte(c.g), b = Byte(c.b), a = Byte(c.a) };
        private static byte Byte(float v) => (byte)Math.Round(Mathf.Clamp01(v) * 255f);
    }

    public static class ColorUtility {
        public static string ToHtmlStringRGB(Color color) {
            Color32 c = color;
            return $"{c.r:X2}{c.g:X2}{c.b:X2}";
        }

        public static string ToHtmlStringRGBA(Color color) {
            Color32 c = color;
            return $"{c.r:X2}{c.g:X2}{c.b:X2}{c.a:X2}";
        }

        public static bool TryParseHtmlString(string html, out Color color) {
            color = default;
            string hex = html.TrimStart('#');
            if (hex.Length is not (6 or 8) || !uint.TryParse(hex.PadRight(8, 'F'), System.Globalization.NumberStyles.HexNumber, null, out uint v)) {
                return false;
            }
            color = new Color((v >> 24) / 255f, ((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f);
            return true;
        }
    }

    public static class Mathf {
        public static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
        public static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
        public static int RoundToInt(float v) => (int)Math.Round(v);
        public static float Cos(float v) => (float)Math.Cos(v);
        public static float Sin(float v) => (float)Math.Sin(v);
        public static float Pow(float a, float b) => (float)Math.Pow(a, b);
        public static float Sqrt(float v) => (float)Math.Sqrt(v);
    }

    public static class Time {
        public static int frameCount;
        public static float realtimeSinceStartup;
        public static float unscaledTime;
    }

    public enum KeyCode { None = 0, A = 97, B, C, D, E, F, G, H, Mouse0 = 323, Mouse1, Mouse2, Mouse3, Mouse4, Mouse5, Mouse6 }

    public static class Input {
        public static readonly HashSet<KeyCode> Held = [];
        public static bool GetKey(KeyCode key) => Held.Contains(key);
    }
}

namespace TMPro {
    using UnityEngine;

    public struct VertexGradient(Color topLeft, Color topRight, Color bottomLeft, Color bottomRight) {
        public Color topLeft = topLeft, topRight = topRight, bottomLeft = bottomLeft, bottomRight = bottomRight;
    }
}

namespace O5Kit.Input {
    public static class O5Input {
        public static bool GetKey(UnityEngine.KeyCode key) => UnityEngine.Input.GetKey(key);
        public static bool GetMouseButton(int button) => UnityEngine.Input.GetKey(UnityEngine.KeyCode.Mouse0 + button);
    }
}

namespace Overlayer.TagImpl {
    public sealed class KpsTracker {
        public static KpsTracker Instance => null;
        public double Rate(int windowMs) => 0d;
    }
}
