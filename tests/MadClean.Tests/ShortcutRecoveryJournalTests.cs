using MadClean.Core;
using Xunit;
using Stage = MadClean.Core.ShortcutJournalStage;

namespace MadClean.Tests;

public sealed class ShortcutRecoveryJournalTests
{
    private readonly Guid operation = Guid.NewGuid(), source = Guid.NewGuid(), vault = Guid.NewGuid(), file = Guid.NewGuid();
    private ShortcutRecoveryJournal Journal => new(operation, 1, source, vault, file);

    private byte[] Through(Stage last)
    {
        byte[] bytes = [];
        for (var stage = Stage.MoveIntent; stage <= last; stage++)
        {
            bytes = [.. bytes, .. Journal.Next(bytes, stage)];
            Assert.Equal(stage, Journal.Read(bytes));
        }
        return bytes;
    }

    [Fact]
    public void OnlyExactRecordBoundariesAreRecognized()
    {
        var bytes = Through(Stage.RestoreObserved);
        Assert.True(bytes.Length <= ShortcutRecoveryJournal.MaximumBytes);
        var valid = Enum.GetValues<Stage>().Skip(1).ToDictionary(x => Through(x).Length);
        for (int length = 0; length <= bytes.Length; length++)
            Assert.Equal(valid.GetValueOrDefault(length), Journal.Read(bytes.AsSpan(0, length)));
    }

    [Fact]
    public void CorruptionAndTrailingBytesFailClosed()
    {
        var bytes = Through(Stage.RestoreObserved);
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] ^= 1;
            Assert.Equal(Stage.Unknown, Journal.Read(bytes));
            bytes[i] ^= 1;
        }
        Assert.Equal(Stage.Unknown, Journal.Read([.. bytes, 0]));
        Assert.Equal(Stage.Unknown, Journal.Read(new byte[1025]));
    }

    [Theory]
    [InlineData(Stage.Unknown)]
    [InlineData(Stage.MoveIntent)]
    [InlineData(Stage.MoveObserved)]
    [InlineData(Stage.RestoreIntent)]
    [InlineData(Stage.RestoreObserved)]
    public void NoReplayOrSkippedStage(Stage current)
    {
        var bytes = Through(current);
        foreach (var next in Enum.GetValues<Stage>())
            if (next != current + 1) Assert.Throws<InvalidDataException>(() => Journal.Next(bytes, next));
    }

    [Fact]
    public void ForeignAndAmbiguousIdentitiesAreRejected()
    {
        var bytes = Through(Stage.MoveObserved);
        foreach (var other in new ShortcutRecoveryJournal[]
        {
            new(Guid.NewGuid(), 1, source, vault, file), new(operation, 2, source, vault, file),
            new(operation, 1, vault, source, file), new(operation, 1, source, vault, Guid.NewGuid())
        })
        {
            Assert.Equal(Stage.Unknown, other.Read(bytes));
            Assert.Throws<InvalidDataException>(() => other.Next(bytes, Stage.RestoreIntent));
        }
        Assert.Throws<ArgumentException>(() => new ShortcutRecoveryJournal(operation, 0, source, vault, file));
        Assert.Throws<ArgumentException>(() => new ShortcutRecoveryJournal(operation, 1, source, source, file));
    }
}
