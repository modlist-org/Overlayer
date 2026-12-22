namespace Overlayer.O5S;

public enum O5ScriptDiagnosticId {
    /// <summary>Data: compiler error name, line.</summary>
    CompileError,
    ReadFailed,
    /// <summary>The top-level code failed. Data: reason.</summary>
    SetupFailed,
    /// <summary>Data: tag name.</summary>
    DuplicateTag,
    /// <summary>Data: host tag name.</summary>
    MissingHostTag,
    /// <summary>Data: host tag name.</summary>
    HostTagNeedsArguments,
    /// <summary>Data: tag name, reason.</summary>
    RuntimeError,
}

public sealed class O5ScriptDiagnostic(O5ScriptDiagnosticId id, string filePath, params object[] data) {
    public O5ScriptDiagnosticId Id { get; } = id;
    public string FilePath { get; } = filePath;
    public object[] Data { get; } = data;
    /// <summary>A missing host tag may still be registered later, so it is only a warning.</summary>
    public bool IsError => Id != O5ScriptDiagnosticId.MissingHostTag;

    public override string ToString() => $"[{Id}] File: {Path.GetFileName(FilePath)} | Data: {string.Join(", ", Data)}";
}
