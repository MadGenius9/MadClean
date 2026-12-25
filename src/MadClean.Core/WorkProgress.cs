namespace MadClean.Core;

/// <summary>Where a scan is. Fraction is null when nobody can know how much is left.</summary>
public sealed record WorkStep(double? Fraction, string Text);

/// <summary>
/// The update scan as one line. WinGet reports its steps and then every app, which fills the first half. Windows Update
/// reports nothing until it answers, so the second half fills only then, and the words say what is still awaited.
/// </summary>
public sealed class UpdateScanProgress
{
    private WorkStep apps = new(0, "starting");
    private bool appsDone, driversDone;

    public WorkStep Apps(WorkStep step) { apps = step; return Now; }
    public WorkStep AppsFinished() { appsDone = true; return Now; }
    public WorkStep DriversFinished() { driversDone = true; return Now; }
    public WorkStep Now => new((appsDone ? 0.5 : Math.Clamp(apps.Fraction ?? 0, 0, 1) / 2) + (driversDone ? 0.5 : 0),
        string.Join(" ", new[] { appsDone ? "" : $"Apps: {apps.Text}.", driversDone ? "" : "Drivers: waiting for Windows Update." }.Where(text => text.Length > 0)));
}

/// <summary>Counts finished checks out of a fixed set, and names the ones still running.</summary>
public sealed class CheckListProgress(params string[] names)
{
    private readonly List<string> open = [.. names];
    public WorkStep Finished(string name) { open.Remove(name); return Now; }
    public WorkStep Now => new((names.Length - open.Count) / (double)names.Length, open.Count == 0 ? "Finishing." : $"Checking {string.Join(", ", open)}.");
}

/// <summary>The line under the bar. A percentage appears only when it is real.</summary>
public static class WorkLine
{
    public static string Format(double? percent, string text, TimeSpan elapsed) =>
        (percent is { } known ? $"{Math.Floor(known):0}%  ·  " : "") + (text.Length == 0 ? "Working." : text) + $"  ·  {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
}
