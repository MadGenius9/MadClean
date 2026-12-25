using System.Diagnostics;
using System.IO;
using MadClean.Core;
using MadClean.Windows;
using Microsoft.Win32;

namespace MadClean.WindowsSmoke;

/// <summary>
/// Installs a made-up background app on a GitHub-hosted runner (two services, a task and two startup entries), puts it to
/// sleep and wakes it through MadClean, and compares Windows' own settings before and after.
/// The service program is a renamed Windows tool, so it never really runs as a service.
/// </summary>
internal static class AppSleepValidation
{
    internal static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("This changes services and tasks, so it only runs on a GitHub-hosted runner.");
            return 2;
        }
        bool passed = true;
        void Check(string name, bool ok, string detail) { passed &= ok; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}"); }

        string app = "ZzSleepCheck" + Guid.NewGuid().ToString("N")[..8], folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), app);
        string program = Path.Combine(folder, "background.exe"), recordPath = Path.Combine(Path.GetTempPath(), app + ".json");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(program, [0x4D, 0x5A]); // No version details, so no publisher.
        void Tool(string file, params string[] args)
        {
            using var process = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false })!;
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException($"{file} {args[0]} ended with {process.ExitCode}.");
        }
        Tool("sc.exe", "create", app + "A", "binPath=", $"\"{program}\" -s", "start=", "auto");
        Tool("sc.exe", "create", app + "B", "binPath=", $"\"{program}\" -s", "start=", "delayed-auto");
        Tool("sc.exe", "create", app + "C", "binPath=", $"\"{program}\" -s", "start=", "demand");
        Tool("schtasks.exe", "/create", "/tn", $@"\{app}\Update", "/tr", $"'{program}' -u", "/sc", "daily", "/st", "03:00", "/ru", "SYSTEM");
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            using (var key = hive.CreateSubKey(run)) key.SetValue(app, $"\"{program}\" -t");

        string Services() => string.Join(' ', new[] { "A", "B", "C" }.Select(letter =>
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + app + letter);
            return $"{letter}={key?.GetValue("Start")}/{key?.GetValue("DelayedAutostart") ?? 0}";
        }));
        var record = new SleepRecord(recordPath);
        SleepApp? Mine() => AppSleepPolicy.Combine(AppSleeper.Find().Apps, record.Load()!).SingleOrDefault(item => item.Name == app);
        try
        {
            var all = AppSleeper.Find();
            foreach (var item in AppSleepPolicy.Combine(all.Apps, record.Load()!)) Console.WriteLine($"  {item.Name}: {item.Details}");
            Check("reads everything", all.Complete, "");
            string before = Services();
            var awake = Mine();
            Check("lists the app", awake is { State: "Awake", Details: "2 services, 1 scheduled task, 2 startup programs" }, awake?.Details ?? "not listed");
            if (awake == null) return 1;
            string? problem = await AppSleeper.SetAsync(Environment.ProcessPath!, awake, false, record);
            var asleep = Mine();
            Check("goes to sleep", problem == null && asleep is { State: "Asleep", Slept.Count: 5 }, problem ?? asleep?.State ?? "gone");
            Check("services are manual", Services().Split(' ').All(text => text[2] == '3'), Services());
            if (asleep == null) return 1;
            problem = await AppSleeper.SetAsync(Environment.ProcessPath!, asleep, true, record);
            var again = Mine();
            Check("wakes up", problem == null && again is { State: "Awake" } && again.Parts.SequenceEqual(awake.Parts), problem ?? again?.State ?? "gone");
            Check("services are exactly as before", Services() == before, $"{before} then {Services()}");
            Check("the record is empty again", record.Load() is { Count: 0 }, "");

            // The administrator copy must not touch a Windows service, even when asked directly.
            int? refused = AppSleeper.TryRunChild([AppSleeper.ChildArgument, AppSleepPolicy.Request(false, [new(SleepPartKind.Service, "EventLog", "", "", true)])]);
            using var eventLog = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\EventLog");
            Check("refuses a Windows service", refused == 4 && eventLog?.GetValue("Start") is 2, $"exit {refused}");
        }
        finally
        {
            foreach (string letter in new[] { "A", "B", "C" }) Tool("sc.exe", "delete", app + letter);
            Tool("schtasks.exe", "/delete", "/tn", $@"\{app}\Update", "/f");
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                using (var key = hive.CreateSubKey(run)) key.DeleteValue(app, throwOnMissingValue: false);
            Directory.Delete(folder, recursive: true);
            File.Delete(recordPath);
        }
        return passed ? 0 : 1;
    }
}
