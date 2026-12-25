using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class AppSleepTests
{
    private static readonly string[] Roots = [@"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users\me\AppData\Local", @"C:\Users\me\AppData\Local\Programs"];
    private static SleepPart Part(string id, bool on, SleepPartKind kind = SleepPartKind.Service) => new(kind, id, id, @"C:\Program Files\App\a.exe", on);

    [Theory]
    [InlineData(@"C:\Program Files\Vendor\App\a.exe", "Vendor", "Vendor")]
    [InlineData(@"c:\program files (x86)\Common Files\Vendor\a.exe", "", "Vendor")]
    [InlineData(@"C:\Users\me\AppData\Local\Programs\Tool\a.exe", "", "Tool")]
    [InlineData(@"C:\Program Files\Vendor\a.exe", "Microsoft Corporation", null)]
    [InlineData(@"C:\Program Files\Windows Defender\a.exe", "", null)]
    [InlineData(@"C:\Program Files\a.exe", "", null)]
    [InlineData(@"C:\Program Files\Vendor\..\..\Windows\a.exe", "", null)]
    [InlineData(@"C:\Windows\System32\svchost.exe", "", null)]
    [InlineData("", "", null)]
    public void OnlyProgramsInAppFoldersBelongToAnApp(string program, string publisher, string? expected) =>
        Assert.Equal(expected, AppSleepPolicy.AppName(program, publisher, Roots));

    [Fact]
    public void SecurityProgramsAreRecognized()
    {
        Assert.True(AppSleepPolicy.IsSecurity("Vendor", [], true));
        Assert.True(AppSleepPolicy.IsSecurity("Tools", ["ESET, spol. s r.o."], false));
        Assert.True(AppSleepPolicy.IsSecurity("AVG", [], false));
        Assert.False(AppSleepPolicy.IsSecurity("Reset Tool", ["Vendor"], false));
    }

    [Fact]
    public void StateComesFromWhatWindowsReports()
    {
        SleepPart one = Part("one", true), two = Part("two", true);
        Assert.Equal("Awake", new SleepApp("App", [one], []).State);
        Assert.Equal("Asleep", new SleepApp("App", [one with { On = false }], [one]).State);
        Assert.Equal("Partly asleep", new SleepApp("App", [one with { On = false }, two], [one]).State);
        Assert.Equal("Awake again", new SleepApp("App", [one], [one]).State);
        var found = new Dictionary<string, IReadOnlyList<SleepPart>> { ["Off"] = [Part("x", false)], ["On"] = [one] };
        Assert.Equal(["Gone", "On"], AppSleepPolicy.Combine(found, new Dictionary<string, SleepPart[]> { ["Gone"] = [two] }).Select(app => app.Name));
    }

    [Fact]
    public void RequestsRoundTripAndAnythingElseIsRefused()
    {
        var parts = new[] { Part("one", true) with { Delayed = true }, Part(@"\Vendor\Täsk", true, SleepPartKind.Task) };
        var request = AppSleepPolicy.ParseRequest(AppSleepPolicy.Request(true, parts));
        Assert.True(request!.Wake); Assert.Equal(parts, request.Parts);
        Assert.Null(AppSleepPolicy.ParseRequest("not base64!"));
        Assert.Null(AppSleepPolicy.ParseRequest(Convert.ToBase64String("{}"u8)));
        Assert.Null(AppSleepPolicy.ParseRequest(AppSleepPolicy.Request(false, [])));
        Assert.Null(AppSleepPolicy.ParseRequest(AppSleepPolicy.Request(false, [Part("", true)])));
    }

    [Fact]
    public void TheRecordIsKeptPerAppAndNeverOverwrittenWhenUnreadable()
    {
        string path = Path.Combine(Path.GetTempPath(), "madclean-sleep-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var record = new SleepRecord(path);
            Assert.Empty(record.Load()!);
            Assert.True(record.Save("One", [Part("a", true)])); Assert.True(record.Save("Two", [Part("b", true)]));
            Assert.True(record.Save("ONE", []));
            Assert.Equal(["Two"], record.Load()!.Keys);
            File.WriteAllText(path, "{broken");
            Assert.Null(record.Load()); Assert.False(record.Save("Three", [Part("c", true)]));
            Assert.Equal("{broken", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }
}
