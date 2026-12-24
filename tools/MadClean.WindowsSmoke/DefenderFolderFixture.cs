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

        const string continuity = "defender-folder-continuity";
        var selected = DefenderCustomScanDraft.Prepare(fixture);
        var other = DefenderCustomScanDraft.Prepare(fixture);
        if (selected == null || other == null || folder != CheckState.Partial)
        {
            report.Unknown(continuity, "A supported owned selection was unavailable.");
            return;
        }
        var first = WindowsDefenderScanScope.ObserveAsync(selected, token).GetAwaiter().GetResult();
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.Combine(fixture, "scope-child-" + Guid.NewGuid().ToString("N")));
        var unselected = WindowsDefenderScanScope.ReviewDescendantsAsync(other, token).GetAwaiter().GetResult();
        var reviewed = WindowsDefenderScanScope.ReviewDescendantsAsync(selected, token).GetAwaiter().GetResult();
        token.ThrowIfCancellationRequested();
        if (unselected.State is CheckState.Available or CheckState.Partial || reviewed.State == CheckState.Available)
            report.Fail(continuity, "A different selection inherited the check or traversal claimed full coverage.");
        else if (first.State == CheckState.Partial && unselected.State == CheckState.Unavailable &&
            reviewed.State == CheckState.Partial && reviewed.Items is [2] && unselected.Items.Count == 0)
            report.Pass(continuity, "The checked draft reviewed the owned marker and child directory. A separate draft of the same path did not inherit the observation.");
        else report.Unknown(continuity, "The owned descendant review and selection boundary were not both established.");
    }
}
