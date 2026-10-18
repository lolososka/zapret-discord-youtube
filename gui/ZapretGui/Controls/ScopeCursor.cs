using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using ZapretGui.Core;

namespace ZapretGui.Controls;

/// <summary>Event-driven overlay: no render timer, no interpolation or invented timestamps.</summary>
public sealed class ScopeCursor : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty=DependencyProperty.Register(nameof(Samples),typeof(IReadOnlyList<PacketSample>),typeof(ScopeCursor),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender,(d,_)=>((ScopeCursor)d).Refresh()));
    public IReadOnlyList<PacketSample>? Samples { get=>(IReadOnlyList<PacketSample>?)GetValue(SamplesProperty);set=>SetValue(SamplesProperty,value); }
    public static readonly DependencyProperty CursorBrushProperty=DependencyProperty.Register(nameof(CursorBrush),typeof(Brush),typeof(ScopeCursor),new FrameworkPropertyMetadata(Brushes.White,FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush CursorBrush { get=>(Brush)GetValue(CursorBrushProperty);set=>SetValue(CursorBrushProperty,value); }
    private double? _fraction;
    private bool _keyboard;
    public string ReadoutText { get;private set; }="";
    internal int CurrentIndex { get;private set; }=-1;
    public ScopeCursor()
    {
        Focusable=true;Cursor=Cursors.Cross;
        SetResourceReference(CursorBrushProperty,"BrushAccentMid");
        AutomationProperties.SetName(this,"История пакетов сетевого интерфейса");
        AutomationProperties.SetHelpText(this,"Наведите указатель или используйте стрелки, Home и End. Escape скрывает значение.");
        MouseMove+=(_,e)=> { _keyboard=false;Inspect((e.GetPosition(this).X-3)/Math.Max(1,ActualWidth-6)); };
        MouseLeave+=(_,_)=> { if(!IsKeyboardFocusWithin)Clear(); };
        MouseLeftButtonDown+=(_,e)=> { Focus();Inspect((e.GetPosition(this).X-3)/Math.Max(1,ActualWidth-6));e.Handled=true; };
        GotKeyboardFocus+=(_,_)=> { if(_fraction is null)Inspect(1);InvalidateVisual(); };
        LostKeyboardFocus+=(_,_)=> { if(!IsMouseOver)Clear(); };
        Unloaded+=(_,_)=>Clear();
    }
    internal void Inspect(double fraction)
    { _fraction=double.IsFinite(fraction)?Math.Clamp(fraction,0,1):null;Refresh(); }
    internal void Clear(){_fraction=null;CurrentIndex=-1;ReadoutText="";InvalidateVisual();}
    public void Refresh()
    {
        var previous=ReadoutText;
        CurrentIndex=_fraction is {} x && Samples is {} samples ? PacketHistory.IndexAt(x,samples.Count) : -1;
        ReadoutText=CurrentIndex>=0&&Samples![CurrentIndex].Time!=default ?
            $"{Samples[CurrentIndex].Time.ToLocalTime():HH:mm:ss.fff}  ·  {Samples[CurrentIndex].PacketsPerSecond:N1} пак/с" : "";
        if(_keyboard)AutomationProperties.SetHelpText(this,ReadoutText.Length==0?"Замер ещё не записан":ReadoutText);
        if(_keyboard&&previous!=ReadoutText)UIElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty,previous,ReadoutText);
        InvalidateVisual();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(e.Key==Key.Escape){Clear();e.Handled=true;return;}
        if(Samples is not {Count:>0} samples)return;
        if(e.Key is not(Key.Left or Key.Right or Key.Home or Key.End))return;
        var first=Enumerable.Range(0,samples.Count).FirstOrDefault(i=>samples[i].Time!=default,-1);
        if(first<0)return;
        var index=CurrentIndex<first?samples.Count-1:CurrentIndex;
        index=e.Key switch{Key.Home=>first,Key.End=>samples.Count-1,Key.Left=>Math.Max(first,index-1),_=>Math.Min(samples.Count-1,index+1)};
        _keyboard=true;Inspect((double)index/Math.Max(1,samples.Count-1));e.Handled=true;
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        if(ActualWidth<40||ActualHeight<32)return;
        if(IsKeyboardFocused)dc.DrawRectangle(null,new Pen(new SolidColorBrush(Color.FromArgb(70,240,240,240)),1),new Rect(.5,.5,ActualWidth-1,ActualHeight-1));
        if(ReadoutText.Length==0||CurrentIndex<0||Samples is not {Count:>0} samples||CurrentIndex>=samples.Count)return;
        var peak=Math.Max(1,samples.Max(sample=>sample.PacketsPerSecond));
        var x=3+(double)CurrentIndex/Math.Max(1,samples.Count-1)*(ActualWidth-6);
        var baseline=ActualHeight-1;
        var y=baseline-Math.Clamp(samples[CurrentIndex].PacketsPerSecond/peak,0,1)*Math.Max(1,baseline-22);
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(100,230,230,230)),1),new Point(x,22),new Point(x,baseline));
        dc.DrawEllipse(CursorBrush,new Pen(new SolidColorBrush(Color.FromRgb(15,15,15)),2),new Point(x,y),4,4);
        var typeface=new Typeface(TryFindResource("FontMono") as FontFamily??new FontFamily("Consolas"),FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
        var text=new FormattedText(ReadoutText,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,typeface,11,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var boxWidth=Math.Min(ActualWidth-8,text.Width+20);
        var left=Math.Clamp(x+12,4,Math.Max(4,ActualWidth-boxWidth-4));
        var top=ActualHeight>100?34:4;
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(24,24,24)),new Pen(new SolidColorBrush(Color.FromRgb(60,60,60)),1),new Rect(left,top,boxWidth,29),5,5);
        dc.PushClip(new RectangleGeometry(new Rect(left+6,top,boxWidth-12,29)));
        dc.DrawText(text,new Point(left+10,top+7));dc.Pop();dc.Pop();
    }
    protected override AutomationPeer OnCreateAutomationPeer()=>new CursorPeer(this);
    private sealed class CursorPeer(ScopeCursor owner) : FrameworkElementAutomationPeer(owner),IValueProvider
    {
        protected override string GetClassNameCore()=>nameof(ScopeCursor);
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Custom;
        public override object? GetPattern(PatternInterface patternInterface)=>patternInterface==PatternInterface.Value?this:base.GetPattern(patternInterface);
        public bool IsReadOnly=>true;
        public string Value=>owner.ReadoutText;
        public void SetValue(string value)=>throw new InvalidOperationException("История замеров доступна только для чтения.");
    }
}
