using Overlayer.Compat;
using Overlayer.ModuleAPI;
using System.Reflection;

namespace Overlayer.Core.Service;

public sealed class ModuleService(OverlayerLogger logger) : IDisposable {
    private readonly OverlayerLogger _logger = logger;
    private readonly List<OverlayerModule> _loadedModules = [];

    public IReadOnlyList<OverlayerModule> LoadedModules => _loadedModules;

    public void DiscoverAndRegisterModules() {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.FullName.StartsWith("UnityEngine") && !a.FullName.StartsWith("Unity") && !a.FullName.StartsWith("System"));

        foreach (var assembly in assemblies) {
            // KeyViewer is built in now: the old DLL would add a second page and its older tags.
            if (assembly.GetName().Name == KeyViewer.KeyViewerFeature.OldModuleAssembly) {
                _logger.Wrn($"[{nameof(ModuleService)}] {KeyViewer.KeyViewerFeature.OldModuleAssembly}.dll is ignored: KeyViewer is built into Overlayer. The DLL can be deleted from UserLibs");
                continue;
            }
            try {
                Type[] types;
                try {
                    types = assembly.GetTypes();
                } catch (ReflectionTypeLoadException e) {
                    types = [.. e.Types.Where(t => t != null)];
                }

                foreach (var type in types) {
                    if (type.Namespace != null && type.Namespace.StartsWith("Overlayer.Module")) {
                        if (!typeof(OverlayerModule).IsAssignableFrom(type) || type.IsInterface || type.IsAbstract) {
                            continue;
                        }

                        var moduleInstance = (OverlayerModule)Activator.CreateInstance(type);
                        _loadedModules.Add(moduleInstance);
                        _logger.Msg($"[{nameof(ModuleService)}] Module found: {moduleInstance.Name} (v{moduleInstance.Version}) by {moduleInstance.Author}");
                    }
                }
            } catch (Exception ex) {
                _logger.Err($"[{nameof(ModuleService)}] Failed to scan assembly {assembly.FullName}: {ex.Message}");
            }
        }
    }

    public void InitializeAllModules() {
        foreach (var module in _loadedModules) {
            try {
                module.OnInitialize();
            } catch (Exception ex) {
                _logger.Err($"[{nameof(ModuleService)}] Failed to initialize core module ({module.Name}): {ex.GetType().Name}: {ex.Message}");
                _logger.Err(ex.ToString());
            }
        }
    }

    /// <summary>The first preferred language a module reports, or null.</summary>
    public string GetPreferredLanguage() {
        foreach (var module in _loadedModules) {
            try {
                string language = module.GetPreferredLanguage();
                if (!string.IsNullOrWhiteSpace(language)) {
                    return language;
                }
            } catch (Exception ex) {
                _logger.Err($"[{nameof(ModuleService)}] Failed to get preferred language from module ({module.Name}): {ex.Message}");
            }
        }
        return null;
    }

    public void NotifyEnabledChanged(bool enabled, bool isDispose) {
        foreach (var module in _loadedModules) {
            try { module.OnModEnabledChanged(enabled, isDispose); } catch (Exception ex) { _logger.Err($"[{nameof(ModuleService)}] Failed to notify status change for module ({module.Name}): {ex.Message}"); }
        }
    }

    public void Dispose() {
        foreach (var module in _loadedModules) {
            try { module.OnDispose(); } catch (Exception ex) { _logger.Err($"[{nameof(ModuleService)}] Failed to dispose module ({module.Name}): {ex.Message}"); }
        }
        _loadedModules.Clear();
    }
}