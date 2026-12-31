using System.Diagnostics;
using System.Text;

namespace MadClean.Windows;

/// <summary>
/// Installs chosen Windows Update drivers. Runs only inside the administrator copy that <see cref="AdministratorUpdater"/>
/// starts. It accepts only update IDs, looks each one up again, makes sure there is a restore point, and then installs.
/// </summary>
internal static class DriverUpdateInstaller
{
    internal static string Run(string[] ids)
    {
        string wanted = string.Join(',', ids.Select(id => $"'{id}'")); // GUIDs only, checked by AdministratorUpdateRequest.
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
            # ForceQuiet answers for the owner. A driver that cannot be installed without questions fails instead of waiting.
            elseif ($u.InstallationBehavior.CanRequestUserInput) { Add-Result $id 'NeedsInput' ([bool]$install.RebootRequired) ([long]$install.HResult) }
            else { Add-Result $id 'InstallFailed' ([bool]$install.RebootRequired) ([long]$install.HResult) }
          } catch { Add-Result $id 'InstallFailed' $false ([long]$_.Exception.HResult) }
        }
        Send 'Finished'
        """;
}
