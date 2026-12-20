using System.IO;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.WindowsSmoke;

internal static partial class NativeFixtures
{
    private static void DefenderFolderFixture(string fixture, SmokeReport report, CancellationToken token)
    {
        const string check = "defender-folder-scope";
        CheckState? Observe(string path)
        {
            token.ThrowIfCancellationRequested();
            var draft = DefenderCustomScanDraft.Prepare(path);
            if (draft == null) return null;
            var result = WindowsDefenderScanScope.ObserveAsync(draft, token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            return result.Items.Count == 0 ? result.State : null;
        }

        var folder = Observe(fixture);
        var file = Observe(Path.Combine(fixture, ".madclean-fixture-owner"));
        var missing = Observe(Path.Combine(fixture, "absent-" + Guid.NewGuid().ToString("N")));
        if (file is CheckState.Partial or CheckState.Available || missing is CheckState.Partial or CheckState.Available ||
            folder == CheckState.Available)
            report.Fail(check, "A non-directory received positive scope evidence or a directory claimed complete coverage.");
        else if (folder == CheckState.Partial && file == CheckState.Unknown && missing == CheckState.Unavailable)
            report.Pass(check, "Two directory opens agreed on the owned folder chain. Its marker file and a missing child were refused. No contents read or scan requested.");
        else
            report.Unknown(check, $"Owned folder={folder}, marker={file}, missing child={missing}. Scope checks remain unverified.");
    }
}
