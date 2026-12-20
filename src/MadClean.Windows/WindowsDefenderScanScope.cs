using System.ComponentModel;
using MadClean.Core;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace MadClean.Windows;

/// <summary>Point-in-time metadata observation of one selected Defender scan folder.</summary>
public static class WindowsDefenderScanScope
{
    public static Task<CheckResult<string>> ObserveAsync(DefenderCustomScanDraft draft, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return Task.Run(() => Observe(draft, token), token);
    }

    private static CheckResult<string> Observe(DefenderCustomScanDraft draft, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
            return CheckResult<string>.Empty(CheckState.Unsupported, "Folder scope checks require Windows.");

        try
        {
            // The existing bounded no-follow handle walk checks the fixed drive,
            // directory attributes, and final path at each step, without enumeration.
            var handles = SystemToolTrustNative.LockDirectoryChain(draft.Folder);
            try
            {
                token.ThrowIfCancellationRequested();
                VerifyHeldFolder(draft, handles, token);
                token.ThrowIfCancellationRequested();
                return CheckResult<string>.Empty(CheckState.Partial,
                    "The folder and its parents matched on two opens of the same fixed local drive. Contents and redirected items inside the folder were not checked. A future request must check the path again.");
            }
            finally
            {
                for (int index = handles.Count - 1; index >= 0; index--)
                    handles[index].Dispose();
            }
        }
        catch (SystemToolTrustFailure failure)
        {
            token.ThrowIfCancellationRequested();
            return CheckResult<string>.Empty(failure.State,
                "A fixed local drive and ordinary folder path could not be verified. Choose an accessible folder without redirected or offline components.");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            token.ThrowIfCancellationRequested();
            return CheckResult<string>.Empty(CheckState.Unavailable,
                "Windows could not open the folder or a parent for this check. Check permissions, drive availability, and whether the folder still exists.");
        }
    }

    // Both chains remain live during comparison. No directory identifiers leave this check.
    internal static void VerifyHeldFolder(DefenderCustomScanDraft draft, IReadOnlyList<SafeFileHandle> held,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var first = held.Select(ReadIdentity).ToArray();
        token.ThrowIfCancellationRequested();
        var second = SystemToolTrustNative.LockDirectoryChain(draft.Folder);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!DefenderDirectoryIdentity.MatchesChain(first, second.Select(ReadIdentity).ToArray()))
                throw new InvalidDataException();
            SystemToolTrustNative.RecheckDirectoryChain(draft.Folder, second);
            SystemToolTrustNative.RecheckDirectoryChain(draft.Folder, held);
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            for (int i = second.Count - 1; i >= 0; i--) second[i].Dispose();
        }
    }

    private static DefenderDirectoryIdentity ReadIdentity(SafeFileHandle handle)
    {
        if (Marshal.SizeOf<FileIdInfo>() != 24 || Marshal.OffsetOf<FileIdInfo>(nameof(FileIdInfo.Id)).ToInt32() != 8)
            throw new InvalidDataException();
        if (!GetFileInformationByHandleEx(handle, 18, out var identity, 24))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(identity.Volume, identity.Id);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo { internal ulong Volume; internal Guid Id; }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileIdInfo info, uint size);
}
