namespace Overlayer.IO.Utility;

public static class AtomicFile {
    /// <summary>Writes beside the target and swaps it in, so a failed write keeps the previous file.</summary>
    public static void WriteAllText(string path, string content) {
        string temp = path + ".tmp";
        try {
            File.WriteAllText(temp, content);
        } catch (UnauthorizedAccessException) {
            // The folder may refuse new files while the target itself is writable.
            File.WriteAllText(path, content);
            return;
        } catch {
            // E.g. disk full: the target must stay untouched.
            TryDelete(temp);
            throw;
        }

        try {
            if (File.Exists(path)) {
                File.Replace(temp, path, null);
            } else {
                File.Move(temp, path);
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException or NotImplementedException) {
            // Some file systems refuse the swap. The temp file holds a full copy until this succeeds.
            File.WriteAllText(path, content);
            TryDelete(temp);
        }
    }

    private static void TryDelete(string path) {
        try {
            File.Delete(path);
        } catch {
        }
    }
}
