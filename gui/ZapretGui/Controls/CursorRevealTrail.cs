namespace ZapretGui.Controls;

public readonly record struct CursorRevealMark(double X, double Y, double CreatedAt);

// Bounded, device-independent trail. Time is monotonic milliseconds, not wall time.
public sealed class CursorRevealTrail
{
    public const int MaximumMarks = 72;
    public const double LifetimeMs = 1500;
    private readonly List<CursorRevealMark> _marks = [];
    private CursorRevealMark? _last;
    private double _lastTime;

    public IReadOnlyList<CursorRevealMark> Marks => _marks;
    public int Count => _marks.Count;

    public void Move(double x, double y, double width, double height, double now)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height)
            || !double.IsFinite(now) || width <= 0 || height <= 0 || x < 0 || y < 0 || x > width || y > height)
        { Leave(); return; }
        if (now < _lastTime) Clear();
        Advance(now);
        var point = new CursorRevealMark(x, y, now);
        if (_last is { } previous)
        {
            var distance = Math.Sqrt(Math.Pow(x - previous.X, 2) + Math.Pow(y - previous.Y, 2));
            if (distance < 2) return;
            var count = Math.Clamp((int)Math.Ceiling(distance / 24), 1, 12);
            for (int index = 1; index <= count; index++)
                Add(new(previous.X + (x - previous.X) * index / count, previous.Y + (y - previous.Y) * index / count, now));
        }
        else Add(point);
        _last = point;
    }

    public void Advance(double now)
    {
        if (!double.IsFinite(now)) return;
        if (now < _lastTime) { Clear(); _lastTime = now; return; }
        _lastTime = now;
        _marks.RemoveAll(mark => now - mark.CreatedAt >= LifetimeMs);
    }

    public static double Opacity(CursorRevealMark mark, double now)
    {
        if (!double.IsFinite(now) || !double.IsFinite(mark.CreatedAt)) return 0;
        var remaining = Math.Clamp(1 - Math.Max(0, now - mark.CreatedAt) / LifetimeMs, 0, 1);
        return remaining * remaining;
    }

    public void Leave() => _last = null;
    public void Clear() { _marks.Clear(); _last = null; _lastTime = 0; }
    private void Add(CursorRevealMark point)
    {
        if (_marks.Count >= MaximumMarks) _marks.RemoveAt(0);
        _marks.Add(point);
    }
}
