using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class CloudCleaningTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("madclean-cloud-").FullName;
    private readonly HashSet<string> online = [];
    private readonly MovingRecycler recycler = new();
    public void Dispose() => Directory.Delete(root, recursive: true);

    private sealed class MovingRecycler : IRecycler
    {
        public List<string> Asked { get; } = [];
        public IReadOnlySet<string> Recycle(IReadOnlyList<string> paths, CancellationToken token)
        {
            Asked.AddRange(paths);
            foreach (string path in paths) File.Delete(path);
            return paths.ToHashSet();
        }
    }
    private CloudCleaner Cleaner() => new(recycler, online.Contains);
    private string Put(string name, byte fill, long size = CloudCleaner.SmallestCopy)
    {
        string path = Path.GetFullPath(Path.Combine(root, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[size]; bytes[^1] = fill; // Only the last byte differs.
        File.WriteAllBytes(path, bytes);
        return path;
    }
    private Task<CloudScan> Scan(bool compare = true) => Cleaner().ScanAsync([new("Test", root, compare)], [], null, CancellationToken.None);

    [Fact]
    public async Task OnlyIdenticalFilesAreCopiesAndOneOfEachIsKept()
    {
        string kept = Put("a.bin", 1), extra = Put("sub/a copy.bin", 1); Put("b.bin", 2); Put("small.bin", 1, 10); Put("small2.bin", 1, 10); Put(".hidden/a.bin", 1);
        var scan = await Scan();
        Assert.True(scan.Complete);
        Assert.Equal([kept, extra], scan.Files.Select(file => file.Path));
        var chosen = CloudCleaner.ExtraCopies(scan.Files);
        Assert.Equal([extra], chosen.Select(file => file.Path));
        Assert.NotNull(CloudCleaner.Refusal(scan.Files, scan.Files));
        Assert.Equal(0, (await Cleaner().CleanAsync(scan.Files, scan.Files, CancellationToken.None)).Removed);
        Assert.Equal(new CloudCleanResult(1, CloudCleaner.SmallestCopy, 0, false), await Cleaner().CleanAsync(chosen, scan.Files, CancellationToken.None));
        Assert.True(File.Exists(kept)); Assert.Equal([extra], recycler.Asked);
    }

    [Fact]
    public async Task ACopyStaysWhenTheOtherOneChangedOrWentAway()
    {
        string kept = Put("a.bin", 1), extra = Put("a copy.bin", 1);
        var scan = await Scan();
        File.Delete(kept);
        Assert.Equal(1, (await Cleaner().CleanAsync(CloudCleaner.ExtraCopies(scan.Files), scan.Files, CancellationToken.None)).Kept);
        Assert.True(File.Exists(extra)); Assert.Empty(recycler.Asked);
    }

    [Fact]
    public async Task OnlineOnlyFilesAreNeverComparedOrRemoved()
    {
        string far = Put("a.bin", 1); Put("b.bin", 1); online.Add(far);
        var scan = await Scan();
        Assert.Empty(scan.Files); Assert.Single(scan.Notes);
        Assert.Empty((await Scan(compare: false)).Files);
        var file = new CloudFile(new("Test", root), far, CloudCleaner.SmallestCopy, File.GetLastWriteTimeUtc(far), true);
        Assert.NotNull(CloudCleaner.Refusal([file], [file]));
    }

    [Fact]
    public void DropboxFoldersComeFromItsOwnFile()
    {
        Assert.Equal([@"C:\Users\me\Dropbox"], CloudCleaner.DropboxFolders("""{"personal":{"path":"C:\\Users\\me\\Dropbox","host":1},"other":5}"""));
        Assert.Empty(CloudCleaner.DropboxFolders("[]")); Assert.Empty(CloudCleaner.DropboxFolders("{broken"));
    }
}
