using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using MadClean.Core;
using MadClean.Windows;
using MadClean.Windows.WinGet;

namespace MadClean.App;

/// <summary>Scan and update: one click finds app and driver updates and installs everything not on the skip list.</summary>
public sealed partial class MainViewModel
{
    private readonly UpdateSkipList updateSkips = new(LocalDataFile("update-skips.json"));
    private readonly UpdateHistory updateHistory = new(LocalDataFile("update-history.jsonl"));
    private string updateRunStatus = "Finds app and driver updates, then installs them. Windows asks for permission when an update needs it.";
    private bool updateRunActive, showUpdateResults, updateRestartNeeded;
    private UpdateInstallResult? selectedUpdateResult;
    private UpdateSkip? selectedUpdateSkip;

    public ICommand ScanAndUpdateCommand { get; private set; } = null!;
    public ICommand SkipSelectedUpdateCommand { get; private set; } = null!;
    public ICommand StopSkippingUpdateCommand { get; private set; } = null!;
    public ObservableCollection<UpdateInstallResult> UpdateResults { get; } = [];
    public ObservableCollection<UpdateSkip> UpdateSkips { get; } = [];
    public string UpdateRunStatus { get => updateRunStatus; private set => Set(ref updateRunStatus, value); }
    public bool UpdateRestartNeeded { get => updateRestartNeeded; private set => Set(ref updateRestartNeeded, value); }
    public bool ShowUpdateResults { get => showUpdateResults; set => Set(ref showUpdateResults, value); }
    public bool HasRunningUpdates => updateRunActive;
    public UpdateInstallResult? SelectedUpdateResult { get => selectedUpdateResult; set { Set(ref selectedUpdateResult, value); CommandManager.InvalidateRequerySuggested(); } }
    public UpdateSkip? SelectedUpdateSkip { get => selectedUpdateSkip; set { Set(ref selectedUpdateSkip, value); CommandManager.InvalidateRequerySuggested(); } }

    private static string LocalDataFile(string name) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MadClean", name);

    private void InitializeUpdateInstall()
    {
        ScanAndUpdateCommand = new AsyncCommand(ScanAndUpdateAsync, () => !IsBusy && !HasPendingAppUpdateDiscovery);
        SkipSelectedUpdateCommand = new ActionCommand(SkipSelectedUpdate, () => !IsBusy && SelectedUpdateResult is { Kind: not UpdateKind.Firmware });
        StopSkippingUpdateCommand = new ActionCommand(StopSkippingUpdate, () => !IsBusy && SelectedUpdateSkip != null);
        foreach (var result in updateHistory.Recent(200)) UpdateResults.Add(result);
        RefreshUpdateSkips();
    }

    public void ExplainUpdateRunCloseBlock() =>
        Status = "An update is installing. Cancel stops after the current one finishes, then MadClean can close.";

    private async Task ScanAndUpdateAsync()
    {
        if (IsBusy || HasPendingAppUpdateDiscovery) return;
        updateSkips.Reload();
        RefreshUpdateSkips();
        if (!updateSkips.Readable)
        {
            UpdateRunStatus = @"Nothing was updated, because your skip list could not be read. Fix or delete %LocalAppData%\MadClean\update-skips.json.";
            return;
        }
        UpdateRunStatus = "Scanning for app and driver updates…";
        await RunAsync(true);
        if (UpdateSummary == "Cancelled") { UpdateRunStatus = "Cancelled. Nothing was updated."; return; }
        var apps = AppUpdateLastObservation?.Result;
        var system = driverOfferSnapshot;
        bool appsChecked = Usable(apps?.State), driversChecked = Usable(system?.State);
        if (!appsChecked && !driversChecked) { UpdateRunStatus = "Nothing was updated, because neither WinGet nor Windows Update answered. Check your connection and try again."; return; }

        using var source = new CancellationTokenSource();
        cancellation = source; IsBusy = true; updateRunActive = true; ShowUpdateResults = true;
        var results = new List<UpdateInstallResult>();
        try
        {
            var plan = UpdatePlan.Create(apps, system, updateSkips, DateTimeOffset.UtcNow);
            results.AddRange(plan.LeftAlone);
            Event(ActivityArea.UpdateInstall, ActivityOutcome.Started);
            results.AddRange(await UpdateAppsAsync(plan.Apps, apps, source.Token));
            results.AddRange(await UpdateDriversAsync(plan.Drivers, source.Token));
            Event(ActivityArea.UpdateInstall, results.Any(result => result.State == UpdateInstallState.Failed) ? ActivityOutcome.Partial : ActivityOutcome.Completed);
        }
        catch (Exception)
        {
            UpdateRunStatus = "Updating stopped unexpectedly. The list below shows what finished.";
            Event(ActivityArea.UpdateInstall, ActivityOutcome.Failed);
        }
        finally
        {
            // Skipped items are choices, not changes, so they are shown but not recorded.
            bool saved = updateHistory.Append(results.Where(result => result.State != UpdateInstallState.Skipped));
            foreach (var result in results) UpdateResults.Insert(0, result);
            UpdateRestartNeeded |= results.Any(result => result.State == UpdateInstallState.RestartNeeded);
            if (!UpdateRunStatus.StartsWith("Updating stopped", StringComparison.Ordinal))
                UpdateRunStatus = Summarize(results, appsChecked, driversChecked) + (saved ? "" : " The record of changes could not be saved.");
            Status = UpdateRunStatus;
            cancellation = null; updateRunActive = false; IsBusy = false;
        }
    }

    private async Task<IReadOnlyList<UpdateInstallResult>> UpdateAppsAsync(IReadOnlyList<AppUpdate> apps, CheckResult<AppUpdate>? snapshot, CancellationToken token)
    {
        if (apps.Count == 0) return [];
        var installer = (StructuredWingetInventory)appUpdateDiscovery;
        var outcomes = new List<(AppUpdate App, AppUpgradeOutcome Outcome)>();
        var results = new List<UpdateInstallResult>();
        foreach (var app in apps)
        {
            if (token.IsCancellationRequested)
            {
                results.Add(new(DateTimeOffset.UtcNow, UpdateKind.App, app.Name, app.Id, app.InstalledVersion, app.AvailableVersion, UpdateInstallState.NotRun, "You cancelled first."));
                continue;
            }
            string heading = $"App {outcomes.Count + 1} of {apps.Count}: {app.Name}";
            UpdateRunStatus = heading;
            var request = AppPackageMetadataPolicy.Prepare(snapshot, app, DateTimeOffset.UtcNow);
            outcomes.Add((app, request.Items is [var selected]
                ? await installer.UpgradeAsync(selected, new Progress<string>(step => { if (updateRunActive) UpdateRunStatus = $"{heading}, {step}"; }))
                : new(false, false, "The scan result was not clear enough to update this app safely.")));
        }
        CheckResult<AppUpdate>? rescan = null;
        if (outcomes.Any(item => item.Outcome.Succeeded))
        {
            UpdateRunStatus = "Checking that the app updates worked…";
            rescan = (await appUpdateDiscovery.ReadObservedAsync(CancellationToken.None)).Result;
        }
        results.AddRange(outcomes.Select(item => UpdatePlan.Confirm(item.App, item.Outcome, rescan, DateTimeOffset.UtcNow)));
        return results;
    }

    private async Task<IReadOnlyList<UpdateInstallResult>> UpdateDriversAsync(IReadOnlyList<SystemUpdate> drivers, CancellationToken token)
    {
        if (drivers.Count == 0) return [];
        if (token.IsCancellationRequested) return DriverInstallReport.Describe(drivers, null, "You cancelled first.", DateTimeOffset.UtcNow);
        UpdateRunStatus = $"Installing {drivers.Count} driver {(drivers.Count == 1 ? "update" : "updates")}. Windows makes a restore point first. The screen may flicker, and this cannot be stopped halfway.";
        var (report, problem) = await DriverUpdateInstaller.InstallAsync(Environment.ProcessPath!, drivers.Select(driver => driver.Identity).ToArray());
        return DriverInstallReport.Describe(drivers, report, problem, DateTimeOffset.UtcNow);
    }

    private static bool Usable(CheckState? state) => state is CheckState.Available or CheckState.Partial;

    private static string Summarize(IReadOnlyList<UpdateInstallResult> results, bool appsChecked, bool driversChecked)
    {
        int Count(params UpdateInstallState[] states) => results.Count(result => states.Contains(result.State));
        int updated = Count(UpdateInstallState.Installed, UpdateInstallState.RestartNeeded), failed = Count(UpdateInstallState.Failed),
            open = Count(UpdateInstallState.StillOffered, UpdateInstallState.NotRun), skipped = Count(UpdateInstallState.Skipped);
        var parts = new List<string> { updated + failed + open == 0 ? "No updates to install were found." : $"{updated} updated." };
        if (failed > 0) parts.Add($"{failed} failed.");
        if (open > 0) parts.Add($"{open} not confirmed or not run.");
        if (skipped > 0) parts.Add($"{skipped} skipped.");
        if (results.Any(result => result.Kind == UpdateKind.Firmware)) parts.Add("A BIOS or firmware update is available. See the list.");
        if (!appsChecked) parts.Add("Apps were not checked, because WinGet did not answer.");
        if (!driversChecked) parts.Add("Drivers were not checked, because Windows Update did not answer.");
        if (Count(UpdateInstallState.RestartNeeded) > 0) parts.Add("Restart when you are ready.");
        return string.Join(' ', parts);
    }

    private void SkipSelectedUpdate()
    {
        if (SelectedUpdateResult is not { } result) return;
        UpdateRunStatus = updateSkips.Add(new(result.Kind, result.Id, result.Name))
            ? $"{result.Name} will be skipped from now on." : "The skip list could not be saved.";
        RefreshUpdateSkips();
    }
    private void StopSkippingUpdate()
    {
        if (SelectedUpdateSkip is not { } skip) return;
        UpdateRunStatus = updateSkips.Remove(skip) ? $"{skip.Name} will be updated again." : "The skip list could not be saved.";
        RefreshUpdateSkips();
    }
    private void RefreshUpdateSkips()
    {
        UpdateSkips.Clear();
        foreach (var skip in updateSkips.Items.OrderBy(skip => skip.Name, StringComparer.CurrentCultureIgnoreCase)) UpdateSkips.Add(skip);
    }
}
