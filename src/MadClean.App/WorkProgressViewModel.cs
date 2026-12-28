using System.Diagnostics;
using System.Windows.Threading;
using MadClean.Core;

namespace MadClean.App;

/// <summary>The progress bar at the top of every page. It shows for anything that makes the owner wait.</summary>
public sealed partial class MainViewModel
{
    private readonly Stopwatch workClock = new();
    private readonly DispatcherTimer workTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private double? workPercent;
    private string workText = "", workPrefix = "";
    private double workFrom, workTo = 1;
    private int workRun;

    public bool ShowWork => IsBusy || healthActive || inspectionActive;
    public bool WorkIsOpenEnded => ShowWork && workPercent == null;
    public double WorkPercent => workPercent ?? 0;
    public string WorkLineText => ShowWork ? WorkLine.Format(workPercent, workPrefix + workText, workClock.Elapsed) : "";

    private void InitializeWorkProgress() => workTimer.Tick += (_, _) => PropertyChanged?.Invoke(this, new(nameof(WorkLineText)));

    /// <summary>Call whenever something starts or stops. A health check or an inspection is one piece of work, although its parts start and stop.</summary>
    private void WorkChanged()
    {
        if (ShowWork && !workTimer.IsEnabled)
        {
            workPercent = null; workText = workPrefix = ""; workFrom = 0; workTo = 1;
            workClock.Restart(); workTimer.Start();
        }
        else if (!ShowWork && workTimer.IsEnabled)
        {
            workRun++; // Anything still reporting belongs to the work that just ended.
            workTimer.Stop(); workClock.Stop();
        }
        NotifyWork();
    }

    /// <summary>Everything reported after this fills only this step's share of the bar.</summary>
    private void BeginWorkStage(int step, int of, string text)
    {
        workFrom = (step - 1d) / of; workTo = step / (double)of; workPrefix = $"Step {step} of {of}. ";
        ReportWork(new(0, text));
    }

    private void ReportWork(WorkStep step)
    {
        if (!ShowWork) return;
        workText = step.Text;
        // A bar that runs backwards tells nobody anything.
        if (step.Fraction is { } part) workPercent = Math.Max(workPercent ?? 0, 100 * (workFrom + (workTo - workFrom) * Math.Clamp(part, 0, 1)));
        else if (workFrom == 0 && workTo == 1) workPercent = null;
        NotifyWork();
    }

    /// <summary>For work on other threads. Reports that arrive after the work ended are dropped.</summary>
    private IProgress<WorkStep> WorkReporter(Func<WorkStep, WorkStep>? change = null)
    {
        int run = workRun;
        return new Progress<WorkStep>(step => { if (run == workRun) ReportWork(change == null ? step : change(step)); });
    }

    private void NotifyWork()
    {
        foreach (string name in new[] { nameof(ShowWork), nameof(WorkIsOpenEnded), nameof(WorkPercent), nameof(WorkLineText) }) PropertyChanged?.Invoke(this, new(name));
    }
}
