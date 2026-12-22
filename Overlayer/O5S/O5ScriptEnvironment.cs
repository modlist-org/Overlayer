using Overlayer.Tag.Core;

namespace Overlayer.O5S;

/// <summary>Everything scripts need from the running mod, so the script core runs without Unity in tests.</summary>
internal sealed class O5ScriptEnvironment {
    public ExprCore.TagLookupDelegate Lookup;
    /// <summary>Removes, then adds global tags in one step. Never replaces a tag it was not told to remove.</summary>
    public Action<IReadOnlyCollection<TagCore>, IReadOnlyCollection<TagCore>> Swap;
    public Action<string> Touch;
    public Func<int> Frame;
    public Func<long> Milliseconds;
    public Action<string> Log;
    public Action<string> Warn;

    public TagCore Find(string name) => Lookup(name, out var tag) ? tag : null;
}
