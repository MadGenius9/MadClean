using System.ComponentModel;
using System.Runtime.CompilerServices;
using MadClean.Core;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace MadClean.Windows;

/// <summary>Point-in-time metadata observation of one selected Defender scan folder.</summary>
public static class WindowsDefenderScanScope
{
    private static readonly ConditionalWeakTable<DefenderCustomScanDraft, DefenderFolderContinuity> Selections = new();

    public static Task<CheckResult<string>> ObserveAsync(DefenderCustomScanDraft draft, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return Task.Run(() =>
        {
            var result = Observe(draft, token, descendants: false);
            return CheckResult<string>.Empty(result.State, result.Message);
        }, token);
    }

    public static Task<CheckResult<int>> ReviewDescendantsAsync(DefenderCustomScanDraft draft, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return Task.Run(() => Observe(draft, token, descendants: true), token);
    }

    private static CheckResult<int> Observe(DefenderCustomScanDraft draft, CancellationToken token, bool descendants)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
            return CheckResult<int>.Empty(CheckState.Unsupported, "Folder scope checks require Windows.");

        try
        {
            // The existing bounded no-follow handle walk checks the fixed drive,
            // directory attributes, and final path at each step, without enumeration.
            var handles = SystemToolTrustNative.LockDirectoryChain(draft.Folder);
            try
            {
                token.ThrowIfCancellationRequested();
                var observed = VerifyHeldFolder(draft, handles, token, requirePrevious: descendants);
                if (descendants)
                {
                    var review = ReviewTree(draft.Folder, observed, token);
                    VerifyHeldFolder(draft, handles, token, requirePrevious: true);
                    return review;
                }
                token.ThrowIfCancellationRequested();
                return CheckResult<int>.Empty(CheckState.Partial,
                    "The folder and its parents matched on two opens of the same fixed local drive. Contents and redirected items inside the folder were not checked. A future request must check the path again.");
            }
            finally
            {
                for (int index = handles.Count - 1; index >= 0; index--)
                    handles[index].Dispose();
            }
        }
        catch (SelectionChangedException)
        {
            token.ThrowIfCancellationRequested();
            return CheckResult<int>.Empty(CheckState.Unavailable,
                "No matching folder check is available. Check the folder scope first. If the folder or a parent changed, select the folder again.");
        }
        catch (SystemToolTrustFailure failure)
        {
            token.ThrowIfCancellationRequested();
            return CheckResult<int>.Empty(failure.State,
                "A fixed local drive and ordinary folder path could not be verified. Choose an accessible folder without redirected or offline components.");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException)
        {
            token.ThrowIfCancellationRequested();
            return CheckResult<int>.Empty(CheckState.Unavailable,
                "Windows could not open the folder or a parent for this check. Check permissions, drive availability, and whether the folder still exists.");
        }
    }

    private sealed class SelectionChangedException : Exception;

    // ConditionalWeakTable binds observations to one draft by reference. No IDs are persisted or displayed.
    internal static DefenderDirectoryIdentity[] VerifyHeldFolder(DefenderCustomScanDraft draft, IReadOnlyList<SafeFileHandle> held,
        CancellationToken token, bool requirePrevious)
    {
        token.ThrowIfCancellationRequested();
        var first = held.Select(ReadIdentity).ToArray();
        token.ThrowIfCancellationRequested();
        var second = SystemToolTrustNative.LockDirectoryChain(draft.Folder);
        try
        {
            token.ThrowIfCancellationRequested();
            var selection = Selections.GetValue(draft, static _ => new DefenderFolderContinuity());
            if (!DefenderDirectoryIdentity.MatchesChain(first, second.Select(ReadIdentity).ToArray()))
            {
                selection.Invalidate();
                throw new SelectionChangedException();
            }
            SystemToolTrustNative.RecheckDirectoryChain(draft.Folder, second);
            SystemToolTrustNative.RecheckDirectoryChain(draft.Folder, held);
            token.ThrowIfCancellationRequested();
            if (!selection.Observe(first, requirePrevious)) throw new SelectionChangedException();
            return first;
        }
        finally
        {
            for (int i = second.Count - 1; i >= 0; i--) second[i].Dispose();
        }
    }

    private static CheckResult<int> ReviewTree(string root, DefenderDirectoryIdentity[] rootChain, CancellationToken token)
    {
        int count = 0;
        var visited = rootChain.Select(id => id.Id).ToHashSet();
        // Walk one level at a time. Never ask the framework to recurse through an unchecked child.
        bool Visit(string path, DefenderDirectoryIdentity[] chain, int depth)
        {
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (count == 256) return false;
                count++;
                var attributes = entry.Attributes;
                if (!DefenderDescendantPolicy.CanReview(attributes, depth)) return false;
                if ((attributes & FileAttributes.Directory) == 0) continue;
                string child = entry.FullName;
                if (ShortcutPathPolicy.NormalizeLocalPath(child, allowDriveRoot: false) != child) return false;
                var handles = SystemToolTrustNative.LockDirectoryChain(child);
                try
                {
                    var next = handles.Select(ReadIdentity).ToArray();
                    if (next.Length != chain.Length + 1 || !DefenderDirectoryIdentity.MatchesChain(chain, next[..^1]) ||
                        next[^1].Volume != chain[0].Volume || next[^1].Id == Guid.Empty || !visited.Add(next[^1].Id))
                        return false;
                    SystemToolTrustNative.RecheckDirectoryChain(child, handles);
                    if (!Visit(child, next, depth + 1)) return false;
                    SystemToolTrustNative.RecheckDirectoryChain(child, handles);
                }
                finally
                {
                    for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
                }
            }
            return true;
        }

        bool complete = Visit(root, rootChain, 0);
        token.ThrowIfCancellationRequested();
        return complete
            ? new CheckResult<int>(CheckState.Partial,
                $"Entries reviewed: {count}. No blocked entries were observed. File contents, later changes and Defender traversal remain unverified.", [count])
            : CheckResult<int>.Empty(CheckState.Unavailable,
                $"Review stopped after {count} entries at an unsupported item, identity change or review limit. Descendant coverage is incomplete.");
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
