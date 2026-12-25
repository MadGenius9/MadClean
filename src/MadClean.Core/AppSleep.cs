using System.Text;
using System.Text.Json;

namespace MadClean.Core;

public enum SleepPartKind { Service, Task, Startup }

/// <summary>One thing Windows starts by itself for an app. Delayed matters only for services.</summary>
public sealed record SleepPart(SleepPartKind Kind, string Id, string Label, string Program, bool On, bool Delayed = false)
{
    public bool Same(SleepPart other) => Kind == other.Kind && Id.Equals(other.Id, StringComparison.OrdinalIgnoreCase);
}

public sealed record SleepApp(string Name, IReadOnlyList<SleepPart> Parts, IReadOnlyList<SleepPart> Slept)
{
    public bool CanSleep => Parts.Any(part => part.On);
    public bool CanWake => Slept.Count > 0;
    public string State => !CanWake ? "Awake" : Slept.All(slept => Parts.Any(part => part.Same(slept) && part.On)) ? "Awake again" : CanSleep ? "Partly asleep" : "Asleep";
    public string Details => AppSleepPolicy.Describe(Parts.Where(part => part.On || Slept.Any(part.Same)));
}

/// <summary>
/// Sleeping an app turns off what Windows starts for it: services go from automatic to manual, tasks are disabled and
/// startup entries are switched off. Nothing is removed, and waking puts back exactly what sleeping turned off.
/// </summary>
public static class AppSleepPolicy
{
    // Turning part of a security product off could leave the PC unprotected without saying so.
    private static readonly string[] Security = ["antivirus", "avast", "avg", "avira", "bitdefender", "crowdstrike", "eset", "f-secure", "g data", "kaspersky", "malwarebytes", "mcafee", "norton", "panda", "sentinelone", "sophos", "symantec", "trend micro", "webroot", "windows defender"];

    public static string Describe(IEnumerable<SleepPart> parts) => string.Join(", ", parts.GroupBy(part => part.Kind).OrderBy(group => group.Key).Select(group => $"{group.Count()} " + (group.Key switch
    {
        SleepPartKind.Service => "service",
        SleepPartKind.Task => "scheduled task",
        _ => "startup program"
    }) + (group.Count() == 1 ? "" : "s")));

    /// <summary>The app a program belongs to, from its folder. Null for Windows, Microsoft, MadClean, and programs outside the usual app folders.</summary>
    public static string? AppName(string program, string publisher, IEnumerable<string> roots)
    {
        if (program.Contains("..", StringComparison.Ordinal) || publisher.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)) return null;
        string? root = roots.Where(item => item.Length > 3 && program.StartsWith(item.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)).MaxBy(item => item.Length);
        if (root == null) return null;
        var folders = program[(root.TrimEnd('\\').Length + 1)..].Split('\\', StringSplitOptions.RemoveEmptyEntries)[..^1];
        string? name = folders.FirstOrDefault(folder => !folder.Equals("Common Files", StringComparison.OrdinalIgnoreCase));
        return name == null || new[] { "Microsoft", "Windows", "MadClean" }.Any(word => name.StartsWith(word, StringComparison.OrdinalIgnoreCase)) ? null : name;
    }

    /// <summary>Protected is Windows' own mark on antivirus services.</summary>
    public static bool IsSecurity(string app, IEnumerable<string> publishers, bool isProtected) =>
        isProtected || publishers.Append(app).Any(text => Security.Any(word => (" " + text + " ").Contains(" " + word, StringComparison.OrdinalIgnoreCase)));

    public static IReadOnlyList<SleepApp> Combine(IReadOnlyDictionary<string, IReadOnlyList<SleepPart>> found, IReadOnlyDictionary<string, SleepPart[]> slept) =>
        found.Keys.Concat(slept.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new SleepApp(name, found.GetValueOrDefault(name) ?? [], slept.GetValueOrDefault(name) ?? []))
            .Where(app => app.CanSleep || app.CanWake).OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public static string Request(bool wake, IEnumerable<SleepPart> parts) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new SleepRequest(wake, parts.ToArray()))));

    public static SleepRequest? ParseRequest(string text)
    {
        try
        {
            var request = JsonSerializer.Deserialize<SleepRequest>(Encoding.UTF8.GetString(Convert.FromBase64String(text)));
            return request?.Parts is { Length: > 0 and <= 200 } parts && parts.All(part => part != null && Enum.IsDefined(part.Kind) && !string.IsNullOrWhiteSpace(part.Id)) ? request : null;
        }
        catch (Exception error) when (error is FormatException or JsonException) { return null; }
    }
}

public sealed record SleepRequest(bool Wake, SleepPart[] Parts);

/// <summary>What MadClean turned off for each app, so waking can put it back. Never overwritten when it cannot be read.</summary>
public sealed class SleepRecord(string path)
{
    /// <summary>Null when the record exists but cannot be read.</summary>
    public IReadOnlyDictionary<string, SleepPart[]>? Load()
    {
        try
        {
            if (!File.Exists(path)) return new Dictionary<string, SleepPart[]>(StringComparer.OrdinalIgnoreCase);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, SleepPart[]>>(File.ReadAllText(path));
            return loaded == null || loaded.Values.Any(parts => parts == null || parts.Any(part => part == null || !Enum.IsDefined(part.Kind) || string.IsNullOrWhiteSpace(part.Id)))
                ? null : new Dictionary<string, SleepPart[]>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>An empty list forgets the app.</summary>
    public bool Save(string app, IReadOnlyList<SleepPart> parts)
    {
        if (Load() is not { } current) return false;
        var next = new Dictionary<string, SleepPart[]>(current, StringComparer.OrdinalIgnoreCase);
        if (parts.Count == 0) next.Remove(app); else next[app] = [.. parts];
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".new", JsonSerializer.Serialize(next));
            File.Move(path + ".new", path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
