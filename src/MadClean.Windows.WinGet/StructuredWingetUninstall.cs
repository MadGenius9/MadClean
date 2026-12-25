using MadClean.Core;
using Microsoft.Management.Deployment;

namespace MadClean.Windows.WinGet;

public sealed partial class StructuredWingetInventory
{
    /// <summary>Every app Windows lists as installed. Reads this PC only; no online source is contacted.</summary>
    public Task<InstalledProgramList> ReadInstalledProgramsAsync(IProgress<WorkStep>? progress = null) => RunOwnedAsync("MadClean installed app list",
        owner => owner.ReadInstalledPrograms(progress), problem => new InstalledProgramList(null, false, problem));

    /// <summary>
    /// Runs the app's own uninstaller through WinGet, then reads the list again. Some uninstallers hand over to a second
    /// process and return at once, so the app gets a short while to disappear.
    /// </summary>
    public async Task<(AppRemovalResult Result, InstalledProgramList After)> UninstallAsync(InstalledProgram program)
    {
        var outcome = AppRemovalPolicy.Refusal(program) is { } refusal ? new AppRemovalOutcome(false, false, refusal)
            : await RunOwnedAsync("MadClean app uninstall", owner => owner.Uninstall(program), problem => new AppRemovalOutcome(false, false, problem)).ConfigureAwait(false);
        for (int attempt = 0; ; attempt++)
        {
            var after = await ReadInstalledProgramsAsync().ConfigureAwait(false);
            var result = AppRemovalPolicy.Confirm(program, outcome, after, DateTimeOffset.UtcNow);
            if (attempt == 9 || result.State is not (AppRemovalState.StillInstalled or AppRemovalState.NotConfirmed)) return (result, after);
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
    }

    private sealed partial class QueryOwner
    {
        private IReadOnlyList<CatalogPackage>? FindInstalled(out bool complete)
        {
            complete = false;
            var manager = Keep(FixedFactory.Manager(_ => { }));
            connectedManager = manager;
            var local = Keep(manager.GetLocalPackageCatalog(LocalPackageCatalog.InstalledPackages));
            var connected = Keep(local.ConnectAsync().AsTask().GetAwaiter().GetResult());
            if (connected.Status != ConnectResultStatus.Ok) return null;
            var catalog = Keep(connected.PackageCatalog);
            var found = Keep(catalog.FindPackagesAsync(Keep(FixedFactory.Find())).AsTask().GetAwaiter().GetResult());
            if (found.Status != FindPackagesResultStatus.Ok) return null;
            complete = !found.WasLimitExceeded;
            var matches = Keep(found.Matches);
            var packages = new List<CatalogPackage>();
            for (int index = 0; index < matches.Count; index++) packages.Add(Keep(Keep(matches[index]).CatalogPackage));
            return packages;
        }

        internal InstalledProgramList ReadInstalledPrograms(IProgress<WorkStep>? progress)
        {
            progress?.Report(new(null, "Finding the apps on this PC."));
            int read = 0;
            if (FindInstalled(out bool complete) is not { } packages) return new(null, false, "Windows' app list could not be read. Try again.");
            var programs = new List<InstalledProgram>();
            // WinGet keeps its list in memory and can go on listing a packaged app after it is gone, so Windows decides.
            var present = ReadPackages();
            complete &= present != null;
            foreach (var package in packages)
            {
                progress?.Report(new((double)read / packages.Count, $"Reading app {++read} of {packages.Count}."));
                if (Program(package) is { } program)
                {
                    if (present == null || !program.Id.StartsWith(PackagedPrefix, StringComparison.OrdinalIgnoreCase) || present.Contains(program.Id)) programs.Add(program);
                }
                else complete = false;
            }
            return new(AppRemovalPolicy.WithoutHelpers(programs.OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()), complete, "");
        }

        private IReadOnlySet<string> helpers = new HashSet<string>();
        /// <summary>
        /// The packaged apps Windows itself reports now, or null when it cannot say. Also notes the helpers, whose files
        /// live in another app's folder.
        /// </summary>
        private HashSet<string>? ReadPackages()
        {
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            helpers = found;
            try
            {
                foreach (var package in new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser(""))
                {
                    string id = PackagedPrefix + package.Id.FullName;
                    present.Add(id);
                    try { if (!string.IsNullOrEmpty(package.EffectiveExternalPath)) found.Add(id); }
                    catch (Exception) { }
                }
                return present;
            }
            catch (Exception) { return null; }
        }
        private const string PackagedPrefix = @"MSIX\";

        private InstalledProgram? Program(CatalogPackage package)
        {
            string? id = Text(() => package.Id), name = Text(() => package.Name);
            if (id == null || name == null || ReadObject(() => package.InstalledVersion) is not { } version) return null;
            string Field(PackageVersionMetadataField field)
            {
                try { return version.GetMetadata(field) is { } value && StructuredWingetPolicy.IsKnownText(value) ? value : ""; }
                catch (Exception) { return ""; }
            }
            // Only whether an uninstall command exists is kept. The command itself never leaves this method.
            bool exe = Field(PackageVersionMetadataField.InstallerType).ToLowerInvariant() is "exe" or "burn" or "inno" or "nullsoft";
            bool removable = !exe || Has(PackageVersionMetadataField.SilentUninstallCommand) || Has(PackageVersionMetadataField.StandardUninstallCommand);
            bool Has(PackageVersionMetadataField field) { try { return !string.IsNullOrWhiteSpace(version.GetMetadata(field)); } catch (Exception) { return false; } }
            return new(id, name, Text(() => version.Version) ?? "", Field(PackageVersionMetadataField.PublisherDisplayName),
                Field(PackageVersionMetadataField.InstalledScope).Equals("Machine", StringComparison.OrdinalIgnoreCase), removable, helpers.Contains(id));
        }

        internal AppRemovalOutcome Uninstall(InstalledProgram program)
        {
            ReadPackages();
            var same = FindInstalled(out _)?.Where(package => Program(package) == program).ToArray();
            if (same is not [var package] || connectedManager is not { } manager)
                return new(false, false, same is { Length: > 1 } ? "Windows lists this app more than once, so MadClean cannot tell which to remove. Use Windows Settings."
                    : "The app changed or is no longer in the list. Show the list again.");
            var options = Keep(FixedFactory.Uninstall());
            // Quiet where the app offers it. Apps without a quiet uninstaller show their own window.
            options.PackageUninstallMode = PackageUninstallMode.Silent;
            options.Force = false;
            var result = Keep(manager.UninstallPackageAsync(package, options).AsTask().GetAwaiter().GetResult());
            if (result.Status == UninstallResultStatus.Ok) return new(true, result.RebootRequired, "");
            return new(false, false, result.Status switch
            {
                UninstallResultStatus.BlockedByPolicy => "A Windows policy blocks this.",
                // 1602 is the installer's own cancel code. 1223 is a declined administrator prompt.
                UninstallResultStatus.UninstallError when result.UninstallerErrorCode is 1602 or 1223 => "Cancelled at the uninstaller or administrator prompt.",
                UninstallResultStatus.UninstallError => $"The app's uninstaller reported error {result.UninstallerErrorCode}. The app may have been open.",
                _ => $"Windows could not uninstall it ({result.Status})."
            });
        }
    }
}
