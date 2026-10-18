using System.Security.Cryptography;
using System.Text;

namespace ZapretGui.Core;

internal sealed record ApplicationScopeSnapshot(bool Enabled, string[] Paths)
{
    public string Key => !Enabled ? "all" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",Paths.Select(p => p.ToUpperInvariant())))));
}

internal sealed record ApplicationScopeLaunch(string Executable,string Arguments,string Key,string? RulesFile) : IDisposable
{
    public void Dispose()
    {
        if (RulesFile is null) return;
        try { File.Delete(RulesFile); } catch { }
    }
}

internal static class ApplicationScopePolicy
{
    public static ApplicationScopeSnapshot Current => !AppSettings.Current.ApplicationScopeEnabled ? new(false,[]) : Normalize(true,AppSettings.Current.ScopeApplications ?? []);
    public static ApplicationScopeSnapshot Normalize(bool enabled,IEnumerable<string> paths)
    {
        var normalized = paths.Select(ValidatePath).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p,StringComparer.OrdinalIgnoreCase).ToArray();
        if (normalized.Length > 64 || Encoding.UTF8.GetByteCount(string.Join("\n",normalized)) > 250000)
            throw new ArgumentException("Выбрано слишком много приложений.");
        if (enabled && normalized.Length == 0) throw new ArgumentException("Выберите хотя бы одно приложение.");
        return new(enabled,normalized);
    }
    public static string ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4000 || path.Any(char.IsControl) ||
            path.Length < 7 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Нужен полный путь к локальному .exe-файлу.");
        return Path.GetFullPath(path);
    }
    public static ApplicationScopeLaunch Prepare(string arguments,string binDirectory,string dataDirectory,ApplicationScopeSnapshot snapshot)
    {
        var winws = Path.Combine(binDirectory,"winws.exe");
        if (!snapshot.Enabled) return new(winws,arguments,snapshot.Key,null);
        var engine = Path.Combine(binDirectory,"zapret-scope.exe");
        if (!File.Exists(engine)) throw new FileNotFoundException("Не найден модуль выбора приложений. Обход для всех приложений не будет включён вместо него.");
        Directory.CreateDirectory(dataDirectory);
        var file = Path.Combine(dataDirectory,"scope-rules-"+Guid.NewGuid().ToString("N")+".txt");
        using (var stream = new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            var bytes = new UTF8Encoding(false,true).GetBytes(string.Join("\n",snapshot.Paths)+"\n");
            stream.Write(bytes);stream.Flush(true);
        }
        return new(engine,"--rules "+Quote(file)+" -- "+arguments,snapshot.Key,file);
    }
    private static string Quote(string text) => "\""+text.Replace("\"","\\\"")+"\"";
}
