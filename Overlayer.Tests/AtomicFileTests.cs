using Overlayer.IO.Utility;
using Xunit;

namespace Overlayer.Tests;

public sealed class AtomicFileTests : IDisposable {
    private readonly string dir = Directory.CreateTempSubdirectory("overlayer-atomic-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public void CreatesThenReplacesWithoutLeavingTempFiles() {
        string path = Path.Combine(dir, "Canvas0.json");
        AtomicFile.WriteAllText(path, "a long first version 한글");
        Assert.Equal("a long first version 한글", File.ReadAllText(path));
        AtomicFile.WriteAllText(path, "short");
        Assert.Equal("short", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(dir));
    }

    [Fact]
    public void StaleTempFromACrashIsOverwritten() {
        string path = Path.Combine(dir, "Canvas0.json");
        File.WriteAllText(path, "old");
        File.WriteAllText(path + ".tmp", "half writ");
        AtomicFile.WriteAllText(path, "new");
        Assert.Equal("new", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(dir));
    }

    [Fact]
    public void FailedTempWriteKeepsTheOriginal() {
        // The name fits, but the name plus ".tmp" passes the 255 character limit.
        string path = Path.Combine(dir, new string('a', 253));
        File.WriteAllText(path, "original");
        Assert.ThrowsAny<IOException>(() => AtomicFile.WriteAllText(path, "new"));
        Assert.Equal("original", File.ReadAllText(path));
    }

    [Fact]
    public void FallsBackToADirectWriteWhenTheTempCannotBeCreated() {
        string path = Path.Combine(dir, "Canvas0.json");
        Directory.CreateDirectory(path + ".tmp");
        AtomicFile.WriteAllText(path, "saved");
        Assert.Equal("saved", File.ReadAllText(path));
    }
}
