using System.Windows;
using ZapretGui.Core;

namespace ZapretGui.Views;

internal static class ApplicationScopeEditor
{
    public static async Task EditAsync(Window? owner,AppState state)
    {
        if(owner is null||!owner.IsVisible||!state.CanChangeApplicationScope)return;
        var dialog=new ApplicationScopeWindow(AppSettings.Current.ApplicationScopeEnabled,AppSettings.Current.ScopeApplications??[]){Owner=owner};
        if(dialog.ShowDialog()!=true||!state.CanChangeApplicationScope)return;
        AppSettings.Current.ApplicationScopeEnabled=dialog.ScopeEnabled;
        AppSettings.Current.ScopeApplications=dialog.SelectedPaths;
        AppSettings.Save();state.NotifyApplicationScopeChanged();
        try { await state.ApplyApplicationScopeAsync(); }
        catch(Exception ex) { state.Notify("Не удалось применить выбор приложений: "+ex.Message,ToastKind.Error); }
    }
}
