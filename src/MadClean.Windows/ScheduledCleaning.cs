using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using MadClean.Core;

namespace MadClean.Windows;

/// <summary>Creates, reads and removes MadClean's one task in Windows Task Scheduler, and does the cleaning when it runs.</summary>
public static class ScheduledCleaning
{
    private const string TaskName = "MadClean scheduled cleaning";
    private const int CreateOrUpdate = 6, InteractiveToken = 3, NotFound = unchecked((int)0x80070002);

    /// <summary>Null when there is no task.</summary>
    public static CleanScheduleState? Read()
    {
        try
        {
            dynamic task = Folder().GetTask(TaskName);
            var parsed = CleanSchedulePolicy.ParseXml((string)task.Xml);
            // Windows reports "never" as the year 1899 or 1999.
            static DateTime? Known(DateTime value) => value.Year < 2000 ? null : value;
            return new(parsed?.Schedule, parsed?.Program ?? "", (bool)task.Enabled, Known((DateTime)task.NextRunTime), Known((DateTime)task.LastRunTime), (int)task.LastTaskResult);
        }
        catch (Exception error) when (error.HResult == NotFound) { return null; }
    }

    /// <summary>Returns null on success, otherwise the reason nothing was saved.</summary>
    public static string? Save(CleanSchedule schedule, string program)
    {
        if (CleanSchedulePolicy.Refusal(schedule, program, [Path.GetTempPath(), .. new WindowsInventory().CleanupLocations.Select(item => item.Path)]) is { } refusal) return refusal;
        using var identity = WindowsIdentity.GetCurrent();
        try
        {
            Folder().RegisterTask(TaskName, CleanSchedulePolicy.TaskXml(schedule, program, identity.User!.Value, DateTime.Today), CreateOrUpdate, null, null, InteractiveToken, null);
            return Read() is { Enabled: true, Schedule: { } saved } state && saved.Day == schedule.Day && saved.Hour == schedule.Hour && saved.Kinds.SequenceEqual(schedule.Kinds.Distinct().Order()) &&
                state.Program == program ? null : "Windows did not keep the schedule as asked.";
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or IOException or ArgumentException)
        { return $"Windows Task Scheduler refused it (code 0x{error.HResult:X8})."; }
    }

    public static string? Remove()
    {
        try { Folder().DeleteTask(TaskName, 0); }
        catch (Exception error) when (error.HResult == NotFound) { }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException) { return $"Windows Task Scheduler refused it (code 0x{error.HResult:X8})."; }
        return Read() == null ? null : "Windows still has the task.";
    }

    /// <summary>Starts the saved task now, exactly as Windows would.</summary>
    public static void RunNow() => Folder().GetTask(TaskName).Run(null);

    /// <summary>Null when these arguments are not for a scheduled run.</summary>
    public static int? TryRunChild(string[] args)
    {
        if (args.Length == 0 || args[0] != CleanSchedulePolicy.Argument) return null;
        if (args.Length != 2 || CleanSchedulePolicy.ParseKinds(args[1]) is not { } kinds) return (int)ScheduledCleanExit.Failed;
        try { return (int)Task.Run(() => CleanAsync(kinds)).GetAwaiter().GetResult(); }
        catch (Exception) { return (int)ScheduledCleanExit.Failed; }
    }

    private static async Task<ScheduledCleanExit> CleanAsync(IReadOnlyList<JunkKind> kinds)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), own = Path.Combine(local, "MadClean");
        if (!Path.IsPathFullyQualified(local)) return ScheduledCleanExit.Failed;
        var exclusions = new CleanupExclusionStore(Path.Combine(own, "cleanup-exclusions.json")).Load();
        if (exclusions.Error != null) return ScheduledCleanExit.ExclusionsUnreadable;
        var browsers = BrowserProfile.Find(local, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        var cleaner = new JunkCleaner(new ShellRecycler(), IsProcessRunning);
        var scan = await cleaner.ScanAsync(new WindowsInventory().CleanupLocations, browsers, exclusions.Items, CancellationToken.None).ConfigureAwait(false);
        var results = await cleaner.CleanAsync(scan.Files.Where(file => kinds.Contains(file.Kind)).ToArray(), browsers, null, CancellationToken.None).ConfigureAwait(false);
        bool saved = new CleanHistory(Path.Combine(own, "clean-history.jsonl")).Append(results);
        return !saved ? ScheduledCleanExit.Failed : results.Any(result => result.Kept > 0) ? ScheduledCleanExit.SomeLeft : ScheduledCleanExit.Cleaned;
    }

    public static bool IsProcessRunning(string name)
    {
        var found = Process.GetProcessesByName(name);
        foreach (var process in found) process.Dispose();
        return found.Length > 0;
    }

    private static dynamic Folder()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        service.Connect();
        return service.GetFolder("\\");
    }
}
