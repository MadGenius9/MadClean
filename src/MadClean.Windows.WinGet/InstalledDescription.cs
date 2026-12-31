using Microsoft.Management.Deployment;

namespace MadClean.Windows.WinGet;

public sealed partial class StructuredWingetInventory
{
    /// <summary>What WinGet says about one installed app, for the hosted validation's log.</summary>
    public static Task<string> DescribeInstalledAsync(string id) => RunOwnedAsync("MadClean installed app facts", owner => owner.Describe(id), problem => problem);

    private sealed partial class QueryOwner
    {
        internal string Describe(string id)
        {
            string Try(Func<string> read) { try { return read(); } catch (Exception error) { return $"({error.GetType().Name} 0x{error.HResult:X8})"; } }
            if (ConnectInstalledCatalog() is not { } catalog) return "no catalog";
            var options = Keep(FixedFactory.Find());
            var filter = Keep(FixedFactory.MatchFilter());
            filter.Field = PackageMatchField.Id; filter.Option = PackageFieldMatchOption.Equals; filter.Value = id;
            options.Selectors.Add(filter);
            var found = Keep(catalog.FindPackagesAsync(options).AsTask().GetAwaiter().GetResult());
            if (found.Matches.Count == 0) return "not found";
            var version = Keep(found.Matches[0].CatalogPackage.InstalledVersion);
            return $"id {Try(() => version.Id)}; name {Try(() => version.DisplayName)}; scope {Try(() => version.GetMetadata(PackageVersionMetadataField.InstalledScope))}; " +
                $"type {Try(() => version.GetMetadata(PackageVersionMetadataField.InstallerType))}; codes {Try(() => string.Join(", ", version.ProductCodes))}";
        }
    }
}
