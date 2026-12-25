using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class WorkProgressTests
{
    private sealed class Steps : IProgress<WorkStep>
    {
        public List<WorkStep> Seen { get; } = [];
        public void Report(WorkStep value) => Seen.Add(value);
    }

    [Fact]
    public void AnUpdateScanIsOnlyDoneWhenBothSourcesAnswered()
    {
        var scan = new UpdateScanProgress();
        Assert.Equal(0, scan.Now.Fraction);
        var half = scan.Apps(new(0.5, "checking 36 of 72"));
        Assert.Equal(0.25, half.Fraction);
        Assert.Equal("Apps: checking 36 of 72. Drivers: waiting for Windows Update.", half.Text);
        Assert.Equal(0.75, scan.DriversFinished().Fraction);
        Assert.DoesNotContain("Drivers", scan.Now.Text, StringComparison.Ordinal);
        Assert.Equal(1, scan.AppsFinished().Fraction);
    }

    [Fact]
    public void ChecksCountUpAndNameWhatIsLeft()
    {
        var checks = new CheckListProgress("disks", "antivirus");
        Assert.Equal(new WorkStep(0, "Checking disks, antivirus."), checks.Now);
        Assert.Equal(new WorkStep(0.5, "Checking antivirus."), checks.Finished("disks"));
        Assert.Equal(new WorkStep(0.5, "Checking antivirus."), checks.Finished("disks"));
        Assert.Equal(1, checks.Finished("antivirus").Fraction);
    }

    [Fact]
    public void APercentageIsShownOnlyWhenKnown()
    {
        Assert.Equal("99%  ·  Checking.  ·  1:05", WorkLine.Format(99.9, "Checking.", TimeSpan.FromSeconds(65)));
        Assert.Equal("Working.  ·  0:00", WorkLine.Format(null, "", TimeSpan.Zero));
    }

    [Fact]
    public async Task ComparingCloudFilesCountsUpToAllOfThem()
    {
        string root = Directory.CreateTempSubdirectory("madclean-progress-").FullName;
        try
        {
            foreach (string name in new[] { "a", "b", "c" }) File.WriteAllBytes(Path.Combine(root, name), new byte[2 * CloudCleaner.SmallestCopy]);
            var steps = new Steps();
            await new CloudCleaner(null!, _ => false).ScanAsync([new("Test", root)], [], steps, CancellationToken.None);
            Assert.Null(steps.Seen[0].Fraction);
            var fractions = steps.Seen.Skip(1).Select(step => step.Fraction!.Value).ToArray();
            Assert.Equal(0, fractions[0]); Assert.Equal(1, fractions[^1]); Assert.Equal(fractions.Order(), fractions);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
