using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MadClean.Core;

namespace MadClean.Windows;

/// <summary>
/// One administrator copy of MadClean for a whole run of updates, so Windows asks for permission once instead of once per
/// app. MadClean itself never runs as administrator. The copy takes one request at a time through a pipe, checks each one
/// itself, and leaves when the pipe closes.
/// </summary>
public sealed class AdministratorUpdater : IDisposable
{
    public const string ChildArgument = "--install-updates";
    private const string PipePrefix = "MadClean.Updates.";
    private const int LineLimit = 256 * 1024;
    private readonly NamedPipeServerStream pipe;
    private readonly Process child;

    private AdministratorUpdater(NamedPipeServerStream pipe, Process child) { this.pipe = pipe; this.child = child; }

    /// <summary>Shows Windows' permission prompt. Declined is true only when the owner said no.</summary>
    public static async Task<(AdministratorUpdater? Updater, bool Declined, string Problem)> StartAsync(string executable)
    {
        string name = PipePrefix + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Process? child = null;
        try
        {
            child = Process.Start(new ProcessStartInfo(executable, [ChildArgument, name])
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (child != null)
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                var connected = pipe.WaitForConnectionAsync(stop.Token);
                if (await Task.WhenAny(connected, child.WaitForExitAsync(stop.Token)).ConfigureAwait(false) == connected)
                {
                    await connected.ConfigureAwait(false);
                    return (new(pipe, child), false, "");
                }
                stop.Cancel();
            }
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        { pipe.Dispose(); return (null, true, "You said no to the administrator prompt, so this was not changed."); }
        catch (Exception error) when (error is Win32Exception or IOException or OperationCanceledException or InvalidOperationException) { }
        child?.Dispose(); pipe.Dispose();
        return (null, false, "Windows could not start the administrator part of MadClean.");
    }

    /// <summary>Null when nothing was installed and the app may still be updated the ordinary way.</summary>
    public async Task<AppUpgradeOutcome?> UpdateAppAsync(string id, string version)
    {
        if (!AdministratorUpdateRequest.Accepts(id, version) || !await SendAsync(new(id, version, null)).ConfigureAwait(false)) return null;
        // No timeout: walking away from a running installer would let the next one start on top of it.
        string? reply = await ReceiveAsync().ConfigureAwait(false);
        if (reply == "none") return null;
        return int.TryParse(reply, out int exit) ? WingetExitPolicy.Read(exit)
            : new(false, false, "The administrator part of MadClean closed without a result. Scan again to see what changed.");
    }

    public async Task<(DriverInstallReport? Report, string Problem)> InstallDriversAsync(IReadOnlyList<string> updateIds)
    {
        string[] ids = AdministratorUpdateRequest.NormalizeDrivers(updateIds) ?? throw new ArgumentException("Driver update IDs must be unique GUIDs.", nameof(updateIds));
        if (!await SendAsync(new(null, null, ids)).ConfigureAwait(false)) return (null, "The administrator part of MadClean closed early, so no drivers were changed.");
        // No timeout: stopping Windows partway through a driver install is worse than waiting for it.
        var report = await ReceiveAsync().ConfigureAwait(false) is { } reply ? DriverInstallReport.Parse(reply, ids) : null;
        return (report, report == null ? "The driver installer closed without a clear result. Check Windows Update history." : "");
    }

    public void Dispose() { pipe.Dispose(); child.Dispose(); }

    private async Task<bool> SendAsync(AdministratorUpdateRequest request)
    {
        try { await pipe.WriteAsync(Encoding.UTF8.GetBytes(request.ToLine() + "\n")).ConfigureAwait(false); return true; }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException) { return false; }
    }

    private async Task<string?> ReceiveAsync()
    {
        try
        {
            using var line = new MemoryStream();
            var one = new byte[1];
            while (line.Length < LineLimit && await pipe.ReadAsync(one).ConfigureAwait(false) == 1)
            {
                if (one[0] == '\n') return Encoding.UTF8.GetString(line.ToArray());
                line.WriteByte(one[0]);
            }
            return null;
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException) { return null; }
    }

    /// <summary>Entry point of the administrator copy. Returns null when these are not its arguments.</summary>
    public static int? TryRunChild(IReadOnlyList<string> args, Func<string?> findWinget)
    {
        if (args.Count == 0 || args[0] != ChildArgument) return null;
        if (args.Count != 2 || !args[1].StartsWith(PipePrefix, StringComparison.Ordinal) || !Guid.TryParseExact(args[1][PipePrefix.Length..], "N", out _)) return 2;
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 3;
        try
        {
            using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Anonymous);
            pipe.Connect(15_000);
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1024, leaveOpen: true);
            string? winget = null;
            while (reader.ReadLine() is { } line)
            {
                if (AdministratorUpdateRequest.Parse(line) is not { } request) return 5;
                string reply = request.Drivers is { } drivers
                    ? DriverUpdateInstaller.Run([.. drivers]).ReplaceLineEndings("")
                    : (winget ??= findWinget()) is { } path && UpdateApp(path, request.AppId!, request.Version!) is { } exit ? exit.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none";
                pipe.Write(Encoding.UTF8.GetBytes(reply + "\n"));
            }
            return 0;
        }
        catch (Exception error) when (error is IOException or TimeoutException or Win32Exception or UnauthorizedAccessException) { return 4; }
    }

    // Exactly the offered version from the official source, silent, with the licence terms accepted for the owner.
    // WinGet still refuses a download that does not match its published fingerprint.
    private static int? UpdateApp(string winget, string id, string version)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(winget, ["upgrade", "--id", id, "--exact", "--version", version, "--source", StructuredWingetPolicy.SourceName,
                "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"]) { UseShellExecute = false, CreateNoWindow = true });
            if (process == null) return null;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception) { return null; }
    }
}
