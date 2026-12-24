using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class JunkCleaningTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("madclean-junk-").FullName;
    private string Local => Path.Combine(root, "local");
    private string Roaming => Path.Combine(root, "roaming");
    private string TempRoot => Path.Combine(root, "tmp");
    public void Dispose() => Directory.Delete(root, recursive: true);

    private sealed class DeletingRecycler : IRecycler
    {
        public List<string> Asked { get; } = [];
        public string? Refuse { get; init; }
        public IReadOnlySet<string> Recycle(IReadOnlyList<string> paths, CancellationToken token)
        {
            Asked.AddRange(paths);
            var gone = paths.Where(path => path != Refuse).ToHashSet();
            foreach (string path in gone) File.Delete(path);
            return gone;
        }
    }

    private static string Write(string path, int bytes = 10, int daysOld = 30)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysOld));
        return path;
    }
    private string Chrome(params string[] parts) => Path.Combine([Local, "Google", "Chrome", "User Data", "Default", .. parts]);
    private void MakeChrome()
    {
        foreach (string name in new[] { "Preferences", "Login Data", "Login Data-journal", "Web Data", "Bookmarks", "History", "History-journal", "Top Sites" }) Write(Chrome(name));
        Write(Chrome("Network", "Cookies"));
        Write(Chrome("Cache", "Cache_Data", "data_0"));
        Write(Chrome("Code Cache", "js", "index"));
        Write(Chrome("Local Storage", "leveldb", "000003.log"));
    }
    private async Task<(JunkScan Scan, IReadOnlyList<BrowserProfile> Browsers)> Scan(JunkCleaner cleaner, params CleanupExclusion[] exclusions)
    {
        Directory.CreateDirectory(TempRoot);
        var browsers = BrowserProfile.Find(Local, Roaming);
        return (await cleaner.ScanAsync([new("User temporary files", TempRoot)], browsers, exclusions, CancellationToken.None), browsers);
    }

    [Fact]
    public async Task CleaningEverythingInAChromiumBrowserKeepsPasswordsBookmarksAndSettings()
    {
        MakeChrome();
        var cleaner = new JunkCleaner(new DeletingRecycler(), _ => false);
        var (scan, browsers) = await Scan(cleaner);
        var results = await cleaner.CleanAsync(scan.Files, browsers, null, CancellationToken.None);

        foreach (string kept in new[] { "Preferences", "Login Data", "Login Data-journal", "Web Data", "Bookmarks" }) Assert.True(File.Exists(Chrome(kept)), kept);
        Assert.True(File.Exists(Chrome("Local Storage", "leveldb", "000003.log")));
        foreach (string gone in new[] { Chrome("History"), Chrome("History-journal"), Chrome("Top Sites"), Chrome("Network", "Cookies"), Chrome("Cache", "Cache_Data", "data_0"), Chrome("Code Cache", "js", "index") })
            Assert.False(File.Exists(gone), gone);
        Assert.Equal(6, results.Sum(result => result.Removed));
        Assert.All(results, result => Assert.Equal(0, result.Kept));
    }

    [Fact]
    public async Task FirefoxCleansCacheAndCookiesButNeverTheFileHoldingBookmarks()
    {
        string profile = Path.Combine(Roaming, "Mozilla", "Firefox", "Profiles", "x.default");
        foreach (string name in new[] { "places.sqlite", "logins.json", "key4.db", "cookies.sqlite", "cookies.sqlite-wal" }) Write(Path.Combine(profile, name));
        string cache = Write(Path.Combine(Local, "Mozilla", "Firefox", "Profiles", "x.default", "cache2", "entries", "AB"));
        var cleaner = new JunkCleaner(new DeletingRecycler(), _ => false);
        var (scan, browsers) = await Scan(cleaner);
        await cleaner.CleanAsync(scan.Files, browsers, null, CancellationToken.None);
        Assert.Contains(scan.Notes, note => note.Contains("Firefox history"));
        Assert.False(File.Exists(cache));
        Assert.Equal(["key4.db", "logins.json", "places.sqlite"], Directory.GetFiles(profile).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task ARunningBrowserIsLeftAlone()
    {
        MakeChrome();
        var cleaner = new JunkCleaner(new DeletingRecycler(), name => name == "chrome");
        var (scan, browsers) = await Scan(cleaner);
        var results = await cleaner.CleanAsync(scan.Files, browsers, null, CancellationToken.None);
        Assert.All(results, result => { Assert.Equal(0, result.Removed); Assert.Contains("still running", result.Detail); });
        Assert.All(scan.Files, file => Assert.True(File.Exists(file.Path)));
    }

    [Fact]
    public async Task TempFilesGoToTheRecyclerOnlyWhenOldAndUnchangedAndLeftoversAreCounted()
    {
        string old = Write(Path.Combine(TempRoot, "old.tmp")), changed = Write(Path.Combine(TempRoot, "changed.tmp")),
            refused = Write(Path.Combine(TempRoot, "sub", "refused.tmp")), recent = Write(Path.Combine(TempRoot, "recent.tmp"), daysOld: 1);
        var recycler = new DeletingRecycler { Refuse = refused };
        var cleaner = new JunkCleaner(recycler, _ => false);
        var (scan, browsers) = await Scan(cleaner);
        Assert.DoesNotContain(scan.Files, file => file.Path == recent);
        Write(changed, bytes: 99);
        var result = Assert.Single(await cleaner.CleanAsync(scan.Files, browsers, null, CancellationToken.None));
        Assert.Equal([old, refused], recycler.Asked.Order());
        Assert.Equal((1, 2, 10L), (result.Removed, result.Kept, result.Bytes));
        Assert.True(File.Exists(changed));
    }

    [Fact]
    public async Task ExclusionsCoverBrowserFilesAndLinksAreNeverFollowed()
    {
        MakeChrome();
        string outside = Write(Path.Combine(root, "precious", "photo.jpg"));
        Directory.CreateSymbolicLink(Chrome("Cache", "link"), Path.GetDirectoryName(outside)!);
        var cleaner = new JunkCleaner(new DeletingRecycler(), _ => false);
        var (scan, browsers) = await Scan(cleaner, new CleanupExclusion(Chrome("History"), false), new CleanupExclusion(Chrome("Code Cache"), true));
        await cleaner.CleanAsync(scan.Files, browsers, null, CancellationToken.None);
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(Chrome("History")));
        Assert.True(File.Exists(Chrome("Code Cache", "js", "index")));
        Assert.False(File.Exists(Chrome("Cache", "Cache_Data", "data_0")));
    }

    [Fact]
    public async Task HandMadeEntriesOutsideTheRootOrOnTheNeverListAreRefused()
    {
        MakeChrome();
        string outside = Write(Path.Combine(root, "precious", "photo.jpg"));
        var cleaner = new JunkCleaner(new DeletingRecycler(), _ => false);
        var (_, browsers) = await Scan(cleaner);
        JunkFile Entry(string path) => new(JunkKind.BrowserHistory, "Chrome", Chrome(), path, 10, DateTime.UtcNow);
        var result = Assert.Single(await cleaner.CleanAsync([Entry(outside), Entry(Chrome("Login Data")), Entry(Chrome("..", "Default", "Bookmarks"))], browsers, null, CancellationToken.None));
        Assert.Equal((0, 3), (result.Removed, result.Kept));
        Assert.True(File.Exists(outside)); Assert.True(File.Exists(Chrome("Login Data"))); Assert.True(File.Exists(Chrome("Bookmarks")));
    }

    [Fact]
    public async Task CancellingFirstRemovesNothing()
    {
        MakeChrome(); Write(Path.Combine(TempRoot, "old.tmp"));
        var recycler = new DeletingRecycler();
        var cleaner = new JunkCleaner(recycler, _ => false);
        var (scan, browsers) = await Scan(cleaner);
        using var stop = new CancellationTokenSource(); stop.Cancel();
        // CleanAsync still reports every group so nothing is silently dropped.
        var results = await cleaner.CleanAsync(scan.Files, browsers, null, stop.Token);
        Assert.Equal(0, results.Sum(result => result.Removed));
        Assert.Equal(scan.Files.Count, results.Sum(result => result.Kept));
        Assert.Empty(recycler.Asked);
    }
}
