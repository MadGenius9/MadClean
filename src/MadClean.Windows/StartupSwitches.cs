using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using MadClean.Core;
using Microsoft.Win32;

namespace MadClean.Windows;

/// <summary>Reads sign-in programs and flips the same on/off record Task Manager uses.</summary>
public static class StartupSwitches
{
    public const string ChildArgument = "--set-startup-program";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static (IReadOnlyList<StartupProgram> Programs, bool Complete) Read()
    {
        var programs = new List<StartupProgram>();
        bool complete = true;
        foreach (var place in Enum.GetValues<StartupPlace>())
        {
            try
            {
                using var approved = OpenApproved(place, write: false);
                foreach (var (name, path) in Entries(place))
                    programs.Add(new(place, name, path, Publisher(path), StartupSwitchPolicy.IsEnabled(approved?.GetValue(name) as byte[])));
            }
            catch (Exception error) when (IsReadError(error)) { complete = false; }
        }
        return (programs.OrderBy(program => program.Label, StringComparer.CurrentCultureIgnoreCase).ToArray(), complete);
    }

    /// <summary>Returns a problem in plain words, or null once Windows reports the new state back.</summary>
    public static async Task<string?> SetAsync(string executable, StartupProgram program, bool enable)
    {
        try
        {
            if (!program.AllUsers) Write(program.Place, program.Name, enable);
            else
            {
                using var child = Process.Start(new ProcessStartInfo(executable, [ChildArgument, .. StartupSwitchPolicy.Arguments(program.Place, program.Name, enable)])
                    { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                if (child == null) return "Windows could not start the administrator step.";
                await child.WaitForExitAsync().ConfigureAwait(false);
            }
            return IsOn(program.Place, program.Name) == enable ? null : "Windows did not keep the change.";
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { return "You said no to the administrator prompt, so nothing changed."; }
        catch (InvalidOperationException) { return "This program is no longer in the startup list. Refresh it."; }
        catch (Exception error) when (IsReadError(error) || error is Win32Exception) { return "Windows refused the change."; }
    }

    /// <summary>Entry point of the administrator copy. Returns null when these are not its arguments.</summary>
    public static int? TryRunChild(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args[0] != ChildArgument) return null;
        if (StartupSwitchPolicy.ParseArguments(args.Skip(1).ToArray()) is not { } request) return 2;
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 3;
        try { Write(request.Place, request.Name, request.Enable); return 0; }
        catch (Exception error) when (IsReadError(error) || error is InvalidOperationException) { return 4; }
    }

    private static bool? IsOn(StartupPlace place, string name)
    {
        using var approved = OpenApproved(place, write: false);
        return StartupSwitchPolicy.IsEnabled(approved?.GetValue(name) as byte[]);
    }

    internal static void Write(StartupPlace place, string name, bool enable)
    {
        // Only entries that exist now, so this can never leave records for made-up names.
        if (!Entries(place).Any(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException();
        using var approved = OpenApproved(place, write: true)!;
        approved.SetValue(name, StartupSwitchPolicy.Record(enable, DateTime.UtcNow), RegistryValueKind.Binary);
    }

    private static RegistryKey? OpenApproved(StartupPlace place, bool write)
    {
        using var hive = RegistryKey.OpenBaseKey(StartupSwitchPolicy.NeedsAdministrator(place) ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
        string key = StartupSwitchPolicy.ApprovedKey(place);
        return write ? hive.CreateSubKey(key, writable: true) : hive.OpenSubKey(key, writable: false);
    }

    private static List<(string Name, string Program)> Entries(StartupPlace place)
    {
        if (place is StartupPlace.UserFolder or StartupPlace.MachineFolder)
        {
            string folder = Environment.GetFolderPath(place == StartupPlace.UserFolder ? Environment.SpecialFolder.Startup : Environment.SpecialFolder.CommonStartup);
            return Directory.Exists(folder)
                ? new DirectoryInfo(folder).EnumerateFiles().Where(file => !file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)).Select(file => (file.Name, "")).ToList()
                : [];
        }
        using var hive = place == StartupPlace.UserRun ? RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default)
            : RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, place == StartupPlace.MachineRun32 ? RegistryView.Registry32 : RegistryView.Registry64);
        using var run = hive.OpenSubKey(RunKey, writable: false);
        return run == null ? [] : run.GetValueNames().Where(name => name.Length is > 0 and <= StartupSwitchPolicy.NameLimit)
            .Select(name => (name, StartupSwitchPolicy.ProgramPath(run.GetValue(name) as string))).ToList();
    }

    internal static string Publisher(string path)
    {
        try
        {
            // Local drives only: looking at a network path could sign in to someone else's server.
            if (path.Length < 4 || path[1] != ':' || new DriveInfo(path[..1]).DriveType != DriveType.Fixed || !File.Exists(path)) return "";
            return FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim() ?? "";
        }
        catch (Exception error) when (IsReadError(error) || error is ArgumentException) { return ""; }
    }
    private static bool IsReadError(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException;
}
