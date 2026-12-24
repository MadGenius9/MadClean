using System.Collections.ObjectModel;
using System.Windows.Input;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.App;

public sealed partial class MainViewModel
{
    private string startupSwitchStatus = "Shows the programs that start when you sign in. Turning one off keeps it installed, and you can turn it back on.";
    private StartupProgram? selectedStartupProgram;
    public ICommand ShowStartupProgramsCommand { get; private set; } = null!;
    public ICommand TurnStartupOnCommand { get; private set; } = null!;
    public ICommand TurnStartupOffCommand { get; private set; } = null!;
    public ObservableCollection<StartupProgram> StartupPrograms { get; } = [];
    public string StartupSwitchStatus { get => startupSwitchStatus; private set => Set(ref startupSwitchStatus, value); }
    public StartupProgram? SelectedStartupProgram { get => selectedStartupProgram; set { Set(ref selectedStartupProgram, value); CommandManager.InvalidateRequerySuggested(); } }

    private void InitializeStartupSwitches()
    {
        ShowStartupProgramsCommand = new AsyncCommand(() => RunStartupStep(null, false), () => !IsBusy);
        TurnStartupOnCommand = new AsyncCommand(() => RunStartupStep(SelectedStartupProgram, true), () => !IsBusy && SelectedStartupProgram is { Enabled: false });
        TurnStartupOffCommand = new AsyncCommand(() => RunStartupStep(SelectedStartupProgram, false), () => !IsBusy && SelectedStartupProgram is { Enabled: true });
    }

    /// <summary>Changes one program when given, then always shows what Windows reports now.</summary>
    private async Task RunStartupStep(StartupProgram? change, bool enable)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            string? problem = change == null ? null : await StartupSwitches.SetAsync(Environment.ProcessPath!, change, enable);
            var (programs, complete) = await Task.Run(StartupSwitches.Read);
            StartupPrograms.Clear();
            foreach (var program in programs) StartupPrograms.Add(program);
            SelectedStartupProgram = change == null ? null : programs.FirstOrDefault(program => program.Place == change.Place && program.Name == change.Name);
            string counts = $"{programs.Count(program => program.Enabled)} on, {programs.Count(program => !program.Enabled)} off." + (complete ? "" : " Some places could not be read.");
            StartupSwitchStatus = change == null ? counts
                : problem != null ? $"{change.Label} was not changed. {problem}"
                : $"{change.Label} is now {(enable ? "on" : "off")}. It takes effect the next time you sign in. {counts}";
            if (change != null) Event(ActivityArea.StartupSwitch, problem == null ? ActivityOutcome.Completed : ActivityOutcome.Failed);
        }
        catch (Exception) { StartupSwitchStatus = "The startup list could not be read. Try again."; }
        finally { IsBusy = false; }
    }
}
