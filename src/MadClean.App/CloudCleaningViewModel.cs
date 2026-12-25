using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.App;

public sealed class CloudRow(CloudFile file) : INotifyPropertyChanged
{
    private bool selected;
    public CloudFile File => file;
    public bool CanSelect => !file.OnlineOnly;
    public string Why => file.OnlineOnly ? "Large, only online" : file.Copies > 0 ? $"Copy, set {file.Copies}" : "Large";
    public bool IsSelected { get => selected; set { selected = value && CanSelect; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed partial class MainViewModel
{
    private readonly CloudCleaner cloudCleaner = new(new ShellRecycler(), CloudDrives.IsOnlineOnly);
    private string cloudStatus = "Looks for large files and identical copies in your OneDrive, Dropbox, Google Drive and iCloud Drive folders.";
    private bool cloudConfirming, cloudActive;
    private CloudFile[] cloudChosen = [];

    public ICommand ScanCloudCommand { get; private set; } = null!;
    public ICommand TickCloudCopiesCommand { get; private set; } = null!;
    public ICommand RemoveCloudFilesCommand { get; private set; } = null!;
    public ICommand ConfirmRemoveCloudFilesCommand { get; private set; } = null!;
    public ICommand CancelRemoveCloudFilesCommand { get; private set; } = null!;
    public ObservableCollection<CloudRow> CloudRows { get; } = [];
    public string CloudStatus { get => cloudStatus; private set => Set(ref cloudStatus, value); }
    public bool CloudConfirming { get => cloudConfirming; private set { Set(ref cloudConfirming, value); PropertyChanged?.Invoke(this, new(nameof(CanTickCloud))); CommandManager.InvalidateRequerySuggested(); } }
    public bool CanTickCloud => !cloudConfirming && !cloudActive;

    private void InitializeCloudCleaning()
    {
        ScanCloudCommand = new AsyncCommand(ScanCloudAsync, () => !IsBusy && !CloudConfirming);
        TickCloudCopiesCommand = new ActionCommand(() =>
        {
            var extra = CloudCleaner.ExtraCopies(CloudRows.Select(row => row.File)).ToHashSet();
            foreach (var row in CloudRows.Where(row => extra.Contains(row.File))) row.IsSelected = true;
            CloudStatus = "Ticked every extra copy, and left one of each. Look through them before you remove anything.";
        }, () => !IsBusy && !CloudConfirming && CloudRows.Any(row => row.File.Copies > 0));
        RemoveCloudFilesCommand = new ActionCommand(AskToRemoveCloudFiles, () => !IsBusy && !CloudConfirming && CloudRows.Any(row => row.CanSelect));
        ConfirmRemoveCloudFilesCommand = new AsyncCommand(RemoveCloudFilesAsync, () => !IsBusy && CloudConfirming);
        CancelRemoveCloudFilesCommand = new ActionCommand(() => { CloudConfirming = false; CloudStatus = "Nothing was removed."; }, () => CloudConfirming);
    }

    private async Task ScanCloudAsync()
    {
        if (IsBusy || CloudConfirming) return;
        CloudRows.Clear();
        var preferences = LoadCleanupPreferences();
        if (preferences.Error != null) { CloudStatus = preferences.Error; return; }
        using var source = new CancellationTokenSource();
        cancellation = source; IsBusy = true; cloudActive = true; CloudStatus = "Finding your cloud folders…";
        try
        {
            var drives = await Task.Run(CloudDrives.Find, source.Token);
            if (drives.Count == 0) { CloudStatus = "No OneDrive, Dropbox, Google Drive or iCloud Drive folder was found on this PC."; return; }
            var scan = await cloudCleaner.ScanAsync(drives, preferences.Items, new Progress<string>(text => { if (cloudActive) CloudStatus = text; }), source.Token);
            foreach (var file in scan.Files) CloudRows.Add(new(file));
            long extra = CloudCleaner.ExtraCopies(scan.Files).Sum(file => file.Bytes);
            int large = scan.Files.Count(file => file.Bytes >= CloudCleaner.LargeFile);
            CloudStatus = string.Join(' ', new[]
            {
                $"Looked in {string.Join(", ", drives.Select(drive => drive.Name).Distinct())}.",
                scan.Files.Count == 0 ? "No large files or copies were found." : $"Extra copies take up {Display.Bytes(extra)}. {large:N0} large files are listed."
            }.Concat(scan.Notes));
        }
        catch (OperationCanceledException) { CloudStatus = "Cancelled. Nothing was removed."; }
        catch (Exception) { CloudStatus = "The scan stopped unexpectedly. Nothing was removed."; }
        finally { cancellation = null; EndCloudWork(); }
    }

    private void AskToRemoveCloudFiles()
    {
        cloudChosen = CloudRows.Where(row => row.IsSelected).Select(row => row.File).ToArray();
        if (CloudCleaner.Refusal(cloudChosen, CloudRows.Select(row => row.File).ToArray()) is { } refusal) { CloudStatus = refusal; return; }
        CloudStatus = $"Remove {cloudChosen.Length:N0} {(cloudChosen.Length == 1 ? "file" : "files")}, {Display.Bytes(cloudChosen.Sum(file => file.Bytes))}? They go to this PC's Recycle Bin, and also disappear from the cloud, your other devices and anyone you share them with.";
        CloudConfirming = true;
    }

    private async Task RemoveCloudFilesAsync()
    {
        if (IsBusy || !CloudConfirming) return;
        using var source = new CancellationTokenSource();
        cancellation = source; IsBusy = true; cloudActive = true; CloudConfirming = false; CloudStatus = "Moving files to the Recycle Bin…";
        try
        {
            var result = await cloudCleaner.CleanAsync(cloudChosen, CloudRows.Select(row => row.File).ToArray(), source.Token);
            CloudStatus = $"Moved {result.Removed:N0} files, {Display.Bytes(result.Bytes)}, to the Recycle Bin." +
                (result.Kept == 0 ? "" : result.Cancelled ? $" You cancelled before the other {result.Kept:N0}." : $" {result.Kept:N0} stayed, because they changed, were in use or had no other copy left.") + " Scan again to see what is left.";
            Event(ActivityArea.CloudCleaning, result.Kept == 0 ? ActivityOutcome.Completed : ActivityOutcome.Partial);
        }
        catch (Exception) { CloudStatus = "Removing stopped unexpectedly. Some files may be in the Recycle Bin. Scan again to see what is left."; Event(ActivityArea.CloudCleaning, ActivityOutcome.Failed); }
        finally { CloudRows.Clear(); cloudChosen = []; cancellation = null; EndCloudWork(); }
    }

    private void EndCloudWork() { cloudActive = false; IsBusy = false; PropertyChanged?.Invoke(this, new(nameof(CanTickCloud))); }
}
