using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ZapretGui.Controls;
using ZapretGui.Core;
using ZapretGui.Views;

namespace ZapretGui.Preview;

internal static class UiPolishChecks
{
    internal static object CreateMiniModel()=>new MiniModel();
    public static async Task RunAsync(Window window,FrameworkElement dashboard,Action<Window,string> capture)
    {
        static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        var cursor=(ScopeCursor)dashboard.FindName("GraphCursor");
        Check(cursor.Samples?.Count==160,"The real graph overlay lost its measured sample source.");
        cursor.Inspect(1);
        var cursorPeer=UIElementAutomationPeer.CreatePeerForElement(cursor)!;
        Check(cursorPeer.GetPattern(PatternInterface.Value) is IValueProvider valuePeer&&valuePeer.IsReadOnly&&valuePeer.Value==cursor.ReadoutText,"The graph readout is not exposed to assistive technology.");
        Check(cursor.CurrentIndex==159&&cursor.ReadoutText.Contains(FullUiReview.PreviewPackets[^1].Time.ToLocalTime().ToString("HH:mm:ss.fff",CultureInfo.CurrentCulture)),"Graph cursor invented a timestamp.");
        var source=PresentationSource.FromVisual(window)!;
        void Key(Key key)=>cursor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.KeyDownEvent});
        Key(System.Windows.Input.Key.Left);Check(cursor.CurrentIndex==158,"Graph keyboard navigation skipped a measured sample.");
        Key(System.Windows.Input.Key.Home);Check(cursor.CurrentIndex==0,"Graph Home did not select first sample.");
        Key(System.Windows.Input.Key.End);Check(cursor.CurrentIndex==159,"Graph End did not select last sample.");
        cursor.Inspect(.4);await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        capture(window,"C:/Temp/zapret-polish-graph.png");
        Key(System.Windows.Input.Key.Escape);Check(cursor.ReadoutText.Length==0,"Graph Escape retained its readout.");
        var history=cursor.Samples;
        cursor.SetCurrentValue(ScopeCursor.SamplesProperty,new PacketSample[4]);cursor.Inspect(.5);
        Check(cursor.ReadoutText.Length==0,"Unrecorded graph padding was reported as a real measurement.");
        cursor.SetCurrentValue(ScopeCursor.SamplesProperty,history);cursor.Clear();

        var state=(IDictionary<string,object?>)window.DataContext;
        state["IsApplicationScoped"]=true;state["ApplicationScopeText"]="Выбранные приложения: 2";
        var nativeProgram=Environment.ProcessPath!;
        var chrome=Path.GetFullPath("C:/Program Files/Google/Chrome/Application/chrome.exe");
        var edge=Path.GetFullPath("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe");
        state["SelectedApplicationBadges"]=new[]{new ApplicationBadge(File.Exists(chrome)?chrome:nativeProgram),new ApplicationBadge(File.Exists(edge)?edge:nativeProgram)};
        await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);await Task.Delay(250);
        capture(window,"C:/Temp/zapret-polish-applications.png");
        state["IsApplicationScoped"]=false;state["ApplicationScopeText"]="Все приложения";state["SelectedApplicationBadges"]=Array.Empty<ApplicationBadge>();
        var image=await ExecutableIcons.GetAsync(nativeProgram);
        Check(image.IsFrozen&&!ReferenceEquals(image,ExecutableIcons.Fallback),"A real local executable icon was not extracted/frozen.");
        Check(ReferenceEquals(await ExecutableIcons.GetAsync("https://example.com/a.exe"),ExecutableIcons.Fallback),"An external icon location was accepted.");

        var model=new MiniModel();
        var mini=new MiniPanelWindow(model){Left=-15000,Top=-15000,ShowInTaskbar=false,Topmost=false};
        mini.Show();await mini.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var power=(Button)mini.FindName("PowerAction");
        Check(ReferenceEquals(power.Command,model.ToggleBypassCommand)&&power.IsEnabled,"The mini-panel did not use the provided bypass command.");
        var invoke=(IInvokeProvider)new ButtonAutomationPeer(power).GetPattern(PatternInterface.Invoke);
        invoke.Invoke();await mini.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        Check(model.IsRunning&&power.Content?.ToString()=="Выключить обход","The mini-panel bypass control did not update its bound state.");
        capture(mini,"C:/Temp/zapret-mini-panel.png");
        model.Busy=true;await mini.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        Check(!power.IsEnabled,"The mini-panel could run a conflicting bypass operation.");
        model.Busy=false;
        var opened=false;mini.OpenRequested+=(_,_)=>opened=true;
        ((Button)mini.FindName("OpenAction")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(opened&&!mini.IsVisible,"Open main window did not dismiss the popup.");
        mini.Close();Check(mini.DataContext is null,"A closed tray popup retained its data context.");
        mini.ShowNearTray();Check(!mini.IsVisible,"A late tray event reopened a closed popup.");
        var focused=new MiniPanelWindow(new MiniModel()){Left=-15000,Top=-15000,Topmost=false};
        focused.Show();await focused.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var closeButton=(Button)focused.FindName("DismissAction");
        Check(closeButton.ActualWidth-closeButton.Padding.Left-closeButton.Padding.Right>=16,"The mini-panel close glyph was clipped by button padding.");
        closeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!focused.IsVisible,"The mini-panel close button did not dismiss the popup.");focused.Close();
        File.WriteAllText("C:/Temp/zapret-ui-polish-checks.txt","PASS: real graph hover timestamp/value, Left/Home/End/Escape, no timestamp on unrecorded slots; scope badges; extracted frozen local PE icon and remote URL rejection; production mini-panel bound command, live state, busy gating, open/dismiss and close cleanup. No AppState, process start or network mutation.");
    }
    private sealed class MiniModel : ObservableObject
    {
        public RelayCommand ToggleBypassCommand{get;}
        public MiniModel()=>ToggleBypassCommand=new RelayCommand(()=>{IsRunning=!IsRunning;RaiseMany(nameof(IsRunning),nameof(StatusTitle));},()=>!Busy);
        public bool IsRunning{get;private set;}
        private bool _busy;
        public bool Busy{get=>_busy;set{_busy=value;Raise(nameof(IsBusy));ToggleBypassCommand.RaiseCanExecuteChanged();}}
        public bool IsBusy=>Busy;
        public string StatusTitle=>IsRunning?"Обход работает":"Обход выключен";
        public string UptimeText=>IsRunning?"12:48":"00:00";
        public string SelectedStrategyName=>"General ALT 13";
        public string ApplicationScopeText=>"Все приложения";
        public object Traffic{get;}=new{TransferRatesText="↓ 328 Кбит/с · ↑ 270 Кбит/с"};
    }
}
