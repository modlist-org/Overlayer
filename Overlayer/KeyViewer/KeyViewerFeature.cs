using Overlayer.Core;
using Overlayer.Overlay;

namespace Overlayer.KeyViewer;

/// <summary>KeyViewer keys and profile import. Was the separate Overlayer.Module.KeyViewer.</summary>
internal static class KeyViewerFeature {
    /// <summary>Packages made with the old module still list it by this name.</summary>
    public const string ModuleName = "KeyViewer";
    public const string OldModuleAssembly = "Overlayer.Module.KeyViewer";

    /// <summary>After the canvases are loaded, and again whenever they are loaded anew.</summary>
    public static void OnCanvasesLoaded() {
        Try("Default images", KvResources.EnsureDefaults);
        // Migration may rename a canvas and its rain file, so rain attaches after it.
        Try("Canvas migration", KvImporter.MigrateExistingCanvases);
        Try("Legacy script removal", KvImporter.RemoveLegacySharedHelper);
        Try("Rain", () => KvRainStore.AttachExisting(OverlayCore.Canvases));
    }

    public static void OnDisabled() => Try("Count save", KvCountStore.FlushAll);

    public static void Dispose() {
        OnDisabled();
        Try("Rain cleanup", KvRainSpriteCache.Dispose);
    }

    private static void Try(string what, Action action) {
        try {
            action();
        } catch (Exception e) {
            MainCore.Log.Wrn($"[KeyViewer] {what} failed: {e.Message}");
        }
    }
}
