using System.IO;
using MadClean.Core;
using MadClean.Windows;
using Microsoft.Win32;

namespace MadClean.WindowsSmoke;

/// <summary>
/// Points OneDrive's and Dropbox's own folder records at made-up folders on a GitHub-hosted runner, then finds and recycles
/// an extra copy with the real Recycle Bin. No cloud app runs there, so real online-only files and syncing are not covered.
/// </summary>
internal static class CloudCleaningValidation
{
    internal static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("This writes cloud app settings, so it only runs on a GitHub-hosted runner.");
            return 2;
        }
        bool passed = true;
        void Check(string name, bool ok, string detail) { passed &= ok; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}"); }

        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "madclean-cloud-" + Guid.NewGuid().ToString("N"));
        string one = Directory.CreateDirectory(Path.Combine(home, "OneDrive")).FullName, drop = Directory.CreateDirectory(Path.Combine(home, "Dropbox")).FullName;
        string dropbox = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dropbox")).FullName;
        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\OneDrive\Accounts\MadCleanCheck")) key.SetValue("UserFolder", one);
        File.WriteAllText(Path.Combine(dropbox, "info.json"), System.Text.Json.JsonSerializer.Serialize(new { personal = new { path = drop } }));
        try
        {
            var content = new byte[3 * 1024 * 1024]; Random.Shared.NextBytes(content);
            string photo = Path.Combine(one, "photo.jpg"), copy = Path.Combine(drop, "photo copied.jpg"), far = Path.Combine(one, "only online.jpg"), big = Path.Combine(one, "film.mp4");
            foreach (string path in new[] { photo, copy, far }) File.WriteAllBytes(path, content);
            File.SetAttributes(far, FileAttributes.Offline);
            using (var film = File.Create(big)) { film.SetLength(CloudCleaner.LargeFile); film.Position = film.Length - 1; film.WriteByte(1); }

            var drives = CloudDrives.Find().Where(drive => drive.Root.StartsWith(home, StringComparison.OrdinalIgnoreCase)).ToArray();
            Check("finds both folders", drives.Length == 2, string.Join(", ", drives.Select(drive => drive.Name)));
            Check("an ordinary file is on this PC", !CloudDrives.IsOnlineOnly(photo), "");
            Check("an offline file is only online", CloudDrives.IsOnlineOnly(far), "");
            var cleaner = new CloudCleaner(new ShellRecycler(), CloudDrives.IsOnlineOnly);
            var scan = await cleaner.ScanAsync(drives, [], null, CancellationToken.None);
            Check("lists the copies and the large file", scan.Complete && scan.Files.Select(file => file.Path).Order().SequenceEqual(new[] { photo, copy, big }.Order()), string.Join(", ", scan.Files.Select(file => file.Name)));
            var result = await cleaner.CleanAsync(CloudCleaner.ExtraCopies(scan.Files), scan.Files, CancellationToken.None);
            Check("recycles one copy and keeps the other", result is { Removed: 1, Kept: 0 } && File.Exists(photo) != File.Exists(copy), $"{result.Removed} removed");
            Check("leaves everything else", File.Exists(far) && File.Exists(big), "");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\OneDrive\Accounts\MadCleanCheck", throwOnMissingSubKey: false);
            File.Delete(Path.Combine(dropbox, "info.json"));
            Directory.Delete(home, recursive: true);
        }
        return passed ? 0 : 1;
    }
}
