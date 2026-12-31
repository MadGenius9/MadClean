using System.Text.Json;

namespace MadClean.Core;

public enum UpdateKind { App, Driver, Firmware }
public enum UpdateInstallState { Installed, RestartNeeded, StillOffered, Failed, Skipped, NeedsYou, NotRun }

/// <summary>One line of the "what changed" record. Detail is MadClean's own wording, never raw installer output.</summary>
public sealed record UpdateInstallResult(DateTimeOffset FinishedUtc, UpdateKind Kind, string Name, string Id,
    string FromVersion, string ToVersion, UpdateInstallState State, string Detail)
{
    public string When => FinishedUtc.ToLocalTime().ToString("g");
    public string Versions => (FromVersion, ToVersion) switch
    {
        ("", "") => "",
        ("", _) => ToVersion,
        _ => $"{FromVersion} → {ToVersion}"
    };
    public string Outcome => State switch
    {
        UpdateInstallState.Installed => "Updated",
        UpdateInstallState.RestartNeeded => "Restart to finish",
        UpdateInstallState.StillOffered => "Not confirmed",
        UpdateInstallState.NeedsYou => "Needs you",
        UpdateInstallState.NotRun => "Not run",
        _ => State.ToString()
    };
}

/// <summary>Provider-neutral outcome of one app upgrade, before it is checked against a second scan.</summary>
public sealed record AppUpgradeOutcome(bool Succeeded, bool RestartNeeded, string Detail);

/// <summary>What one scan found that MadClean can install, and what it deliberately leaves alone.</summary>
public sealed record UpdatePlan(IReadOnlyList<AppUpdate> Apps, IReadOnlyList<SystemUpdate> Drivers, IReadOnlyList<UpdateInstallResult> LeftAlone)
{
    public const int DriverLimit = 64;
    // Updating App Installer can restart the WinGet service MadClean is talking to, so it goes last.
    private const string AppInstallerId = "Microsoft.AppInstaller";

    public static UpdatePlan Create(CheckResult<AppUpdate>? apps, CheckResult<SystemUpdate>? system, UpdateSkipList skips, DateTimeOffset nowUtc)
    {
        var left = new List<UpdateInstallResult>();
        var chosenApps = new List<AppUpdate>();
        foreach (var app in Usable(apps).Where(app => app.Status == CheckState.Available))
        {
            if (skips.Contains(UpdateKind.App, app.Id))
                left.Add(new(nowUtc, UpdateKind.App, app.Name, app.Id, app.InstalledVersion, app.AvailableVersion, UpdateInstallState.Skipped, "On your skip list."));
            else chosenApps.Add(app);
        }
        var chosenDrivers = new List<SystemUpdate>();
        foreach (var offer in Usable(system).Where(offer => offer.Kind is "Driver" or "Firmware"))
        {
            if (offer.Kind == "Firmware")
                left.Add(new(nowUtc, UpdateKind.Firmware, offer.Title, offer.Identity, "", "", UpdateInstallState.NeedsYou,
                    "BIOS or device firmware update offered. MadClean never installs these. Check your PC maker's support page if you want it."));
            else if (skips.Contains(UpdateKind.Driver, offer.Identity))
                left.Add(new(nowUtc, UpdateKind.Driver, offer.Title, offer.Identity, "", "", UpdateInstallState.Skipped, "On your skip list."));
            // Without a class this could be firmware, so it is not safe to install unattended.
            else if (offer.DriverClass == "Unknown" || !Guid.TryParseExact(offer.Identity, "D", out _))
                left.Add(new(nowUtc, UpdateKind.Driver, offer.Title, offer.Identity, "", "", UpdateInstallState.NeedsYou,
                    "Windows did not say what kind of driver this is, so it could be firmware. Install it from Windows Update if you want it."));
            else if (chosenDrivers.Count == DriverLimit)
                left.Add(new(nowUtc, UpdateKind.Driver, offer.Title, offer.Identity, "", "", UpdateInstallState.NotRun, "Too many drivers for one run. Scan again."));
            else chosenDrivers.Add(offer);
        }
        return new(chosenApps.OrderBy(app => app.Id.Equals(AppInstallerId, StringComparison.OrdinalIgnoreCase)).ToArray(), chosenDrivers, left);
    }

    /// <summary>An installer saying "OK" is not proof. Only call it updated when a second scan stops offering it.</summary>
    public static UpdateInstallResult Confirm(AppUpdate app, AppUpgradeOutcome outcome, CheckResult<AppUpdate>? rescan, DateTimeOffset nowUtc)
    {
        UpdateInstallResult Result(UpdateInstallState state, string detail) =>
            new(nowUtc, UpdateKind.App, app.Name, app.Id, app.InstalledVersion, app.AvailableVersion, state, detail);
        if (!outcome.Succeeded) return Result(UpdateInstallState.Failed, outcome.Detail);
        if (outcome.RestartNeeded) return Result(UpdateInstallState.RestartNeeded, "Installed. Restart Windows to finish.");
        if (rescan == null || rescan.State is not (CheckState.Available or CheckState.Partial))
            return Result(UpdateInstallState.StillOffered, "The installer finished, but the second scan did not run, so this is not confirmed.");
        var rows = rescan.Items.Where(row => row.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (rows.Length == 0)
            return Result(UpdateInstallState.StillOffered, "The installer finished, but the second scan could not find the app.");
        return rows.Any(row => row.InstalledVersion == app.InstalledVersion)
            ? Result(UpdateInstallState.StillOffered, "The installer finished, but Windows still reports the old version. Restart the app, then scan again.")
            : Result(UpdateInstallState.Installed, "");
    }

    private static IEnumerable<T> Usable<T>(CheckResult<T>? result) =>
        result is { State: CheckState.Available or CheckState.Partial } ? result.Items : [];
}

/// <summary>One line of the list the owner ticks. Exactly one of App and Driver is set when MadClean can install it.</summary>
public sealed record UpdateOffer(UpdateKind Kind, string Id, string Name, string Versions, string Note, AppUpdate? App = null, SystemUpdate? Driver = null)
{
    public bool CanInstall => App != null || Driver != null;

    public static IReadOnlyList<UpdateOffer> List(UpdatePlan plan) =>
    [
        .. plan.Apps.Select(app => new UpdateOffer(UpdateKind.App, app.Id, app.Name, $"{app.InstalledVersion} → {app.AvailableVersion}", "", App: app)),
        .. plan.Drivers.Select(driver => new UpdateOffer(UpdateKind.Driver, driver.Identity, driver.Title, "", "", Driver: driver)),
        .. plan.LeftAlone.Where(item => item.State != UpdateInstallState.Skipped).Select(item => new UpdateOffer(item.Kind, item.Id, item.Name, item.Versions, item.Detail))
    ];

    public static string Summary(IReadOnlyList<UpdateOffer> offers, bool appsChecked, bool driversChecked)
    {
        if (!appsChecked && !driversChecked) return "Neither WinGet nor Windows Update answered. Check your connection and try again.";
        int ready = offers.Count(offer => offer.CanInstall);
        var parts = new List<string> { ready == 0 ? "No updates to install were found." : $"{ready} {(ready == 1 ? "update" : "updates")} found. Tick the ones you want, then choose Update ticked." };
        if (offers.Any(offer => offer.Kind == UpdateKind.Firmware)) parts.Add("A BIOS or firmware update is available. See the list.");
        if (!appsChecked) parts.Add("Apps were not checked, because WinGet did not answer.");
        if (!driversChecked) parts.Add("Drivers were not checked, because Windows Update did not answer.");
        return string.Join(' ', parts);
    }

    /// <summary>The same result in a few words, for the Overview page.</summary>
    public static string Count(IReadOnlyList<UpdateOffer> offers, bool appsChecked, bool driversChecked)
    {
        if (!appsChecked && !driversChecked) return "Could not check";
        string Part(UpdateKind kind, bool read, string one, string many)
        {
            int count = offers.Count(offer => offer.CanInstall && offer.Kind == kind);
            return read ? $"{count} {(count == 1 ? one : many)}" : $"{many} not checked";
        }
        return $"{Part(UpdateKind.App, appsChecked, "app", "apps")}, {Part(UpdateKind.Driver, driversChecked, "driver", "drivers")}" +
            (offers.Any(offer => offer.Kind == UpdateKind.Firmware) ? ", BIOS or firmware" : "");
    }
}

/// <summary>Result sent back by the one-time administrator process.</summary>
public sealed record DriverInstallReport(string Stage, bool RestartNeeded, IReadOnlyList<DriverInstallItem> Items)
{
    public static readonly string[] Outcomes = ["Installed", "NotOffered", "Firmware", "NeedsInput", "DownloadFailed", "InstallFailed", "Busy", "RestartFirst"];
    public static readonly string[] Stages = ["Finished", "NoRestorePoint", "SearchFailed"];

    public static DriverInstallReport? Parse(string json, IReadOnlyCollection<string> requested)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            string stage = root.GetProperty("Stage").GetString()!;
            if (!Stages.Contains(stage)) return null;
            var items = root.GetProperty("Results").EnumerateArray().Select(item => new DriverInstallItem(
                item.GetProperty("Id").GetString()!, item.GetProperty("Outcome").GetString()!,
                item.GetProperty("RestartNeeded").GetBoolean(), item.GetProperty("Code").GetInt64())).ToArray();
            if (items.Any(item => !Outcomes.Contains(item.Outcome) || !requested.Contains(item.Id, StringComparer.OrdinalIgnoreCase)) ||
                items.DistinctBy(item => item.Id.ToUpperInvariant()).Count() != items.Length) return null;
            return new(stage, items.Any(item => item.RestartNeeded), items);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return null; }
    }

    public static IReadOnlyList<UpdateInstallResult> Describe(IReadOnlyList<SystemUpdate> drivers, DriverInstallReport? report, string noReport, DateTimeOffset nowUtc) =>
        drivers.Select(driver =>
        {
            UpdateInstallResult Result(UpdateInstallState state, string detail) =>
                new(nowUtc, UpdateKind.Driver, driver.Title, driver.Identity, "", "", state, detail);
            if (report == null) return Result(UpdateInstallState.NotRun, noReport);
            if (report.Stage == "NoRestorePoint") return Result(UpdateInstallState.NotRun,
                "Not installed, because Windows could not make a restore point. Turn on System Protection for drive C:, then scan again.");
            if (report.Stage == "SearchFailed") return Result(UpdateInstallState.Failed, "Windows Update did not answer. Try again later.");
            var item = report.Items.FirstOrDefault(item => item.Id.Equals(driver.Identity, StringComparison.OrdinalIgnoreCase));
            return item?.Outcome switch
            {
                "Installed" => item.RestartNeeded ? Result(UpdateInstallState.RestartNeeded, "Installed. Restart Windows to finish.") : Result(UpdateInstallState.Installed, ""),
                "NotOffered" => Result(UpdateInstallState.NotRun, "Windows Update no longer offers this driver."),
                "Firmware" => Result(UpdateInstallState.NeedsYou, "This turned out to be firmware, so MadClean left it alone."),
                "NeedsInput" => Result(UpdateInstallState.NeedsYou, "This driver would not install without asking questions. Install it from Windows Update."),
                "DownloadFailed" => Result(UpdateInstallState.Failed, $"The download failed (code 0x{unchecked((uint)item.Code):X8})."),
                "InstallFailed" => Result(UpdateInstallState.Failed, $"Windows could not install it (code 0x{unchecked((uint)item.Code):X8})."),
                "Busy" => Result(UpdateInstallState.NotRun, "Windows is already installing something. Try again when it is done."),
                "RestartFirst" => Result(UpdateInstallState.NotRun, "Windows needs a restart before it can install this. Restart, then scan again."),
                _ => Result(UpdateInstallState.NotRun, "Windows did not report a result for this driver.")
            };
        }).ToArray();
}
public sealed record DriverInstallItem(string Id, string Outcome, bool RestartNeeded, long Code);
