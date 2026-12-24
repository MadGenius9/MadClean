using System.Text;

namespace MadClean.Core;

public enum ShortcutJournalStage { Unknown, MoveIntent, MoveObserved, RestoreIntent, RestoreObserved }

/// <summary>Fixed, bounded evidence for one owned shortcut. No paths or replay authority.</summary>
public sealed class ShortcutRecoveryJournal
{
    public const int MaximumBytes = 1024;
    private readonly byte[] header;

    public ShortcutRecoveryJournal(Guid operation, ulong volume, Guid sourceParent, Guid destinationParent, Guid file)
    {
        if (operation == Guid.Empty || volume == 0 || sourceParent == Guid.Empty || destinationParent == Guid.Empty ||
            file == Guid.Empty || sourceParent == destinationParent || file == sourceParent || file == destinationParent)
            throw new ArgumentException("A distinct file and directory pair on one volume is required.");
        header = Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"MC-LINK-1 {operation:N} {volume:X16} {sourceParent:N} {destinationParent:N} {file:N}\n"));
    }

    // Every prefix is checked against independently supplied evidence. A missing, torn,
    // duplicated or foreign record cannot authorize even a subsequent journal append.
    public ShortcutJournalStage Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaximumBytes || !bytes.StartsWith(header)) return ShortcutJournalStage.Unknown;
        bytes = bytes[header.Length..];
        for (var stage = ShortcutJournalStage.MoveIntent; stage <= ShortcutJournalStage.RestoreObserved; stage++)
        {
            var record = Record(stage);
            if (!bytes.StartsWith(record)) return ShortcutJournalStage.Unknown;
            bytes = bytes[record.Length..];
            if (bytes.IsEmpty) return stage;
        }
        return ShortcutJournalStage.Unknown;
    }

    public byte[] Next(ReadOnlySpan<byte> existing, ShortcutJournalStage stage)
    {
        if (stage == ShortcutJournalStage.MoveIntent && existing.IsEmpty)
            return [.. header, .. Record(stage)];
        var previous = Read(existing);
        if (previous == ShortcutJournalStage.Unknown || previous == ShortcutJournalStage.RestoreObserved ||
            stage != previous + 1) throw new InvalidDataException();
        return Record(stage).ToArray();
    }

    private static ReadOnlySpan<byte> Record(ShortcutJournalStage stage) => stage switch
    {
        ShortcutJournalStage.MoveIntent => "1 move intent\n"u8,
        ShortcutJournalStage.MoveObserved => "2 move observed\n"u8,
        ShortcutJournalStage.RestoreIntent => "3 restore intent\n"u8,
        ShortcutJournalStage.RestoreObserved => "4 restore observed\n"u8,
        _ => throw new InvalidDataException()
    };
}
