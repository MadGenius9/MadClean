using MadClean.Core;
using Xunit;

namespace MadClean.Tests;

public sealed class StartupFolderPolicyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(@"C:\")]
    [InlineData(@"\\server\Startup")]
    [InlineData(@"C:\Apps\..\Startup")]
    [InlineData(@"C:\Apps\\Startup")]
    [InlineData(@"C:\Apps\Startup.")]
    [InlineData(@"C:\Apps\Startup:alternate")]
    public void RejectsMissingRemoteOrAmbiguousRoots(string? path) =>
        Assert.False(StartupFolderPolicy.IsSupportedRoot(path));

    [Theory]
    [InlineData(FileAttributes.Directory)]
    [InlineData(FileAttributes.Offline)]
    [InlineData(FileAttributes.Encrypted)]
    [InlineData(FileAttributes.ReparsePoint | FileAttributes.Archive)]
    [InlineData((FileAttributes)0x40000)]
    [InlineData((FileAttributes)0x400000)]
    public void RejectsIndirectAndUnavailableItems(FileAttributes attributes) =>
        Assert.False(StartupFolderPolicy.CanDisplay("App.lnk", attributes));

    [Theory]
    [InlineData("..")]
    [InlineData(@"other\App.lnk")]
    [InlineData("App.lnk:stream")]
    [InlineData("App\u202eexe.lnk")]
    public void RejectsMisleadingLeaves(string name) =>
        Assert.False(StartupFolderPolicy.CanDisplay(name, FileAttributes.Normal));

    [Fact]
    public void KeepsLocalNamesWithoutInferringTargets()
    {
        Assert.True(StartupFolderPolicy.IsSupportedRoot(@"C:\ProgramData\Start Menu\Startup"));
        Assert.True(StartupFolderPolicy.CanDisplay("\u00C9diteur.lnk", FileAttributes.Hidden | FileAttributes.Archive));
        Assert.True(StartupFolderPolicy.CanDisplay("Example.cmd", FileAttributes.Normal));
    }
}
