using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ZapretGui.Core;

namespace ZapretGui.Controls;

/// <summary>Only realized list items request icons; unload/recycling cancels stale UI completions.</summary>
public sealed class ExecutableIcon : Image
{
    public static readonly DependencyProperty ExecutablePathProperty=DependencyProperty.Register(nameof(ExecutablePath),typeof(string),typeof(ExecutableIcon),new PropertyMetadata(null,Changed));
    public string? ExecutablePath { get=>(string?)GetValue(ExecutablePathProperty);set=>SetValue(ExecutablePathProperty,value); }
    private CancellationTokenSource? _request;
    public ExecutableIcon()
    {
        Width=24;Height=24;Stretch=Stretch.Uniform;Source=ExecutableIcons.Fallback;
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
        Focusable=false;IsHitTestVisible=false;
        Loaded+=(_,_)=>Refresh();Unloaded+=(_,_)=>Cancel();
    }
    private static void Changed(DependencyObject d,DependencyPropertyChangedEventArgs e)
    { var icon=(ExecutableIcon)d;icon.Source=ExecutableIcons.Fallback;if(icon.IsLoaded)icon.Refresh(); }
    private void Cancel(){var old=_request;_request=null;old?.Cancel();old?.Dispose();}
    private async void Refresh()
    {
        Cancel();var request=new CancellationTokenSource();_request=request;
        try { var source=await ExecutableIcons.GetAsync(ExecutablePath,request.Token);if(ReferenceEquals(_request,request)&&IsLoaded)Source=source; }
        catch(OperationCanceledException) { }
        finally { if(ReferenceEquals(_request,request))_request=null;request.Dispose(); }
    }
}
