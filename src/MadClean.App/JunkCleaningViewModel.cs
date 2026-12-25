using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.App;

/// <summary>One tick box on the Cleanup page: a kind of junk from one place.</summary>
public sealed class JunkGroup(JunkKind kind, string name, IReadOnlyList<JunkFile> files) : INotifyPropertyChanged
{
    // History and cookies sign you out or lose things people want, so they start unticked.
    private bool selected = kind is JunkKind.TempFiles or JunkKind.BrowserCache;
    public event PropertyChangedEventHandler? PropertyChanged;
    public JunkKind Kind => kind;
    public string Name => kind switch
    {
        JunkKind.BrowserCache => $"{name} cache",
        JunkKind.BrowserHistory => $"{name} history",
        JunkKind.BrowserCookies => $"{name} cookies (signs you out of websites)",
        _ => name
    };
    public IReadOnlyList<JunkFile> Files { get; private set; } = files;
    public string Size => $"{Display.Bytes(Files.Sum(file => file.Bytes))}, {Files.Count:N0} {(Files.Count == 1 ? "file" : "files")}";
    public bool IsSelected { get => selected; set { selected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
    public void Remove(JunkFile file)
    {
        Files = Files.Where(item => !ReferenceEquals(item, file)).ToArray();
        PropertyChanged?.Invoke(this, new(nameof(Files)));
        PropertyChanged?.Invoke(this, new(nameof(Size)));
    }
}

public sealed partial class MainViewModel
{
    private readonly JunkCleaner junkCleaner = new(new ShellRecycler(), ScheduledCleaning.IsProcessRunning);
    private readonly CleanHistory cleanHistory = new(LocalDataFile("clean-history.jsonl"));
    private IReadOnlyList<BrowserProfile> junkBrowsers = [];
    private string junkStatus = "Finds old temp files and browser leftovers. Nothing is removed until you confirm.";
    private bool junkConfirming, cleaningActive;
    private JunkGroup? selectedJunkGroup;
    private JunkFile? selectedJunkFile;

    public ICommand FindJunkCommand { get; private set; } = null!;
    public ICommand CleanJunkCommand { get; private set; } = null!;
    public ICommand ConfirmCleanJunkCommand { get; private set; } = null!;
    public ICommand CancelCleanJunkCommand { get; private set; } = null!;
    public ICommand KeepJunkFileCommand { get; private set; } = null!;
    public ICommand EmptyRecycleBinCommand { get; private set; } = null!;
    public ObservableCollection<JunkGroup> JunkGroups { get; } = [];
    public string JunkStatus { get => junkStatus; private set => Set(ref junkStatus, value); }
    public bool JunkConfirming { get => junkConfirming; private set { Set(ref junkConfirming, value); CommandManager.InvalidateRequerySuggested(); } }
    public bool HasRunningCleaning => cleaningActive;
    public JunkGroup? SelectedJunkGroup { get => selectedJunkGroup; set => Set(ref selectedJunkGroup, value); }
    public JunkFile? SelectedJunkFile { get => selectedJunkFile; set { Set(ref selectedJunkFile, value); CommandManager.InvalidateRequerySuggested(); } }

    private void InitializeJunkCleaning()
    {
        FindJunkCommand = new AsyncCommand(FindJunkAsync, () => !IsBusy && !JunkConfirming);
        CleanJunkCommand = new ActionCommand(AskToClean, () => !IsBusy && !JunkConfirming && ChosenJunk().Any());
        ConfirmCleanJunkCommand = new AsyncCommand(CleanJunkAsync, () => !IsBusy && JunkConfirming);
        CancelCleanJunkCommand = new ActionCommand(() => { JunkConfirming = false; JunkStatus = "Nothing was removed."; }, () => !IsBusy && JunkConfirming);
        KeepJunkFileCommand = new ActionCommand(KeepJunkFile, () => !IsBusy && !JunkConfirming && SelectedJunkFile != null);
        EmptyRecycleBinCommand = new ActionCommand(EmptyRecycleBin, () => !IsBusy && !JunkConfirming);
    }

    public void ExplainCleaningCloseBlock() => Status = "Cleaning is still running. Cancel it first, or wait a moment.";
    private IEnumerable<JunkFile> ChosenJunk() => JunkGroups.Where(group => group.IsSelected).SelectMany(group => group.Files);

    private bool junkScanComplete;

    /// <summary>False when the scan did not finish.</summary>
    private async Task<bool> FindJunkAsync()
    {
        if (IsBusy) return false;
        var preferences = LoadCleanupPreferences();
        InvalidateCleanupPreview("Choose Scan local to rebuild the detailed preview.");
        JunkGroups.Clear(); SelectedJunkGroup = null; SelectedJunkFile = null;
        if (preferences.Error != null) { JunkStatus = preferences.Error; return false; }
        using var source = new CancellationTokenSource();
        cancellation = source; IsBusy = true; JunkStatus = "Looking for junk…";
        try
        {
            junkBrowsers = await Task.Run(() => BrowserProfile.Find(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)), source.Token);
            var scan = await junkCleaner.ScanAsync(inventory.CleanupLocations, junkBrowsers, preferences.Items, source.Token, WorkReporter());
            foreach (var group in scan.Files.GroupBy(file => (file.Kind, file.Group)).OrderBy(group => group.Key.Kind))
                JunkGroups.Add(new(group.Key.Kind, group.Key.Group, group.OrderByDescending(file => file.Bytes).ToArray()));
            JunkStatus = string.Join(' ', new[] { scan.Files.Count == 0 ? "No junk was found." : $"Found {Display.Bytes(scan.Files.Sum(file => file.Bytes))}. Untick anything you want to keep." }
                .Concat(scan.Notes));
            junkScanComplete = scan.Complete;
            return true;
        }
        catch (OperationCanceledException) { JunkStatus = "Cancelled. Nothing was removed."; return false; }
        catch (Exception) { JunkStatus = "The scan stopped unexpectedly. Nothing was removed."; return false; }
        finally { cancellation = null; IsBusy = false; }
    }

    private void AskToClean()
    {
        if (!ChosenJunk().Any()) return;
        JunkStatus = DescribeChosenJunk() + " Continue?";
        JunkConfirming = true;
    }

    private string DescribeChosenJunk()
    {
        var chosen = ChosenJunk().ToArray();
        long recycled = chosen.Where(file => file.Kind == JunkKind.TempFiles).Sum(file => file.Bytes), deleted = chosen.Sum(file => file.Bytes) - recycled;
        var parts = new List<string>();
        if (recycled > 0) parts.Add($"{Display.Bytes(recycled)} of temp files will go to the Recycle Bin.");
        if (deleted > 0) parts.Add($"{Display.Bytes(deleted)} of browser data will be deleted for good. Close your browsers first.");
        return parts.Count == 0 ? "The chosen files are empty, and will still be removed." : string.Join(' ', parts);
    }

    private async Task CleanJunkAsync()
    {
        if (IsBusy || !JunkConfirming) return;
        var chosen = ChosenJunk().ToArray();
        using var source = new CancellationTokenSource();
        cancellation = source; IsBusy = true; cleaningActive = true; JunkConfirming = false;
        Event(ActivityArea.JunkCleaning, ActivityOutcome.Started);
        try
        {
            var results = await junkCleaner.CleanAsync(chosen, junkBrowsers, new Progress<string>(text => { if (cleaningActive) JunkStatus = text; }), source.Token);
            bool saved = cleanHistory.Append(results);
            int kept = results.Sum(result => result.Kept);
            long recycled = results.Where(result => result.Kind == JunkKind.TempFiles).Sum(result => result.Bytes);
            JunkStatus = $"Removed {Display.Bytes(results.Sum(result => result.Bytes))}." +
                (recycled > 0 ? " Empty the Recycle Bin to get the temp file space back." : "") +
                string.Concat(results.Where(result => result.Kept > 0).Select(result => $" {result.Group}: {result.Kept:N0} left. {result.Detail}")) +
                (saved ? "" : " The record of this cleaning could not be saved.");
            Event(ActivityArea.JunkCleaning, kept > 0 ? ActivityOutcome.Partial : ActivityOutcome.Completed);
        }
        catch (Exception) { JunkStatus = "Cleaning stopped unexpectedly. Some files may have been removed. Scan again to see what is left."; Event(ActivityArea.JunkCleaning, ActivityOutcome.Failed); }
        finally
        {
            JunkGroups.Clear(); SelectedJunkGroup = null; SelectedJunkFile = null;
            InvalidateCleanupPreview("Files were cleaned. Choose Scan local to rebuild the detailed preview.");
            Status = JunkStatus;
            cancellation = null; cleaningActive = false; IsBusy = false;
        }
    }

    private void KeepJunkFile()
    {
        if (SelectedJunkGroup is not { } group || SelectedJunkFile is not { } file) return;
        SaveCleanupPreferences(items => items.Append(new(file.Path, false)).ToArray());
        if (!CleanupExclusions.Any(item => item.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase))) { JunkStatus = "That choice could not be saved, so untick the whole group instead."; return; }
        SelectedJunkFile = null;
        group.Remove(file);
        JunkStatus = "That file will always be kept. You can undo this under Persistent exclusions below.";
    }

    private void EmptyRecycleBin()
    {
        var window = Application.Current?.MainWindow;
        JunkStatus = ShellRecycler.EmptyBin(window == null ? IntPtr.Zero : new WindowInteropHelper(window).Handle)
            ? "The Recycle Bin is empty." : "The Recycle Bin was not emptied. It may already be empty, or you chose No.";
    }
}
