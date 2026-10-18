using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZapretGui.Core;

/// <summary>Reads PE icon resources off the UI thread. Never launches the executable or downloads an image.</summary>
internal static class ExecutableIcons
{
    private const int CacheLimit = 96;
    private static readonly object Gate = new();
    private static readonly Dictionary<string,Task<ImageSource>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> Order = new();
    private static readonly SemaphoreSlim Workers = new(2,2);
    public static ImageSource Fallback { get; } = CreateFallback();
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file,int index,out IntPtr large,out IntPtr small,uint count);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    public static Task<ImageSource> GetAsync(string? path,CancellationToken cancellation=default)
    {
        if (cancellation.IsCancellationRequested) return Task.FromCanceled<ImageSource>(cancellation);
        try { path=ApplicationScopePolicy.ValidatePath(path!); }
        catch { return Task.FromResult(Fallback); }
        Task<ImageSource> task;
        lock(Gate)
        {
            if(!Cache.TryGetValue(path,out task!))
            {
                while(Cache.Count>=CacheLimit && Order.Count>0)
                {
                    var oldest=Order.Peek();
                    if(!Cache[oldest].IsCompleted) return Task.FromResult(Fallback);
                    Order.Dequeue();Cache.Remove(oldest);
                }
                task=ReadAsync(path);Cache.Add(path,task);Order.Enqueue(path);
            }
        }
        return task.WaitAsync(cancellation);
    }
    private static async Task<ImageSource> ReadAsync(string path)
    {
        await Workers.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(()=>Read(path)).ConfigureAwait(false); }
        catch { return Fallback; }
        finally { Workers.Release(); }
    }
    private static ImageSource Read(string path)
    {
        IntPtr large=IntPtr.Zero,small=IntPtr.Zero;
        try
        {
            // Avoid mapped drives and reparse-point paths: reading a badge must not contact a file server.
            if(new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed) return Fallback;
            var root=Path.GetPathRoot(path)!;
            var current=root;
            foreach(var part in path[root.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries))
            {
                current=Path.Combine(current,part);
                if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)return Fallback;
            }
            if(!File.Exists(path)||ExtractIconExW(path,0,out large,out small,1) is 0 or uint.MaxValue) return Fallback;
            var handle=large!=IntPtr.Zero?large:small;
            if(handle==IntPtr.Zero)return Fallback;
            var image=Imaging.CreateBitmapSourceFromHIcon(handle,Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(32,32));
            image.Freeze();return image;
        }
        catch { return Fallback; }
        finally { if(large!=IntPtr.Zero)DestroyIcon(large);if(small!=IntPtr.Zero&&small!=large)DestroyIcon(small); }
    }
    private static ImageSource CreateFallback()
    {
        var group=new DrawingGroup();
        using(var dc=group.Open())
        {
            var pen=new Pen(new SolidColorBrush(Color.FromRgb(170,170,170)),1.5);
            dc.DrawRoundedRectangle(null,pen,new Rect(3,4,26,24),4,4);
            dc.DrawLine(pen,new Point(3,11),new Point(29,11));
            dc.DrawLine(pen,new Point(8,7.5),new Point(11,7.5));
        }
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
}

public sealed record ApplicationBadge(string Path)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
}
