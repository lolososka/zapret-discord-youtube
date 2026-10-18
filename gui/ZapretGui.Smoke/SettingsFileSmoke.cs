using System.Text.Json;
using ZapretGui.Core;

namespace ZapretGui.Smoke;

internal static class SettingsFileSmoke
{
    public static async Task<int> RunAsync()
    {
        int checks = 0;
        void Check(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
        var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        var root = Path.Combine(tempRoot, "zapret-settings-smoke-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(root, "preferences", "settings.json");
        try
        {
            Check(new AppSettings().Accent == "Black", "Fresh settings must select the monochrome preset.");
            var legacy = JsonSerializer.Deserialize<AppSettings>("{\"Accent\":\"Rose\",\"AutoStartBypass\":true,\"LastStrategy\":\"general (ALT13).bat\"}")!;
            Check(legacy.Accent == "Rose" && legacy.AutoStartBypass && legacy.LastStrategy == "general (ALT13).bat", "Older saved preferences must keep their explicit choices.");
            AtomicSettingsFile.Write(file, "{\"Accent\":\"Black\",\"LastStrategy\":\"тест\"}");
            using (var doc = JsonDocument.Parse(File.ReadAllBytes(file)))
                Check(doc.RootElement.GetProperty("LastStrategy").GetString() == "тест", "Initial UTF-8 preferences must round trip.");
            AtomicSettingsFile.Write(file, "{\"value\":2}");
            Check(File.ReadAllText(file) == "{\"value\":2}", "An existing preferences file must be atomically replaced.");

            var before = File.ReadAllBytes(file);
            bool denied = false;
            using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { AtomicSettingsFile.Write(file, "{\"value\":999}"); }
                catch (IOException) { denied = true; }
                catch (UnauthorizedAccessException) { denied = true; }
                Check(denied, "A locked destination must reject a save, not fall back to a direct write.");
                Check(File.ReadAllBytes(file).SequenceEqual(before), "A failed save damaged the last intact preferences.");
            }
            Check(!Directory.EnumerateFiles(root, "*.tmp-*", SearchOption.AllDirectories).Any(), "Failed saves leaked temporary files.");
            await Task.WhenAll(Enumerable.Range(0, 64).Select(index => Task.Run(() =>
                AtomicSettingsFile.Write(file, JsonSerializer.Serialize(new { index, text = new string('x', 4096) })))));
            using (var doc = JsonDocument.Parse(File.ReadAllBytes(file)))
                Check(doc.RootElement.GetProperty("text").GetString()!.Length == 4096, "Concurrent saves produced partial JSON.");
            Check(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Count() == 1, "Concurrent writers left shared temporary artifacts.");
            AtomicSettingsFile.Write(file, "{\"value\":42}");
            Check(File.ReadAllText(file) == "{\"value\":42}", "A rejected save must not prevent a later successful retry.");
        }
        finally
        {
            if (Directory.Exists(root) && Directory.GetParent(root)?.FullName == tempRoot &&
                Path.GetFileName(root).StartsWith("zapret-settings-smoke-", StringComparison.Ordinal)) Directory.Delete(root, recursive: true);
        }
        return checks;
    }
}
