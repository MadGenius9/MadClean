using System.Globalization;
using System.Windows.Input;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.App;

public sealed record CleanDayChoice(string Title, DayOfWeek? Day);
public sealed record CleanHourChoice(string Title, int Hour);

public sealed partial class MainViewModel
{
    private string cleanScheduleStatus = "Not checked.";
    private bool cleanScheduleShown, scheduleTemp = true, scheduleCache = true, scheduleHistory, scheduleCookies;
    private CleanDayChoice selectedCleanDay = null!;
    private CleanHourChoice selectedCleanHour = null!;

    public ICommand SaveCleanScheduleCommand { get; private set; } = null!;
    public ICommand RemoveCleanScheduleCommand { get; private set; } = null!;
    public IReadOnlyList<CleanDayChoice> CleanDays { get; } =
        [new("Every day", null), .. Enum.GetValues<DayOfWeek>().Select(day => new CleanDayChoice($"Every {CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(day)}", day))];
    public IReadOnlyList<CleanHourChoice> CleanHours { get; } =
        Enumerable.Range(0, 24).Select(hour => new CleanHourChoice(DateTime.Today.AddHours(hour).ToString("t"), hour)).ToArray();
    public CleanDayChoice SelectedCleanDay { get => selectedCleanDay; set => Set(ref selectedCleanDay, value); }
    public CleanHourChoice SelectedCleanHour { get => selectedCleanHour; set => Set(ref selectedCleanHour, value); }
    public bool ScheduleTemp { get => scheduleTemp; set => Set(ref scheduleTemp, value); }
    public bool ScheduleCache { get => scheduleCache; set => Set(ref scheduleCache, value); }
    public bool ScheduleHistory { get => scheduleHistory; set => Set(ref scheduleHistory, value); }
    public bool ScheduleCookies { get => scheduleCookies; set => Set(ref scheduleCookies, value); }
    public string CleanScheduleStatus { get => cleanScheduleStatus; private set => Set(ref cleanScheduleStatus, value); }

    private void InitializeCleanSchedule()
    {
        selectedCleanDay = CleanDays.Single(choice => choice.Day == DayOfWeek.Sunday);
        selectedCleanHour = CleanHours[12];
        SaveCleanScheduleCommand = new AsyncCommand(() => ChangeCleanScheduleAsync(false), () => !IsBusy);
        RemoveCleanScheduleCommand = new AsyncCommand(() => ChangeCleanScheduleAsync(true), () => !IsBusy);
    }

    /// <summary>Runs when the Cleanup page opens. Only the first look fills in the choices, so later ones never undo an edit.</summary>
    public async Task ShowCleanScheduleAsync()
    {
        try
        {
            var state = await Task.Run(ScheduledCleaning.Read);
            CleanScheduleStatus = CleanSchedulePolicy.Describe(state, Environment.ProcessPath ?? "");
            if (cleanScheduleShown) return;
            cleanScheduleShown = true;
            if (state?.Schedule is not { } schedule) return;
            SelectedCleanDay = CleanDays.Single(choice => choice.Day == schedule.Day);
            SelectedCleanHour = CleanHours[schedule.Hour];
            ScheduleTemp = schedule.Kinds.Contains(JunkKind.TempFiles);
            ScheduleCache = schedule.Kinds.Contains(JunkKind.BrowserCache);
            ScheduleHistory = schedule.Kinds.Contains(JunkKind.BrowserHistory);
            ScheduleCookies = schedule.Kinds.Contains(JunkKind.BrowserCookies);
        }
        catch (Exception) { CleanScheduleStatus = "The schedule could not be read from Windows Task Scheduler."; }
    }

    private async Task ChangeCleanScheduleAsync(bool remove)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var kinds = new[] { (ScheduleTemp, JunkKind.TempFiles), (ScheduleCache, JunkKind.BrowserCache), (ScheduleHistory, JunkKind.BrowserHistory), (ScheduleCookies, JunkKind.BrowserCookies) }
                .Where(choice => choice.Item1).Select(choice => choice.Item2).ToArray();
            var schedule = new CleanSchedule(kinds, SelectedCleanDay.Day, SelectedCleanHour.Hour);
            string? problem = await Task.Run(() => remove ? ScheduledCleaning.Remove() : ScheduledCleaning.Save(schedule, Environment.ProcessPath ?? ""));
            cleanScheduleShown = true;
            if (problem == null) await ShowCleanScheduleAsync();
            else CleanScheduleStatus = $"The schedule was not {(remove ? "turned off" : "saved")}. {problem}";
            Event(ActivityArea.CleanSchedule, problem == null ? ActivityOutcome.Completed : ActivityOutcome.Failed);
        }
        catch (Exception) { CleanScheduleStatus = "Windows Task Scheduler did not answer. Try again."; }
        finally { IsBusy = false; }
    }
}
