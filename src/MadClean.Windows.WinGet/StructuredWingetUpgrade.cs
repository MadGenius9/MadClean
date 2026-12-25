using System.Runtime.InteropServices;
using MadClean.Core;
using Microsoft.Management.Deployment;

namespace MadClean.Windows.WinGet;

public sealed partial class StructuredWingetInventory
{
    /// <summary>
    /// Installs one offered update with WinGet's silent mode. Waits for the installer to finish however long it takes:
    /// walking away from a running installer would let the next one start on top of it.
    /// </summary>
    public Task<AppUpgradeOutcome> UpgradeAsync(AppPackageMetadataRequest request, IProgress<string>? progress) =>
        RunOwnedAsync("MadClean WinGet app update", owner => owner.Upgrade(request, progress), problem => new AppUpgradeOutcome(false, false, problem));

    /// <summary>One WinGet job at a time, on its own thread, owned until WinGet really returns.</summary>
    private static async Task<T> RunOwnedAsync<T>(string name, Func<QueryOwner, T> work, Func<string, T> problem)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return problem("This needs Windows 11.");
        var owner = new QueryOwner();
        lock (Gate)
        {
            if (pending is not null) return problem("WinGet is still busy with earlier work. Try again when it is done.");
            pending = owner;
        }
        var finished = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Finish(T outcome)
        {
            lock (Gate) { if (ReferenceEquals(pending, owner)) pending = null; }
            finished.TrySetResult(outcome);
        }
        try
        {
            new Thread(() =>
            {
                T outcome;
                bool initialized = false;
                try
                {
                    Marshal.ThrowExceptionForHR(Native.CoInitializeEx(IntPtr.Zero, 0));
                    initialized = true;
                    outcome = work(owner);
                }
                catch (Exception error) { outcome = problem($"WinGet stopped unexpectedly (code 0x{error.HResult:X8})."); }
                finally
                {
                    GC.KeepAlive(owner.Retained);
                    if (initialized) Native.CoUninitialize();
                }
                Finish(outcome);
            }) { IsBackground = true, Name = name }.Start();
        }
        catch (Exception error) when (error is ThreadStateException or OutOfMemoryException) { Finish(problem("This could not start.")); }
        return await finished.Task.ConfigureAwait(false);
    }

    private sealed partial class QueryOwner
    {
        internal AppUpgradeOutcome Upgrade(AppPackageMetadataRequest request, IProgress<string>? progress)
        {
            var lookup = FindSelectedOffered(request);
            if (lookup.Offered == null || lookup.Package is not { } package || connectedManager is not { } manager)
                return new(false, false, "The offered version changed or could not be found again. Scan again.");
            var options = Keep(FixedFactory.InstallerReviewOptions());
            options.PackageInstallMode = PackageInstallMode.Silent;
            // The owner chose unattended updates, which includes the package's own licence terms.
            options.AcceptPackageAgreements = true;
            options.AllowHashMismatch = false;
            options.Force = false;
            var operation = Keep(manager.UpgradePackageAsync(package, options));
            operation.Progress = (_, value) => progress?.Report(value.State switch
            {
                PackageInstallProgressState.Queued => "waiting",
                PackageInstallProgressState.Downloading => value.DownloadProgress > 0 ? $"downloading {value.DownloadProgress:P0}" : "downloading",
                PackageInstallProgressState.Installing => "installing",
                _ => "finishing"
            });
            var result = Keep(operation.AsTask().GetAwaiter().GetResult());
            if (result.Status == InstallResultStatus.Ok) return new(true, result.RebootRequired, "");
            return new(false, false, result.Status switch
            {
                InstallResultStatus.BlockedByPolicy => "A Windows policy blocks this update.",
                InstallResultStatus.DownloadError => "The download failed or did not match its published fingerprint.",
                // 1602 is the installer's own cancel code. 1223 is a declined administrator prompt.
                InstallResultStatus.InstallError when result.InstallerErrorCode is 1602 or 1223 => "Cancelled at the installer or administrator prompt.",
                InstallResultStatus.InstallError => $"The app's installer reported error {result.InstallerErrorCode}. The app may have been open.",
                InstallResultStatus.NoApplicableInstallers or InstallResultStatus.NoApplicableUpgrade =>
                    "This app was installed in a way WinGet cannot update. Update it from inside the app.",
                _ => $"WinGet could not update it ({result.Status})."
            });
        }
    }
}
