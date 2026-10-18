namespace ZapretGui.Core;

public readonly record struct PacketSample(DateTimeOffset Time, double PacketsPerSecond);

/// <summary>Bounded, UI-thread history. Empty slots have no timestamp, not fabricated zero measurements.</summary>
internal sealed class PacketHistory(int capacity)
{
    public double[] Values { get; } = new double[capacity > 1 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity))];
    public PacketSample[] Samples { get; } = new PacketSample[capacity];
    public void Clear() { Array.Clear(Values); Array.Clear(Samples); }
    public void Push(double value, DateTimeOffset time)
    {
        value = double.IsFinite(value) ? Math.Max(0, value) : 0;
        Array.Copy(Values, 1, Values, 0, Values.Length - 1);
        Array.Copy(Samples, 1, Samples, 0, Samples.Length - 1);
        Values[^1] = value; Samples[^1] = new(time, value);
    }
    public static int IndexAt(double fraction, int count)
        => count < 1 || !double.IsFinite(fraction) ? -1 : (int)Math.Round(Math.Clamp(fraction, 0, 1) * (count - 1));
}
