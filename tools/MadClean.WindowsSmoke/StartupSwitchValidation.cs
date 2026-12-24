using System.IO;
using MadClean.Core;
using MadClean.Windows;
using Microsoft.Win32;

namespace MadClean.WindowsSmoke;

/// <summary>
/// Adds its own startup entries on a GitHub-hosted runner, turns them off and on through MadClean, including the
/// administrator copy, and checks Windows' own record and that the entries themselves never changed.
/// It cannot sign out and back in, so it does not prove what Windows does at the next sign-in.
/// </summary>
internal static class StartupSwitchValidation
{
    internal static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("This changes startup settings, so it only runs on a GitHub-hosted runner.");
            return 2;
        }
        bool passed = true;
        void Check(string name, bool ok, string detail) { passed &= ok; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}"); }

        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run", command = "\"C:\\Windows\\System32\\cmd.exe\" /c exit";
        string marker = "MadClean check " + Guid.NewGuid().ToString("N");
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.Create), marker + ".cmd");
        File.WriteAllText(file, "@exit");
        foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.CreateSubKey(run);
            key.SetValue(marker, command);
        }
        StartupProgram[] Mine() => StartupSwitches.Read().Programs.Where(program => program.Name.StartsWith(marker, StringComparison.Ordinal)).ToArray();
        var before = Mine();
        Check("list shows new entries as on", before.Length == 4 && before.All(program => program.Enabled), $"{before.Length} of 4");
        foreach (var program in before)
        {
            string? off = await StartupSwitches.SetAsync(Environment.ProcessPath!, program, false);
            var now = Mine().Single(item => item.Place == program.Place);
            Check($"{program.Place} turns off", off == null && !now.Enabled && now with { Enabled = true } == program, off ?? now.State);
            string? on = await StartupSwitches.SetAsync(Environment.ProcessPath!, program, true);
            now = Mine().Single(item => item.Place == program.Place);
            Check($"{program.Place} turns on again", on == null && now == program, on ?? now.State);
        }
        string? missing = await StartupSwitches.SetAsync(Environment.ProcessPath!, before[0] with { Name = marker + " missing" }, false);
        Check("an entry that is not there is refused", missing != null, missing ?? "accepted");
        return passed ? 0 : 1;
    }
}
