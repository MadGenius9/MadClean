using System.Diagnostics;
using System.IO;
using MadClean.Core;
using MadClean.Windows.WinGet;

namespace MadClean.WindowsSmoke;

/// <summary>
/// Uninstalls one portable, one ordinary (NSIS), one Inno Setup, one Windows Installer and one packaged (MSIX) app through MadClean's own code
/// on a GitHub-hosted runner, and checks that each is really gone and nothing else left the list.
/// The runner is already an administrator, so it does not prove the administrator prompt.
/// </summary>
internal static class AppRemovalValidation
{
    private static readonly (string Id, string Name)[] Apps =
        [("jqlang.jq", "jq"), ("Notepad++.Notepad++", "Notepad++"), ("WinMerge.WinMerge", "WinMerge"), ("7zip.7zip", "7-Zip"),
            ("Microsoft.WindowsTerminal.Preview", "Windows Terminal Preview")];

    internal static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("This uninstalls software, so it only runs on a GitHub-hosted runner.");
            return 2;
        }
        bool passed = true;
        void Check(string name, bool ok, string detail) { passed &= ok; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}"); }

        string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        foreach (var (id, _) in Apps)
        {
            string[] extra = id == "7zip.7zip" ? ["--installer-type", "wix"] : [];
            using var setup = Process.Start(new ProcessStartInfo(winget, ["install", "--id", id, "--exact", "--source", "winget", "--no-upgrade",
                "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity", .. extra]) { UseShellExecute = false })!;
            await setup.WaitForExitAsync();
            Console.WriteLine($"setup {id}: exit 0x{setup.ExitCode:X8}");
        }

        var inventory = new StructuredWingetInventory();
        var before = await inventory.ReadInstalledProgramsAsync();
        Check("list is complete", before is { Programs.Count: > 0, Complete: true }, before.Programs == null ? before.Problem : $"{before.Programs.Count} apps, complete {before.Complete}");
        if (before.Programs == null) return 1;
        var removed = new List<string>();
        InstalledProgramList last = before;
        foreach (var (_, name) in Apps)
        {
            var mine = before.Programs.Where(program => program.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || program.Name.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase)).ToArray();
            Check($"list has {name}", mine.Length > 0, string.Join("; ", mine.Select(program => $"{program.Name} {program.Version} {program.Id}")));
            Check($"{name} is listed once", mine.Length == 1, $"{mine.Length}");
            foreach (var program in mine)
            {
                var (result, after) = await inventory.UninstallAsync(program);
                Check($"uninstall {program.Name}", result.State == AppRemovalState.Removed, $"{result.State} {result.Detail}");
                removed.Add(program.Id); last = after;
            }
        }
        string[] lost = before.Programs.Select(program => program.Id).Except(last.Programs?.Select(program => program.Id) ?? []).Except(removed).ToArray();
        Console.WriteLine("Helpers now on their own: " + string.Join("; ", last.Programs?.Where(program => program.IsHelper).Select(program => program.Id) ?? []));
        Check("nothing else left the list", lost.Length == 0, string.Join("; ", lost));
        var (missing, _) = await inventory.UninstallAsync(new(@"ARP\User\X64\" + Guid.NewGuid().ToString("N"), "Not installed", "1", "", false, true));
        Check("an app that is not there is not called a success", missing.Detail != "", $"{missing.State} {missing.Detail}");
        return passed ? 0 : 1;
    }
}
