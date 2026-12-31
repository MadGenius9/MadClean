using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using MadClean.Core;
using MadClean.Windows;
using MadClean.Windows.WinGet;

namespace MadClean.App;

/// <summary>One found update, with a tick box when MadClean can install it.</summary>
public sealed class UpdateRow(UpdateOffer offer) : INotifyPropertyChanged
{
    private bool selected;
    public UpdateOffer Offer => offer;
    public bool CanSelect => offer.CanInstall;
    public bool IsSelected { get => selected; set { selected = value && CanSelect; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); CommandManager.InvalidateRequerySuggested(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>A scan lists app and driver updates with nothing ticked. Only what the owner ticks is installed.</summary>
public sealed partial class MainViewModel
{
    private readonly UpdateSkipList updateSkips = new(LocalDataFile("update-skips.json"));
    private readonly UpdateHistory updateHistory = new(LocalDataFile("update-history.jsonl"));
    private string updateRunStatus = "Scan to see which apps and drivers have an update. Then tick the ones you want.";
    private bool updateRunActive, showUpdateResults, updateRestartNeeded;
    private UpdateInstallResult? selectedUpdateResult;
    private UpdateRow? selectedUpdateOffer;
    private CheckResult<AppUpdate>? updateOfferSnapshot;
    private UpdateSkip? selectedUpdateSkip;

    public ICommand ScanForUpdatesCommand { get; private set; } = null!;
    public ICommand TickAllUpdatesCommand { get; private set; } = null!;
    public ICommand UpdateTickedCommand { get; private set; } = null!;
    public ObservableCollection<UpdateRow> UpdateOffers { get; } = [];
    public bool HasUpdateOffers => UpdateOffers.Count > 0;
    public bool CanTickUpdates => !updateRunActive;
    public UpdateRow? SelectedUpdateOffer { get => selectedUpdateOffer; set { Set(ref selectedUpdateOffer, value); CommandManager.InvalidateRequerySuggested(); } }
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
        ScanForUpdatesCommand = new AsyncCommand(ScanForUpdatesAsync, () => !IsBusy && !HasPendingAppUpdateDiscovery);
        TickAllUpdatesCommand = new ActionCommand(() => { foreach (var row in UpdateOffers) row.IsSelected = true; }, () => !IsBusy && UpdateOffers.Any(row => row.CanSelect));
        UpdateTickedCommand = new AsyncCommand(UpdateTickedAsync, () => !IsBusy && !HasPendingAppUpdateDiscovery && UpdateOffers.Any(row => row.IsSelected));
        SkipSelectedUpdateCommand = new ActionCommand(SkipSelectedUpdate, () => !IsBusy && SelectedUpdateOffer is { CanSelect: true });
        StopSkippingUpdateCommand = new ActionCommand(StopSkippingUpdate, () => !IsBusy && SelectedUpdateSkip != null);
        foreach (var result in updateHistory.Recent(200)) UpdateResults.Add(result);
        RefreshUpdateSkips();
    }

    public void ExplainUpdateRunCloseBlock() =>
        Status = "An update is installing. Cancel stops after the current one finishes, then MadClean can close.";

    private async Task ScanForUpdatesAsync()
    {
        if (IsBusy || HasPendingAppUpdateDiscovery) return;
        ClearUpdateOffers();
        updateSkips.Reload();
        RefreshUpdateSkips();
        if (!updateSkips.Readable)
        {
            UpdateRunStatus = @"Not scanned, because your skip list could not be read. Fix or delete %LocalAppData%\MadClean\update-skips.json.";
            UpdateSummary = "Not checked. See Updates.";
            return;
        }
        UpdateRunStatus = "Scanning for app and driver updates…";
        await RunAsync(true);
        UpdateRunStatus = UpdateSummary == "Cancelled" ? "Cancelled. Nothing was changed." : ShowUpdateOffers();
        Status = UpdateRunStatus;
    }

    /// <summary>Lists what the last scan found, with nothing ticked, and returns it in one line.</summary>
    private string ShowUpdateOffers()
    {
        ClearUpdateOffers();
        updateOfferSnapshot = AppUpdateLastObservation?.Result;
        var system = driverOfferSnapshot;
        foreach (var offer in UpdateOffer.List(UpdatePlan.Create(updateOfferSnapshot, system, updateSkips, DateTimeOffset.UtcNow))) UpdateOffers.Add(new(offer));
        PropertyChanged?.Invoke(this, new(nameof(HasUpdateOffers)));
        ShowUpdateCount();
        return UpdateOffer.Summary(UpdateOffers.Select(row => row.Offer).ToArray(), Usable(updateOfferSnapshot?.State), Usable(system?.State));
    }

    /// <summary>The Overview line counts what is still in the list, so it follows installs and skips.</summary>
    private void ShowUpdateCount() =>
        UpdateSummary = UpdateOffer.Count(UpdateOffers.Select(row => row.Offer).ToArray(), Usable(updateOfferSnapshot?.State), Usable(driverOfferSnapshot?.State));

    private void ClearUpdateOffers()
    {
        UpdateOffers.Clear(); SelectedUpdateOffer = null; updateOfferSnapshot = null;
        PropertyChanged?.Invoke(this, new(nameof(HasUpdateOffers)));
    }

    /// <summary>Installs only the ticked updates.</summary>
    private async Task UpdateTickedAsync()
    {
        var ticked = UpdateOffers.Where(row => row.IsSelected).Select(row => row.Offer).ToArray();
        if (IsBusy || ticked.Length == 0) return;
        var apps = ticked.Where(offer => offer.App != null).Select(offer => offer.App!).ToArray();
        var drivers = ticked.Where(offer => offer.Driver != null).Select(offer => offer.Driver!).ToArray();

        using var source = new CancellationTokenSource();
        cancellation = source; IsBusy = true; updateRunActive = true; ShowUpdateResults = true;
        PropertyChanged?.Invoke(this, new(nameof(CanTickUpdates)));
        var results = new List<UpdateInstallResult>();
        try
        {
            Event(ActivityArea.UpdateInstall, ActivityOutcome.Started);
            // Asked once, at the start, so the owner can walk away after saying yes.
            AdministratorUpdater? administrator = null;
            bool declined = false; string problem = "";
            if (drivers.Length > 0 || apps.Any(app => app.MachineWide))
            {
                UpdateRunStatus = "Windows asks for permission once. Say yes, and MadClean does the rest.";
                ReportWork(new(null, "Waiting for your yes to the Windows permission prompt."));
                (administrator, declined, problem) = await AdministratorUpdater.StartAsync(Environment.ProcessPath!);
            }
            using (administrator)
            {
                results.AddRange(await UpdateAppsAsync(apps, updateOfferSnapshot, drivers.Length, administrator, declined ? problem : null, source.Token));
                results.AddRange(await UpdateDriversAsync(drivers, administrator, problem, source.Token));
            }
            Event(ActivityArea.UpdateInstall, results.Any(result => result.State == UpdateInstallState.Failed) ? ActivityOutcome.Partial : ActivityOutcome.Completed);
        }
        catch (Exception)
        {
            UpdateRunStatus = "Updating stopped unexpectedly. The results below show what finished.";
            Event(ActivityArea.UpdateInstall, ActivityOutcome.Failed);
        }
        finally
        {
            bool saved = updateHistory.Append(results);
            foreach (var result in results) UpdateResults.Insert(0, result);
            UpdateRestartNeeded |= results.Any(result => result.State == UpdateInstallState.RestartNeeded);
            // What was tried leaves the list. The rest stays, still unticked, so it can be chosen next.
            foreach (var row in UpdateOffers.Where(row => row.IsSelected).ToArray()) UpdateOffers.Remove(row);
            ShowUpdateCount();
            PropertyChanged?.Invoke(this, new(nameof(HasUpdateOffers)));
            if (!UpdateRunStatus.StartsWith("Updating stopped", StringComparison.Ordinal))
                UpdateRunStatus = Summarize(results) + (saved ? "" : " The record of changes could not be saved.");
            Status = UpdateRunStatus;
            cancellation = null; updateRunActive = false; IsBusy = false;
            PropertyChanged?.Invoke(this, new(nameof(CanTickUpdates)));
        }
    }

    private async Task<IReadOnlyList<UpdateInstallResult>> UpdateAppsAsync(IReadOnlyList<AppUpdate> apps, CheckResult<AppUpdate>? snapshot, int laterDrivers,
        AdministratorUpdater? administrator, string? declined, CancellationToken token)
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
            if (app.MachineWide && declined != null)
            {
                results.Add(new(DateTimeOffset.UtcNow, UpdateKind.App, app.Name, app.Id, app.InstalledVersion, app.AvailableVersion, UpdateInstallState.NotRun, declined));
                continue;
            }
            int done = outcomes.Count + results.Count;
            string heading = $"App {done + 1} of {apps.Count}: {app.Name}";
            UpdateRunStatus = heading;
            double share = (double)done / (apps.Count + laterDrivers);
            ReportWork(new(share, heading + "."));
            if (app.MachineWide && administrator != null && await administrator.UpdateAppAsync(app.Id, app.AvailableVersion) is { } finished)
            {
                outcomes.Add((app, finished));
                continue;
            }
            var request = AppPackageMetadataPolicy.Prepare(snapshot, app, DateTimeOffset.UtcNow);
            outcomes.Add((app, request.Items is [var selected]
                ? await installer.UpgradeAsync(selected, new Progress<string>(step => { if (updateRunActive) { UpdateRunStatus = $"{heading}, {step}"; ReportWork(new(share, $"{heading}, {step}.")); } }))
                : new(false, false, "The scan result was not clear enough to update this app safely.")));
        }
        CheckResult<AppUpdate>? rescan = null;
        if (outcomes.Any(item => item.Outcome.Succeeded))
        {
            UpdateRunStatus = "Checking that the app updates worked…";
            ReportWork(new((double)apps.Count / (apps.Count + laterDrivers), "Checking that the app updates worked."));
            rescan = (await appUpdateDiscovery.ReadObservedAsync(CancellationToken.None)).Result;
        }
        results.AddRange(outcomes.Select(item => UpdatePlan.Confirm(item.App, item.Outcome, rescan, DateTimeOffset.UtcNow)));
        return results;
    }

    private async Task<IReadOnlyList<UpdateInstallResult>> UpdateDriversAsync(IReadOnlyList<SystemUpdate> drivers, AdministratorUpdater? administrator, string noAdministrator, CancellationToken token)
    {
        if (drivers.Count == 0) return [];
        if (token.IsCancellationRequested) return DriverInstallReport.Describe(drivers, null, "You cancelled first.", DateTimeOffset.UtcNow);
        if (administrator == null) return DriverInstallReport.Describe(drivers, null, noAdministrator, DateTimeOffset.UtcNow);
        UpdateRunStatus = $"Installing {drivers.Count} driver {(drivers.Count == 1 ? "update" : "updates")}. Windows makes a restore point first. The screen may flicker, and this cannot be stopped halfway.";
        ReportWork(new(null, $"Installing {drivers.Count} driver {(drivers.Count == 1 ? "update" : "updates")}."));
        var (report, problem) = await administrator.InstallDriversAsync(drivers.Select(driver => driver.Identity).ToArray());
        return DriverInstallReport.Describe(drivers, report, problem, DateTimeOffset.UtcNow);
    }

    private static bool Usable(CheckState? state) => state is CheckState.Available or CheckState.Partial;

    private static string Summarize(IReadOnlyList<UpdateInstallResult> results)
    {
        int Count(params UpdateInstallState[] states) => results.Count(result => states.Contains(result.State));
        int failed = Count(UpdateInstallState.Failed), open = Count(UpdateInstallState.StillOffered, UpdateInstallState.NotRun, UpdateInstallState.NeedsYou);
        var parts = new List<string> { $"{Count(UpdateInstallState.Installed, UpdateInstallState.RestartNeeded)} updated." };
        if (failed > 0) parts.Add($"{failed} failed.");
        if (open > 0) parts.Add($"{open} not confirmed or not run.");
        if (Count(UpdateInstallState.RestartNeeded) > 0) parts.Add("Restart when you are ready.");
        return string.Join(' ', parts);
    }

    private void SkipSelectedUpdate()
    {
        if (SelectedUpdateOffer is not { CanSelect: true } row) return;
        bool saved = updateSkips.Add(new(row.Offer.Kind, row.Offer.Id, row.Offer.Name));
        UpdateRunStatus = saved ? $"{row.Offer.Name} will not be offered again." : "The skip list could not be saved.";
        if (saved) { UpdateOffers.Remove(row); ShowUpdateCount(); PropertyChanged?.Invoke(this, new(nameof(HasUpdateOffers))); }
        RefreshUpdateSkips();
    }
    private void StopSkippingUpdate()
    {
        if (SelectedUpdateSkip is not { } skip) return;
        UpdateRunStatus = updateSkips.Remove(skip) ? $"{skip.Name} will be offered again after the next scan." : "The skip list could not be saved.";
        RefreshUpdateSkips();
    }
    private void RefreshUpdateSkips()
    {
        UpdateSkips.Clear();
        foreach (var skip in updateSkips.Items.OrderBy(skip => skip.Name, StringComparer.CurrentCultureIgnoreCase)) UpdateSkips.Add(skip);
    }
}
