using System.Text.Json;
using System.Text.RegularExpressions;

namespace MadClean.Core;

/// <summary>One request to the administrator copy: a single app update, or the chosen drivers.</summary>
public sealed record AdministratorUpdateRequest(string? AppId, string? Version, IReadOnlyList<string>? Drivers)
{
    // Checked again by the administrator copy. Nothing here may be readable as a WinGet option.
    private static readonly Regex Id = new(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,127}\z", RegexOptions.CultureInvariant);

    public static bool Accepts(string id, string version) => Id.IsMatch(id) && version.Length is > 0 and <= 128 &&
        !version.StartsWith('-') && !version.Any(character => char.IsControl(character) || character == '"');

    public string ToLine() => JsonSerializer.Serialize(this);

    public static AdministratorUpdateRequest? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<AdministratorUpdateRequest>(line) switch
            {
                { AppId: { } id, Version: { } version, Drivers: null } app when Accepts(id, version) => app,
                { AppId: null, Version: null, Drivers: { } drivers } request when NormalizeDrivers(drivers) is { } ids => request with { Drivers = ids },
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    public static string[]? NormalizeDrivers(IReadOnlyList<string> ids)
    {
        var parsed = new List<string>();
        foreach (string id in ids)
        {
            if (!Guid.TryParseExact(id, "D", out var value) || parsed.Contains(value.ToString("D"))) return null;
            parsed.Add(value.ToString("D"));
        }
        return parsed.Count is 0 or > UpdatePlan.DriverLimit ? null : [.. parsed];
    }
}

/// <summary>What WinGet's exit code means. Codes are from Microsoft's published WinGet return code list.</summary>
public static class WingetExitPolicy
{
    /// <summary>Null when WinGet gave up before running any installer, so the app may still be updated the ordinary way.</summary>
    public static AppUpgradeOutcome? Read(int? exitCode) => exitCode is not { } code ? null : unchecked((uint)code) switch
    {
        0 => new(true, false, ""),
        0x8A150109 or 0x8A15010B => new(true, true, ""),
        0x8A15010A => new(false, false, "Restart Windows first, then try this update again."),
        0x8A150101 or 0x8A150103 or 0x8A150111 => new(false, false, "The app is open. Close it and try again."),
        0x8A150102 => new(false, false, "Windows is busy installing something else. Try again when it is done."),
        0x8A150105 => new(false, false, "There is not enough free disk space."),
        0x8A15010C => new(false, false, "Cancelled at the installer."),
        0x8A15003A or 0x8A15010F => new(false, false, "A Windows policy blocks this update."),
        0x8A150008 or 0x8A150011 or 0x8A15002D or 0x8A15002E or 0x8A150086 or 0x8A150107 =>
            new(false, false, "The download failed or did not match its published fingerprint."),
        // Not allowed as administrator, the source did not open, or this app was not found that way.
        0x8A150056 or 0x8A15007D or 0x8A15000A or 0x8A15000B or 0x8A15000F or 0x8A150012 or 0x8A150015 or 0x8A150045 or 0x8A15004B or
            0x8A150010 or 0x8A150014 or 0x8A150016 or 0x8A150017 or 0x8A15002B or 0x8A15008E or 0xC0000135 => null,
        var other => new(false, false, $"The app's installer did not finish (code 0x{other:X8}). The app may have been open.")
    };
}
