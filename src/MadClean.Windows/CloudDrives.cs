using System.Runtime.InteropServices;
using System.Security;
using MadClean.Core;
using Microsoft.Win32;

namespace MadClean.Windows;

/// <summary>Finds the synced folders of OneDrive, Dropbox, Google Drive and iCloud Drive on this PC. It never signs in to anything.</summary>
public static class CloudDrives
{
    public static IReadOnlyList<CloudDrive> Find()
    {
        var found = new List<CloudDrive>();
        void Add(string name, string? root, bool compare = true)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || !Directory.Exists(root)) return;
                root = Path.GetFullPath(root);
                if (!found.Any(drive => drive.Root.Equals(root, StringComparison.OrdinalIgnoreCase))) found.Add(new(name, root, compare));
            }
            catch (Exception error) when (IsReadError(error)) { }
        }
        try
        {
            using var accounts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts", writable: false);
            foreach (string account in accounts?.GetSubKeyNames() ?? [])
            {
                using var key = accounts!.OpenSubKey(account, writable: false);
                Add("OneDrive", key?.GetValue("UserFolder") as string);
            }
        }
        catch (Exception error) when (IsReadError(error)) { }
        foreach (var folder in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            try
            {
                string info = Path.Combine(Environment.GetFolderPath(folder), "Dropbox", "info.json");
                if (File.Exists(info)) foreach (string root in CloudCleaner.DropboxFolders(File.ReadAllText(info))) Add("Dropbox", root);
            }
            catch (Exception error) when (IsReadError(error)) { }
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add("iCloud Drive", Path.Combine(home, "iCloudDrive"));
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                // Google's drive letter downloads whatever is read from it, without marking which files are only online.
                if (drive.IsReady && drive.VolumeLabel.StartsWith("Google Drive", StringComparison.OrdinalIgnoreCase)) Add("Google Drive", Path.Combine(drive.Name, "My Drive"), compare: false);
            }
            catch (Exception error) when (IsReadError(error)) { }
        }
        if (Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "DriveFS"))) Add("Google Drive", Path.Combine(home, "My Drive"));
        return found;
    }

    /// <summary>True when the contents are not on this PC, or when that cannot be told.</summary>
    public static bool IsOnlineOnly(string path)
    {
        const uint offline = 0x1000, recallOnOpen = 0x40000, recallOnRead = 0x400000, invalid = 0xFFFFFFFF;
        uint attributes = GetFileAttributesW(path);
        if (attributes == invalid || (attributes & (offline | recallOnOpen | recallOnRead)) != 0) return true;
        // A second sign that does not depend on the cloud app's marks: a large file that takes no space here.
        uint low = GetCompressedFileSizeW(path, out uint high);
        return low == invalid && Marshal.GetLastPInvokeError() != 0 || (low | high) == 0;
    }

    private static bool IsReadError(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetFileAttributesW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetCompressedFileSizeW(string path, out uint high);
}
