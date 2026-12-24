using System.Buffers.Binary;
using System.Text;

namespace MadClean.Core;

public enum StartupPlace { UserRun, MachineRun, MachineRun32, UserFolder, MachineFolder }

/// <summary>One program that Windows starts at sign-in, and whether its switch is on.</summary>
public sealed record StartupProgram(StartupPlace Place, string Name, string Program, string Publisher, bool Enabled)
{
    public bool AllUsers => StartupSwitchPolicy.NeedsAdministrator(Place);
    public string State => Enabled ? "On" : "Off";
    public string Who => AllUsers ? "Everyone on this PC" : "Only you";
    public string Label => Place is StartupPlace.UserFolder or StartupPlace.MachineFolder ? Path.GetFileNameWithoutExtension(Name) : Name;
}

/// <summary>
/// The on/off record Task Manager keeps beside each startup entry. MadClean changes only that record, never the entry
/// itself, so anything it turns off can be turned back on here or in Task Manager.
/// </summary>
public static class StartupSwitchPolicy
{
    public const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    public const int NameLimit = 260;

    public static bool NeedsAdministrator(StartupPlace place) => place is StartupPlace.MachineRun or StartupPlace.MachineRun32 or StartupPlace.MachineFolder;
    public static string ApprovedKey(StartupPlace place) => ApprovedRoot + place switch
    {
        StartupPlace.UserRun or StartupPlace.MachineRun => "Run",
        StartupPlace.MachineRun32 => "Run32",
        StartupPlace.UserFolder or StartupPlace.MachineFolder => "StartupFolder",
        _ => throw new ArgumentOutOfRangeException(nameof(place))
    };

    /// <summary>No record means on. Otherwise an odd first byte means off.</summary>
    public static bool IsEnabled(byte[]? record) => record is not { Length: > 0 } || (record[0] & 1) == 0;

    /// <summary>Twelve bytes: the state, then the time it was turned off.</summary>
    public static byte[] Record(bool enabled, DateTime utcNow)
    {
        var record = new byte[12];
        record[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(4), utcNow.ToFileTimeUtc());
        return record;
    }

    /// <summary>Only the program's path. The rest of a startup command can hold private values, so it is never kept.</summary>
    public static string ProgramPath(string? command)
    {
        string text = (command ?? "").Trim();
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : "";
        }
        int extension = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return extension > 0 ? text[..(extension + 4)] : "";
    }

    public static string[] Arguments(StartupPlace place, string name, bool enable) =>
        [place.ToString(), enable ? "on" : "off", Convert.ToBase64String(Encoding.Unicode.GetBytes(name))];

    /// <summary>Strict reading of what the administrator copy was asked to do. Null for anything unexpected.</summary>
    public static (StartupPlace Place, string Name, bool Enable)? ParseArguments(IReadOnlyList<string> args)
    {
        if (args.Count != 3 || args[1] is not ("on" or "off")) return null;
        var place = Enum.GetValues<StartupPlace>().Where(item => item.ToString() == args[0]).ToArray();
        if (place.Length != 1 || !NeedsAdministrator(place[0])) return null;
        try
        {
            string name = Encoding.Unicode.GetString(Convert.FromBase64String(args[2]));
            return name.Length is 0 or > NameLimit || name.Contains('\0') ? null : (place[0], name, args[1] == "on");
        }
        catch (FormatException) { return null; }
    }
}
