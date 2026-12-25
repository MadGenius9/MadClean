using System.Security.Cryptography;
using System.Text.Json;

namespace MadClean.Core;

/// <summary>A synced folder. Compare is false where reading a file could download it without Windows saying so.</summary>
public sealed record CloudDrive(string Name, string Root, bool Compare = true);

/// <summary>A large file, or one of several identical ones when Copies has a number. Online-only files are shown but never read or removed.</summary>
public sealed record CloudFile(CloudDrive Drive, string Path, long Bytes, DateTime ModifiedUtc, bool OnlineOnly, int Copies = 0)
{
    public string Size => Display.Bytes(Bytes);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string Name => System.IO.Path.GetFileName(Path);
}
public sealed record CloudScan(IReadOnlyList<CloudFile> Files, IReadOnlyList<string> Notes, bool Complete);
public sealed record CloudCleanResult(int Removed, long Bytes, int Kept, bool Cancelled);

/// <summary>Finds large files and identical copies in cloud folders, and moves chosen ones to the Recycle Bin.</summary>
public sealed class CloudCleaner(IRecycler recycler, Func<string, bool> isOnlineOnly)
{
    public const long LargeFile = 100L * 1024 * 1024, SmallestCopy = 1024 * 1024;
    private const int LargeLimit = 200;

    /// <summary>Dropbox writes where its folders are in info.json.</summary>
    public static IReadOnlyList<string> DropboxFolders(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind != JsonValueKind.Object ? [] : document.RootElement.EnumerateObject()
                .Where(account => account.Value.ValueKind == JsonValueKind.Object && account.Value.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String)
                .Select(account => account.Value.GetProperty("path").GetString()!).ToArray();
        }
        catch (JsonException) { return []; }
    }

    public Task<CloudScan> ScanAsync(IReadOnlyList<CloudDrive> drives, IReadOnlyList<CleanupExclusion> exclusions, IProgress<WorkStep>? progress, CancellationToken token) => Task.Run(() =>
    {
        if (!CleanupExclusionRules.TryNormalize(exclusions, out var normalized)) return new CloudScan([], ["Your exclusions could not be read, so nothing was scanned."], false);
        var rules = new CleanupExclusionRules(normalized);
        var all = new List<CloudFile>();
        int unread = 0, seen = 0;
        foreach (var drive in drives)
        {
            var pending = new Stack<string>([drive.Root]);
            while (pending.TryPop(out string? folder))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (rules.ExcludesDirectory(folder)) continue;
                    foreach (var child in new DirectoryInfo(folder).EnumerateDirectories())
                        // The cloud apps keep their own working files in folders with these names.
                        if (child.Name[0] is not ('.' or '$') && !IsLink(child)) pending.Push(child.FullName);
                    foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
                    {
                        if (seen++ % 250 == 0) progress?.Report(new(null, $"Looking through {drive.Name}, {seen:N0} files so far."));
                        if (file.Length < SmallestCopy || IsLink(file) || rules.ExcludesFile(file.FullName)) continue;
                        all.Add(new(drive, file.FullName, file.Length, file.LastWriteTimeUtc, !drive.Compare || isOnlineOnly(file.FullName)));
                    }
                }
                catch (Exception error) when (IsFileError(error)) { unread++; }
            }
        }

        var copies = new List<CloudFile>();
        var candidates = all.Where(file => !file.OnlineOnly).GroupBy(file => file.Bytes).Where(group => group.Count() > 1).ToArray();
        int done = 0, total = candidates.Sum(group => group.Count());
        long doneBytes = 0, totalBytes = candidates.Sum(group => group.Key * group.Count());
        int number = 0;
        foreach (var group in candidates)
        {
            var hashed = new List<(string Hash, CloudFile File)>();
            foreach (var file in group)
            {
                token.ThrowIfCancellationRequested();
                done++;
                int shown = -1;
                void Read(long bytes)
                {
                    int percent = (int)(100 * (doneBytes + bytes) / totalBytes);
                    if (percent != shown) progress?.Report(new((shown = percent) / 100d, $"Comparing file {done:N0} of {total:N0}."));
                }
                Read(0);
                string? found = Hash(file, Read, token);
                doneBytes += file.Bytes;
                if (found is { } hash) hashed.Add((hash, file)); else unread++;
            }
            foreach (var same in hashed.GroupBy(item => item.Hash).Where(items => items.Count() > 1))
            {
                number++;
                copies.AddRange(same.Select(item => item.File with { Copies = number }));
            }
        }
        var known = copies.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var large = all.Where(file => file.Bytes >= LargeFile && !known.Contains(file.Path)).OrderByDescending(file => file.Bytes).ToArray();
        var notes = new List<string>();
        if (large.Length > LargeLimit) notes.Add($"Only the {LargeLimit} largest of {large.Length:N0} large files are listed.");
        if (all.Any(file => file.OnlineOnly)) notes.Add("Files that are only online were not compared, because reading them would download them.");
        if (unread > 0) notes.Add($"{unread:N0} files or folders could not be read.");
        return new CloudScan([.. copies.OrderByDescending(file => file.Bytes).ThenBy(file => file.Copies).ThenBy(file => file.Path.Length), .. large.Take(LargeLimit)], notes, unread == 0);
    }, token);

    /// <summary>The copies beyond the first of each set. The one with the shortest path is kept.</summary>
    public static IReadOnlyList<CloudFile> ExtraCopies(IEnumerable<CloudFile> files) => files.Where(file => file.Copies > 0).GroupBy(file => file.Copies)
        .SelectMany(group => group.OrderBy(file => file.Path.Length).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).Skip(1)).ToArray();

    /// <summary>Why these cannot be removed together, or null.</summary>
    public static string? Refusal(IReadOnlyList<CloudFile> chosen, IReadOnlyList<CloudFile> listed)
    {
        if (chosen.Count == 0) return "Tick the files to remove first.";
        if (chosen.Any(file => file.OnlineOnly)) return "Files that are only online cannot be removed here. Delete those on the cloud service's website.";
        return chosen.Where(file => file.Copies > 0).GroupBy(file => file.Copies).Any(group => group.Count() == listed.Count(file => file.Copies == group.Key))
            ? "Every copy of a file is ticked. Leave at least one of each." : null;
    }

    public Task<CloudCleanResult> CleanAsync(IReadOnlyList<CloudFile> chosen, IReadOnlyList<CloudFile> listed, CancellationToken token) => Task.Run(() =>
    {
        if (Refusal(chosen, listed) != null) return new CloudCleanResult(0, 0, chosen.Count, false);
        var picked = chosen.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // The list is a promise: a changed file is no longer the one that was approved, and a copy only goes while another one is still there.
        var ready = chosen.Where(file => IsUnchanged(file) &&
            (file.Copies == 0 || listed.Any(other => other.Copies == file.Copies && !picked.Contains(other.Path) && IsUnchanged(other)))).ToArray();
        var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in ready.Chunk(50))
        {
            if (token.IsCancellationRequested) break;
            gone.UnionWith(recycler.Recycle(batch.Select(file => file.Path).ToArray(), token));
        }
        var removed = ready.Where(file => gone.Contains(file.Path)).ToArray();
        return new CloudCleanResult(removed.Length, removed.Sum(file => file.Bytes), chosen.Count - removed.Length, token.IsCancellationRequested);
    });

    private bool IsUnchanged(CloudFile file)
    {
        try
        {
            var info = new FileInfo(file.Path);
            return info.Exists && info.Length == file.Bytes && info.LastWriteTimeUtc == file.ModifiedUtc && !IsLink(info) && !isOnlineOnly(file.Path);
        }
        catch (Exception error) when (IsFileError(error)) { return false; }
    }
    private string? Hash(CloudFile file, Action<long> progress, CancellationToken token)
    {
        try
        {
            if (!IsUnchanged(file)) return null;
            using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 20];
            long total = 0;
            for (int read; (read = stream.Read(buffer)) > 0;) { token.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, read); progress(Math.Min(total += read, file.Bytes)); }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (Exception error) when (IsFileError(error)) { return null; }
    }
    // OneDrive marks ordinary synced files as reparse points too, so only real links count.
    private static bool IsLink(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null;
    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
