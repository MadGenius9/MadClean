using System.IO;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.WindowsSmoke;

/// <summary>
/// Saves a real cleaning task in Windows Task Scheduler on a GitHub-hosted runner, has Windows run it, checks that it
/// cleaned an old temp file and kept a new one, then removes the task. It does not wait for a scheduled time to arrive.
/// </summary>
internal static class CleanScheduleValidation
{
    internal static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("This cleans the real temp folder, so it only runs on a GitHub-hosted runner.");
            return 2;
        }
        bool passed = true;
        void Check(string name, bool ok, string detail) { passed &= ok; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}"); }

        string program = Environment.ProcessPath!, folder = new WindowsInventory().CleanupLocations[0].Path, marker = "madclean-schedule-" + Guid.NewGuid().ToString("N");
        string old = Path.Combine(folder, marker + "-old.tmp"), recent = Path.Combine(folder, marker + "-new.tmp");
        File.WriteAllText(old, "madclean check"); File.WriteAllText(recent, "madclean check");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));
        Check("starts without a task", ScheduledCleaning.Read() == null, "");
        try
        {
            string? problem = ScheduledCleaning.Save(new([JunkKind.TempFiles], DayOfWeek.Sunday, 12), program);
            var state = ScheduledCleaning.Read();
            Check("saves weekly", problem == null && state is { NextRun: { DayOfWeek: DayOfWeek.Sunday, Hour: 12 } }, problem ?? CleanSchedulePolicy.Describe(state, program));
            problem = ScheduledCleaning.Save(new([JunkKind.TempFiles], null, 3), program);
            state = ScheduledCleaning.Read();
            Check("replaces it with daily", problem == null && state is { Schedule.Day: null, NextRun.Hour: 3 }, problem ?? CleanSchedulePolicy.Describe(state, program));
            if (state != null)
            {
                ScheduledCleaning.RunNow();
                const int running = 0x41301, neverRan = 0x41303, queued = 0x41325;
                for (int second = 0; second < 180 && (state = ScheduledCleaning.Read())?.LastResult is running or neverRan or queued; second++) await Task.Delay(1000);
                Check("Windows ran it", state?.LastResult is (int)ScheduledCleanExit.Cleaned or (int)ScheduledCleanExit.SomeLeft, CleanSchedulePolicy.Describe(state, program) + $" Result 0x{state?.LastResult:X}");
                Check("old temp file went", !File.Exists(old), "");
                Check("new temp file stayed", File.Exists(recent), "");
            }
        }
        finally
        {
            string? problem = ScheduledCleaning.Remove();
            Check("turns off", problem == null && ScheduledCleaning.Read() == null, problem ?? "");
        }
        return passed ? 0 : 1;
    }
}
