using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class StartupSwitchTests
{
    [Fact]
    public void RecordsRoundTripAndAMissingRecordMeansOn()
    {
        Assert.True(StartupSwitchPolicy.IsEnabled(null));
        Assert.True(StartupSwitchPolicy.IsEnabled([]));
        var off = StartupSwitchPolicy.Record(false, new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal((12, (byte)3, false), (off.Length, off[0], StartupSwitchPolicy.IsEnabled(off)));
        Assert.Contains(off[4..], value => value != 0);
        var on = StartupSwitchPolicy.Record(true, DateTime.UtcNow);
        Assert.Equal([2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], on);
        Assert.True(StartupSwitchPolicy.IsEnabled(on));
    }

    [Theory]
    [InlineData((byte)2, true)]
    [InlineData((byte)6, true)]
    [InlineData((byte)3, false)]
    [InlineData((byte)7, false)]
    public void WindowsOwnRecordValuesAreUnderstood(byte first, bool enabled) =>
        Assert.Equal(enabled, StartupSwitchPolicy.IsEnabled([first, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --token=secret", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Program Files\\App\\app.exe /background secret", "C:\\Program Files\\App\\app.exe")]
    [InlineData("\"unfinished secret", "")]
    [InlineData("secret value", "")]
    [InlineData(null, "")]
    public void OnlyTheProgramPathIsKeptFromACommand(string? command, string expected) =>
        Assert.Equal(expected, StartupSwitchPolicy.ProgramPath(command));

    [Fact]
    public void AdministratorArgumentsRoundTripAwkwardNames()
    {
        const string name = "My \"odd\" app % ünï";
        Assert.Equal((StartupPlace.MachineRun32, name, false), StartupSwitchPolicy.ParseArguments(StartupSwitchPolicy.Arguments(StartupPlace.MachineRun32, name, false)));
    }

    [Fact]
    public void AdministratorCopyRefusesUserEntriesAndMalformedRequests()
    {
        string name = StartupSwitchPolicy.Arguments(StartupPlace.MachineRun, "app", true)[2];
        string[][] bad = [[], ["MachineRun", "on"], ["UserRun", "on", name], ["1", "on", name], ["Nowhere", "on", name], ["MachineRun", "maybe", name],
            ["MachineRun", "on", "%%%"], ["MachineRun", "on", ""], StartupSwitchPolicy.Arguments(StartupPlace.MachineRun, new string('x', 261), true), StartupSwitchPolicy.Arguments(StartupPlace.MachineRun, "a\0b", true)];
        Assert.All(bad, args => Assert.Null(StartupSwitchPolicy.ParseArguments(args)));
    }
}
