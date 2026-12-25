using System.Text.Json;

namespace MadClean.Core;

public enum JunkKind { TempFiles, BrowserCache, BrowserHistory, BrowserCookies }

/// <summary>One file that will be removed. Root is the folder MadClean chose; nothing outside it is touched.</summary>
public sealed record JunkFile(JunkKind Kind, string Group, string Root, string Path, long Bytes, DateTime ModifiedUtc)
{
    public string Size => Display.Bytes(Bytes);
}
public sealed record JunkScan(IReadOnlyList<JunkFile> Files, IReadOnlyList<string> Notes, bool Complete);
public sealed record JunkCleanResult(DateTimeOffset FinishedUtc, JunkKind Kind, string Group, int Removed, long Bytes, int Kept, string Detail);

/// <summary>Moves files to the Recycle Bin and returns the ones that really left.</summary>
public interface IRecycler { IReadOnlySet<string> Recycle(IReadOnlyList<string> paths, CancellationToken token); }

/// <summary>One browser profile, and the exact files in it that MadClean may remove.</summary>
public sealed record BrowserProfile(string Browser, string Process, string Name, string DataPath, string CachePath, bool Chromium)
{
    private static readonly string[] ChromiumCaches = ["Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache"];
    private static readonly string[] ChromiumHistory = ["History", "Visited Links", "Top Sites", "Shortcuts", "Network Action Predictor"];

    public string Label => Name.Length == 0 ? Browser : $"{Browser} ({Name})";
    public IEnumerable<string> CacheFolders => Chromium ? ChromiumCaches.Select(name => Path.Combine(CachePath, name)) : [Path.Combine(CachePath, "cache2")];
    // Firefox keeps history and bookmarks in the same file, so its history cannot be removed by deleting a file.
    public IEnumerable<string> HistoryFiles => Chromium ? ChromiumHistory.SelectMany(name => WithJournal(Path.Combine(DataPath, name))) : [];
    public IEnumerable<string> CookieFiles => Chromium
        ? WithJournal(Path.Combine(DataPath, "Network", "Cookies")).Concat(WithJournal(Path.Combine(DataPath, "Cookies")))
        : new[] { "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm" }.Select(name => Path.Combine(DataPath, name));
    private static string[] WithJournal(string path) => [path, path + "-journal"];

    public static IReadOnlyList<BrowserProfile> Find(string local, string roaming)
    {
        var found = new List<BrowserProfile>();
        void Chromium(string browser, string process, params string[] parts)
        {
            string root = Path.Combine([local, .. parts, "User Data"]);
            foreach (string profile in Folders(root).Where(folder => File.Exists(Path.Combine(folder, "Preferences"))))
                found.Add(new(browser, process, Path.GetFileName(profile) is "Default" ? "" : Path.GetFileName(profile), profile, profile, true));
        }
        Chromium("Chrome", "chrome", "Google", "Chrome");
        Chromium("Edge", "msedge", "Microsoft", "Edge");
        Chromium("Brave", "brave", "BraveSoftware", "Brave-Browser");
        Chromium("Vivaldi", "vivaldi", "Vivaldi");
        foreach (var (browser, folder) in new[] { ("Opera", "Opera Stable"), ("Opera GX", "Opera GX Stable") })
            foreach (string profile in new[] { folder, Path.Combine(folder, "Default") })
                if (File.Exists(Path.Combine(roaming, "Opera Software", profile, "Preferences")))
                    found.Add(new(browser, "opera", "", Path.Combine(roaming, "Opera Software", profile), Path.Combine(local, "Opera Software", profile), true));
        foreach (string profile in Folders(Path.Combine(roaming, "Mozilla", "Firefox", "Profiles")))
            found.Add(new("Firefox", "firefox", Path.GetFileName(profile), profile, Path.Combine(local, "Mozilla", "Firefox", "Profiles", Path.GetFileName(profile)), false));
        return found;
    }
    private static string[] Folders(string root)
    {
        try { return Directory.Exists(root) && !JunkCleaner.IsLink(root) ? Directory.GetDirectories(root).Where(folder => !JunkCleaner.IsLink(folder)).ToArray() : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}

/// <summary>
/// Finds and removes temp files and browser leftovers. Browser files come from a fixed list of names, so passwords,
/// bookmarks and settings are never candidates, and a second name check stops them even if that list is edited wrongly.
/// </summary>
public sealed class JunkCleaner(IRecycler recycler, Func<string, bool> isRunning)
{
    private static readonly string[] NeverRemove = ["Login Data", "Web Data", "Bookmarks", "Preferences", "Secure Preferences", "Local State", "logins", "key3.db", "key4.db", "cert9.db", "places.sqlite", "signons"];
    private const int BatchSize = 200;

    public async Task<JunkScan> ScanAsync(IReadOnlyList<CleanupLocation> temporary, IReadOnlyList<BrowserProfile> browsers,
        IReadOnlyList<CleanupExclusion> exclusions, CancellationToken token, IProgress<WorkStep>? progress = null)
    {
        progress?.Report(new(0, "Looking through temp files."));
        if (!CleanupExclusionRules.TryNormalize(exclusions, out var normalized))
            return new([], ["Your exclusions could not be read, so nothing was scanned."], false);
        var rules = new CleanupExclusionRules(normalized);
        var report = await new CleanupScanner().ScanAsync(temporary, token, exclusions).ConfigureAwait(false);
        var roots = temporary.DistinctBy(item => item.Category).ToDictionary(item => item.Category, item => item.Path);
        var files = report.Candidates.Select(item => new JunkFile(JunkKind.TempFiles, item.Category, roots[item.Category], item.Path, item.Bytes, item.ModifiedUtc)).ToList();
        var notes = new List<string>();
        if (report.Issues.Count > 0) notes.Add($"{report.Issues.Count} temp files or folders are in use or need administrator access, so they were left out.");
        bool complete = !report.Truncated && report.Issues.Count == 0;
        await Task.Run(() =>
        {
            int looked = 1; // The temp folders come first and count as one place.
            foreach (var profile in browsers)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report(new(looked++ / (browsers.Count + 1d), $"Looking through {profile.Label}."));
                foreach (string folder in profile.CacheFolders) complete &= AddFolder(JunkKind.BrowserCache, profile, folder);
                foreach (string path in profile.HistoryFiles) complete &= AddFile(JunkKind.BrowserHistory, profile, profile.DataPath, path);
                foreach (string path in profile.CookieFiles) complete &= AddFile(JunkKind.BrowserCookies, profile, profile.DataPath, path);
            }
        }, token).ConfigureAwait(false);
        if (browsers.Any(profile => !profile.Chromium)) notes.Add("Firefox history is not cleaned, because Firefox stores it together with your bookmarks.");
        return new(files, notes, complete);

        bool AddFile(JunkKind kind, BrowserProfile profile, string root, string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || rules.ExcludesFile(path) || rules.ExcludesDirectory(Path.GetDirectoryName(path)!) || !IsSafe(kind, root, path)) return true;
                files.Add(new(kind, profile.Label, root, path, info.Length, info.LastWriteTimeUtc));
                return true;
            }
            catch (Exception error) when (IsFileError(error)) { return false; }
        }
        bool AddFolder(JunkKind kind, BrowserProfile profile, string root)
        {
            bool whole = true;
            var pending = new Stack<string>([root]);
            while (pending.TryPop(out string? folder))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!Directory.Exists(folder) || IsLink(folder) || rules.ExcludesDirectory(folder)) continue;
                    foreach (string child in Directory.EnumerateDirectories(folder)) pending.Push(child);
                    foreach (string path in Directory.EnumerateFiles(folder)) whole &= AddFile(kind, profile, root, path);
                }
                catch (Exception error) when (IsFileError(error)) { whole = false; }
            }
            return whole;
        }
    }

    /// <summary>Temp files go to the Recycle Bin. Browser data is deleted for good, since a copy in the bin would defeat the point.</summary>
    public Task<IReadOnlyList<JunkCleanResult>> CleanAsync(IReadOnlyList<JunkFile> files, IReadOnlyList<BrowserProfile> browsers,
        IProgress<string>? progress, CancellationToken token) => Task.Run<IReadOnlyList<JunkCleanResult>>(() =>
    {
        var results = new List<JunkCleanResult>();
        var processes = browsers.DistinctBy(profile => profile.Label).ToDictionary(profile => profile.Label, profile => profile);
        foreach (var group in files.GroupBy(file => (file.Kind, file.Group)))
        {
            var (kind, name) = group.Key;
            var all = group.ToArray();
            void Add(IReadOnlyCollection<JunkFile> removed, string detail) =>
                results.Add(new(DateTimeOffset.UtcNow, kind, name, removed.Count, removed.Sum(file => file.Bytes), all.Length - removed.Count, detail));
            if (token.IsCancellationRequested) { Add([], "You cancelled first."); continue; }
            progress?.Report($"Cleaning {name}…");
            if (kind == JunkKind.TempFiles)
            {
                // The preview is a promise: a file that changed since then is no longer the one that was approved.
                var unchanged = all.Where(file => IsSafe(kind, file.Root, file.Path) && IsUnchanged(file)).ToArray();
                var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var batch in unchanged.Chunk(BatchSize))
                {
                    if (token.IsCancellationRequested) break;
                    gone.UnionWith(recycler.Recycle(batch.Select(file => file.Path).ToArray(), token));
                }
                var removed = unchanged.Where(file => gone.Contains(file.Path)).ToArray();
                Add(removed, removed.Length == all.Length ? "Moved to the Recycle Bin."
                    : token.IsCancellationRequested ? "Cancelled partway. What moved is in the Recycle Bin."
                    : "Moved to the Recycle Bin. The rest were in use, changed, or need administrator access.");
                continue;
            }
            if (!processes.TryGetValue(name, out var profile)) { Add([], "The browser profile could not be found again."); continue; }
            if (isRunning(profile.Process)) { Add([], $"{profile.Browser} is still running. Close it, including its icon near the clock, then clean again."); continue; }
            var deleted = new List<JunkFile>();
            foreach (var file in all)
            {
                if (token.IsCancellationRequested) break;
                try
                {
                    if (!IsSafe(kind, file.Root, file.Path) || !File.Exists(file.Path)) continue;
                    File.Delete(file.Path);
                    deleted.Add(file);
                }
                catch (Exception error) when (IsFileError(error)) { }
            }
            Add(deleted, deleted.Count == all.Length ? "Deleted." : token.IsCancellationRequested ? "Cancelled partway." : "Deleted. Some files were in use or already gone.");
        }
        return results;
    });

    /// <summary>True only for a normal file inside its root, reached without links, that is not on the never-remove list.</summary>
    internal static bool IsSafe(JunkKind kind, string root, string path)
    {
        string name = Path.GetFileName(path);
        if (kind != JunkKind.BrowserCache && NeverRemove.Any(item => name.StartsWith(item, StringComparison.OrdinalIgnoreCase))) return false;
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), full = Path.GetFullPath(path);
        if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            for (string? part = full; part != null && part.Length >= fullRoot.Length; part = Path.GetDirectoryName(part))
                if (IsLink(part)) return false;
            return (File.GetAttributes(full) & FileAttributes.Directory) == 0;
        }
        catch (Exception error) when (IsFileError(error)) { return false; }
    }
    internal static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static bool IsUnchanged(JunkFile file)
    {
        try { var info = new FileInfo(file.Path); return info.Exists && info.Length == file.Bytes && info.LastWriteTimeUtc == file.ModifiedUtc; }
        catch (Exception error) when (IsFileError(error)) { return false; }
    }
    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}

/// <summary>Append-only record of what was cleaned: totals only, never file names.</summary>
public sealed class CleanHistory(string path)
{
    public bool Append(IEnumerable<JunkCleanResult> results)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllLines(path, results.Select(result => JsonSerializer.Serialize(result)));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
