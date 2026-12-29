using UnityEngine;
using UnityEngine.EventSystems;

namespace Overlayer.UI;

/// <summary>What is under the pointer, top first. One UI raycast per frame shared by everyone asking.</summary>
internal static class PointerRaycast {
    /// <summary>The latest result. Only valid right after <see cref="At"/>.</summary>
#if ML && IL2CPP
    public static readonly Il2CppSystem.Collections.Generic.List<RaycastResult> Hits = new();
#else
    public static readonly List<RaycastResult> Hits = [];
#endif

    private static EventSystem system;
    private static PointerEventData pointer;
    private static Vector2 position;
    private static int frame = -1;
    private static int shown;

    // What is open right now: hiding or showing one of these changes what the pointer is on.
    private static int Shown => (UICore.IsOpen ? 1 : 0) | (HudEdit.HudEditor.IsOpen ? 2 : 0) | (UICore.CurrentMenuState << 2);

#if ML && IL2CPP
    public static Il2CppSystem.Collections.Generic.List<RaycastResult> At(Vector2 mouse) {
#else
    public static List<RaycastResult> At(Vector2 mouse) {
#endif
        var current = EventSystem.current;
        if (current == null) {
            Hits.Clear();
            frame = -1;
            return Hits;
        }
        if (!ReferenceEquals(system, current)) {
            system = current;
            pointer = new PointerEventData(current);
            frame = -1;
        }
        int now = Shown;
        if (frame != Time.frameCount || now != shown || !mouse.Equals(position)) {
            frame = Time.frameCount;
            shown = now;
            position = mouse;
            pointer.position = mouse;
            Hits.Clear();
            current.RaycastAll(pointer, Hits);
        }
        return Hits;
    }

    /// <summary>Something under the pointer appeared or went away: the next caller this frame looks again.</summary>
    public static void Invalidate() => frame = -1;

    /// <summary>Lets go of the scene's objects.</summary>
    public static void Reset() {
        Hits.Clear();
        system = null;
        pointer = null;
        frame = -1;
    }
}
