namespace MadClean.Windows;

internal readonly record struct DefenderDirectoryIdentity(ulong Volume, Guid Id)
{
    internal static bool MatchesChain(IReadOnlyList<DefenderDirectoryIdentity> held,
        IReadOnlyList<DefenderDirectoryIdentity> reopened)
    {
        if (held.Count < 2 || held.Count != reopened.Count) return false;
        var seen = new HashSet<Guid>();
        for (int i = 0; i < held.Count; i++)
        {
            var current = held[i];
            if (current.Volume == 0 || current.Volume != held[0].Volume || current.Id == Guid.Empty ||
                !seen.Add(current.Id) || current != reopened[i]) return false;
        }
        return true;
    }
}

// One instance per exact selection. An observed replacement cannot silently become the new baseline.
internal sealed class DefenderFolderContinuity
{
    private DefenderDirectoryIdentity[]? baseline;
    private bool changed;
    private readonly object sync = new();

    internal void Invalidate()
    {
        lock (sync) changed = true;
    }

    internal bool Observe(DefenderDirectoryIdentity[] current, bool requirePrevious)
    {
        lock (sync)
        {
            if (changed || (requirePrevious && baseline == null)) return false;
            if (!DefenderDirectoryIdentity.MatchesChain(baseline ?? current, current))
            {
                changed = true;
                return false;
            }
            baseline ??= current.ToArray();
            return true;
        }
    }
}

internal static class DefenderDescendantPolicy
{
    internal static bool CanReview(FileAttributes attributes, int depth) =>
        depth is >= 0 and <= 8 &&
        (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Encrypted |
            FileAttributes.Device | (FileAttributes)0x40000 | (FileAttributes)0x400000)) == 0 &&
        (depth < 8 || (attributes & FileAttributes.Directory) == 0);
}
