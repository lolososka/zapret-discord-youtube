using ZapretGui.Controls;

namespace ZapretGui.Smoke;

internal static class CursorRevealSmoke
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
        var trail = new CursorRevealTrail();
        Check(trail.Count == 0, "Idle backdrop must be empty.");
        trail.Move(20, 30, 600, 500, 100);
        Check(trail.Count == 1 && trail.Marks[0].X == 20, "The first point must appear at the pointer.");
        trail.Move(260, 30, 600, 500, 116);
        Check(trail.Count == 11, "Fast motion must be interpolated to avoid holes.");
        Check(trail.Marks.All(mark => mark.X is >= 20 and <= 260 && mark.Y == 30), "Interpolation left the surface.");
        int before = trail.Count;
        trail.Move(260, 30, 600, 500, 120);
        Check(trail.Count == before, "Stationary input must not continually add marks.");
        for (int i = 0; i < 1000; i++) trail.Move(i % 2 == 0 ? 0 : 600, 200, 600, 500, 120 + i);
        Check(trail.Count == CursorRevealTrail.MaximumMarks, "The trail must have bounded memory and draw cost.");
        trail.Advance(3000);
        Check(trail.Count == 0, "Idle marks must expire so rendering can stop.");
        trail.Clear(); trail.Move(10, 10, 600, 500, 10); trail.Leave(); trail.Move(590, 490, 600, 500, 20);
        Check(trail.Count == 2, "Leaving and re-entering must not draw a bridge across the panel.");
        trail.Move(double.NaN, 10, 600, 500, 30);
        trail.Move(10, double.PositiveInfinity, 600, 500, 30);
        trail.Move(-1, 10, 600, 500, 30);
        trail.Move(10, 10, 0, 500, 30);
        trail.Move(10, 10, 600, 500, double.NaN);
        Check(trail.Count == 2, "Invalid pointer or surface data must not enter the renderer.");
        trail.Advance(5);
        Check(trail.Count == 0, "A reset time source must not preserve future marks.");
        var mark = new CursorRevealMark(0, 0, 100);
        Check(CursorRevealTrail.Opacity(mark, 100) == 1, "Fresh marks must be visible.");
        Check(CursorRevealTrail.Opacity(mark, 850) == .25, "The trail must fade smoothly.");
        Check(CursorRevealTrail.Opacity(mark, 1600) == 0 && CursorRevealTrail.Opacity(mark, 5000) == 0, "Expired marks must disappear completely.");
        Check(CursorRevealTrail.Opacity(mark, double.NaN) == 0, "Malformed time must not reach a drawing opacity.");
        trail.Clear(); Check(trail.Count == 0, "Lifecycle cleanup must remove all marks.");
        Check(new ZapretGui.Core.AppSettings().CursorBackground, "The new optional preference must keep old settings compatible.");
        var oldSettings = System.Text.Json.JsonSerializer.Deserialize<ZapretGui.Core.AppSettings>("{\"Accent\":\"Rose\",\"LastStrategy\":\"general (ALT13).bat\",\"ReducedMotion\":true}")!;
        Check(oldSettings.CursorBackground && oldSettings.Accent == "Rose" && oldSettings.LastStrategy == "general (ALT13).bat" && oldSettings.ReducedMotion,
            "Loading an older settings file must preserve its preferences.");
        var disabled = System.Text.Json.JsonSerializer.Deserialize<ZapretGui.Core.AppSettings>("{\"CursorBackground\":false}")!;
        Check(!disabled.CursorBackground, "An explicit opt-out must survive settings loading.");
        return checks;
    }
}
