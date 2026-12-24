using System.IO;
using System.Security.Principal;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.WindowsSmoke;

/// <summary>
/// Cleans a folder this check made itself, on a GitHub-hosted runner, and confirms the temp files really reached the
/// Windows Recycle Bin, that a file in use stays put, and that saved passwords in a made-up browser profile survive.
/// </summary>
internal static class JunkCleaningValidation
{
    internal static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("This deletes files, so it only runs on a GitHub-hosted runner.");
            return 2;
        }
        bool passed = true;
        void Check(string name, bool ok, string detail) { passed &= ok; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}"); }

        string root = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "madclean-junk-" + Guid.NewGuid().ToString("N"));
        string temp = Path.Combine(root, "temp"), local = Path.Combine(root, "local"), profile = Path.Combine(local, "Google", "Chrome", "User Data", "Default");
        string Make(string folder, string name)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, "madclean check");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-30));
            return path;
        }
        string marker = Guid.NewGuid().ToString("N");
        string[] old = Enumerable.Range(0, 5).Select(i => Make(Path.Combine(temp, "a b"), $"{marker}-{i}.tmp")).ToArray();
        string busy = Make(temp, $"{marker}-busy.tmp"), passwords = Make(profile, "Login Data"), history = Make(profile, "History"),
            cookies = Make(Path.Combine(profile, "Network"), "Cookies"), cache = Make(Path.Combine(profile, "Cache", "Cache_Data"), "data_0");
        Make(profile, "Preferences");

        var cleaner = new JunkCleaner(new ShellRecycler(), _ => false);
        var browsers = BrowserProfile.Find(local, Path.Combine(root, "roaming"));
        var scan = await cleaner.ScanAsync([new("User temporary files", temp)], browsers, [], CancellationToken.None);
        Check("scan", scan.Files.Count == 9, $"{scan.Files.Count} files, expected 9");
        IReadOnlyList<JunkCleanResult> results;
        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None))
            results = await cleaner.CleanAsync(scan.Files, browsers, null, CancellationToken.None);
        foreach (var result in results) Console.WriteLine($"     {result.Kind}: removed {result.Removed}, kept {result.Kept}. {result.Detail}");
        Check("old temp files left", old.All(path => !File.Exists(path)), $"{old.Count(File.Exists)} of {old.Length} still there");
        Check("file in use stayed", File.Exists(busy), "");
        Check("browser data deleted", !File.Exists(history) && !File.Exists(cookies) && !File.Exists(cache), "");
        Check("passwords stayed", File.Exists(passwords), "");

        // Each recycled file gets an $I record in the bin that holds its original path in UTF-16.
        string bin = Path.Combine(Path.GetPathRoot(root)!, "$Recycle.Bin", WindowsIdentity.GetCurrent().User!.Value);
        int recorded = Directory.Exists(bin) ? Directory.EnumerateFiles(bin, "$I*").Count(path => System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(path)).Contains(marker, StringComparison.Ordinal)) : 0;
        Check("recycle bin holds them", recorded == old.Length, $"{recorded} of {old.Length} found in the bin");
        Directory.Delete(root, recursive: true);
        return passed ? 0 : 1;
    }
}
