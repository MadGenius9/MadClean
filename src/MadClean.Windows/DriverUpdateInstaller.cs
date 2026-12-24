using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using MadClean.Core;

namespace MadClean.Windows;

/// <summary>
/// Installs chosen Windows Update drivers. MadClean itself never runs as administrator, so it starts one short-lived
/// administrator copy (Windows shows its normal prompt). That copy accepts only update IDs, looks each one up again,
/// makes sure there is a restore point, installs, reports back through a pipe and exits.
/// </summary>
public static class DriverUpdateInstaller
{
    public const string ChildArgument = "--install-driver-updates";
    private const int ReportLimit = 256 * 1024;

    public static async Task<(DriverInstallReport? Report, string Problem)> InstallAsync(string executable, IReadOnlyList<string> updateIds)
    {
        string[] ids = Normalize(updateIds) ?? throw new ArgumentException("Driver update IDs must be unique GUIDs.", nameof(updateIds));
        string pipeName = "MadClean.Drivers." + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Process? child;
        try
        {
            child = Process.Start(new ProcessStartInfo(executable, [ChildArgument, pipeName, string.Join(',', ids)])
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        { return (null, "You said no to the administrator prompt, so no drivers were changed."); }
        catch (Win32Exception error) { return (null, $"Windows could not start the driver installer (code {error.NativeErrorCode})."); }
        if (child == null) return (null, "Windows could not start the driver installer.");
        using (child)
        {
            var read = ReadAsync(pipe);
            // No timeout: stopping Windows partway through a driver install is worse than waiting for it.
            await child.WaitForExitAsync().ConfigureAwait(false);
            // The child writes before it exits, so anything still unread arrives immediately.
            if (await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false) != read)
                return (null, "The driver installer closed without a result. Check Windows Update history.");
            var report = DriverInstallReport.Parse(await read.ConfigureAwait(false), ids);
            return (report, report == null ? "The driver installer closed without a clear result. Check Windows Update history." : "");
        }
    }

    /// <summary>Entry point of the administrator copy. Returns null when these are not its arguments.</summary>
    public static int? TryRunChild(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args[0] != ChildArgument) return null;
        if (args.Count != 3 || !args[1].StartsWith("MadClean.Drivers.", StringComparison.Ordinal) ||
            !Guid.TryParseExact(args[1]["MadClean.Drivers.".Length..], "N", out _) || Normalize(args[2].Split(',')) is not { } ids) return 2;
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 3;
        try
        {
            using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Anonymous);
            pipe.Connect(15_000); // Before any change: with nobody to report to, do nothing.
            string output = RunScript(ids);
            pipe.Write(Encoding.UTF8.GetBytes(output));
            pipe.WaitForPipeDrain();
            return 0;
        }
        catch (Exception error) when (error is IOException or TimeoutException or Win32Exception or UnauthorizedAccessException) { return 4; }
    }

    private static string[]? Normalize(IReadOnlyList<string> ids)
    {
        var parsed = new List<string>();
        foreach (string id in ids)
        {
            if (!Guid.TryParseExact(id, "D", out var value) || parsed.Contains(value.ToString("D"))) return null;
            parsed.Add(value.ToString("D"));
        }
        return parsed.Count is 0 or > UpdatePlan.DriverLimit ? null : [.. parsed];
    }

    private static async Task<string> ReadAsync(NamedPipeServerStream pipe)
    {
        try
        {
            await pipe.WaitForConnectionAsync().ConfigureAwait(false);
            using var content = new MemoryStream();
            var buffer = new byte[4096];
            int count;
            while ((count = await pipe.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                if (content.Length + count > ReportLimit) return "";
                content.Write(buffer, 0, count);
            }
            return Encoding.UTF8.GetString(content.ToArray());
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { return ""; }
    }

    private static string RunScript(string[] ids)
    {
        string wanted = string.Join(',', ids.Select(id => $"'{id}'")); // GUIDs only, checked above.
        string script = Script.Replace("__WANTED__", wanted, StringComparison.Ordinal);
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        using var process = Process.Start(new ProcessStartInfo(powershell,
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))])
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 })
            ?? throw new IOException("Windows PowerShell did not start.");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    // Drivers go in one at a time so one failure does not hide what happened to the others.
    // Windows makes at most one restore point a day by default, so one from the last 24 hours counts.
    private const string Script = """
        $env:PSModulePath = [System.IO.Path]::Combine($PSHOME, 'Modules')
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        $wanted = @(__WANTED__)
        $results = New-Object System.Collections.ArrayList
        function Add-Result([string]$id,[string]$outcome,[bool]$restart,[long]$code) {
          [void]$results.Add([pscustomobject]@{Id=$id;Outcome=$outcome;RestartNeeded=$restart;Code=$code})
        }
        function Send([string]$stage) {
          [pscustomobject]@{Stage=$stage;Results=@($results)} | ConvertTo-Json -Depth 4 -Compress
          exit 0
        }
        try { Checkpoint-Computer -Description 'MadClean before driver updates' -RestorePointType DEVICE_DRIVER_INSTALL -WarningAction SilentlyContinue } catch { }
        $recent = $false
        try {
          foreach ($point in @(Get-ComputerRestorePoint)) {
            if ([System.Management.ManagementDateTimeConverter]::ToDateTime($point.CreationTime) -gt (Get-Date).AddHours(-24)) { $recent = $true }
          }
        } catch { }
        if (-not $recent) { Send 'NoRestorePoint' }
        try {
          $session = New-Object -ComObject Microsoft.Update.Session
          $session.ClientApplicationID = 'MadClean'
          $found = $session.CreateUpdateSearcher().Search("IsInstalled=0 and IsHidden=0 and Type='Driver'")
          if ([int]$found.ResultCode -notin 2,3) { Send 'SearchFailed' }
          $offered = @{}
          for ($i=0; $i -lt $found.Updates.Count; $i++) { $u=$found.Updates.Item($i); $offered[[string]$u.Identity.UpdateID]=$u }
        } catch { Send 'SearchFailed' }
        foreach ($id in $wanted) {
          try {
            $u = $offered[$id]
            if ($null -eq $u) { Add-Result $id 'NotOffered' $false 0; continue }
            $class = [string]$u.DriverClass
            if ([string]::IsNullOrWhiteSpace($class) -or $class -eq 'Firmware') { Add-Result $id 'Firmware' $false 0; continue }
            if ($u.InstallationBehavior.CanRequestUserInput) { Add-Result $id 'NeedsInput' $false 0; continue }
            if (-not $u.EulaAccepted) { $u.AcceptEula() }
            $one = New-Object -ComObject Microsoft.Update.UpdateColl
            [void]$one.Add($u)
            if (-not $u.IsDownloaded) {
              $downloader = $session.CreateUpdateDownloader()
              $downloader.Updates = $one
              $download = $downloader.Download()
              if ([int]$download.ResultCode -ne 2) { Add-Result $id 'DownloadFailed' $false ([long]$download.HResult); continue }
            }
            $installer = $session.CreateUpdateInstaller()
            if ($installer.IsBusy) { Add-Result $id 'Busy' $false 0; continue }
            if ($installer.RebootRequiredBeforeInstallation) { Add-Result $id 'RestartFirst' $false 0; continue }
            $installer.Updates = $one
            $installer.AllowSourcePrompts = $false
            $installer.ForceQuiet = $true
            $install = $installer.Install()
            if ([int]$install.ResultCode -eq 2) { Add-Result $id 'Installed' ([bool]$install.RebootRequired) 0 }
            else { Add-Result $id 'InstallFailed' ([bool]$install.RebootRequired) ([long]$install.HResult) }
          } catch { Add-Result $id 'InstallFailed' $false ([long]$_.Exception.HResult) }
        }
        Send 'Finished'
        """;
}
