using Overlayer.Async;
using Overlayer.Compat;
using Overlayer.Core;
using Overlayer.KeyViewer;
using Overlayer.Localization;
using Overlayer.UI.Utility;
using O5Kit.Control;
using O5Kit.Factory;
using UnityEngine;

#if ML && IL2CPP
using Il2CppTMPro;
#else
using TMPro;
#endif

namespace Overlayer.UI.Factory.Page;

internal static class PageKeyViewer {
    private static O5InputField pathInput;
    private static O5InputField nameInput;
    private static O5Toggle countToggle;
    private static O5Toggle imageToggle;
    private static TextMeshProUGUI statusLabel;

    public static void Create(RectTransform parent) {
        var (_, content, _) = O5Factory.ScrollView(O5KitAdapters.Ctx, parent, 12f, 18f);

        _ = O5Factory.ControlTextH1(O5KitAdapters.Ctx, O5Factory.Row(O5KitAdapters.Ctx, content))
           .gameObject.AddComponent<TextLocalization>()
           .Init("KEYVIEWER", "KeyViewer");

        var desc = O5Factory.ControlText(O5KitAdapters.Ctx,
            O5Factory.Row(O5KitAdapters.Ctx, content), 20f);
        desc.gameObject.AddComponent<TextLocalization>().Init(
            "KEYVIEWER_DESC",
            "Imports KeyViewer v4 profiles (*.json) as a canvas, including pressed states, easing, and rain. Positions can be adjusted in the inspector");

        pathInput = O5Factory.Input(O5KitAdapters.Ctx, O5Factory.Row(O5KitAdapters.Ctx, content), "keyviewer_import_path", new O5InputOptions { DefaultValue = string.Empty, Value = string.Empty, OnChanged = _ => { }, Placeholder = "KeyViewer profile JSON path", Icon = null });
        pathInput.Placeholder.gameObject.AddComponent<TextLocalization>()
            .Init("KEYVIEWER_PATH_PH", "KeyViewer profile JSON path");

        var browseRow = O5Factory.Row(O5KitAdapters.Ctx, content);
        var browse = O5Factory.Button(O5KitAdapters.Ctx, browseRow, "keyviewer_browse", new O5ButtonOptions { Text = "Browse", OnClick = BeginBrowse });
        browse.Label.gameObject.AddComponent<TextLocalization>().Init("BROWSE", "Browse");

        nameInput = O5Factory.Input(O5KitAdapters.Ctx, O5Factory.Row(O5KitAdapters.Ctx, content), "keyviewer_profile_name", new O5InputOptions { DefaultValue = "KeyViewer", Value = "KeyViewer", OnChanged = _ => { }, Placeholder = "Canvas name", Icon = null });
        nameInput.Placeholder.gameObject.AddComponent<TextLocalization>()
            .Init("KEYVIEWER_NAME_PH", "Canvas name");

        countToggle = O5Factory.Toggle(O5KitAdapters.Ctx, O5Factory.Row(O5KitAdapters.Ctx, content), "keyviewer_include_count", new O5ToggleOptions { DefaultValue = true, Value = true, Text = "Include Count Text", OnChanged = _ => { } });
        countToggle.Label.gameObject.AddComponent<TextLocalization>()
            .Init("KEYVIEWER_INCLUDE_COUNT", "Include Count Text");
        countToggle.EnabledWhen = () => MainCore.IsModEnabled;

        imageToggle = O5Factory.Toggle(O5KitAdapters.Ctx, O5Factory.Row(O5KitAdapters.Ctx, content), "keyviewer_import_images", new O5ToggleOptions { DefaultValue = true, Value = true, Text = "Import Custom Images and Fonts", OnChanged = _ => { } });
        imageToggle.Label.gameObject.AddComponent<TextLocalization>()
            .Init("KEYVIEWER_IMPORT_IMAGES", "Import Custom Images and Fonts");
        imageToggle.EnabledWhen = () => MainCore.IsModEnabled;
        imageToggle.Rect.AddToolTip(O5KitAdapters.Ctx, () => MainCore.Tr.Get(
            "DESC_KEYVIEWER_IMPORT_IMAGES",
            "Copies the profile's image and font files into the user resources"));

        var importRow = O5Factory.Row(O5KitAdapters.Ctx, content);
        var import = O5Factory.Button(O5KitAdapters.Ctx, importRow, "keyviewer_import", new O5ButtonOptions { Text = "Import to Canvas", OnClick = BeginImport });
        import.Label.gameObject.AddComponent<TextLocalization>().Init("KEYVIEWER_IMPORT", "Import to Canvas");

        var statusRow = O5Factory.Row(O5KitAdapters.Ctx, content);
        statusLabel = O5Factory.ControlText(O5KitAdapters.Ctx, statusRow, 20f);
        statusLabel.text = string.Empty;
    }

    private static void BeginBrowse() {
        string currentPath = string.Empty;
        try { currentPath = pathInput?.Value ?? string.Empty; } catch { }
        string initialDirectory = !string.IsNullOrWhiteSpace(currentPath)
            ? Path.GetDirectoryName(currentPath)
            : null;
        _ = NativeDialogThread.Run(() => {
            try {
                string dir = initialDirectory;
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) {
                    dir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                }
                return NativeFileDialog.Extended.NFD.OpenDialog(
                    dir,
                    new Dictionary<string, string> { ["JSON"] = "json" });
            } catch (Exception e) {
                MainCore.Log.Err($"[KeyViewer] File dialog failed: {e.Message}");
                return null;
            }
        }).ContinueWith(task => {
            MainThread.Enqueue(() => {
                if (!MainCore.IsModEnabled) return;
                string path = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                if (string.IsNullOrWhiteSpace(path)) return;
                try {
                    pathInput.Set(path);
                    nameInput.Set(Path.GetFileNameWithoutExtension(path));
                } catch { }
                SetStatus(MainCore.Tr.Get("KEYVIEWER_FILE_SELECTED", "File selected"));
            });
        });
    }

    private static void BeginImport() {
        string path = null;
        string name = "KeyViewer";
        try {
            path = pathInput != null ? pathInput.Value : string.Empty;
            name = nameInput != null ? nameInput.Value : "KeyViewer";
        } catch {
            path = string.Empty;
            name = "KeyViewer";
        }
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) {
            SetStatus(MainCore.Tr.Get("KEYVIEWER_NO_FILE", "Profile JSON file not found"));
            return;
        }
        if (string.IsNullOrWhiteSpace(name)) {
            name = Path.GetFileNameWithoutExtension(path);
        }
        SetStatus(MainCore.Tr.Get("KEYVIEWER_IMPORTING", "Importing..."));
        KvImportResult result;
        try {
            result = KvImporter.ImportFile(path, name,
                countToggle?.Value ?? true,
                imageToggle?.Value ?? true);
        } catch (Exception e) {
            SetStatus(string.Format(MainCore.Tr.Get("KEYVIEWER_FAILED", "Import failed: {0}"), e.Message));
            MainCore.Log.Err($"[KeyViewer] Import exception: {e}");
            return;
        }
        if (!result.Success) {
            SetStatus(string.Format(MainCore.Tr.Get("KEYVIEWER_FAILED", "Import failed: {0}"), result.Error));
            return;
        }
        string msg = string.Format(MainCore.Tr.Get("KEYVIEWER_IMPORTED", "Imported '{0}'"), result.CanvasName);
        if (result.Warnings != null && result.Warnings.Count > 0) {
            msg += "\n" + string.Join("\n", result.Warnings);
        }
        SetStatus(msg);
    }

    private static void SetStatus(string text) {
        try {
            if (statusLabel != null) statusLabel.text = text;
        } catch { }
        try {
            MainCore.Log.Msg($"[KeyViewer] {text}");
        } catch { }
    }
}
