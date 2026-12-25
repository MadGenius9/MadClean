using System.Collections.ObjectModel;
using System.Windows.Input;
using MadClean.Core;
using MadClean.Windows.WinGet;

namespace MadClean.App;

public sealed partial class MainViewModel
{
    private readonly StructuredWingetInventory appRemover = new();
    private readonly AppRemovalHistory appRemovalHistory = new(LocalDataFile("uninstall-history.jsonl"));
    private IReadOnlyList<InstalledProgram> removablePrograms = [];
    private string appRemovalStatus = "Shows the apps on this PC. Nothing is uninstalled until you confirm.", appRemovalSearch = "";
    private bool appRemovalConfirming, appRemovalActive;
    private InstalledProgram? selectedRemovableProgram;

    public ICommand ShowRemovableProgramsCommand { get; private set; } = null!;
    public ICommand UninstallProgramCommand { get; private set; } = null!;
    public ICommand ConfirmUninstallProgramCommand { get; private set; } = null!;
    public ICommand CancelUninstallProgramCommand { get; private set; } = null!;
    public ObservableCollection<InstalledProgram> RemovablePrograms { get; } = [];
    public string AppRemovalStatus { get => appRemovalStatus; private set => Set(ref appRemovalStatus, value); }
    public string AppRemovalSearch { get => appRemovalSearch; set { Set(ref appRemovalSearch, value); FilterRemovablePrograms(); } }
    public bool AppRemovalConfirming
    {
        get => appRemovalConfirming;
        private set { Set(ref appRemovalConfirming, value); PropertyChanged?.Invoke(this, new(nameof(CanChooseRemovableProgram))); CommandManager.InvalidateRequerySuggested(); }
    }
    // The app named in the question must stay the app that is removed.
    public bool CanChooseRemovableProgram => !appRemovalConfirming && !appRemovalActive;
    public bool HasRunningAppRemoval => appRemovalActive;
    public InstalledProgram? SelectedRemovableProgram
    { get => selectedRemovableProgram; set { Set(ref selectedRemovableProgram, value); CommandManager.InvalidateRequerySuggested(); } }

    private void InitializeAppRemoval()
    {
        ShowRemovableProgramsCommand = new AsyncCommand(ShowRemovableProgramsAsync, () => !IsBusy && !AppRemovalConfirming);
        UninstallProgramCommand = new ActionCommand(AskToUninstall, () => !IsBusy && !AppRemovalConfirming && SelectedRemovableProgram != null);
        ConfirmUninstallProgramCommand = new AsyncCommand(UninstallProgramAsync, () => !IsBusy && AppRemovalConfirming);
        CancelUninstallProgramCommand = new ActionCommand(() => { AppRemovalConfirming = false; AppRemovalStatus = "Nothing was uninstalled."; }, () => !IsBusy && AppRemovalConfirming);
    }

    public void ExplainAppRemovalCloseBlock() => Status = "An uninstaller is still running. Finish or cancel it in its own window, then close MadClean.";

    private async Task ShowRemovableProgramsAsync()
    {
        if (IsBusy) return;
        IsBusy = true; AppRemovalStatus = "Reading the app list…";
        try
        {
            var list = await appRemover.ReadInstalledProgramsAsync(WorkReporter());
            ShowRemovablePrograms(list);
            AppRemovalStatus = list.Programs == null ? list.Problem : $"{list.Programs.Count:N0} apps." + (list.Complete ? "" : " Some could not be read and are missing here.");
        }
        catch (Exception) { AppRemovalStatus = "The app list could not be read. Try again."; }
        finally { IsBusy = false; }
    }

    private void AskToUninstall()
    {
        if (SelectedRemovableProgram is not { } program) return;
        if (AppRemovalPolicy.Refusal(program) is { } refusal) { AppRemovalStatus = $"{program.Name} was not uninstalled. {refusal}"; return; }
        AppRemovalStatus = AppRemovalPolicy.Question(program);
        AppRemovalConfirming = true;
    }

    private async Task UninstallProgramAsync()
    {
        if (IsBusy || !AppRemovalConfirming || SelectedRemovableProgram is not { } program) return;
        IsBusy = true; appRemovalActive = true; AppRemovalConfirming = false;
        AppRemovalStatus = $"Uninstalling {program.Name}. Windows may ask for permission, and the app may show its own window.";
        Event(ActivityArea.AppRemoval, ActivityOutcome.Started);
        try
        {
            var (result, after) = await appRemover.UninstallAsync(program);
            bool saved = appRemovalHistory.Append(result);
            if (after.Programs != null) ShowRemovablePrograms(after);
            AppRemovalStatus = AppRemovalPolicy.Describe(result) + (saved ? "" : " The record of this could not be saved.");
            Event(ActivityArea.AppRemoval, result.State switch
            {
                AppRemovalState.Removed => ActivityOutcome.Completed,
                AppRemovalState.Failed => ActivityOutcome.Failed,
                _ => ActivityOutcome.Partial
            });
        }
        catch (Exception) { AppRemovalStatus = $"Something went wrong while uninstalling {program.Name}. Show the list again to see if it is still there."; Event(ActivityArea.AppRemoval, ActivityOutcome.Failed); }
        finally
        {
            appRemovalActive = false; IsBusy = false; Status = AppRemovalStatus;
            PropertyChanged?.Invoke(this, new(nameof(CanChooseRemovableProgram)));
        }
    }

    private void ShowRemovablePrograms(InstalledProgramList list)
    {
        removablePrograms = list.Programs ?? [];
        FilterRemovablePrograms();
    }

    private void FilterRemovablePrograms()
    {
        var keep = SelectedRemovableProgram;
        RemovablePrograms.Clear();
        foreach (var program in AppRemovalPolicy.Search(removablePrograms, AppRemovalSearch)) RemovablePrograms.Add(program);
        SelectedRemovableProgram = keep != null && RemovablePrograms.Contains(keep) ? keep : null;
    }
}
