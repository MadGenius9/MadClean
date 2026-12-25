using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class HealthCheckTests
{
    private const long Gigabyte = 1L << 30;
    private static readonly UpdateSkipList NoSkips = new(Path.Combine(Path.GetTempPath(), "madclean-health-" + Guid.NewGuid().ToString("N") + ".json"));
    private static CheckResult<T> Ok<T>(params T[] items) => new(CheckState.Available, "", items);
    private static HealthState[] States(CheckResult<AppUpdate>? apps, CheckResult<SystemUpdate>? system) =>
        HealthPolicy.Updates(apps, system, NoSkips, DateTimeOffset.UnixEpoch).Select(finding => finding.State).ToArray();

    [Fact]
    public void ACheckThatDidNotAnswerIsNeverGood()
    {
        Assert.Equal(HealthState.NotChecked, HealthPolicy.Junk(null).State);
        Assert.Equal(HealthState.NotChecked, HealthPolicy.Junk(0, complete: false).State);
        Assert.Equal(HealthState.Good, HealthPolicy.Junk(0).State);
        Assert.Equal(HealthState.CanFix, HealthPolicy.Junk(Gigabyte, complete: false).State);
        Assert.Equal(HealthState.NotChecked, HealthPolicy.Space(null).State);
        Assert.Equal(HealthState.NotChecked, HealthPolicy.Space(Ok<DiskInfo>()).State);
        Assert.Equal(HealthState.NotChecked, HealthPolicy.Space(new(CheckState.Partial, "", [new("C:", 100 * Gigabyte, 50 * Gigabyte)])).State);
        Assert.Equal(HealthState.NotChecked, HealthPolicy.Startup(null, false).State);
        Assert.Equal(HealthState.NotChecked, HealthPolicy.Startup([], false).State);
        Assert.Equal(HealthState.NotChecked, HealthPolicy.Security(null).State);
        Assert.Equal([HealthState.NotChecked, HealthState.NotChecked], States(null, null));
        Assert.Equal([HealthState.NotChecked], States(Ok<AppUpdate>(), CheckResult<SystemUpdate>.Empty(CheckState.Failed, "")));
        Assert.Equal([HealthState.Good], States(Ok<AppUpdate>(), Ok<SystemUpdate>()));
    }

    [Fact]
    public void UpdatesCanBeFixedButFirmwareOnlyGetsAMention()
    {
        var app = new AppUpdate("App", "Maker.App", "1", "2", "winget", CheckState.Available);
        var firmware = new SystemUpdate("BIOS", "Firmware", Guid.NewGuid().ToString("D"), true, "Firmware");
        Assert.Equal([HealthState.CanFix], States(Ok(app), Ok<SystemUpdate>()));
        var findings = HealthPolicy.Updates(Ok<AppUpdate>(), Ok(firmware), NoSkips, DateTimeOffset.UnixEpoch);
        Assert.Equal([(HealthArea.Updates, HealthState.Good), (HealthArea.Firmware, HealthState.Look)], findings.Select(finding => (finding.Area, finding.State)));
    }

    [Theory]
    [InlineData(100, 50, HealthState.Good)]
    [InlineData(100, 9, HealthState.Look)]
    [InlineData(1000, 90, HealthState.Look)]
    [InlineData(50, 9, HealthState.Look)]
    public void LowDiskSpaceNeedsALook(long total, long free, HealthState expected) =>
        Assert.Equal(expected, HealthPolicy.Space(Ok(new DiskInfo("C:", total * Gigabyte, free * Gigabyte))).State);

    [Fact]
    public void OnlyProgramsThatAreOnCountTowardStartup()
    {
        StartupProgram Program(int number, bool on) => new(StartupPlace.UserRun, "App " + number, "", "", on);
        var many = Enumerable.Range(0, HealthPolicy.ManyStartupPrograms).ToArray();
        Assert.Equal(HealthState.Look, HealthPolicy.Startup(many.Select(number => Program(number, true)).ToArray(), true).State);
        Assert.Equal(HealthState.Good, HealthPolicy.Startup(many.Select(number => Program(number, number == 0)).ToArray(), true).State);
    }

    [Fact]
    public void ProtectionThatIsOffNeedsALook()
    {
        DefenderInfo Info(bool? on) => new(true, on, true, "Normal", "1", "", "Available", []);
        Assert.Equal(HealthState.Good, HealthPolicy.Security(Ok(Info(true))).State);
        Assert.Equal(HealthState.Look, HealthPolicy.Security(Ok(Info(false))).State);
        Assert.Equal(HealthState.NotChecked, HealthPolicy.Security(Ok(Info(null))).State);
    }

    [Fact]
    public void TheSummaryAdmitsWhatDidNotFinish()
    {
        Assert.Equal("Everything checked looks good.", HealthPolicy.Summary([new(HealthArea.Space, HealthState.Good, "")]));
        Assert.Contains("1 check did not finish.", HealthPolicy.Summary([new(HealthArea.Space, HealthState.NotChecked, "")]), StringComparison.Ordinal);
    }
}
