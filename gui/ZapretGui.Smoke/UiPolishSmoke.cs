using ZapretGui.Core;

namespace ZapretGui.Smoke;

internal static class UiPolishSmoke
{
    public static int Run()
    {
        var count=0;
        void Check(bool ok,string text){count++;if(!ok)throw new InvalidOperationException(text);}
        var history=new PacketHistory(4);
        Check(history.Values.Length==4&&history.Samples.All(s=>s.Time==default),"Empty history invented timestamps.");
        var first=new DateTimeOffset(2026,10,18,10,0,0,TimeSpan.FromHours(2));
        for(var i=0;i<7;i++)history.Push(i+.25,first.AddMilliseconds(i*500));
        Check(history.Values.SequenceEqual(new[]{3.25,4.25,5.25,6.25}),"History did not keep the latest bounded values.");
        Check(history.Samples.Select(s=>s.PacketsPerSecond).SequenceEqual(history.Values),"Graph and readout used different samples.");
        Check(history.Samples[0].Time==first.AddMilliseconds(1500)&&history.Samples[^1].Time==first.AddMilliseconds(3000),"Measurement timestamps were reconstructed instead of preserved.");
        Check(PacketHistory.IndexAt(-1,4)==0&&PacketHistory.IndexAt(2,4)==3,"Graph pointer escaped its history.");
        Check(PacketHistory.IndexAt(.5,5)==2&&PacketHistory.IndexAt(double.NaN,4)==-1&&PacketHistory.IndexAt(1,0)==-1,"Invalid graph hit-testing.");
        history.Push(double.PositiveInfinity,first);history.Push(-1,first);
        Check(history.Values.All(double.IsFinite)&&history.Values.All(v=>v>=0),"Invalid samples reached the graph.");
        history.Clear();Check(history.Values.All(v=>v==0)&&history.Samples.All(s=>s.Time==default),"Restart retained old history/readouts.");
        foreach(var area in new[]{new PopupBounds(0,0,1920,1040),new(-1920,0,1920,1080),new(0,-1440,2560,1400),new(80,0,1840,1080)})
        foreach(var scale in new[]{1d,1.25,1.5,2})
        foreach(var anchor in new[]{(area.Left,area.Top),(area.Left+area.Width,area.Top+area.Height),(area.Left+100,area.Top+100)})
        {
            var popup=PopupPlacement.Calculate(area,anchor.Item1,anchor.Item2,360*scale,430*scale);
            Check(popup.Left>=area.Left&&popup.Top>=area.Top&&popup.Left+popup.Width<=area.Left+area.Width&&popup.Top+popup.Height<=area.Top+area.Height,"Tray popup escaped a monitor work area or taskbar at a supported DPI.");
        }
        return count;
    }
}
