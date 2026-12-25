using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class AppRemovalTests
{
    private static readonly InstalledProgram App = new(@"ARP\Machine\X64\Example", "Example", "1.0", "Example Ltd", true, true);
    private static readonly AppRemovalOutcome Ok = new(true, false, ""), Failed = new(false, false, "It failed.");
    private static AppRemovalState State(AppRemovalOutcome outcome, InstalledProgramList after) =>
        AppRemovalPolicy.Confirm(App, outcome, after, DateTimeOffset.UnixEpoch).State;

    [Fact]
    public void OnlyACompleteListWithoutTheAppMeansRemoved()
    {
        Assert.Equal(AppRemovalState.Removed, State(Ok, new([], true, "")));
        Assert.Equal(AppRemovalState.StillInstalled, State(Ok, new([App with { Id = App.Id.ToUpperInvariant() }], true, "")));
        Assert.Equal(AppRemovalState.NotConfirmed, State(Ok, new([], false, "")));
        Assert.Equal(AppRemovalState.NotConfirmed, State(Ok, new(null, false, "unread")));
    }

    [Fact]
    public void AFailedUninstallerIsNeverCalledDoneWhileTheAppMayBeThere()
    {
        Assert.Equal(AppRemovalState.Failed, State(Failed, new([App], true, "")));
        Assert.Equal(AppRemovalState.Failed, State(Failed, new([], false, "")));
        Assert.Equal(AppRemovalState.Failed, State(Failed, new(null, false, "unread")));
        Assert.Equal(AppRemovalState.Removed, State(Failed, new([], true, "")));
        Assert.Equal(AppRemovalState.RestartNeeded, State(new(true, true, ""), new([App], true, "")));
    }

    [Theory]
    [InlineData(@"MSIX\Microsoft.DesktopAppInstaller_1.26.0.0_x64__8wekyb3d8bbwe", true)]
    [InlineData(@"MSIX\Microsoft.WindowsStore_22501.0.0.0_x64__8wekyb3d8bbwe", true)]
    [InlineData("Microsoft.AppInstaller", true)]
    [InlineData(@"MSIX\Microsoft.WindowsCalculator_11.0.0.0_x64__8wekyb3d8bbwe", false)]
    public void PartsWindowsOrMadCleanNeedAreRefused(string id, bool refused) =>
        Assert.Equal(refused, AppRemovalPolicy.Refusal(App with { Id = id }) != null);

    [Fact]
    public void AnAppWithoutAnUninstallerIsRefused() => Assert.NotNull(AppRemovalPolicy.Refusal(App with { CanRemove = false }));

    [Theory]
    [InlineData("Microsoft Visual C++ 2015-2022 Redistributable (x64)", true)]
    [InlineData("NVIDIA Graphics Driver 600.10", true)]
    [InlineData("Notepad++ (64-bit x64)", false)]
    public void SharedPartsGetAnExtraWarning(string name, bool warned) =>
        Assert.Equal(warned, AppRemovalPolicy.Question(App with { Name = name }).Contains("Other programs", StringComparison.Ordinal));

    [Fact]
    public void AHelperIsHiddenOnlyWhileItsAppIsListed()
    {
        var parent = App with { Name = "Example (64-bit)" };
        var helper = App with { Id = @"MSIX\Example_1.0.0.0_neutral__abc", IsHelper = true };
        Assert.Equal([parent], AppRemovalPolicy.WithoutHelpers([helper, parent]));
        Assert.Equal([helper], AppRemovalPolicy.WithoutHelpers([helper]));
        Assert.Equal(2, AppRemovalPolicy.WithoutHelpers([App, parent]).Count);
    }

    [Fact]
    public void SearchMatchesNameOrMaker()
    {
        InstalledProgram[] all = [App, App with { Name = "Other", Publisher = "Someone" }];
        Assert.Equal([App], AppRemovalPolicy.Search(all, " EXAMPLE "));
        Assert.Equal("Other", Assert.Single(AppRemovalPolicy.Search(all, "someone")).Name);
        Assert.Equal(2, AppRemovalPolicy.Search(all, "").Count);
    }
}
