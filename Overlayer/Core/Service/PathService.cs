namespace Overlayer.Core.Service;

public sealed class PathService(string rootPath) {
    public string RootPath { get; } = rootPath;

    public string ConfigPath => Path.Combine(RootPath, "Settings.json");
    public string LangPath => Path.Combine(RootPath, "Lang");
    public string TempPath => Path.Combine(RootPath, "Temp");
    public string ModulePath => Path.Combine(RootPath, "Module");
    public string JSPath => Path.Combine(RootPath, "JS");
    public string O5ScriptPath => Path.Combine(RootPath, "O5Script");

    public string UserResourcePath => Path.Combine(RootPath, "UserResources.json");
    public string UserImagePath => Path.Combine(RootPath, "Resources", "Images");
    public string UserFontPath => Path.Combine(RootPath, "Resources", "Fonts");
    public string PackagesPath => Path.Combine(RootPath, "Packages");
    public string PresetsPath => Path.Combine(RootPath, "Presets");

    public void Initialize() {
        Directory.CreateDirectory(RootPath);
        Directory.CreateDirectory(LangPath);
        Directory.CreateDirectory(TempPath);
        Directory.CreateDirectory(ModulePath);
        Directory.CreateDirectory(JSPath);
        Directory.CreateDirectory(O5ScriptPath);
        Directory.CreateDirectory(UserImagePath);
        Directory.CreateDirectory(UserFontPath);
        Directory.CreateDirectory(PackagesPath);
        Directory.CreateDirectory(PresetsPath);
    }
}
