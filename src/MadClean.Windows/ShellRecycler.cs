using System.Runtime.InteropServices;
using MadClean.Core;

namespace MadClean.Windows;

/// <summary>Moves files to the Windows Recycle Bin, then checks which ones really left.</summary>
public sealed class ShellRecycler : IRecycler
{
    public IReadOnlySet<string> Recycle(IReadOnlyList<string> paths, CancellationToken token)
    {
        var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // One file Windows refuses stops the whole batch, so leave those out before asking.
        string[] ready = paths.Where(CanDelete).ToArray();
        if (ready.Length == 0) return gone;
        var worker = new Thread(() =>
        {
            Move(ready);
            foreach (string left in ready.Where(File.Exists))
            {
                if (token.IsCancellationRequested) break;
                Move([left]);
            }
        }) { IsBackground = true, Name = "MadClean Recycle Bin" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        worker.Join();
        gone.UnionWith(ready.Where(path => !File.Exists(path)));
        return gone;
    }

    /// <summary>Asks Windows to empty the bin. Windows shows its own confirmation. False when cancelled, empty or failed.</summary>
    public static bool EmptyBin(IntPtr owner) => SHEmptyRecycleBinW(owner, null, 0) == 0;

    private static void Move(string[] paths)
    {
        var operation = new FileOperation
        {
            Function = 3, // delete
            From = string.Join('\0', paths) + "\0\0",
            // Allow undo is what makes this the Recycle Bin. Silent, no progress or error boxes.
            // Want-nuke-warning makes Windows ask if a file could only be deleted for good.
            Flags = 0x0040 | 0x0010 | 0x0004 | 0x0400 | 0x4000
        };
        _ = SHFileOperationW(ref operation);
    }

    private static bool CanDelete(string path)
    {
        const uint delete = 0x00010000, openExisting = 3, openLink = 0x00200000;
        IntPtr handle = CreateFileW(path, delete, 7, IntPtr.Zero, openExisting, openLink, IntPtr.Zero);
        if (handle == new IntPtr(-1)) return false;
        CloseHandle(handle);
        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public IntPtr Window;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        public int AnyAborted;
        public IntPtr NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ProgressTitle;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperationW(ref FileOperation operation);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBinW(IntPtr owner, string? root, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
