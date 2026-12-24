using O5Kit.Input;
using Overlayer.Compat.Interface;
using Overlayer.Native;
using Overlayer.Tag.Core;
using UnityEngine;

namespace Overlayer.TagImpl;

public sealed class KpsTracker : IRuntimeTick {
    public static KpsTracker Instance { get; private set; }

    private const int MaxWindowMs = 10000;
    private const int MaxSamples = 1024;
    private const int IdleMilliseconds = 10000;
    private const int RetryMilliseconds = 3000;

    private static readonly KeyCode[] KeyboardKeys = BuildKeyboardKeys();
    private readonly DecayingCounter ring = new(MaxSamples, MaxWindowMs / 1000d);
    private readonly Dictionary<int, (double value, double next)> held = [];
    private readonly object gate = new();
    private int askedAt = Environment.TickCount - IdleMilliseconds;
    private int startedAt = Environment.TickCount - RetryMilliseconds - 1;

    public KpsTracker() {
        Instance = this;
    }

    public bool SuppressUnityKeys { get; set; }

    public void ReportKeyPress() {
        lock (gate) {
            ring.Add(UnityEngine.Time.realtimeSinceStartup);
        }
    }

    public void Tick() {
        bool useRaw = false;
        try {
            useRaw = Overlayer.Core.MainCore.Conf?.UseRawInput?.Value ?? true;
        } catch {
            useRaw = true;
        }

        int tick = Environment.TickCount;
        bool rawActive = false;
        // The system passes every key through the reader, so it runs only while someone shows the value.
        if (useRaw && unchecked(tick - askedAt) is >= 0 and < IdleMilliseconds) {
            if (!OvRawInput.IsRunning && unchecked(tick - startedAt) is < 0 or > RetryMilliseconds) {
                startedAt = tick;
                OvRawInput.Start();
            }
            if (OvRawInput.IsRunning) {
                rawActive = true;
                uint count = OvRawInput.PollCount();
                // Unity does not report what is typed into other windows either.
                if (count > 0 && Application.isFocused) {
                    double now = UnityEngine.Time.realtimeSinceStartup;
                    lock (gate) {
                        for (uint i = 0; i < count; i++) {
                            ring.Add(now);
                        }
                    }
                }
            }
        } else if (OvRawInput.IsRunning) {
            OvRawInput.Stop();
        }

        if (!rawActive && !SuppressUnityKeys && O5Input.AnyKeyboardKeyDown) {
            double now = UnityEngine.Time.realtimeSinceStartup;
            int keys = O5Input.GetDownKeyCount(KeyboardKeys);
            if (keys > 0) {
                lock (gate) {
                    for (int i = 0; i < keys; i++) {
                        ring.Add(now);
                    }
                }
            }
        }
    }

    public double Rate(int windowMs) {
        askedAt = Environment.TickCount;
        double now = UnityEngine.Time.realtimeSinceStartup;
        if (windowMs <= 0) {
            return DecaySum(now);
        }
        int w = Math.Min(Math.Max(windowMs, 1), MaxWindowMs);
        if (!held.TryGetValue(w, out var e) || now >= e.next) {
            if (held.Count > 32) {
                held.Clear();
            }
            double value = DecaySum(now);
            held[w] = (value, now + w / 1000d);
            return value;
        }
        return e.value;
    }

    private double DecaySum(double now) {
        lock (gate) {
            return ring.Sum(now);
        }
    }

    private static KeyCode[] BuildKeyboardKeys() {
        var keys = new List<KeyCode>();
        foreach (KeyCode key in Enum.GetValues(typeof(KeyCode))) {
            if (key == KeyCode.None) {
                continue;
            }
            if (key is >= KeyCode.Mouse0 and <= KeyCode.Mouse6) {
                continue;
            }
            if (key is >= KeyCode.JoystickButton0 and <= KeyCode.Joystick8Button19) {
                continue;
            }
            keys.Add(key);
        }
        return [.. keys];
    }
}

public static class KpsTags {
    [Tag(TagType = TagType.ProcessFormat, Desc = "Keyboard key presses (value refreshes every window)\nEx) {Kps} / {Kps:0.00} / {Kps:500,0.00}\nwindow: milliseconds (default 0 = every frame, max 10000)")]
    public static double Kps(int windowMs = 0) => KpsTracker.Instance?.Rate(windowMs) ?? 0d;
}
