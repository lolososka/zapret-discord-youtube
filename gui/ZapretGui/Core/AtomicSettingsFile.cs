using System.Text;

namespace ZapretGui.Core;

/// <summary>Never truncates the live preferences file, including on a failed replacement.</summary>
internal static class AtomicSettingsFile
{
    private static readonly object WriteGate = new();

    public static void Write(string path, string json)
    {
        lock (WriteGate)
        {
            var fullPath = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var pending = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(Encoding.UTF8.GetBytes(json));
                    output.Flush(flushToDisk: true);
                }
                if (File.Exists(fullPath)) File.Replace(pending, fullPath, null, ignoreMetadataErrors: true);
                else File.Move(pending, fullPath);
            }
            finally
            {
                // Only this invocation's exact temporary file; never remove another save's files.
                try { if (File.Exists(pending)) File.Delete(pending); } catch { }
            }
        }
    }
}
