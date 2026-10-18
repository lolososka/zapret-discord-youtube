using ZapretGui.Core;

namespace ZapretGui.Smoke;

internal static class ApplicationScopeSmoke
{
    public static int Run()
    {
        var count=0;
        void Check(bool ok,string text){count++;if(!ok)throw new InvalidOperationException(text);}
        void Reject(Action action,string text){bool rejected=false;try{action();}catch(ArgumentException){rejected=true;}Check(rejected,text);}
        Check(!new AppSettings().ApplicationScopeEnabled,"Old installs must keep global bypass by default.");
        Check(new AppSettings().NavigationStyle=="List","Old navigation must remain the default.");
        var first=ApplicationScopePolicy.Normalize(true,["C:\\Apps\\Browser.exe","c:\\apps\\browser.exe","C:\\Apps\\Discord.exe"]);
        Check(first.Paths.Length==2,"Application identities were not deduplicated.");
        var second=ApplicationScopePolicy.Normalize(true,["c:\\apps\\discord.exe","C:\\Apps\\Browser.exe"]);
        Check(first.Key==second.Key,"A case/order-only change must not restart the engine.");
        Check(first.Key!=ApplicationScopePolicy.Normalize(false,[]).Key,"Selected and global configurations must differ.");
        Reject(()=>ApplicationScopePolicy.Normalize(true,[]),"An empty selection must not silently select all applications.");
        foreach(var value in new[]{"browser.exe","\\\\server\\share\\tool.exe","https://example.com/tool.exe","C:\\a\n.exe","C:\\a.dll"})
            Reject(()=>ApplicationScopePolicy.ValidatePath(value),"Unsafe/non-local executable path accepted.");
        Reject(()=>ApplicationScopePolicy.Normalize(true,Enumerable.Range(0,65).Select(i=>$"C:\\Apps\\app{i}.exe")),"The native rule budget was exceeded.");
        var root=Path.Combine(Path.GetTempPath(),"zapret-scope-smoke-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var absent=false;try{ApplicationScopePolicy.Prepare("--test",root,root,first);}catch(FileNotFoundException){absent=true;}
            Check(absent&&!Directory.EnumerateFiles(root).Any(),"A missing native module must not fall back globally or leave a rules file.");
            File.WriteAllBytes(Path.Combine(root,"zapret-scope.exe"),[0]);
            using(var launch=ApplicationScopePolicy.Prepare("--marker=keep",root,root,first))
            {
                Check(launch.Executable.EndsWith("zapret-scope.exe")&&launch.Arguments.EndsWith(" -- --marker=keep"),"The selected-mode launch lost the original strategy arguments.");
                Check(File.ReadAllLines(launch.RulesFile!).SequenceEqual(first.Paths),"Native rules did not round-trip as UTF-8 lines.");
            }
            Check(!Directory.EnumerateFiles(root,"scope-rules-*").Any(),"A completed launch leaked its transient rules file.");
            using var all=ApplicationScopePolicy.Prepare("--original",root,root,new(false,[]));
            Check(all.Executable.EndsWith("winws.exe")&&all.Arguments=="--original"&&all.RulesFile is null,"Global mode was changed by the optional scope module.");
        }
        finally{Directory.Delete(root,true);}
        return count;
    }
}
