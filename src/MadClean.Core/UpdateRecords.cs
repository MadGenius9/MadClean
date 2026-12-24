using System.Text.Json;

namespace MadClean.Core;

public sealed record UpdateSkip(UpdateKind Kind, string Id, string Name);

/// <summary>Apps and drivers the owner never wants updated. An unreadable list blocks updating instead of being ignored.</summary>
public sealed class UpdateSkipList
{
    public const int Limit = 512;
    private readonly string path;
    private List<UpdateSkip> items = [];
    public UpdateSkipList(string path) { this.path = path; Reload(); }
    public IReadOnlyList<UpdateSkip> Items => items;
    public bool Readable { get; private set; }

    public bool Contains(UpdateKind kind, string id) => items.Any(item => Same(item, kind, id));

    public void Reload()
    {
        try
        {
            var loaded = File.Exists(path) ? JsonSerializer.Deserialize<List<UpdateSkip>>(File.ReadAllText(path)) : [];
            Readable = loaded != null && loaded.Count <= Limit && loaded.All(item => item != null && Enum.IsDefined(item.Kind) && !string.IsNullOrWhiteSpace(item.Id));
            items = Readable ? loaded! : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { Readable = false; items = []; }
    }

    public bool Add(UpdateSkip skip) => Contains(skip.Kind, skip.Id) || items.Count < Limit && Save([.. items, skip]);
    public bool Remove(UpdateSkip skip) => Save(items.Where(item => !Same(item, skip.Kind, skip.Id)).ToList());

    private bool Save(List<UpdateSkip> next)
    {
        if (!Readable) return false; // Never replace a list that could not be read.
        string temporary = path + ".new";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(next));
            File.Move(temporary, path, overwrite: true);
            items = next;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
    private static bool Same(UpdateSkip item, UpdateKind kind, string id) => item.Kind == kind && item.Id.Equals(id, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Append-only record of what MadClean installed, kept on this PC.</summary>
public sealed class UpdateHistory(string path)
{
    public bool Append(IEnumerable<UpdateInstallResult> results)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllLines(path, results.Select(result => JsonSerializer.Serialize(result)));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Newest first. A damaged line is left out without losing the others.</summary>
    public IReadOnlyList<UpdateInstallResult> Recent(int count)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var results = new List<UpdateInstallResult>();
            foreach (string line in File.ReadLines(path).Reverse())
            {
                if (results.Count == count) break;
                try { if (JsonSerializer.Deserialize<UpdateInstallResult>(line) is { Name: not null, Id: not null } result) results.Add(result); }
                catch (JsonException) { }
            }
            return results;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}
