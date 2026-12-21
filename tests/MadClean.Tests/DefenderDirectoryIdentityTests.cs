using MadClean.Windows;
using Xunit;

namespace MadClean.Tests;

public sealed class DefenderDirectoryIdentityTests
{
    private static readonly DefenderDirectoryIdentity Root = new(1, Guid.NewGuid());
    private static readonly DefenderDirectoryIdentity Parent = new(1, Guid.NewGuid());
    private static readonly DefenderDirectoryIdentity Folder = new(1, Guid.NewGuid());

    [Fact]
    public void DistinctMatchingComponentsQualify()
    {
        Assert.True(DefenderDirectoryIdentity.MatchesChain([Root, Folder], [Root, Folder]));
        Assert.True(DefenderDirectoryIdentity.MatchesChain([Root, Parent, Folder], [Root, Parent, Folder]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ReplacementAtAnyDepthInvalidatesTheSelection(int index)
    {
        DefenderDirectoryIdentity[] held = [Root, Parent, Folder];
        var current = held.ToArray();
        current[index] = new(1, Guid.NewGuid());
        Assert.False(DefenderDirectoryIdentity.MatchesChain(held, current));
        current[index] = held[index] with { Volume = 2 };
        Assert.False(DefenderDirectoryIdentity.MatchesChain(held, current));
    }

    [Fact]
    public void MissingReorderedOrUnselectedComponentsAreRejected()
    {
        Assert.False(DefenderDirectoryIdentity.MatchesChain([], []));
        Assert.False(DefenderDirectoryIdentity.MatchesChain([Root], [Root]));
        Assert.False(DefenderDirectoryIdentity.MatchesChain([Root, Parent, Folder], [Root, Folder]));
        Assert.False(DefenderDirectoryIdentity.MatchesChain([Root, Folder], [Root, Parent, Folder]));
        Assert.False(DefenderDirectoryIdentity.MatchesChain([Root, Parent, Folder], [Root, Folder, Parent]));
    }

    [Fact]
    public void MatchingInvalidIdentitiesRemainUnsupported()
    {
        foreach (DefenderDirectoryIdentity[] invalid in new DefenderDirectoryIdentity[][]
        {
            [Root, Root],
            [Root, Parent, Parent],
            [Root, new(1, Guid.Empty)],
            [Root, new(2, Folder.Id)],
            [new(0, Root.Id), new(0, Folder.Id)]
        })
            Assert.False(DefenderDirectoryIdentity.MatchesChain(invalid, invalid));
    }

    [Fact]
    public void FirstReviewRequiresAnExplicitCheckAndRetainsAnIndependentCopy()
    {
        var selection = new DefenderFolderContinuity();
        DefenderDirectoryIdentity[] ids = [Root, Folder];
        Assert.False(selection.Observe(ids, requirePrevious: true));
        Assert.True(selection.Observe(ids, requirePrevious: false));
        ids[1] = Parent;
        Assert.True(selection.Observe([Root, Folder], requirePrevious: true));
        Assert.False(selection.Observe(ids, requirePrevious: true));
        Assert.False(selection.Observe([Root, Folder], requirePrevious: false));
    }

    [Fact]
    public void ADisagreementWithinOneCheckInvalidatesEarlierEvidence()
    {
        var selection = new DefenderFolderContinuity();
        Assert.True(selection.Observe([Root, Folder], false));
        selection.Invalidate();
        Assert.False(selection.Observe([Root, Folder], true));
        Assert.False(selection.Observe([Root, Folder], false));
    }

    [Theory]
    [InlineData(FileAttributes.ReparsePoint)]
    [InlineData(FileAttributes.Directory | FileAttributes.ReparsePoint)]
    [InlineData(FileAttributes.Offline)]
    [InlineData(FileAttributes.Encrypted)]
    [InlineData(FileAttributes.Device)]
    [InlineData((FileAttributes)0x40000)]
    [InlineData((FileAttributes)0x400000)]
    public void UnsupportedDescendantsStopReview(FileAttributes attributes) =>
        Assert.False(DefenderDescendantPolicy.CanReview(attributes, 0));

    [Fact]
    public void DepthLimitStopsBeforeOpeningAnotherSubfolder()
    {
        Assert.True(DefenderDescendantPolicy.CanReview(FileAttributes.Directory, 7));
        Assert.False(DefenderDescendantPolicy.CanReview(FileAttributes.Directory, 8));
        Assert.True(DefenderDescendantPolicy.CanReview(FileAttributes.Normal, 8));
        Assert.False(DefenderDescendantPolicy.CanReview(FileAttributes.Normal, 9));
    }
}
