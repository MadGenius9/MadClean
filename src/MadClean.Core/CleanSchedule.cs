using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace MadClean.Core;

/// <summary>What the owner chose to have cleaned without being asked, and when. A null day means every day.</summary>
public sealed record CleanSchedule(IReadOnlyList<JunkKind> Kinds, DayOfWeek? Day, int Hour);
public sealed record CleanScheduleState(CleanSchedule? Schedule, string Program, bool Enabled, DateTime? NextRun, DateTime? LastRun, int LastResult);
public enum ScheduledCleanExit { Cleaned = 0, SomeLeft = 10, ExclusionsUnreadable = 11, Failed = 12 }

/// <summary>
/// The Windows task that cleans on a schedule. The task itself holds every choice, so what Windows will run and what
/// MadClean shows can never disagree.
/// </summary>
public static class CleanSchedulePolicy
{
    public const string Argument = "--scheduled-clean";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static string[] Arguments(IEnumerable<JunkKind> kinds) => [Argument, string.Join(',', kinds.Distinct().Order())];

    /// <summary>Exactly the list MadClean itself writes, or null. Anything else cleans nothing.</summary>
    public static IReadOnlyList<JunkKind>? ParseKinds(string text)
    {
        var kinds = Enum.GetValues<JunkKind>().Where(kind => text.Split(',').Contains(kind.ToString(), StringComparer.Ordinal)).ToArray();
        return kinds.Length > 0 && string.Join(',', kinds) == text ? kinds : null;
    }

    /// <summary>A task pointing into a temp folder would break as soon as that folder is cleaned.</summary>
    public static string? Refusal(CleanSchedule schedule, string program, IEnumerable<string> temporaryFolders)
    {
        if (schedule.Kinds.Count == 0) return "Tick at least one thing to clean.";
        if (!Path.IsPathFullyQualified(program) || program.Length > 260) return "MadClean could not find its own program file.";
        return temporaryFolders.Any(folder => folder.Length > 0 && program.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            ? "MadClean is running from a temporary folder. Unzip it somewhere permanent, such as Documents, open it from there, then save the schedule." : null;
    }

    public static string TaskXml(CleanSchedule schedule, string program, string userSid, DateTime today)
    {
        XElement E(string name, params object[] content) => new(Ns + name, content);
        var when = schedule.Day is { } day
            ? E("ScheduleByWeek", E("WeeksInterval", "1"), E("DaysOfWeek", E(day.ToString())))
            : E("ScheduleByDay", E("DaysInterval", "1"));
        return new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            E("RegistrationInfo", E("Description", "Cleans the things chosen in MadClean. Turn it off on MadClean's Cleanup page.")),
            E("Triggers", E("CalendarTrigger",
                E("StartBoundary", today.Date.AddHours(schedule.Hour).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)), E("Enabled", "true"), when)),
            // Only while the owner is signed in, with ordinary rights. It never asks for administrator permission.
            E("Principals", new XElement(Ns + "Principal", new XAttribute("id", "Owner"), E("UserId", userSid), E("LogonType", "InteractiveToken"), E("RunLevel", "LeastPrivilege"))),
            E("Settings", E("MultipleInstancesPolicy", "IgnoreNew"), E("DisallowStartIfOnBatteries", "true"), E("StartWhenAvailable", "true"),
                E("ExecutionTimeLimit", "PT1H"), E("Enabled", "true")),
            new XElement(Ns + "Actions", new XAttribute("Context", "Owner"), E("Exec", E("Command", program), E("Arguments", string.Join(' ', Arguments(schedule.Kinds)))))).ToString();
    }

    /// <summary>Reads back a task MadClean made. Null when it is not one, for example after someone edited it.</summary>
    public static (CleanSchedule Schedule, string Program)? ParseXml(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new() { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 65_536 });
            var root = XDocument.Load(reader).Root!;
            var trigger = root.Element(Ns + "Triggers")!.Elements().Single();
            var action = root.Element(Ns + "Actions")!.Elements().Single();
            string[] arguments = action.Element(Ns + "Arguments")!.Value.Split(' ');
            if (arguments is not [Argument, var list] || ParseKinds(list) is not { } kinds) return null;
            var start = DateTime.Parse(trigger.Element(Ns + "StartBoundary")!.Value, CultureInfo.InvariantCulture);
            DayOfWeek? day = trigger.Element(Ns + "ScheduleByWeek") is { } week
                ? Enum.Parse<DayOfWeek>(week.Element(Ns + "DaysOfWeek")!.Elements().Single().Name.LocalName)
                : trigger.Element(Ns + "ScheduleByDay") != null ? null : throw new FormatException();
            return (new(kinds, day, start.Hour), action.Element(Ns + "Command")!.Value);
        }
        catch (Exception error) when (error is XmlException or NullReferenceException or InvalidOperationException or FormatException or ArgumentException) { return null; }
    }

    public static string Describe(CleanScheduleState? state, string program)
    {
        if (state == null) return "Automatic cleaning is off.";
        if (state.Schedule == null) return "Windows has a MadClean cleaning task, but it was changed outside MadClean. Save the schedule again, or turn it off.";
        if (!state.Enabled) return "Automatic cleaning is set up, but the task was disabled in Windows. Save the schedule again to turn it on.";
        if (!state.Program.Equals(program, StringComparison.OrdinalIgnoreCase))
            return $"Automatic cleaning is set up for another copy of MadClean, at {state.Program}. Save the schedule again to use this copy.";
        string next = state.NextRun is { } at ? $"Automatic cleaning is on. Next: {at:f}." : "Automatic cleaning is on.";
        return state.LastRun is not { } last ? next : $"{next} Last: {last:f}. " + state.LastResult switch
        {
            (int)ScheduledCleanExit.Cleaned => "It finished.",
            (int)ScheduledCleanExit.SomeLeft => "It finished, but left some things because a browser was open or files were in use.",
            (int)ScheduledCleanExit.ExclusionsUnreadable => "It cleaned nothing, because your list of files to keep could not be read.",
            0x41301 => "It is running now.",
            _ => "It did not finish."
        };
    }
}
