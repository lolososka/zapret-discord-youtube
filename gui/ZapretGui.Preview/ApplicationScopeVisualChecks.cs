using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ZapretGui.Views;

namespace ZapretGui.Preview;

internal static class ApplicationScopeVisualChecks
{
    public static async Task RunAsync(Action<Window,string> capture)
    {
        var dialog = new ApplicationScopeWindow(true,["C:\\Apps\\Browser.exe","C:\\Apps\\Discord.exe"])
        { Left=-15000,Top=-15000,WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false };
        dialog.Show();
        await dialog.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var list=(ListBox)dialog.FindName("Applications");
        if(list.Items.Count<2||!list.Items.Cast<ScopeApplication>().Any(app=>app.Selected&&app.Name=="Discord"))
            throw new InvalidOperationException("The process chooser lost saved application selections.");
        var search=(TextBox)dialog.FindName("Search");search.Text="Discord";
        await dialog.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        if(list.Items.Cast<ScopeApplication>().Any(app=>!app.Name.Contains("Discord",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Application search does not filter the native chooser.");
        search.Text="";
        capture(dialog,"C:/Temp/zapret-application-chooser.png");
        dialog.Width=520;dialog.Height=440;
        await dialog.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        capture(dialog,"C:/Temp/zapret-application-chooser-small.png");
        if(list.ActualHeight<40)throw new InvalidOperationException("The process chooser collapses at its minimum size.");
        dialog.Close();
        File.WriteAllText("C:/Temp/zapret-scope-dialog-checks.txt","PASS: production WPF application chooser; saved selected paths, native search/filter, 660x680 and 520x440 layouts; no applied settings, no engine or network changes.");
    }
}
