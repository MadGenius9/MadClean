using System.Collections.ObjectModel;
using System.Windows.Input;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.App;

/// <summary>One line of the health check, with a tick box when MadClean can fix it.</summary>
public sealed class HealthRow(HealthFinding finding)
{
    public HealthArea Area => finding.Area;
    public string Text => finding.Text;
    public bool CanFix => finding.State == HealthState.CanFix;
    public bool IsSelected { get; set; } = finding.State == HealthState.CanFix;
    public string State => finding.State switch
    {
        HealthState.Good => "Good",
        HealthState.CanFix => "Can fix",
        HealthState.Look => "Take a look",
        _ => "Not checked"
    };
}

public sealed partial class MainViewModel
{
    private string healthStatus = "Checks junk, updates, disk space, startup programs and antivirus in one go. Nothing changes until you confirm.";
    private bool healthConfirming, healthActive, healthStopped;
    private JunkFile[] healthFixJunk = [];

    public ICommand OpenHealthCheckCommand { get; private set; } = null!;
    public ICommand RunHealthCheckCommand { get; private set; } = null!;
    public ICommand FixHealthCommand { get; private set; } = null!;
    public ICommand ConfirmFixHealthCommand { get; private set; } = null!;
    public ICommand CancelFixHealthCommand { get; private set; } = null!;
    public ObservableCollection<HealthRow> HealthRows { get; } = [];
    public string HealthStatus { get => healthStatus; private set => Set(ref healthStatus, value); }
    public bool HealthConfirming { get => healthConfirming; private set { Set(ref healthConfirming, value); PropertyChanged?.Invoke(this, new(nameof(CanTickHealth))); CommandManager.InvalidateRequerySuggested(); } }
    public bool CanTickHealth => !healthConfirming && !healthActive;

    private void InitializeHealthCheck()
    {
        bool Idle() => !IsBusy && !healthActive && !HealthConfirming && !JunkConfirming;
        OpenHealthCheckCommand = new AsyncCommand(async () => { SelectedPage = 18; await RunHealthCheckAsync(); }, Idle);
        RunHealthCheckCommand = new AsyncCommand(RunHealthCheckAsync, Idle);
        FixHealthCommand = new ActionCommand(AskToFixHealth, () => Idle() && HealthRows.Any(row => row.CanFix));
        ConfirmFixHealthCommand = new AsyncCommand(FixHealthAsync, () => !IsBusy && !healthActive && HealthConfirming);
        CancelFixHealthCommand = new ActionCommand(() => { HealthConfirming = false; HealthStatus = "Nothing was changed."; }, () => HealthConfirming);
    }

    private void SetHealthActive(bool active)
    {
        healthActive = active; healthStopped = false;
        WorkChanged();
        PropertyChanged?.Invoke(this, new(nameof(CanTickHealth)));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task RunHealthCheckAsync()
    {
        if (IsBusy || healthActive) return;
        SetHealthActive(true); HealthRows.Clear();
        try
        {
            HealthStatus = "Looking for junk…";
            BeginWorkStage(1, 3, "Looking for junk.");
            bool junkRead = await FindJunkAsync();
            var findings = new List<HealthFinding> { HealthPolicy.Junk(junkRead ? ChosenJunk().Sum(file => file.Bytes) : null, junkScanComplete) };
            if (!healthStopped)
            {
                HealthStatus = "Checking disk space, startup programs and antivirus…";
                BeginWorkStage(2, 3, "Checking disk space, startup programs and antivirus.");
                findings.AddRange(await ReadLocalHealthAsync());
            }
            if (!healthStopped)
            {
                HealthStatus = "Looking for app and driver updates. This can take a few minutes…";
                BeginWorkStage(3, 3, "Looking for app and driver updates.");
                updateSkips.Reload(); RefreshUpdateSkips();
                // Old results must not pass for new ones when WinGet is still busy with earlier work.
                bool fresh = !HasPendingAppUpdateDiscovery;
                if (fresh) await RunAsync(true);
                if (fresh && !healthStopped) UpdateRunStatus = ShowUpdateOffers();
                findings.InsertRange(1, HealthPolicy.Updates(fresh ? AppUpdateLastObservation?.Result : null, fresh ? driverOfferSnapshot : null, updateSkips, DateTimeOffset.UtcNow));
            }
            foreach (var finding in findings) HealthRows.Add(new(finding));
            HealthStatus = healthStopped ? "Stopped early. Only the lines below were checked." : HealthPolicy.Summary(findings);
        }
        catch (Exception) { HealthStatus = "The health check stopped unexpectedly. Nothing was changed."; }
        finally { SetHealthActive(false); }
    }

    private async Task<IReadOnlyList<HealthFinding>> ReadLocalHealthAsync()
    {
        using var source = new CancellationTokenSource();
        cancellation = source; IsBusy = true;
        async Task<T?> Try<T>(Func<Task<T>> read) where T : class { try { return await read(); } catch (Exception) { return null; } }
        try
        {
            var disks = Try(() => inventory.DisksAsync(source.Token));
            var defender = Try(() => inventory.DefenderAsync(source.Token));
            var startup = Try(() => Task.Run(() => new StartupReading(StartupSwitches.Read()), source.Token));
            await Task.WhenAll(disks, defender, startup);
            return [HealthPolicy.Space(await disks), HealthPolicy.Startup((await startup)?.Value.Programs, (await startup)?.Value.Complete == true), HealthPolicy.Security(await defender)];
        }
        finally { cancellation = null; IsBusy = false; }
    }
    private sealed record StartupReading((IReadOnlyList<StartupProgram> Programs, bool Complete) Value);

    private void AskToFixHealth()
    {
        bool ticked = HealthRows.Any(row => row is { CanFix: true, IsSelected: true, Area: HealthArea.Junk });
        healthFixJunk = ticked ? ChosenJunk().ToArray() : [];
        if (healthFixJunk.Length == 0) { HealthStatus = ticked ? "The junk list is no longer current. Run the health check again." : "Tick something to fix first."; return; }
        HealthStatus = DescribeChosenJunk() + " Continue?";
        HealthConfirming = true;
    }

    private async Task FixHealthAsync()
    {
        if (IsBusy || healthActive || !HealthConfirming) return;
        // The question named exactly these files. Ticking something else on the Cleanup page meanwhile makes the answer stale.
        if (!healthFixJunk.SequenceEqual(ChosenJunk()))
        {
            HealthConfirming = false;
            HealthStatus = "What is ticked on the Cleanup page changed. Nothing was changed. Choose Fix again.";
            return;
        }
        SetHealthActive(true); HealthConfirming = false; HealthStatus = "Cleaning…";
        try
        {
            JunkConfirming = true; // Already confirmed on this page.
            await CleanJunkAsync();
            foreach (var row in HealthRows.Where(row => row.Area == HealthArea.Junk).ToArray()) HealthRows.Remove(row);
            HealthStatus = JunkStatus;
        }
        catch (Exception) { HealthStatus = "Cleaning stopped unexpectedly. Run the health check again to see what is left."; }
        finally { SetHealthActive(false); }
    }
}
