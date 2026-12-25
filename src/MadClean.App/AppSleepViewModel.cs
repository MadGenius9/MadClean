using System.Collections.ObjectModel;
using System.Windows.Input;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.App;

public sealed partial class MainViewModel
{
    private readonly SleepRecord sleepRecord = new(LocalDataFile("sleeping-apps.json"));
    private string sleepStatus = "Shows apps that run things in the background. Putting one to sleep stops that until you wake it. The app stays installed.";
    private SleepApp? selectedSleepApp;
    private bool sleepConfirming;

    public ICommand FindSleepAppsCommand { get; private set; } = null!;
    public ICommand SleepAppCommand { get; private set; } = null!;
    public ICommand ConfirmSleepAppCommand { get; private set; } = null!;
    public ICommand CancelSleepAppCommand { get; private set; } = null!;
    public ICommand WakeAppCommand { get; private set; } = null!;
    public ObservableCollection<SleepApp> SleepApps { get; } = [];
    public string SleepStatus { get => sleepStatus; private set => Set(ref sleepStatus, value); }
    public SleepApp? SelectedSleepApp
    {
        get => selectedSleepApp;
        set { Set(ref selectedSleepApp, value); SleepConfirming = false; PropertyChanged?.Invoke(this, new(nameof(SelectedSleepParts))); }
    }
    public string SelectedSleepParts => SelectedSleepApp == null ? "" : string.Join(", ", SelectedSleepApp.Parts.Where(part => part.On || SelectedSleepApp.Slept.Any(part.Same)).Select(part => part.Label));
    public bool SleepConfirming { get => sleepConfirming; private set { Set(ref sleepConfirming, value); CommandManager.InvalidateRequerySuggested(); } }

    private void InitializeAppSleep()
    {
        FindSleepAppsCommand = new AsyncCommand(() => RunSleepStep(null, false), () => !IsBusy);
        SleepAppCommand = new ActionCommand(() =>
        {
            var app = SelectedSleepApp!;
            SleepStatus = $"Put {app.Name} to sleep? This turns off {AppSleepPolicy.Describe(app.Parts.Where(part => part.On))}. Features that need them, such as syncing or updating itself, stop until you wake it.";
            SleepConfirming = true;
        }, () => !IsBusy && !SleepConfirming && SelectedSleepApp is { CanSleep: true });
        ConfirmSleepAppCommand = new AsyncCommand(() => RunSleepStep(SelectedSleepApp, false), () => !IsBusy && SleepConfirming);
        CancelSleepAppCommand = new ActionCommand(() => { SleepConfirming = false; SleepStatus = "Nothing was changed."; }, () => SleepConfirming);
        WakeAppCommand = new AsyncCommand(() => RunSleepStep(SelectedSleepApp, true), () => !IsBusy && !SleepConfirming && SelectedSleepApp is { CanWake: true });
    }

    /// <summary>Changes one app when given, then always shows what Windows reports now.</summary>
    private async Task RunSleepStep(SleepApp? change, bool wake)
    {
        if (IsBusy) return;
        IsBusy = true; SleepConfirming = false;
        ReportWork(new(null, change == null ? "Finding background apps." : wake ? $"Waking {change.Name}." : $"Putting {change.Name} to sleep."));
        try
        {
            string? problem = change == null ? null : await AppSleeper.SetAsync(Environment.ProcessPath!, change, wake, sleepRecord);
            var (found, complete) = await Task.Run(AppSleeper.Find);
            SleepApps.Clear();
            if (sleepRecord.Load() is not { } slept) { SleepStatus = "MadClean's record of sleeping apps could not be read, so sleeping is off."; return; }
            foreach (var app in AppSleepPolicy.Combine(found, slept)) SleepApps.Add(app);
            SelectedSleepApp = change == null ? null : SleepApps.FirstOrDefault(app => app.Name.Equals(change.Name, StringComparison.OrdinalIgnoreCase));
            string counts = $"{SleepApps.Count(app => !app.CanWake)} awake, {SleepApps.Count(app => app.CanWake)} put to sleep." + (complete ? "" : " Some places could not be read.");
            SleepStatus = change == null ? counts
                : problem != null ? $"{change.Name}: {problem}"
                : wake ? $"{change.Name} is awake again. {counts}"
                : $"{change.Name} is asleep. A window of it that is open now stays open until you close it. {counts}";
            if (change != null) Event(ActivityArea.AppSleep, problem == null ? ActivityOutcome.Completed : ActivityOutcome.Failed);
        }
        catch (Exception) { SleepStatus = "Something went wrong. Choose Show background apps to see how things are now."; }
        finally { IsBusy = false; }
    }
}
