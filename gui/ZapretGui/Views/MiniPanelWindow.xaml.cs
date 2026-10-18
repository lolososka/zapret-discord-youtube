using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ZapretGui.Controls;
using ZapretGui.Core;

namespace ZapretGui.Views;

public partial class MiniPanelWindow : Window
{
    private bool _closed;
    private bool _closing;
    private bool _placing;
    public event EventHandler? OpenRequested;
    public event EventHandler? StrategiesRequested;
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetWindowRect(IntPtr window,out NativeRect rect);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);

    // An injected data context keeps visual tests entirely separate from AppState.
    public MiniPanelWindow(object state)
    {
        InitializeComponent();DataContext=state;
        SourceInitialized+=(_,_)=>NativeInterop.ApplyModernWindow(this);
        Closing+=(_,_)=>_closing=true;
        Closed+=(_,_)=> { _closed=true;PanelRoot.BeginAnimation(OpacityProperty,null);DataContext=null; };
    }
    public void ShowNearTray()
    {
        if(_closed||_closing)return;
        _placing=true;PanelRoot.Opacity=Fx.ReducedMotion?1:0;
        Show();UpdateLayout();Place();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>
        {
            if(_closed||_closing||!IsVisible){_placing=false;return;}
            Place();_placing=false;Activate();PowerAction.Focus();
            if(Fx.ReducedMotion)PanelRoot.Opacity=1;
            else PanelRoot.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(140)){FillBehavior=FillBehavior.Stop});
            PanelRoot.Opacity=1;
        }));
    }
    private void Place()
    {
        var handle=new WindowInteropHelper(this).Handle;
        if(!GetWindowRect(handle,out var rect))return;
        var cursor=System.Windows.Forms.Cursor.Position;
        var area=System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        var bounds=PopupPlacement.Calculate(new(area.Left,area.Top,area.Width,area.Height),cursor.X,cursor.Y,rect.Right-rect.Left,rect.Bottom-rect.Top);
        SetWindowPos(handle,IntPtr.Zero,(int)bounds.Left,(int)bounds.Top,0,0,0x0001|0x0004|0x0010);
    }
    public void Dismiss()
    {
        if(_closed||_closing||!IsVisible)return;
        PanelRoot.BeginAnimation(OpacityProperty,null);PanelRoot.Opacity=1;Hide();
    }
    private void OnDeactivated(object? sender,EventArgs e){if(!_placing)Dismiss();}
    private void OnHide(object sender,RoutedEventArgs e)=>Dismiss();
    private void OnKeyDown(object sender,KeyEventArgs e){if(e.Key==Key.Escape){Dismiss();e.Handled=true;}}
    private void OnOpen(object sender,RoutedEventArgs e){Dismiss();OpenRequested?.Invoke(this,EventArgs.Empty);}
    private void OnStrategies(object sender,RoutedEventArgs e){Dismiss();StrategiesRequested?.Invoke(this,EventArgs.Empty);}
}
