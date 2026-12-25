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
    private bool healthConfirming, healthActive, healthStopped, healthFixUpdates;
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
            bool junkRead = await FindJunkAsync();
            var findings = new List<HealthFinding> { HealthPolicy.Junk(junkRead ? ChosenJunk().Sum(file => file.Bytes) : null, junkScanComplete) };
            if (!healthStopped)
            {
                HealthStatus = "Checking disk space, startup programs and antivirus…";
                findings.AddRange(await ReadLocalHealthAsync());
            }
            if (!healthStopped)
            {
                HealthStatus = "Looking for app and driver updates. This can take a few minutes…";
                updateSkips.Reload(); RefreshUpdateSkips();
                // Old results must not pass for new ones when WinGet is still busy with earlier work.
                bool fresh = !HasPendingAppUpdateDiscovery;
                if (fresh) await RunAsync(true);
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

    private bool HealthTicked(HealthArea area) => HealthRows.Any(row => row.Area == area && row.CanFix && row.IsSelected);

    private void AskToFixHealth()
    {
        healthFixJunk = HealthTicked(HealthArea.Junk) ? ChosenJunk().ToArray() : [];
        bool clean = healthFixJunk.Length > 0, update = healthFixUpdates = HealthTicked(HealthArea.Updates);
        if (!clean && !update) { HealthStatus = HealthTicked(HealthArea.Junk) ? "The junk list is no longer current. Run the health check again." : "Tick something to fix first."; return; }
        var parts = new List<string>();
        if (clean) parts.Add(DescribeChosenJunk());
        if (update) parts.Add("App and driver updates will be scanned again and installed. Save your work and close your other apps, because installers can close them.");
        HealthStatus = string.Join(' ', parts) + " Continue?";
        HealthConfirming = true;
    }

    private async Task FixHealthAsync()
    {
        if (IsBusy || healthActive || !HealthConfirming) return;
        bool clean = healthFixJunk.Length > 0, update = healthFixUpdates;
        // The question named exactly these files. Ticking something else on the Cleanup page meanwhile makes the answer stale.
        if (clean && !healthFixJunk.SequenceEqual(ChosenJunk()))
        {
            HealthConfirming = false;
            HealthStatus = "What is ticked on the Cleanup page changed. Nothing was changed. Choose Fix again.";
            return;
        }
        SetHealthActive(true); HealthConfirming = false;
        var done = new List<string>();
        try
        {
            if (clean)
            {
                HealthStatus = "Cleaning…";
                JunkConfirming = true; // Already confirmed on this page.
                await CleanJunkAsync();
                done.Add(JunkStatus);
            }
            if (update)
            {
                if (healthStopped) done.Add("You cancelled before the updates.");
                else
                {
                    HealthStatus = "Installing updates. The Updates page shows each one…";
                    await ScanAndUpdateAsync();
                    done.Add(UpdateRunStatus);
                }
            }
            HealthStatus = string.Join(' ', done) + " Run the health check again to see what is left.";
        }
        catch (Exception) { HealthStatus = string.Join(' ', done.Append("Fixing stopped unexpectedly. Run the health check again to see what is left.")); }
        finally { HealthRows.Clear(); SetHealthActive(false); }
    }
}
