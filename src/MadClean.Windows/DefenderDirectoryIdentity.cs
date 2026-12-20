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
