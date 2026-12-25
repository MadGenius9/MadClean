using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using MadClean.Core;
using Microsoft.Win32;

namespace MadClean.Windows;

/// <summary>Finds what Windows starts for each app, and turns it off and back on. One administrator prompt covers a whole app.</summary>
public static class AppSleeper
{
    public const string ChildArgument = "--app-sleep";
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
    private const int Automatic = 2, Manual = 3;

    public static (IReadOnlyDictionary<string, IReadOnlyList<SleepPart>> Apps, bool Complete) Find()
    {
        var found = new List<(SleepPart Part, string Publisher, bool Protected)>();
        var (startup, complete) = StartupSwitches.Read();
        found.AddRange(startup.Where(item => item.Program.Length > 0)
            .Select(item => (new SleepPart(SleepPartKind.Startup, item.Place + "|" + item.Name, item.Label, item.Program, item.Enabled), item.Publisher, false)));
        complete &= AddServices(found) & AddTasks(found);

        string Known(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);
        string local = Known(Environment.SpecialFolder.LocalApplicationData);
        string[] roots = [Known(Environment.SpecialFolder.ProgramFiles), Known(Environment.SpecialFolder.ProgramFilesX86), Known(Environment.SpecialFolder.CommonApplicationData),
            Known(Environment.SpecialFolder.ApplicationData), local, .. local.Length > 0 ? new[] { local + @"\Programs" } : []];
        var apps = found.Select(item => (item.Part, item.Publisher, item.Protected, App: AppSleepPolicy.AppName(item.Part.Program, item.Publisher, roots)))
            .Where(item => item.App != null).GroupBy(item => item.App!, StringComparer.OrdinalIgnoreCase)
            .Where(group => !AppSleepPolicy.IsSecurity(group.Key, group.Select(item => item.Publisher), group.Any(item => item.Protected)))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<SleepPart>)group.Select(item => item.Part).ToArray(), StringComparer.OrdinalIgnoreCase);
        return (apps, complete);
    }

    /// <summary>Returns a problem in plain words, or null when everything asked for was read back as changed.</summary>
    public static async Task<string?> SetAsync(string executable, SleepApp app, bool wake, SleepRecord record)
    {
        var asked = (wake ? app.Slept : app.Parts.Where(part => part.On)).ToArray();
        if (asked.Length == 0) return "There is nothing to change.";
        // Saved first, so a crash halfway can still be undone.
        if (!wake && !record.Save(app.Name, [.. app.Slept, .. asked.Where(part => !app.Slept.Any(part.Same))])) return "MadClean could not save what to put back, so nothing changed.";
        string? problem = null;
        try
        {
            var elevated = asked.Where(NeedsAdministrator).ToArray();
            if (elevated.Length > 0)
            {
                using var child = Process.Start(new ProcessStartInfo(executable, [ChildArgument, AppSleepPolicy.Request(wake, elevated)])
                    { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                if (child == null) problem = "Windows could not start the administrator step.";
                else await child.WaitForExitAsync().ConfigureAwait(false);
            }
            if (problem == null) foreach (var part in asked.Except(elevated)) SwitchStartup(part, wake);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { problem = "You said no to the administrator prompt."; }
        catch (Win32Exception) { problem = "Windows refused the change."; }

        var (now, complete) = await Task.Run(Find).ConfigureAwait(false);
        var parts = now.GetValueOrDefault(app.Name) ?? [];
        SleepPart? Current(SleepPart part) => parts.FirstOrDefault(part.Same);
        // What is still off stays in the record. A part that is gone is forgotten only when everything could be read.
        var wanted = wake ? app.Slept : [.. app.Slept, .. asked.Where(part => !app.Slept.Any(part.Same))];
        var stillOff = wanted.Where(part => Current(part) is { } current ? !current.On : !complete).ToArray();
        if (!record.Save(app.Name, stillOff)) return "The change was made, but MadClean could not update its record of it.";
        int left = asked.Count(part => Current(part) is { } current ? current.On != wake : !complete);
        return left == 0 ? null : $"{left} of {asked.Length} parts did not change. {problem ?? "Windows or the app refused."}";
    }

    /// <summary>Entry point of the administrator copy. Returns null when these are not its arguments.</summary>
    public static int? TryRunChild(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args[0] != ChildArgument) return null;
        if (args.Count != 2 || AppSleepPolicy.ParseRequest(args[1]) is not { } request) return 2;
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 3;
        // Only parts this copy finds for itself, so a request can never reach Windows, Microsoft or security programs.
        var known = Find().Apps.Values.SelectMany(parts => parts).ToArray();
        int failed = 0;
        foreach (var part in request.Parts)
        {
            try
            {
                if (!NeedsAdministrator(part) || known.FirstOrDefault(part.Same) is not { } current) { failed++; continue; }
                if (current.On == request.Wake) continue;
                if (part.Kind == SleepPartKind.Service) SwitchService(part, request.Wake);
                else if (part.Kind == SleepPartKind.Task) Scheduler().GetFolder("\\").GetTask(part.Id).Enabled = request.Wake;
                else SwitchStartup(part, request.Wake);
            }
            catch (Exception error) when (IsExpected(error)) { failed++; }
        }
        return failed == 0 ? 0 : 4;
    }

    private static bool NeedsAdministrator(SleepPart part) => part.Kind != SleepPartKind.Startup || Place(part) is not { } place || StartupSwitchPolicy.NeedsAdministrator(place);
    private static StartupPlace? Place(SleepPart part) => Enum.TryParse<StartupPlace>(part.Id.Split('|')[0], out var place) && Enum.IsDefined(place) ? place : null;

    private static void SwitchStartup(SleepPart part, bool on)
    {
        try { if (Place(part) is { } place) StartupSwitches.Write(place, part.Id[(part.Id.IndexOf('|') + 1)..], on); }
        catch (Exception error) when (IsExpected(error)) { } // Reading the state back reports it.
    }

    private static bool AddServices(List<(SleepPart, string, bool)> found)
    {
        bool complete = true;
        try
        {
            using var services = Registry.LocalMachine.OpenSubKey(ServicesKey, writable: false);
            foreach (string name in services?.GetSubKeyNames() ?? [])
            {
                try
                {
                    using var key = services!.OpenSubKey(name, writable: false);
                    // 0x10 and 0x20 are ordinary programs. Everything else is a driver or a per-user copy.
                    if (key?.GetValue("Type") is not int type || (type & 0x30) == 0 || (type & 0xC0) != 0 || key.GetValue("Start") is not (int start and (Automatic or Manual))) continue;
                    string program = StartupSwitchPolicy.ProgramPath(key.GetValue("ImagePath") as string);
                    if (program.Length == 0) continue;
                    string label = key.GetValue("DisplayName") is string { Length: > 0 } text && text[0] != '@' ? text : name;
                    found.Add((new(SleepPartKind.Service, name, label, program, start == Automatic, key.GetValue("DelayedAutostart") is 1), StartupSwitches.Publisher(program), key.GetValue("LaunchProtected") is int and not 0));
                }
                catch (Exception error) when (IsExpected(error)) { complete = false; }
            }
            return complete && services != null;
        }
        catch (Exception error) when (IsExpected(error)) { return false; }
    }

    private static bool AddTasks(List<(SleepPart, string, bool)> found)
    {
        bool complete = true;
        void Visit(dynamic folder)
        {
            foreach (dynamic task in folder.GetTasks(1))
            {
                try
                {
                    foreach (dynamic action in task.Definition.Actions)
                    {
                        if ((int)action.Type != 0) continue;
                        string program = Environment.ExpandEnvironmentVariables(((string?)action.Path ?? "").Trim('"', ' '));
                        found.Add((new(SleepPartKind.Task, (string)task.Path, (string)task.Name, program, (bool)task.Enabled), StartupSwitches.Publisher(program), false));
                        break;
                    }
                }
                catch (Exception error) when (IsExpected(error)) { complete = false; }
            }
            foreach (dynamic child in folder.GetFolders(0))
                if (!((string)child.Path).Equals(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) Visit(child);
        }
        try { Visit(Scheduler().GetFolder("\\")); return complete; }
        catch (Exception error) when (IsExpected(error)) { return false; }
    }

    private static dynamic Scheduler()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        service.Connect();
        return service;
    }

    private static void SwitchService(SleepPart part, bool on)
    {
        const uint unchanged = 0xFFFFFFFF, connect = 1, rights = 0x2 | 0x4 | 0x10 | 0x20; // Change settings, read state, start, stop.
        nint manager = OpenSCManager(null, null, connect);
        if (manager == 0) throw new Win32Exception();
        try
        {
            nint service = OpenService(manager, part.Id, rights);
            if (service == 0) throw new Win32Exception();
            try
            {
                if (!ChangeServiceConfig(service, unchanged, on ? (uint)Automatic : Manual, unchanged, null, null, 0, null, null, null, null)) throw new Win32Exception();
                if (on)
                {
                    int delayed = part.Delayed ? 1 : 0;
                    ChangeServiceConfig2(service, 3, ref delayed);
                    StartService(service, 0, 0); // It starts with Windows anyway if this does not work.
                }
                else ControlService(service, 1, out _); // One that refuses to stop now stays off after the next restart.
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    private static bool IsExpected(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or COMException or Win32Exception or InvalidOperationException or ArgumentException or InvalidCastException;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus { public uint Type, State, Accepted, ExitCode, SpecificExitCode, CheckPoint, WaitHint; }

    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenService(nint manager, string name, uint access);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfig(nint service, uint type, uint start, uint error, string? path, string? group, nint tag, string? dependencies, string? account, string? password, string? display);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ChangeServiceConfig2(nint service, uint level, ref int info);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool StartService(nint service, uint count, nint arguments);
    [DllImport("advapi32", SetLastError = true)] private static extern bool ControlService(nint service, uint control, out ServiceStatus status);
    [DllImport("advapi32", SetLastError = true)] private static extern bool CloseServiceHandle(nint handle);
}
