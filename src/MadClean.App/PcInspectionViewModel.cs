using System.Windows.Input;

namespace MadClean.App;

/// <summary>"Inspect this PC": the local checks, then the same scan for app and driver updates that the Updates page runs. It installs nothing.</summary>
public sealed partial class MainViewModel
{
    private bool inspectionActive, inspectionStopped;

    public ICommand InspectCommand { get; private set; } = null!;

    private void InitializePcInspection() => InspectCommand = new AsyncCommand(InspectAsync, () => !IsBusy && !healthActive && !inspectionActive);

    private async Task InspectAsync()
    {
        if (IsBusy || healthActive || inspectionActive) return;
        inspectionActive = true; inspectionStopped = false; WorkChanged();
        try
        {
            BeginWorkStage(1, 2, "Checking this PC.");
            await RunAsync(false);
            if (inspectionStopped) return;
            BeginWorkStage(2, 2, "Looking for app and driver updates.");
            if (HasPendingAppUpdateDiscovery) UpdateSummary = "Not checked. WinGet is still busy.";
            else await ScanForUpdatesAsync();
        }
        finally { inspectionActive = false; WorkChanged(); CommandManager.InvalidateRequerySuggested(); }
    }
}
