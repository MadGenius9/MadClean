namespace MadClean.Core;

public enum HealthArea { Junk, Updates, Firmware, Space, Startup, Security }
public enum HealthState { Good, CanFix, Look, NotChecked }
/// <summary>One line of the health check, in plain words.</summary>
public sealed record HealthFinding(HealthArea Area, HealthState State, string Text);

/// <summary>Turns what the checks returned into findings. A check that did not answer is "Not checked", never "Good".</summary>
public static class HealthPolicy
{
    private const long SmallJunk = 10L * 1024 * 1024, LowSpace = 10L * 1024 * 1024 * 1024;
    public const int ManyStartupPrograms = 10;

    /// <summary>Bytes is null when the scan did not finish.</summary>
    public static HealthFinding Junk(long? bytes, bool complete = true) => bytes switch
    {
        null => new(HealthArea.Junk, HealthState.NotChecked, "Junk could not be checked. See the Cleanup page for the reason."),
        < SmallJunk when !complete => new(HealthArea.Junk, HealthState.NotChecked, "Some folders could not be checked for junk. See the Cleanup page."),
        < SmallJunk => new(HealthArea.Junk, HealthState.Good, "There is almost no junk to clean."),
        _ => new(HealthArea.Junk, HealthState.CanFix, $"{Display.Bytes(bytes.Value)} of old temp files and browser cache can be cleaned.")
    };

    public static IReadOnlyList<HealthFinding> Updates(CheckResult<AppUpdate>? apps, CheckResult<SystemUpdate>? system, UpdateSkipList skips, DateTimeOffset nowUtc)
    {
        bool appsRead = Read(apps), driversRead = Read(system);
        var findings = new List<HealthFinding>();
        if (!skips.Readable) findings.Add(new(HealthArea.Updates, HealthState.NotChecked, "Updates are on hold, because your skip list could not be read."));
        else
        {
            var plan = UpdatePlan.Create(apps, system, skips, nowUtc);
            var ready = new List<string>();
            if (plan.Apps.Count > 0) ready.Add(Count(plan.Apps.Count, "app update"));
            if (plan.Drivers.Count > 0) ready.Add(Count(plan.Drivers.Count, "driver update"));
            if (ready.Count > 0) findings.Add(new(HealthArea.Updates, HealthState.Look, string.Join(" and ", ready) + " found. Tick the ones you want on the Updates page."));
            else if (appsRead && driversRead) findings.Add(new(HealthArea.Updates, HealthState.Good, "No app or driver updates to install were found."));
            if (!appsRead) findings.Add(new(HealthArea.Updates, HealthState.NotChecked, "Apps were not checked, because WinGet did not answer."));
            if (!driversRead) findings.Add(new(HealthArea.Updates, HealthState.NotChecked, "Drivers were not checked, because Windows Update did not answer."));
        }
        if (driversRead && system!.Items.Any(offer => offer.Kind == "Firmware"))
            findings.Add(new(HealthArea.Firmware, HealthState.Look, "Windows Update offers a BIOS or device firmware update. MadClean never installs these. Check your PC maker's support page if you want it."));
        return findings;
    }

    public static HealthFinding Space(CheckResult<DiskInfo>? disks)
    {
        if (!Read(disks) || disks!.Items.Count == 0) return new(HealthArea.Space, HealthState.NotChecked, "Disk space could not be read.");
        var low = disks.Items.Where(disk => disk.TotalBytes > 0 && (disk.FreeBytes < LowSpace || disk.FreeBytes < disk.TotalBytes / 10)).ToArray();
        if (low.Length > 0) return new(HealthArea.Space, HealthState.Look, string.Join(' ', low.Select(disk => $"Drive {disk.Name} is nearly full, with {Display.Bytes(disk.FreeBytes)} free.")));
        return disks.State == CheckState.Available ? new(HealthArea.Space, HealthState.Good, "Your drives have enough free space.")
            : new(HealthArea.Space, HealthState.NotChecked, "Some drives could not be read. The others have enough free space.");
    }

    public static HealthFinding Startup(IReadOnlyList<StartupProgram>? programs, bool complete)
    {
        if (programs == null) return new(HealthArea.Startup, HealthState.NotChecked, "Startup programs could not be read.");
        int on = programs.Count(program => program.Enabled);
        string text = $"{Count(on, "program")} {(on == 1 ? "starts" : "start")} when you sign in.";
        if (on >= ManyStartupPrograms) return new(HealthArea.Startup, HealthState.Look, text + " Turning off the ones you do not need can speed up signing in.");
        return complete ? new(HealthArea.Startup, HealthState.Good, text) : new(HealthArea.Startup, HealthState.NotChecked, text + " Some places could not be read.");
    }

    public static HealthFinding Security(CheckResult<DefenderInfo>? defender)
    {
        if (!Read(defender) || defender!.Items is not [{ } info] || info.RealTimeEnabled is not { } on)
            return new(HealthArea.Security, HealthState.NotChecked, "Microsoft Defender did not say whether it is on.");
        return on ? new(HealthArea.Security, HealthState.Good, "Microsoft Defender's real-time protection is on.")
            : new(HealthArea.Security, HealthState.Look, "Microsoft Defender's real-time protection is off. That is normal only if you use another antivirus.");
    }

    public static string Summary(IReadOnlyList<HealthFinding> findings)
    {
        int fix = findings.Count(finding => finding.State == HealthState.CanFix), look = findings.Count(finding => finding.State == HealthState.Look),
            missing = findings.Count(finding => finding.State == HealthState.NotChecked);
        var parts = new List<string>();
        if (fix > 0) parts.Add($"MadClean can fix {Count(fix, "thing")}.");
        if (look > 0) parts.Add($"{Count(look, "thing")} {(look == 1 ? "needs" : "need")} a look from you.");
        if (missing > 0) parts.Add($"{Count(missing, "check")} did not finish.");
        return parts.Count == 0 ? "Everything checked looks good." : string.Join(' ', parts);
    }

    private static bool Read<T>(CheckResult<T>? result) => result is { State: CheckState.Available or CheckState.Partial };
    private static string Count(int number, string thing) => $"{number:N0} {thing}{(number == 1 ? "" : "s")}";
}
