using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class UpdateInstallationTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 4, 0, 0, TimeSpan.Zero);
    private const string DriverId = "11111111-2222-3333-4444-555555555555", OtherId = "aaaaaaaa-2222-3333-4444-555555555555";
    private readonly string folder = Directory.CreateTempSubdirectory("madclean-updates-").FullName;
    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static AppUpdate App(string id, string installed = "1.0", string offered = "2.0", CheckState state = CheckState.Available) =>
        new(id + " name", id, installed, offered, "winget", state);
    private static SystemUpdate Offer(string id, string kind = "Driver", string driverClass = "Display") => new(id + " title", kind, id, false, driverClass);
    private static CheckResult<T> Found<T>(params T[] items) => new(CheckState.Partial, "", items);
    private UpdateSkipList Skips() => new(Path.Combine(folder, "skips.json"));

    [Fact]
    public void PlanTakesOnlyConfirmedAppUpdatesAndPutsAppInstallerLast()
    {
        var plan = UpdatePlan.Create(Found(App("Microsoft.AppInstaller"), App("a"), App("b", state: CheckState.Unknown), App("c")), null, Skips(), Now);
        Assert.Equal(["a", "c", "Microsoft.AppInstaller"], plan.Apps.Select(app => app.Id));
        Assert.Empty(plan.LeftAlone);
    }

    [Fact]
    public void PlanNeverInstallsFirmwareUnclassifiedOrMalformedDriversOrPlainWindowsUpdates()
    {
        var plan = UpdatePlan.Create(null, Found(Offer(DriverId), Offer(OtherId, "Firmware", "Firmware"),
            Offer("bbbbbbbb-2222-3333-4444-555555555555", driverClass: "Unknown"), Offer("not-a-guid"), Offer("x", "Software")), Skips(), Now);
        Assert.Equal([DriverId], plan.Drivers.Select(driver => driver.Identity));
        Assert.Equal([UpdateKind.Firmware, UpdateKind.Driver, UpdateKind.Driver], plan.LeftAlone.Select(item => item.Kind));
        Assert.All(plan.LeftAlone, item => Assert.Equal(UpdateInstallState.NeedsYou, item.State));
    }

    [Fact]
    public void TheListOffersATickOnlyForWhatMadCleanCanInstall()
    {
        Skips().Add(new(UpdateKind.App, "skipped", "app"));
        var offers = UpdateOffer.List(UpdatePlan.Create(Found(App("a"), App("skipped")), Found(Offer(DriverId), Offer(OtherId, "Firmware", "Firmware")), Skips(), Now));
        Assert.Equal([("a", true), (DriverId, true), (OtherId, false)], offers.Select(offer => (offer.Id, offer.CanInstall)));
        string summary = UpdateOffer.Summary(offers, true, false);
        Assert.StartsWith("2 updates found.", summary, StringComparison.Ordinal);
        Assert.Contains("BIOS", summary, StringComparison.Ordinal); Assert.Contains("Drivers were not checked", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("No updates", UpdateOffer.Summary([], false, false), StringComparison.Ordinal);
        Assert.Equal("1 app, 1 driver, BIOS or firmware", UpdateOffer.Count(offers, true, true));
        Assert.Equal("0 apps, drivers not checked", UpdateOffer.Count([], true, false));
        Assert.Equal("Could not check", UpdateOffer.Count([], false, false));
    }

    [Fact]
    public void SkipListIsHonoredForAppsAndDriversAndSurvivesReload()
    {
        Assert.True(Skips().Add(new(UpdateKind.App, "A", "app")));
        Assert.True(Skips().Add(new(UpdateKind.Driver, DriverId.ToUpperInvariant(), "driver")));
        var plan = UpdatePlan.Create(Found(App("a"), App("b")), Found(Offer(DriverId)), Skips(), Now);
        Assert.Equal(["b"], plan.Apps.Select(app => app.Id));
        Assert.Empty(plan.Drivers);
        Assert.All(plan.LeftAlone, item => Assert.Equal(UpdateInstallState.Skipped, item.State));
        Assert.True(Skips().Remove(new(UpdateKind.App, "a", "")));
        Assert.Single(Skips().Items);
    }

    [Fact]
    public void FailedScansPlanNothing()
    {
        var plan = UpdatePlan.Create(new(CheckState.Failed, "", [App("a")]), new(CheckState.Cancelled, "", [Offer(DriverId)]), Skips(), Now);
        Assert.Empty(plan.Apps); Assert.Empty(plan.Drivers); Assert.Empty(plan.LeftAlone);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[{\"Kind\":0,\"Id\":\"\",\"Name\":\"x\"}]")]
    public void DamagedSkipListIsReportedAndNeverOverwritten(string content)
    {
        string path = Path.Combine(folder, "skips.json");
        File.WriteAllText(path, content);
        var skips = Skips();
        Assert.False(skips.Readable);
        Assert.False(skips.Add(new(UpdateKind.App, "a", "a")));
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public void AppCountsAsUpdatedOnlyWhenTheSecondScanShowsANewVersion()
    {
        var app = App("a");
        var ok = new AppUpgradeOutcome(true, false, "");
        Assert.Equal(UpdateInstallState.Installed, UpdatePlan.Confirm(app, ok, Found(App("a", "2.0", "2.0", CheckState.Unknown)), Now).State);
        Assert.Equal(UpdateInstallState.StillOffered, UpdatePlan.Confirm(app, ok, Found(App("a")), Now).State);
        Assert.Equal(UpdateInstallState.StillOffered, UpdatePlan.Confirm(app, ok, Found(App("b")), Now).State);
        Assert.Equal(UpdateInstallState.StillOffered, UpdatePlan.Confirm(app, ok, null, Now).State);
        Assert.Equal(UpdateInstallState.RestartNeeded, UpdatePlan.Confirm(app, ok with { RestartNeeded = true }, null, Now).State);
        Assert.Equal(UpdateInstallState.Failed, UpdatePlan.Confirm(app, new(false, false, "why"), Found(App("a", "2.0")), Now).State);
    }

    [Theory]
    [InlineData("Installed", false, UpdateInstallState.Installed)]
    [InlineData("Installed", true, UpdateInstallState.RestartNeeded)]
    [InlineData("InstallFailed", false, UpdateInstallState.Failed)]
    [InlineData("DownloadFailed", false, UpdateInstallState.Failed)]
    [InlineData("Firmware", false, UpdateInstallState.NeedsYou)]
    [InlineData("NeedsInput", false, UpdateInstallState.NeedsYou)]
    [InlineData("NotOffered", false, UpdateInstallState.NotRun)]
    [InlineData("Busy", false, UpdateInstallState.NotRun)]
    [InlineData("RestartFirst", false, UpdateInstallState.NotRun)]
    public void DriverReportMapsEachOutcome(string outcome, bool restart, UpdateInstallState expected)
    {
        string json = $$"""{"Stage":"Finished","Results":[{"Id":"{{DriverId}}","Outcome":"{{outcome}}","RestartNeeded":{{(restart ? "true" : "false")}},"Code":-2145124329}]}""";
        var result = Assert.Single(DriverInstallReport.Describe([Offer(DriverId)], DriverInstallReport.Parse(json, [DriverId]), "", Now));
        Assert.Equal(expected, result.State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"Stage":"Other","Results":[]}""")]
    [InlineData("""{"Stage":"Finished","Results":[{"Id":"aaaaaaaa-2222-3333-4444-555555555555","Outcome":"Installed","RestartNeeded":false,"Code":0}]}""")]
    [InlineData("""{"Stage":"Finished","Results":[{"Id":"11111111-2222-3333-4444-555555555555","Outcome":"Great","RestartNeeded":false,"Code":0}]}""")]
    public void UnclearDriverReportsAreNeverSuccess(string json)
    {
        Assert.Null(DriverInstallReport.Parse(json, [DriverId]));
        Assert.Equal(UpdateInstallState.NotRun, Assert.Single(DriverInstallReport.Describe([Offer(DriverId)], null, "why", Now)).State);
    }

    [Fact]
    public void MissingRestorePointAndMissingRowsAreNotReportedAsInstalled()
    {
        var stopped = DriverInstallReport.Parse("""{"Stage":"NoRestorePoint","Results":[]}""", [DriverId]);
        Assert.Contains("restore point", Assert.Single(DriverInstallReport.Describe([Offer(DriverId)], stopped, "", Now)).Detail);
        var empty = DriverInstallReport.Parse("""{"Stage":"Finished","Results":[]}""", [DriverId]);
        Assert.Equal(UpdateInstallState.NotRun, Assert.Single(DriverInstallReport.Describe([Offer(DriverId)], empty, "", Now)).State);
    }

    [Fact]
    public void HistoryReadsNewestFirstAndSurvivesADamagedLine()
    {
        string path = Path.Combine(folder, "history.jsonl");
        var history = new UpdateHistory(path);
        UpdateInstallResult Row(string id) => new(Now, UpdateKind.App, id, id, "1", "2", UpdateInstallState.Installed, "");
        Assert.True(history.Append([Row("a"), Row("b")]));
        File.AppendAllText(path, "{damaged\n");
        Assert.True(history.Append([Row("c")]));
        Assert.Equal(["c", "b", "a"], history.Recent(10).Select(row => row.Id));
        Assert.Equal(["c", "b"], history.Recent(2).Select(row => row.Id));
    }
}
