using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using MadClean.App;
using MadClean.Core;

namespace MadClean.WindowsSmoke;

/// <summary>
/// Installs old versions of two small apps on a GitHub-hosted runner, scans through the real window's commands, ticks one
/// of them, and checks that only that one was updated.
/// </summary>
internal static class UpdateTicksValidation
{
    private const string Wanted = "junegunn.fzf", Unwanted = "BurntSushi.ripgrep.MSVC";

    internal static int Run()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("This installs apps, so it only runs on a GitHub-hosted runner.");
            return 2;
        }
        return AppWindow.Run(CheckAsync);
    }

    private static async Task<bool> CheckAsync(MainViewModel model)
    {
        bool passed = true;
        void Check(string name, bool ok, string detail) { passed &= ok; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}"); }
        async Task Press(ICommand command, int minutes)
        {
            if (!command.CanExecute(null)) throw new InvalidOperationException("A button that should work is off. " + model.UpdateRunStatus);
            command.Execute(null);
            for (var end = DateTime.UtcNow.AddMinutes(minutes); model.IsBusy; await Task.Delay(500))
                if (DateTime.UtcNow > end) throw new TimeoutException(model.UpdateRunStatus);
            await Task.Delay(1000); // The command finishes its last line after the busy flag clears.
        }
        UpdateRow? Row(string id) => model.UpdateOffers.SingleOrDefault(row => row.Offer.Id == id);

        string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        foreach (string id in new[] { Wanted, Unwanted })
        {
            string? version = await UpdateInstallValidation.PreviousVersionAsync(winget, id);
            if (version == null) { Check($"setup {id}", false, "no earlier version is published"); return false; }
            using var setup = Process.Start(new ProcessStartInfo(winget, ["install", "--id", id, "--exact", "--version", version, "--source", "winget",
                "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"]) { UseShellExecute = false })!;
            await setup.WaitForExitAsync();
            Check($"setup {id}", setup.ExitCode == 0, $"old version {version}, exit 0x{setup.ExitCode:X8}");
        }

        var bar = new List<(double Percent, string Line)>();
        void Watch(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(model.WorkLineText) && model.ShowWork && (bar.Count == 0 || bar[^1].Percent != model.WorkPercent)) bar.Add((model.WorkPercent, model.WorkLineText));
        }
        model.PropertyChanged += Watch;
        await Press(model.ScanForUpdatesCommand, 12);
        model.PropertyChanged -= Watch;
        foreach (var (_, line) in bar.Where((_, index) => index % Math.Max(1, bar.Count / 12) == 0)) Console.WriteLine("  " + line);
        Check("the scan showed its progress", bar.Select(item => item.Percent).Distinct().Count() >= 10 && bar.Zip(bar.Skip(1)).All(pair => pair.First.Percent <= pair.Second.Percent) && !model.ShowWork,
            $"{bar.Count} steps, up to {bar.LastOrDefault().Percent:0}%");
        foreach (var row in model.UpdateOffers) Console.WriteLine($"  {row.Offer.Kind}: {row.Offer.Name} {row.Offer.Versions}");
        Check("lists both with nothing ticked", Row(Wanted) != null && Row(Unwanted) != null && model.UpdateOffers.All(row => !row.IsSelected), model.UpdateRunStatus);
        Check("installs nothing by itself", model.UpdateResults.Count == 0 && !model.UpdateTickedCommand.CanExecute(null), "");
        if (Row(Wanted) is not { } wanted) return false;
        wanted.IsSelected = true;
        await Press(model.UpdateTickedCommand, 12);
        Check("updated only the ticked one", model.UpdateResults is [{ Id: Wanted, State: UpdateInstallState.Installed }], model.UpdateRunStatus);
        Check("keeps the other in the list, unticked", Row(Wanted) == null && Row(Unwanted) is { IsSelected: false }, "");
        await Press(model.ScanForUpdatesCommand, 12);
        Check("a new scan still offers the other", Row(Wanted) == null && Row(Unwanted) != null, model.UpdateRunStatus);
        return passed;
    }
}
