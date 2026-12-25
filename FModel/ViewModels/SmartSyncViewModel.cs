using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using AdonisUI.Controls;
using CUE4Parse.FileProvider.Objects;
using FModel.Extensions;
using FModel.Framework;
using FModel.Services;
using FModel.Settings;
using FModel.Views.Resources.Controls;
using Serilog;
using MessageBox = AdonisUI.Controls.MessageBox;
using MessageBoxButton = AdonisUI.Controls.MessageBoxButton;
using MessageBoxImage = AdonisUI.Controls.MessageBoxImage;
using MessageBoxResult = AdonisUI.Controls.MessageBoxResult;

namespace FModel.ViewModels;

public sealed record SmartSyncPreviewRow(string Badge, string Path, string SizeDelta, string Archive);

public sealed class ArchiveFolderOption : ViewModel
{
    public string FolderGroup { get; }
    public int ArchiveCount { get; }
    public long TotalBytes { get; }
    public bool IsRootGroup { get; }

    public string DisplayLabel => $"{FolderGroup} ({ArchiveCount:N0} • {StringExtensions.GetReadableSize(TotalBytes)})";

    private readonly Action _onChanged;
    private bool _isIncluded;
    public bool IsIncluded
    {
        get => _isIncluded;
        set
        {
            if (SetProperty(ref _isIncluded, value))
                _onChanged?.Invoke();
        }
    }

    public ArchiveFolderOption(ArchiveFolderGroupSummary summary, Action onChanged)
    {
        FolderGroup = summary.FolderGroup;
        ArchiveCount = summary.ArchiveCount;
        TotalBytes = summary.TotalBytes;
        IsRootGroup = summary.IsRootGroup;
        _isIncluded = summary.IsRootGroup;
        _onChanged = onChanged;
    }

    internal void SetSilently(bool value)
    {
        _isIncluded = value;
        RaisePropertyChanged(nameof(IsIncluded));
    }
}

public sealed class SmartSyncViewModel : ViewModel
{
    private SmartSyncService _service;
    private string _loadedGameDir = string.Empty;
    private int _lastMountedCount = -1;
    private SmartSyncDiffReport _lastReport;
    private Dictionary<string, GameFile> _lastCleanFiles;
    private SmartSyncManifest _lastManifest;
    private CancellationTokenSource _cts;
    private bool _loadingProfile;

    public ObservableCollection<SyncProfile> Profiles { get; } = [];
    public ObservableCollection<ArchiveFolderOption> ArchiveFolderOptions { get; } = [];
    public ObservableCollection<SmartSyncPreviewRow> PreviewRows { get; } = [];

    private SyncProfile _selectedProfile;
    public SyncProfile SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (SetProperty(ref _selectedProfile, value))
            {
                LoadSelectedProfileToFields();
                RaiseCommandStates();
            }
        }
    }

    private string _profileName = string.Empty;
    public string ProfileName
    {
        get => _profileName;
        set { if (SetProperty(ref _profileName, value)) PersistProfileFields(); }
    }

    private string _outputDirectory = string.Empty;
    public string OutputDirectory
    {
        get => _outputDirectory;
        set
        {
            if (SetProperty(ref _outputDirectory, value))
            {
                PersistProfileFields();
                RefreshManifestBanner();
            }
        }
    }

    private string _folderFilter = string.Empty;
    public string FolderFilter
    {
        get => _folderFilter;
        set { if (SetProperty(ref _folderFilter, value)) PersistProfileFields(); }
    }

    private bool _exportTextures = true;
    public bool ExportTextures
    {
        get => _exportTextures;
        set { if (SetProperty(ref _exportTextures, value)) { PersistProfileFields(); RaiseCommandStates(); } }
    }

    private bool _exportMeshes;
    public bool ExportMeshes
    {
        get => _exportMeshes;
        set { if (SetProperty(ref _exportMeshes, value)) { PersistProfileFields(); RaiseCommandStates(); } }
    }

    private bool _exportAudio;
    public bool ExportAudio
    {
        get => _exportAudio;
        set { if (SetProperty(ref _exportAudio, value)) { PersistProfileFields(); RaiseCommandStates(); } }
    }

    private bool _exportAnimations;
    public bool ExportAnimations
    {
        get => _exportAnimations;
        set { if (SetProperty(ref _exportAnimations, value)) { PersistProfileFields(); RaiseCommandStates(); } }
    }

    private bool _exportProperties;
    public bool ExportProperties
    {
        get => _exportProperties;
        set { if (SetProperty(ref _exportProperties, value)) { PersistProfileFields(); RaiseCommandStates(); } }
    }

    private bool _exportRaw;
    public bool ExportRaw
    {
        get => _exportRaw;
        set { if (SetProperty(ref _exportRaw, value)) { PersistProfileFields(); RaiseCommandStates(); } }
    }

    private bool _isolatePatchFolder = true;
    public bool IsolatePatchFolder
    {
        get => _isolatePatchFolder;
        set { if (SetProperty(ref _isolatePatchFolder, value)) PersistProfileFields(); }
    }

    private bool _deleteRemovedFiles;
    public bool DeleteRemovedFiles
    {
        get => _deleteRemovedFiles;
        set { if (SetProperty(ref _deleteRemovedFiles, value)) { PersistProfileFields(); RaiseCommandStates(); } }
    }

    private bool _excludeNewerArchivesOnSeed = true;
    public bool ExcludeNewerArchivesOnSeed
    {
        get => _excludeNewerArchivesOnSeed;
        set { if (SetProperty(ref _excludeNewerArchivesOnSeed, value)) PersistProfileFields(); }
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaisePropertyChanged(nameof(IsIdle));
                RaiseCommandStates();
            }
        }
    }

    public bool IsIdle => !IsBusy;
    public bool HasProfile => SelectedProfile != null;
    public bool CanRunActions => IsIdle && HasProfile && GetSelectedBulkTypes() != EBulkType.None;
    public bool CanExportReport => IsIdle && _lastReport != null;

    private string _manifestBanner = "Create or select a Sync Profile to track incremental exports.";
    public string ManifestBanner
    {
        get => _manifestBanner;
        private set => SetProperty(ref _manifestBanner, value);
    }

    private string _statusMessage = "Ready.";
    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    private string _telemetryText = string.Empty;
    public string TelemetryText
    {
        get => _telemetryText;
        private set => SetProperty(ref _telemetryText, value);
    }

    private double _progressValue;
    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    private bool _isIndeterminate;
    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => SetProperty(ref _isIndeterminate, value);
    }

    private string _unchangedCountText = "—";
    public string UnchangedCountText
    {
        get => _unchangedCountText;
        private set => SetProperty(ref _unchangedCountText, value);
    }

    private string _addedCountText = "—";
    public string AddedCountText
    {
        get => _addedCountText;
        private set => SetProperty(ref _addedCountText, value);
    }

    private string _modifiedCountText = "—";
    public string ModifiedCountText
    {
        get => _modifiedCountText;
        private set => SetProperty(ref _modifiedCountText, value);
    }

    private string _deletedCountText = "—";
    public string DeletedCountText
    {
        get => _deletedCountText;
        private set => SetProperty(ref _deletedCountText, value);
    }

    public void EnsureInitialized()
    {
        var cue4 = ApplicationService.ApplicationView?.CUE4Parse;
        if (cue4?.Provider == null) return;

        var curGameDir = SyncProfileStore.NormalizeDir(UserSettings.Default.GameDirectory);
        var mountedCount = cue4.Provider.MountedVfs.Count;
        var sameGame = _service != null && string.Equals(_loadedGameDir, curGameDir, StringComparison.OrdinalIgnoreCase);

        if (sameGame && _lastMountedCount == mountedCount)
        {
            RefreshManifestBanner();
            return;
        }

        _loadedGameDir = curGameDir;
        _lastMountedCount = mountedCount;
        _service = new SmartSyncService(cue4);

        var prevChecked = SelectedProfile?.IncludedFolderGroups is { Count: > 0 }
            ? new HashSet<string>(SelectedProfile.IncludedFolderGroups, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>([FileItem.RootGroupName], StringComparer.OrdinalIgnoreCase);

        ArchiveFolderOptions.Clear();
        foreach (var group in _service.DiscoverArchiveFolderGroups())
        {
            var opt = new ArchiveFolderOption(group, PersistProfileFields);
            opt.SetSilently(prevChecked.Contains(group.FolderGroup));
            ArchiveFolderOptions.Add(opt);
        }

        if (!sameGame)
        {
            LoadProfilesForCurrentGame();
        }
        else
        {
            RefreshManifestBanner();
            RaiseCommandStates();
        }
    }

    private void LoadProfilesForCurrentGame()
    {
        var cue4 = ApplicationService.ApplicationView?.CUE4Parse;
        var projectName = string.IsNullOrWhiteSpace(cue4?.Provider?.ProjectName) ? "DefaultGame" : cue4.Provider.ProjectName;
        var all = SyncProfileStore.LoadAll();

        Profiles.Clear();
        foreach (var p in all.Where(x => string.Equals(SyncProfileStore.NormalizeDir(x.GameDirectory), _loadedGameDir, StringComparison.OrdinalIgnoreCase)))
            Profiles.Add(p);

        if (Profiles.Count == 0)
        {
            var defaultOut = !string.IsNullOrWhiteSpace(UserSettings.Default.ModelDirectory)
                ? UserSettings.Default.ModelDirectory
                : UserSettings.Default.OutputDirectory;
            var def = new SyncProfile
            {
                Name = $"{projectName} — Textures",
                ProjectName = projectName,
                GameDirectory = _loadedGameDir,
                OutputDirectory = defaultOut,
                IncludedFolderGroups = [FileItem.RootGroupName],
                BulkTypes = (int) EBulkType.Textures
            };
            Profiles.Add(def);
            SaveCurrentGameProfiles();
        }

        SelectedProfile = Profiles[0];
    }

    public SyncProfile CreateProfile(string name = null, string folderFilter = "")
    {
        EnsureInitialized();
        var cue4 = ApplicationService.ApplicationView?.CUE4Parse;
        var projectName = string.IsNullOrWhiteSpace(cue4?.Provider?.ProjectName) ? "DefaultGame" : cue4.Provider.ProjectName;
        var defaultOut = !string.IsNullOrWhiteSpace(UserSettings.Default.ModelDirectory)
            ? UserSettings.Default.ModelDirectory
            : UserSettings.Default.OutputDirectory;

        var profileName = !string.IsNullOrWhiteSpace(name)
            ? name
            : string.IsNullOrWhiteSpace(folderFilter)
                ? $"{projectName} Sync {Profiles.Count + 1}"
                : $"{projectName} — {folderFilter.Trim('/').Split('/').Last()}";

        var profile = new SyncProfile
        {
            Name = profileName,
            ProjectName = projectName,
            GameDirectory = _loadedGameDir,
            OutputDirectory = defaultOut,
            FolderFilter = folderFilter ?? string.Empty,
            IncludedFolderGroups = [FileItem.RootGroupName],
            BulkTypes = (int) EBulkType.Textures
        };

        Profiles.Add(profile);
        SaveCurrentGameProfiles();
        SelectedProfile = profile;
        StatusMessage = $"Created sync profile '{profile.Name}'.";
        return profile;
    }

    public void DeleteSelectedProfile()
    {
        if (IsBusy || SelectedProfile == null) return;
        var victim = SelectedProfile;
        var confirm = MessageBox.Show(
            $"Delete sync profile '{victim.Name}' and its manifest?\n(Exported files on disk will NOT be deleted.)",
            "Delete Sync Profile",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var manifestPath = victim.GetManifestPath();
            if (File.Exists(manifestPath)) File.Delete(manifestPath);
        }
        catch { /* ignore */ }

        Profiles.Remove(victim);
        SaveCurrentGameProfiles();
        SelectedProfile = Profiles.FirstOrDefault();
        InvalidateLastDiff();
        StatusMessage = $"Deleted sync profile '{victim.Name}'.";
    }

    private void LoadSelectedProfileToFields()
    {
        _loadingProfile = true;
        _lastReport = null;
        PreviewRows.Clear();
        UnchangedCountText = AddedCountText = ModifiedCountText = DeletedCountText = "—";

        try
        {
            if (SelectedProfile == null)
            {
                ProfileName = string.Empty;
                OutputDirectory = string.Empty;
                FolderFilter = string.Empty;
                ManifestBanner = "Click + to create a Sync Profile.";
                return;
            }

            ProfileName = SelectedProfile.Name;
            OutputDirectory = SelectedProfile.OutputDirectory;
            FolderFilter = SelectedProfile.FolderFilter;

            var mask = (EBulkType) SelectedProfile.BulkTypes;
            ExportTextures = (mask & EBulkType.Textures) != 0;
            ExportMeshes = (mask & EBulkType.Meshes) != 0;
            ExportAudio = (mask & EBulkType.Audio) != 0;
            ExportAnimations = (mask & EBulkType.Animations) != 0;
            ExportProperties = (mask & EBulkType.Properties) != 0;
            ExportRaw = (mask & EBulkType.Raw) != 0;

            IsolatePatchFolder = SelectedProfile.IsolatePatchFolder;
            DeleteRemovedFiles = SelectedProfile.DeleteRemovedFiles;
            ExcludeNewerArchivesOnSeed = SelectedProfile.ExcludeNewerArchivesOnSeed;

            var savedGroups = new HashSet<string>(
                SelectedProfile.IncludedFolderGroups is { Count: > 0 } ? SelectedProfile.IncludedFolderGroups : [FileItem.RootGroupName],
                StringComparer.OrdinalIgnoreCase);
            foreach (var opt in ArchiveFolderOptions)
                opt.SetSilently(savedGroups.Contains(opt.FolderGroup));
        }
        finally
        {
            _loadingProfile = false;
        }

        RefreshManifestBanner();
    }

    private void PersistProfileFields()
    {
        if (_loadingProfile || SelectedProfile == null) return;
        SelectedProfile.Name = ProfileName;
        SelectedProfile.OutputDirectory = OutputDirectory;
        SelectedProfile.FolderFilter = FolderFilter;
        SelectedProfile.BulkTypes = (int) GetSelectedBulkTypes();
        SelectedProfile.IsolatePatchFolder = IsolatePatchFolder;
        SelectedProfile.DeleteRemovedFiles = DeleteRemovedFiles;
        SelectedProfile.ExcludeNewerArchivesOnSeed = ExcludeNewerArchivesOnSeed;
        if (ArchiveFolderOptions.Count > 0)
            SelectedProfile.IncludedFolderGroups = GetSelectedFolderGroups().ToList();
        InvalidateLastDiff();
        SaveCurrentGameProfiles();
    }

    private void InvalidateLastDiff()
    {
        _lastReport = null;
        _lastCleanFiles = null;
        _lastManifest = null;
        PreviewRows.Clear();
        RaiseCommandStates();
    }

    private void SaveCurrentGameProfiles()
    {
        var others = SyncProfileStore.LoadAll()
            .Where(x => !string.Equals(SyncProfileStore.NormalizeDir(x.GameDirectory), _loadedGameDir, StringComparison.OrdinalIgnoreCase))
            .ToList();
        others.AddRange(Profiles);
        SyncProfileStore.SaveAll(others);
    }

    public EBulkType GetSelectedBulkTypes()
    {
        var mask = EBulkType.None;
        if (ExportTextures) mask |= EBulkType.Textures;
        if (ExportMeshes) mask |= EBulkType.Meshes;
        if (ExportAudio) mask |= EBulkType.Audio;
        if (ExportAnimations) mask |= EBulkType.Animations;
        if (ExportProperties) mask |= EBulkType.Properties;
        if (ExportRaw) mask |= EBulkType.Raw;
        return mask;
    }

    public IReadOnlyList<string> GetSelectedFolderGroups()
        => ArchiveFolderOptions.Where(x => x.IsIncluded).Select(x => x.FolderGroup).ToList();

    public void RefreshManifestBanner()
    {
        if (SelectedProfile == null || _service == null) return;
        try
        {
            var path = SelectedProfile.GetManifestPath();
            if (!File.Exists(path))
            {
                ManifestBanner = "Not synced yet — click Sync for initial export, or Adopt Existing Folder if already exported.";
                return;
            }

            var header = SmartSyncManifest.ReadHeaderSummary(path);
            if (header.HasValue)
            {
                var h = header.Value;
                var lastSync = h.LastSyncUtc == default ? "Never" : h.LastSyncUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                var sizeMb = h.FileSizeBytes / (1024.0 * 1024.0);
                var trackedBytes = h.TotalTrackedBytes >= 0 ? h.TotalTrackedBytes : SelectedProfile.LastTrackedBytes;
                var bytesPart = trackedBytes > 0 ? $" ({StringExtensions.GetReadableSize(trackedBytes)})" : string.Empty;
                ManifestBanner = $"Tracked: {h.EntryCount:N0} packages{bytesPart}  •  Last Sync: {lastSync}  •  Manifest: {sizeMb:F1} MB";
                return;
            }

            var fallbackSizeMb = new FileInfo(path).Length / (1024.0 * 1024.0);
            ManifestBanner = $"Manifest ready ({fallbackSizeMb:F1} MB) — click Check Diff to inspect.";
        }
        catch (Exception ex)
        {
            ManifestBanner = $"Manifest error: {ex.Message}";
        }
    }

    public async Task<bool> CheckDiffAsync()
    {
        EnsureInitialized();
        if (IsBusy || SelectedProfile == null || _service == null) return false;
        if (ApplicationService.ApplicationView?.CUE4Parse?.Provider?.MountedVfs.Count is null or 0)
        {
            StatusMessage = "Load game archives in the Archives tab before checking diff.";
            return false;
        }
        var bulk = GetSelectedBulkTypes();
        var groups = GetSelectedFolderGroups();
        if (bulk == EBulkType.None || groups.Count == 0)
        {
            StatusMessage = "Select at least one archive folder and asset type.";
            return false;
        }

        IsBusy = true;
        IsIndeterminate = true;
        ProgressValue = 0;
        TelemetryText = string.Empty;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        try
        {
            var opts = BuildOptions(bulk, groups);
            var (report, cleanFiles, manifest) = await _service.AnalyzeDiffAsync(
                opts,
                msg => Application.Current?.Dispatcher.InvokeAsync(() => StatusMessage = msg),
                _cts.Token);

            _lastReport = report;
            _lastCleanFiles = cleanFiles;
            _lastManifest = manifest;

            UnchangedCountText = $"{report.UnchangedCount:N0}";
            AddedCountText = $"+{report.Added.Count:N0} ({StringExtensions.GetReadableSize(report.AddedBytes)})";
            ModifiedCountText = $"~{report.Modified.Count:N0} ({SmartSyncDiffReport.FormatSignedBytes(report.ModifiedNetDeltaBytes)})";
            DeletedCountText = $"-{report.Deleted.Count:N0}";

            PopulatePreviewRows(report);

            StatusMessage = report.TotalToExportCount == 0 && report.Deleted.Count == 0
                ? $"Up to date! 0 changes across {report.TotalLivePackages:N0} packages ({report.AnalysisDuration.TotalSeconds:F2}s)."
                : $"Found {report.TotalToExportCount:N0} package(s) to sync across {report.TotalLivePackages:N0} total ({report.AnalysisDuration.TotalSeconds:F2}s).";
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Diff canceled.";
            return false;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Sync diff failed");
            StatusMessage = $"Diff error: {ex.Message}";
            return false;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsIndeterminate = false;
            IsBusy = false;
            RaiseCommandStates();
        }
    }

    public async Task SyncNowAsync()
    {
        EnsureInitialized();
        if (IsBusy || SelectedProfile == null || _service == null) return;
        if (ApplicationService.ApplicationView?.CUE4Parse?.Provider?.MountedVfs.Count is null or 0)
        {
            StatusMessage = "Load game archives in the Archives tab before syncing.";
            return;
        }
        var bulk = GetSelectedBulkTypes();
        var groups = GetSelectedFolderGroups();
        if (bulk == EBulkType.None || groups.Count == 0)
        {
            StatusMessage = "Select at least one archive folder and asset type.";
            return;
        }

        // 1. Pre-flight .usmap freshness check (prompts if game updated more recently than .usmap!)
        var freshness = _service.CheckMappingsFreshness(groups);
        if (freshness.IsStale)
        {
            if (!string.IsNullOrEmpty(freshness.NewerLocalMappingCandidate))
            {
                var candName = Path.GetFileName(freshness.NewerLocalMappingCandidate);
                var curName = Path.GetFileName(freshness.CurrentMappingPath);
                var choice = MessageBox.Show(
                    $"A newer mapping file was found in your mappings folder:\n\n  Newer:   {candName}\n  Current: {curName}\n\nSwitch to the newer .usmap and reload mappings before syncing?",
                    "Newer Mapping File Detected",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (choice == MessageBoxResult.Cancel) return;
                if (choice == MessageBoxResult.Yes)
                {
                    var ep = UserSettings.Default.CurrentDir.Endpoints[(int) EEndpointType.Mapping];
                    ep.Overwrite = true;
                    ep.FilePath = freshness.NewerLocalMappingCandidate;
                    UserSettings.Save();
                    StatusMessage = $"Reloading mappings from {candName}...";
                    await ApplicationService.ApplicationView.CUE4Parse.InitMappings(true);
                }
            }
            else if (freshness.NewestArchiveUtc.HasValue && freshness.CurrentMappingUtc.HasValue)
            {
                var choice = MessageBox.Show(
                    $"Game archive '{freshness.NewestArchiveName}' ({freshness.NewestArchiveUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}) is newer than your mapping file '{Path.GetFileName(freshness.CurrentMappingPath)}' ({freshness.CurrentMappingUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}).\n\nContinue syncing with your current mappings?",
                    "Mapping File May Be Outdated",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (choice != MessageBoxResult.Yes) return;
            }
        }

        // 2. Analyze diff automatically if not already analyzed
        if (_lastReport == null)
        {
            var ok = await CheckDiffAsync();
            if (!ok || _lastReport == null) return;
        }

        if (_lastReport.TotalToExportCount == 0 && (!DeleteRemovedFiles || _lastReport.Deleted.Count == 0))
            return;

        IsBusy = true;
        IsIndeterminate = false;
        ProgressValue = 0;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        try
        {
            var opts = BuildOptions(bulk, groups);
            var progress = new Progress<StreamingExportProgress>(p =>
            {
                Application.Current?.Dispatcher.InvokeAsync(() =>
                {
                    ProgressValue = p.TotalExpected > 0 ? Math.Min(1.0, (double) p.Processed / p.TotalExpected) : 1.0;
                    var etaStr = p.ItemsPerSecond > 0.1 && p.TotalExpected > p.Processed
                        ? TimeSpan.FromSeconds((p.TotalExpected - p.Processed) / p.ItemsPerSecond).ToString(@"hh\:mm\:ss")
                        : "--:--";
                    StatusMessage = $"Syncing {p.Processed:N0} / {p.TotalExpected:N0}  •  {p.ExportedFiles:N0} exported  •  {p.SkippedAssets:N0} skipped";
                    TelemetryText = $"{p.ItemsPerSecond:F0} pkg/s  |  {p.WorkingSetMb:F0} MB RAM  |  ETA {etaStr}  |  {p.CurrentPath}";
                });
            });

            var result = await _service.ExecuteSyncAsync(_lastReport, _lastCleanFiles, _lastManifest, opts, progress, _cts.Token);
            ProgressValue = result.ExportSummary.Canceled ? ProgressValue : 1.0;

            SelectedProfile.LastSyncUtc = DateTime.UtcNow;
            SelectedProfile.LastTrackedCount = _lastManifest.Entries.Count;
            SelectedProfile.LastTrackedBytes = _lastManifest.TotalTrackedBytes();
            SaveCurrentGameProfiles();

            var summary = result.ExportSummary.Canceled
                ? $"Canceled & checkpoint saved ({result.ExportSummary.Processed:N0} processed, {result.ExportSummary.ExportedFiles:N0} files)."
                : $"Synced {result.ExportSummary.ExportedFiles:N0} files in {result.ExportSummary.Elapsed.TotalSeconds:F1}s ({result.ExportSummary.FailedAssets:N0} failed)" +
                  (result.DeletedOrphanDiskFiles > 0 ? $", {result.DeletedOrphanDiskFiles:N0} removed." : ".");

            StatusMessage = summary;
            TelemetryText = !string.IsNullOrEmpty(result.PatchMirrorDirectory)
                ? $"Patch Mirror: {result.PatchMirrorDirectory}"
                : $"Manifest: {result.ManifestPath}";

            FLogger.Append(ELog.Information, () =>
            {
                FLogger.Text($"[Sync: {SelectedProfile.Name}] {summary} ", Constants.WHITE);
                if (!string.IsNullOrEmpty(result.PatchMirrorDirectory))
                    FLogger.Link("Open PatchDiff", result.PatchMirrorDirectory, true);
            });

            RefreshManifestBanner();
            _lastReport = null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Sync execution failed");
            StatusMessage = $"Sync error: {ex.Message}";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsBusy = false;
            RaiseCommandStates();
        }
    }

    public async Task AdoptExistingFolderAsync()
    {
        EnsureInitialized();
        if (IsBusy || SelectedProfile == null || _service == null) return;
        if (ApplicationService.ApplicationView?.CUE4Parse?.Provider?.MountedVfs.Count is null or 0)
        {
            StatusMessage = "Load game archives in the Archives tab before adopting an existing folder.";
            return;
        }
        var bulk = GetSelectedBulkTypes();
        var groups = GetSelectedFolderGroups();
        if (bulk == EBulkType.None || groups.Count == 0)
        {
            StatusMessage = "Select asset types & archive folders first.";
            return;
        }

        IsBusy = true;
        IsIndeterminate = true;
        ProgressValue = 0;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        try
        {
            var result = await _service.SeedBaselineFromDiskAsync(
                OutputDirectory,
                bulk,
                groups,
                ExcludeNewerArchivesOnSeed,
                msg => Application.Current?.Dispatcher.InvokeAsync(() => StatusMessage = msg),
                _cts.Token,
                SelectedProfile.GetManifestPath());

            var patchNote = result.ExcludedNewerArchives.Count > 0
                ? $" Left {result.ExcludedNewerArchives.Count} newer patch archive(s) pending ({string.Join(", ", result.ExcludedNewerArchives.Take(2))}) — click Sync to export ONLY that patch!"
                : " Baseline saved.";

            StatusMessage = $"Adopted {result.MatchedPackages:N0} packages ({result.DiskFilesScanned:N0} disk files) in {result.Elapsed.TotalSeconds:F1}s.{patchNote}";
            TelemetryText = $"Manifest: {result.ManifestPath}";
            RefreshManifestBanner();
            _lastReport = null;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Baseline adoption canceled.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Adopt existing folder failed");
            StatusMessage = $"Adopt error: {ex.Message}";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsIndeterminate = false;
            IsBusy = false;
            RaiseCommandStates();
        }
    }

    public void ExportDiffReport()
    {
        if (_lastReport == null) return;
        try
        {
            var dir = Path.Combine(OutputDirectory, ".data", "sync", "reports");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"diff_report_{DateTime.Now:yyyy-MM-dd_HHmmss}.txt");
            File.WriteAllText(path, _lastReport.FormatTextReport());
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not export report: {ex.Message}";
        }
    }

    public void Cancel()
    {
        _cts?.Cancel();
        StatusMessage = "Canceling & saving checkpoint...";
    }

    private void PopulatePreviewRows(SmartSyncDiffReport report)
    {
        PreviewRows.Clear();
        const int maxPreview = 300;
        var added = 0;

        foreach (var item in report.Modified.OrderByDescending(x => Math.Abs(x.NewSize - x.PreviousSize)))
        {
            if (added++ >= maxPreview) break;
            var delta = item.NewSize - item.PreviousSize;
            PreviewRows.Add(new SmartSyncPreviewRow("MOD", item.Path,
                $"{StringExtensions.GetReadableSize(item.PreviousSize)} → {StringExtensions.GetReadableSize(item.NewSize)} ({SmartSyncDiffReport.FormatSignedBytes(delta)})",
                item.NewArchive));
        }

        foreach (var item in report.Added.OrderByDescending(x => x.NewSize))
        {
            if (added++ >= maxPreview) break;
            PreviewRows.Add(new SmartSyncPreviewRow("NEW", item.Path, "+" + StringExtensions.GetReadableSize(item.NewSize), item.NewArchive));
        }

        foreach (var item in report.Deleted.OrderByDescending(x => x.PreviousSize))
        {
            if (added++ >= maxPreview) break;
            PreviewRows.Add(new SmartSyncPreviewRow("DEL", item.Path, "-" + StringExtensions.GetReadableSize(item.PreviousSize), item.PreviousArchive));
        }
    }

    private SmartSyncOptions BuildOptions(EBulkType bulk, IReadOnlyList<string> groups) => new()
    {
        BulkTypes = bulk,
        OutputDirectory = OutputDirectory,
        ManifestPathOverride = SelectedProfile?.GetManifestPath(),
        FolderFilter = FolderFilter,
        IncludedFolderGroups = groups,
        ExcludeSubfolderMods = !groups.Any(g => !string.Equals(g, FileItem.RootGroupName, StringComparison.OrdinalIgnoreCase)),
        IsolatePatchFolder = IsolatePatchFolder,
        DeleteRemovedFiles = DeleteRemovedFiles
    };

    private void RaiseCommandStates()
    {
        RaisePropertyChanged(nameof(HasProfile));
        RaisePropertyChanged(nameof(CanRunActions));
        RaisePropertyChanged(nameof(CanExportReport));
    }
}
