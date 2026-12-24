using System.Text.Json;
using System.Text.RegularExpressions;

namespace MadClean.Core;

/// <summary>
/// One app in the list Windows itself keeps, as WinGet reports it. A helper is a small package that only points into
/// another app's folder, such as the one that adds Notepad++ to the right-click menu.
/// </summary>
public sealed record InstalledProgram(string Id, string Name, string Version, string Publisher, bool AllUsers, bool CanRemove, bool IsHelper = false)
{
    public string Who => AllUsers ? "Everyone on this PC" : "Only you";
}
/// <summary>Programs is null when the list could not be read, which is never the same as "nothing installed".</summary>
public sealed record InstalledProgramList(IReadOnlyList<InstalledProgram>? Programs, bool Complete, string Problem);
public enum AppRemovalState { Removed, RestartNeeded, StillInstalled, NotConfirmed, Failed }
/// <summary>What the app's own uninstaller reported, before the installed list is read again.</summary>
public sealed record AppRemovalOutcome(bool Succeeded, bool RestartNeeded, string Detail);
public sealed record AppRemovalResult(DateTimeOffset FinishedUtc, string Name, string Id, string Version, AppRemovalState State, string Detail);

public static partial class AppRemovalPolicy
{
    /// <summary>Why MadClean will not remove this app, or null when it may.</summary>
    public static string? Refusal(InstalledProgram program) =>
        ProtectedParts().IsMatch(program.Id) ? "Windows or MadClean needs this to install, update or protect apps, so MadClean leaves it alone."
        : !program.CanRemove ? "This app did not tell Windows how to uninstall it. Look for an uninstaller in its own folder or on its maker's site."
        : null;

    /// <summary>Leaves out a helper while the app it belongs to is listed. That app's own uninstaller looks after it.</summary>
    public static IReadOnlyList<InstalledProgram> WithoutHelpers(IReadOnlyList<InstalledProgram> programs) =>
        programs.Where(program => !program.IsHelper || !programs.Any(other => !other.IsHelper && other.Name.StartsWith(program.Name, StringComparison.OrdinalIgnoreCase))).ToArray();

    /// <summary>The question shown before anything runs.</summary>
    public static string Question(InstalledProgram program) =>
        $"Uninstall {program.Name}{(program.Version == "" ? "" : " " + program.Version)}? This cannot be undone here, and its settings may go too. Close the app first." +
        (SharedParts().IsMatch(program.Name) ? " Other programs or your hardware may need this one, so only continue if you know what it is for." : "");

    public static IReadOnlyList<InstalledProgram> Search(IEnumerable<InstalledProgram> programs, string text) =>
        programs.Where(program => program.Name.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase) ||
            program.Publisher.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();

    /// <summary>An uninstaller saying "OK" is not proof. Only a complete, fresh list without the app is.</summary>
    public static AppRemovalResult Confirm(InstalledProgram program, AppRemovalOutcome outcome, InstalledProgramList after, DateTimeOffset nowUtc)
    {
        AppRemovalResult Result(AppRemovalState state, string detail) => new(nowUtc, program.Name, program.Id, program.Version, state, detail);
        bool listed = after.Programs?.Any(item => item.Id.Equals(program.Id, StringComparison.OrdinalIgnoreCase)) == true;
        if (after.Programs != null && after.Complete && !listed)
            return outcome.RestartNeeded ? Result(AppRemovalState.RestartNeeded, "Restart Windows to finish.")
                : Result(AppRemovalState.Removed, outcome.Succeeded ? "" : "Windows no longer lists it, although its uninstaller did not report success.");
        if (!outcome.Succeeded) return Result(AppRemovalState.Failed, outcome.Detail);
        if (outcome.RestartNeeded) return Result(AppRemovalState.RestartNeeded, "Restart Windows to finish.");
        return listed
            ? Result(AppRemovalState.StillInstalled, "The uninstaller ended, but Windows still lists the app. If its window is still open, finish there, then show the list again.")
            : Result(AppRemovalState.NotConfirmed, "The uninstaller ended, but the app list could not be fully read again, so this is not confirmed.");
    }

    public static string Describe(AppRemovalResult result) => (result.State switch
    {
        AppRemovalState.Removed => $"{result.Name} was uninstalled.",
        AppRemovalState.RestartNeeded => $"{result.Name} is almost gone.",
        AppRemovalState.Failed => $"{result.Name} was not uninstalled.",
        _ => $"{result.Name} may still be installed."
    } + " " + result.Detail).TrimEnd();

    // App Installer is WinGet itself. The rest are the Store and Windows Security.
    [GeneratedRegex(@"Microsoft\.(DesktopAppInstaller|AppInstaller|WindowsStore|StorePurchaseApp|SecHealthUI)(_|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProtectedParts();
    [GeneratedRegex(@"Visual C\+\+|\.NET\b|WebView2|Windows App Runtime|WindowsAppRuntime|Redistributable|\bRuntime\b|\bDrivers?\b|Chipset", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SharedParts();
}

/// <summary>Append-only record of what MadClean uninstalled, kept on this PC.</summary>
public sealed class AppRemovalHistory(string path)
{
    public bool Append(AppRemovalResult result)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllLines(path, [JsonSerializer.Serialize(result)]);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
