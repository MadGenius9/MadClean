using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class CleanScheduleTests
{
    private static readonly string Program = Path.Combine(Path.GetPathRoot(Environment.CurrentDirectory)!, "Apps & Tools", "MadClean", "MadClean.exe");
    private static string Xml(CleanSchedule schedule) => CleanSchedulePolicy.TaskXml(schedule, Program, "S-1-5-21-1", new DateTime(2026, 12, 24, 9, 30, 0));

    [Theory]
    [InlineData(null, 0)]
    [InlineData(DayOfWeek.Sunday, 12)]
    [InlineData(DayOfWeek.Saturday, 23)]
    public void TheTaskHoldsEveryChoice(DayOfWeek? day, int hour)
    {
        var parsed = CleanSchedulePolicy.ParseXml(Xml(new([JunkKind.BrowserCache, JunkKind.TempFiles], day, hour)));
        Assert.Equal((Program, day, hour), (parsed!.Value.Program, parsed.Value.Schedule.Day, parsed.Value.Schedule.Hour));
        Assert.Equal([JunkKind.TempFiles, JunkKind.BrowserCache], parsed.Value.Schedule.Kinds);
    }

    [Fact]
    public void TheTaskNeverAsksForAdministratorRights()
    {
        string xml = Xml(new([JunkKind.TempFiles], null, 1));
        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml, StringComparison.Ordinal);
        Assert.Contains("<LogonType>InteractiveToken</LogonType>", xml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("tempfiles")]
    [InlineData("TempFiles,Passwords")]
    [InlineData("TempFiles,TempFiles")]
    [InlineData("BrowserCache,TempFiles")]
    public void AnUnfamiliarListCleansNothing(string text) => Assert.Null(CleanSchedulePolicy.ParseKinds(text));

    [Fact]
    public void AnEditedTaskIsNotTakenForOurs()
    {
        string xml = Xml(new([JunkKind.TempFiles], null, 1));
        Assert.Null(CleanSchedulePolicy.ParseXml(xml.Replace("--scheduled-clean TempFiles", "--other", StringComparison.Ordinal)));
        Assert.Null(CleanSchedulePolicy.ParseXml("<Task/>"));
        Assert.Null(CleanSchedulePolicy.ParseXml("not xml"));
        Assert.Contains("changed outside", CleanSchedulePolicy.Describe(new(null, "", true, null, null, 0), Program), StringComparison.Ordinal);
    }

    [Fact]
    public void AProgramInATempFolderOrAnEmptyChoiceIsRefused()
    {
        var schedule = new CleanSchedule([JunkKind.TempFiles], null, 1);
        Assert.Null(CleanSchedulePolicy.Refusal(schedule, Program, ["", Path.GetTempPath()]));
        Assert.NotNull(CleanSchedulePolicy.Refusal(schedule, Program, [Path.GetDirectoryName(Path.GetDirectoryName(Program))!]));
        Assert.NotNull(CleanSchedulePolicy.Refusal(schedule with { Kinds = [] }, Program, []));
        Assert.NotNull(CleanSchedulePolicy.Refusal(schedule, "", []));
    }

    [Fact]
    public void AFailedOrMovedScheduleIsNotShownAsWorking()
    {
        var state = new CleanScheduleState(new([JunkKind.TempFiles], null, 1), Program, true, null, new DateTime(2026, 12, 24), (int)ScheduledCleanExit.Failed);
        Assert.Contains("did not finish", CleanSchedulePolicy.Describe(state, Program), StringComparison.Ordinal);
        Assert.Contains("another copy", CleanSchedulePolicy.Describe(state, Program + "2"), StringComparison.Ordinal);
        Assert.Contains("disabled", CleanSchedulePolicy.Describe(state with { Enabled = false }, Program), StringComparison.Ordinal);
        Assert.Contains("is off", CleanSchedulePolicy.Describe(null, Program), StringComparison.Ordinal);
    }
}
