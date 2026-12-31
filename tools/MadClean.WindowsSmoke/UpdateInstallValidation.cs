using System.Diagnostics;
using System.IO;
using MadClean.Core;
using MadClean.Windows;
using MadClean.Windows.WinGet;

namespace MadClean.WindowsSmoke;

/// <summary>
/// Installs two deliberately old apps on a hosted runner, updates them through MadClean's own code and confirms the
/// new versions with a second scan. Then sends an update ID that nobody offers through the administrator driver route.
/// Refuses to run anywhere except a GitHub-hosted runner.
/// </summary>
internal static class UpdateInstallValidation
{
    // One portable app and one with a normal silent installer.
    private static readonly string[] OldApps = ["jqlang.jq", "Notepad++.Notepad++"];

    internal static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("This installs software, so it only runs on a GitHub-hosted runner.");
            return 2;
        }
        bool passed = true;
        void Check(string name, bool ok, string detail)
        {
            passed &= ok;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}");
        }

        string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        foreach (string id in OldApps)
        {
            // WinGet drops old versions over time, so ask for the one published before the current one.
            string? version = await PreviousVersionAsync(winget, id);
            if (version == null) { Check($"setup {id}", false, "no earlier version is published"); continue; }
            using var setup = Process.Start(new ProcessStartInfo(winget, ["install", "--id", id, "--exact", "--version", version, "--source", "winget",
                "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"]) { UseShellExecute = false })!;
            await setup.WaitForExitAsync();
            Check($"setup {id}", setup.ExitCode == 0, $"old version {version}, exit 0x{setup.ExitCode:X8}");
        }

        var inventory = new StructuredWingetInventory();
        var scan = (await inventory.ReadObservedAsync(CancellationToken.None)).Result;
        var plan = UpdatePlan.Create(scan, null, new UpdateSkipList(Path.Combine(Path.GetTempPath(), "madclean-no-skips.json")), DateTimeOffset.UtcNow);
        var outcomes = new List<(AppUpdate App, AppUpgradeOutcome Outcome)>();
        Console.WriteLine("  WinGet program: " + (WingetProgram.Find() ?? "not found"));
        var (administrator, _, startProblem) = await AdministratorUpdater.StartAsync(Environment.ProcessPath!);
        Check("one administrator copy starts", administrator != null, startProblem);
        if (administrator == null) return 1;
        foreach (string id in OldApps)
        {
            var app = plan.Apps.SingleOrDefault(app => app.Id == id);
            Check($"scan offers {id}", app != null, app == null ? $"not offered; scan {scan.State}" : $"{app.InstalledVersion} to {app.AvailableVersion}");
            if (app == null) continue;
            Console.WriteLine("  " + await StructuredWingetInventory.DescribeInstalledAsync(id));
            Check($"knows who {id} is installed for", app.MachineWide == (id == OldApps[1]), app.MachineWide ? "everyone" : "this account");
            if (app.MachineWide)
            {
                var result = await administrator.UpdateAppAsync(app.Id, app.AvailableVersion);
                Check($"administrator copy updates {id}", result is { Succeeded: true }, result == null ? "left for the ordinary way" : result.Detail);
                outcomes.Add((app, result ?? new(false, false, "not run")));
                continue;
            }
            var request = AppPackageMetadataPolicy.Prepare(scan, app, DateTimeOffset.UtcNow).Items.SingleOrDefault();
            if (request == null) { Check($"prepare {id}", false, "no request"); continue; }
            outcomes.Add((app, await inventory.UpgradeAsync(request, null)));
        }
        var rescan = (await inventory.ReadObservedAsync(CancellationToken.None)).Result;
        foreach (var (app, outcome) in outcomes)
        {
            var result = UpdatePlan.Confirm(app, outcome, rescan, DateTimeOffset.UtcNow);
            Check($"update {app.Id}", result.State == UpdateInstallState.Installed, $"{result.State} {result.Detail}");
        }

        string unoffered = Guid.NewGuid().ToString("D");
        var (report, problem) = await administrator.InstallDriversAsync([unoffered]);
        Check("an app that is not there is left alone", await administrator.UpdateAppAsync("MadClean.NoSuchApp", "1.0") == null, "");
        administrator.Dispose();
        // Windows Server has no System Restore, so stopping at the restore point is the expected result here.
        Check("driver route", report is { Stage: "NoRestorePoint" } or { Stage: "Finished", Items: [{ Outcome: "NotOffered" }] },
            report == null ? problem : $"{report.Stage}, {report.Items.Count} results");
        return passed ? 0 : 1;
    }

    internal static async Task<string?> PreviousVersionAsync(string winget, string id)
    {
        using var list = Process.Start(new ProcessStartInfo(winget, ["show", "--id", id, "--exact", "--versions", "--source", "winget",
            "--accept-source-agreements", "--disable-interactivity"]) { UseShellExecute = false, RedirectStandardOutput = true })!;
        string output = await list.StandardOutput.ReadToEndAsync();
        await list.WaitForExitAsync();
        // Newest first, one per line, under a dashed rule.
        return output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .SkipWhile(line => !line.StartsWith("---", StringComparison.Ordinal)).Skip(2).FirstOrDefault();
    }
}
