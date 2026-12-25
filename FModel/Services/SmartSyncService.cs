using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.VirtualFileSystem;
using FModel.Settings;
using FModel.ViewModels;
using Serilog;

namespace FModel.Services;

public sealed record ArchiveFolderGroupSummary(
    string FolderGroup,
    int ArchiveCount,
    long TotalBytes,
    bool IsRootGroup);

public sealed record MappingFreshnessCheck(
    bool IsStale,
    string CurrentMappingPath,
    DateTime? CurrentMappingUtc,
    string NewestArchiveName,
    DateTime? NewestArchiveUtc,
    string NewerLocalMappingCandidate);

public sealed record SmartSyncOptions
{
    public required EBulkType BulkTypes { get; init; }
    public required string OutputDirectory { get; init; }
    public string ManifestPathOverride { get; init; }
    public string FolderFilter { get; init; } = string.Empty;
    public IReadOnlyCollection<string> IncludedFolderGroups { get; init; }
    public bool ExcludeSubfolderMods { get; init; } = true;
    public bool IsolatePatchFolder { get; init; } = true;
    public bool DeleteRemovedFiles { get; init; }
    public int Concurrency { get; init; }
}

public sealed record SmartSyncExecutionResult(
    StreamingExportSummary ExportSummary,
    int DeletedOrphanPackages,
    int DeletedOrphanDiskFiles,
    string PatchMirrorDirectory,
    string DiffReportPath,
    string ManifestPath);

public sealed record SeedBaselineResult(
    int DiskFilesScanned,
    int MatchedPackages,
    int TotalBaselinePackages,
    DateTime? NewestDiskExportUtc,
    IReadOnlyList<string> ExcludedNewerArchives,
    TimeSpan Elapsed,
    string ManifestPath);

/// <summary>
/// Generic, game-agnostic cryptographic incremental sync service for any UE4/UE5 game.
/// Diffs mounted VFS packages via ChunkHashIndex (.utoc ChunkHash for package + .ubulk + .uptnl),
/// respects per-game / per-directory manifests + user-chosen archive folder scope,
/// supports timestamp-cutoff baseline seeding to catch pending patches without re-exporting,
/// and exports only Added/Modified items through StreamingExportService.
/// </summary>
public sealed class SmartSyncService
{
    private readonly CUE4ParseViewModel _cue4Parse;
    private readonly AbstractVfsFileProvider _provider;
    private readonly string _projectName;
    private readonly string _gameDirectory;

    public SmartSyncService(CUE4ParseViewModel cue4Parse)
    {
        _cue4Parse = cue4Parse;
        _provider = cue4Parse.Provider;
        _projectName = string.IsNullOrWhiteSpace(_provider.ProjectName) ? "DefaultGame" : _provider.ProjectName;
        _gameDirectory = UserSettings.Default.GameDirectory;
    }

    public SmartSyncService(AbstractVfsFileProvider provider, string projectName, string gameDirectory)
    {
        _provider = provider;
        _projectName = string.IsNullOrWhiteSpace(projectName) ? "DefaultGame" : projectName;
        _gameDirectory = gameDirectory ?? string.Empty;
    }

    public string GetManifestPath(string outputDirectory, string manifestPathOverride = null)
        => !string.IsNullOrWhiteSpace(manifestPathOverride)
            ? manifestPathOverride
            : SmartSyncManifest.GetDefaultPath(_projectName, _gameDirectory, outputDirectory);

    public SmartSyncManifest LoadManifest(string outputDirectory, string manifestPathOverride = null)
    {
        var path = GetManifestPath(outputDirectory, manifestPathOverride);
        return SmartSyncManifest.Load(path, _projectName, _gameDirectory, outputDirectory);
    }

    /// <summary>
    /// Compares the newest game archive timestamp in the selected folder scope against the
    /// active .usmap mapping file (and scans the mapping folder for any newer local .usmap!).
    /// </summary>
    public MappingFreshnessCheck CheckMappingsFreshness(IReadOnlyCollection<string> includedGroups)
    {
        var filter = BuildArchiveFilter(includedGroups, excludeSubfolderFallback: true);
        string newestArchive = null;
        DateTime newestArchiveUtc = DateTime.MinValue;

        foreach (var vfs in _provider.MountedVfs)
        {
            if (!filter(vfs) || string.IsNullOrEmpty(vfs.Path) || !File.Exists(vfs.Path))
                continue;
            var ts = File.GetLastWriteTimeUtc(vfs.Path);
            if (ts > newestArchiveUtc)
            {
                newestArchiveUtc = ts;
                newestArchive = vfs.Name;
            }
        }

        string mappingPath = null;
        var endpoints = UserSettings.Default?.CurrentDir?.Endpoints;
        if (endpoints != null && endpoints.Length > (int) EEndpointType.Mapping)
        {
            var ep = endpoints[(int) EEndpointType.Mapping];
            if (ep.Overwrite && !string.IsNullOrWhiteSpace(ep.FilePath) && File.Exists(ep.FilePath))
                mappingPath = ep.FilePath;
        }

        if (mappingPath == null && Directory.Exists(CacheService.MappingsDirectory))
        {
            mappingPath = Directory.EnumerateFiles(CacheService.MappingsDirectory, "*.usmap")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }

        DateTime? mappingUtc = mappingPath != null && File.Exists(mappingPath)
            ? File.GetLastWriteTimeUtc(mappingPath)
            : null;

        // Check if there is an even newer .usmap sitting in the same folder as the current mapping!
        string newerCandidate = null;
        if (mappingPath != null && mappingUtc.HasValue)
        {
            var mapDir = Path.GetDirectoryName(mappingPath);
            if (!string.IsNullOrEmpty(mapDir) && Directory.Exists(mapDir))
            {
                var newestInDir = Directory.EnumerateFiles(mapDir, "*.usmap")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (newestInDir != null &&
                    !newestInDir.Equals(mappingPath, StringComparison.OrdinalIgnoreCase) &&
                    File.GetLastWriteTimeUtc(newestInDir) > mappingUtc.Value.AddMinutes(5))
                {
                    newerCandidate = newestInDir;
                }
            }
        }

        // Consider stale if newest archive is > 1 hour newer than current .usmap (or no local .usmap found when game has newer candidate)
        var isStale = (mappingUtc.HasValue && newestArchiveUtc > mappingUtc.Value.AddHours(1))
                      || !string.IsNullOrEmpty(newerCandidate);

        return new MappingFreshnessCheck(
            isStale,
            mappingPath,
            mappingUtc,
            newestArchive,
            newestArchiveUtc > DateTime.MinValue ? newestArchiveUtc : null,
            newerCandidate);
    }

    /// <summary>
    /// Discovers every actual archive folder group present in Provider.MountedVfs
    /// (e.g. "Game Archives", "~mods", "DLC", "optional") dynamically for any UE game.
    /// </summary>
    public IReadOnlyList<ArchiveFolderGroupSummary> DiscoverArchiveFolderGroups()
    {
        var groups = new Dictionary<string, (int Count, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        foreach (var vfs in _provider.MountedVfs)
        {
            var group = FileItem.ResolveFolderGroup(vfs.Path, _gameDirectory);
            var (c, b) = groups.GetValueOrDefault(group);
            groups[group] = (c + 1, b + vfs.Length);
        }

        return groups
            .Select(kv => new ArchiveFolderGroupSummary(
                kv.Key,
                kv.Value.Count,
                kv.Value.Bytes,
                string.Equals(kv.Key, FileItem.RootGroupName, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(g => g.IsRootGroup ? 0 : 1)
            .ThenBy(g => g.FolderGroup, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private Func<IAesVfsReader, bool> BuildArchiveFilter(IReadOnlyCollection<string> includedGroups, bool excludeSubfolderFallback)
    {
        if (includedGroups is { Count: > 0 })
        {
            var allowed = new HashSet<string>(includedGroups, StringComparer.OrdinalIgnoreCase);
            return r => allowed.Contains(FileItem.ResolveFolderGroup(r.Path, _gameDirectory));
        }

        if (excludeSubfolderFallback)
            return r => string.Equals(FileItem.ResolveFolderGroup(r.Path, _gameDirectory), FileItem.RootGroupName, StringComparison.OrdinalIgnoreCase);

        return _ => true;
    }

    /// <summary>
    /// Builds a clean dictionary of live game files from MountedVfs in ascending ReadOrder
    /// restricted strictly to the selected archive filter so unselected folders (such as ~mods)
    /// never shadow vanilla game assets.
    /// </summary>
    public Dictionary<string, GameFile> BuildCleanVfsSnapshot(
        Func<IAesVfsReader, bool> includeArchive,
        string folderFilter,
        CancellationToken ct)
    {
        var normalizedFilter = NormalizeFolderFilter(folderFilter);
        var clean = new Dictionary<string, GameFile>(StringComparer.OrdinalIgnoreCase);

        foreach (var vfs in _provider.MountedVfs.OrderBy(v => v.ReadOrder))
        {
            ct.ThrowIfCancellationRequested();
            if (includeArchive != null && !includeArchive(vfs))
                continue;

            foreach (var (_, file) in vfs.Files)
            {
                if (!MatchesFilter(file.Path, normalizedFilter)) continue;
                clean[file.Path] = file;
            }
        }

        return clean;
    }

    public Task<(SmartSyncDiffReport Report, Dictionary<string, GameFile> CleanFiles, SmartSyncManifest Manifest)> AnalyzeDiffAsync(
        SmartSyncOptions options,
        Action<string> statusCallback = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            var archiveFilter = BuildArchiveFilter(options.IncludedFolderGroups, options.ExcludeSubfolderMods);

            statusCallback?.Invoke("Reading .utoc cryptographic chunk hashes...");
            var hashIndex = ChunkHashIndex.Build(_provider, archiveFilter, ct);

            statusCallback?.Invoke("Building clean game VFS snapshot...");
            var allCleanFiles = BuildCleanVfsSnapshot(archiveFilter, options.FolderFilter, ct);

            var primaryLive = new Dictionary<string, GameFile>(allCleanFiles.Count / 2, StringComparer.OrdinalIgnoreCase);
            foreach (var (path, file) in allCleanFiles)
            {
                if (file.IsUePackagePayload) continue;
                primaryLive[path] = file;
            }

            statusCallback?.Invoke($"Comparing {primaryLive.Count:N0} live packages against manifest...");
            var manifest = LoadManifest(options.OutputDirectory, options.ManifestPathOverride);
            var normalizedFilter = NormalizeFolderFilter(options.FolderFilter);

            var added = new List<SmartSyncDiffItem>();
            var modified = new List<SmartSyncDiffItem>();
            var categoryBackfill = new List<SmartSyncDiffItem>();
            var deleted = new List<SmartSyncDiffItem>();

            var unchangedCount = 0;
            long unchangedBytes = 0;
            long totalLiveBytes = 0;
            var requestedMask = (int) options.BulkTypes;

            foreach (var (path, file) in primaryLive)
            {
                ct.ThrowIfCancellationRequested();
                var fp = hashIndex.GetFingerprint(file, allCleanFiles);
                totalLiveBytes += fp.TotalSize;

                if (!manifest.Entries.TryGetValue(path, out var prev))
                {
                    added.Add(new SmartSyncDiffItem(
                        ESmartSyncChangeKind.Added,
                        path,
                        0,
                        fp.TotalSize,
                        string.Empty,
                        fp.ArchiveName,
                        fp.ContentHash,
                        []));
                }
                else if (!string.Equals(prev.ContentHash, fp.ContentHash, StringComparison.OrdinalIgnoreCase))
                {
                    modified.Add(new SmartSyncDiffItem(
                        ESmartSyncChangeKind.Modified,
                        path,
                        prev.Size,
                        fp.TotalSize,
                        prev.ArchiveName,
                        fp.ArchiveName,
                        fp.ContentHash,
                        prev.OutputFiles));
                }
                else
                {
                    var missingCategories = requestedMask & ~prev.SyncedCategories;
                    if (missingCategories != 0 &&
                        (prev.DetectedCategories == 0 || (prev.DetectedCategories & missingCategories) != 0 ||
                         (missingCategories & (int) (EBulkType.Raw | EBulkType.Properties)) != 0))
                    {
                        categoryBackfill.Add(new SmartSyncDiffItem(
                            ESmartSyncChangeKind.CategoryBackfill,
                            path,
                            prev.Size,
                            fp.TotalSize,
                            prev.ArchiveName,
                            fp.ArchiveName,
                            fp.ContentHash,
                            prev.OutputFiles));
                    }
                    else
                    {
                        unchangedCount++;
                        unchangedBytes += fp.TotalSize;
                    }
                }
            }

            long totalBaselineBytes = 0;
            var totalBaselineCount = 0;
            foreach (var (path, prev) in manifest.Entries)
            {
                if (!MatchesFilter(path, normalizedFilter)) continue;
                totalBaselineCount++;
                totalBaselineBytes += prev.Size;

                if (!primaryLive.ContainsKey(path))
                {
                    deleted.Add(new SmartSyncDiffItem(
                        ESmartSyncChangeKind.Deleted,
                        path,
                        prev.Size,
                        0,
                        prev.ArchiveName,
                        string.Empty,
                        string.Empty,
                        prev.OutputFiles));
                }
            }

            sw.Stop();
            var report = new SmartSyncDiffReport
            {
                AnalyzedUtc = DateTime.UtcNow,
                AnalysisDuration = sw.Elapsed,
                ProjectName = _projectName,
                FolderFilter = options.FolderFilter ?? string.Empty,
                RequestedTypes = options.BulkTypes,
                ExcludedSubfolderMods = options.ExcludeSubfolderMods,
                IndexedIoStoreArchives = hashIndex.IndexedArchives,
                IndexedIoStoreChunks = hashIndex.IndexedChunks,
                TotalLivePackages = primaryLive.Count,
                TotalLiveBytes = totalLiveBytes,
                TotalBaselinePackages = totalBaselineCount,
                TotalBaselineBytes = totalBaselineBytes,
                UnchangedCount = unchangedCount,
                UnchangedBytes = unchangedBytes,
                Added = added,
                Modified = modified,
                CategoryBackfill = categoryBackfill,
                Deleted = deleted
            };

            return (report, primaryLive, manifest);
        }, ct);
    }

    public async Task<SmartSyncExecutionResult> ExecuteSyncAsync(
        SmartSyncDiffReport report,
        Dictionary<string, GameFile> cleanLiveFiles,
        SmartSyncManifest manifest,
        SmartSyncOptions options,
        IProgress<StreamingExportProgress> progress = null,
        CancellationToken ct = default)
    {
        var manifestPath = GetManifestPath(options.OutputDirectory, options.ManifestPathOverride);
        var manifestLock = new object();
        var dirtyCounter = 0;
        var requestedMask = (int) options.BulkTypes;

        var itemsToSync = new List<SmartSyncDiffItem>(report.TotalToExportCount);
        itemsToSync.AddRange(report.Added);
        itemsToSync.AddRange(report.Modified);
        itemsToSync.AddRange(report.CategoryBackfill);

        var diffItemLookup = new Dictionary<string, SmartSyncDiffItem>(itemsToSync.Count, StringComparer.OrdinalIgnoreCase);
        var gameFilesToExport = new List<GameFile>(itemsToSync.Count);
        foreach (var item in itemsToSync)
        {
            if (cleanLiveFiles.TryGetValue(item.Path, out var gf))
            {
                diffItemLookup[item.Path] = item;
                gameFilesToExport.Add(gf);
            }
        }

        string patchMirrorDir = null;
        if (options.IsolatePatchFolder && itemsToSync.Count > 0)
        {
            patchMirrorDir = Path.Combine(options.OutputDirectory, $"PatchDiff_{DateTime.Now:yyyy-MM-dd_HHmmss}");
            Directory.CreateDirectory(patchMirrorDir);
        }

        var streamer = _cue4Parse != null
            ? new StreamingExportService(_cue4Parse)
            : new StreamingExportService(_provider);

        var streamOptions = new StreamingExportOptions
        {
            BulkTypes = options.BulkTypes,
            OutputDirectory = options.OutputDirectory,
            PropertiesDirectory = options.OutputDirectory,
            AudioDirectory = options.OutputDirectory,
            PatchMirrorDirectory = patchMirrorDir,
            ExportOptions = UserSettings.GetExportOptions(),
            Concurrency = options.Concurrency,
            TotalExpectedCount = gameFilesToExport.Count
        };

        void StampManifestMetadata()
        {
            manifest.LastSyncUtc = DateTime.UtcNow;
            manifest.LastBulkTypes |= requestedMask;
            manifest.UeVersion = _provider.Versions.Game.ToString();
            manifest.TextureFormat = UserSettings.Default.TextureExportFormat.ToString();
            manifest.MeshFormat = UserSettings.Default.MeshExportFormat.ToString();
            if (options.IncludedFolderGroups is { Count: > 0 })
                manifest.IncludedFolderGroups = options.IncludedFolderGroups.ToList();
        }

        void OnItemCompleted(StreamingItemResult result)
        {
            if (result.Failed) return;
            if (!diffItemLookup.TryGetValue(result.Entry.Path, out var diffItem))
                return;

            var relOutputs = result.OutputFiles
                .Select(f => MakeRelativeToOutput(f, options.OutputDirectory))
                .Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var shouldCheckpoint = false;
            lock (manifestLock)
            {
                if (!manifest.Entries.TryGetValue(result.Entry.Path, out var entry))
                {
                    entry = new SmartSyncEntry();
                    manifest.Entries[result.Entry.Path] = entry;
                }

                if (!string.Equals(entry.ContentHash, diffItem.NewContentHash, StringComparison.OrdinalIgnoreCase))
                {
                    entry.SyncedCategories = 0;
                    entry.OutputFiles.Clear();
                }

                entry.Size = diffItem.NewSize;
                entry.ContentHash = diffItem.NewContentHash;
                entry.ArchiveName = diffItem.NewArchive;
                entry.DetectedCategories |= (int) result.DetectedCategories;
                entry.SyncedCategories |= requestedMask;
                entry.LastSyncedUtc = DateTime.UtcNow;

                foreach (var rel in relOutputs)
                {
                    if (!entry.OutputFiles.Contains(rel, StringComparer.OrdinalIgnoreCase))
                        entry.OutputFiles.Add(rel);
                }

                dirtyCounter++;
                if (dirtyCounter >= 2000)
                {
                    dirtyCounter = 0;
                    shouldCheckpoint = true;
                }
            }

            if (shouldCheckpoint)
            {
                lock (manifestLock)
                {
                    StampManifestMetadata();
                    manifest.SaveAtomic(manifestPath);
                }
            }
        }

        StreamingExportSummary summary;
        try
        {
            summary = await streamer.RunAsync(gameFilesToExport, streamOptions, OnItemCompleted, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            lock (manifestLock)
            {
                StampManifestMetadata();
                manifest.SaveAtomic(manifestPath);
            }
        }

        var deletedPackages = 0;
        var deletedDiskFiles = 0;
        if (!summary.Canceled && options.DeleteRemovedFiles && report.Deleted.Count > 0)
        {
            lock (manifestLock)
            {
                foreach (var del in report.Deleted)
                {
                    if (del.ExistingOutputFiles != null)
                    {
                        foreach (var rel in del.ExistingOutputFiles)
                        {
                            var full = Path.IsPathRooted(rel) ? rel : Path.Combine(options.OutputDirectory, rel);
                            try
                            {
                                if (File.Exists(full))
                                {
                                    File.Delete(full);
                                    deletedDiskFiles++;
                                }
                            }
                            catch (Exception ex)
                            {
                                Log.Warning(ex, "IncrementalSync: failed to delete orphaned file '{File}'", full);
                            }
                        }
                    }

                    if (manifest.Entries.Remove(del.Path))
                        deletedPackages++;
                }

                StampManifestMetadata();
                manifest.SaveAtomic(manifestPath);
            }
        }

        string diffReportPath = null;
        try
        {
            var reportDir = !string.IsNullOrWhiteSpace(patchMirrorDir)
                ? patchMirrorDir
                : Path.Combine(options.OutputDirectory, ".data", "sync", "reports");
            Directory.CreateDirectory(reportDir);
            diffReportPath = Path.Combine(reportDir, $"diff_report_{DateTime.Now:yyyy-MM-dd_HHmmss}.txt");
            await File.WriteAllTextAsync(diffReportPath, report.FormatTextReport(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "IncrementalSync: failed to write diff report");
        }

        return new SmartSyncExecutionResult(summary, deletedPackages, deletedDiskFiles, patchMirrorDir, diffReportPath, manifestPath);
    }

    /// <summary>
    /// Seeds a baseline manifest from an already-exported directory on disk WITHOUT re-exporting unchanged files.
    /// When excludeArchivesNewerThanExport is true, any game archive whose file timestamp is newer than the
    /// newest exported media file on disk is automatically excluded from the baseline — so clicking Analyze Diff
    /// immediately catches and exports ONLY that pending game patch!
    /// </summary>
    public Task<SeedBaselineResult> SeedBaselineFromDiskAsync(
        string outputDirectory,
        EBulkType assumedTypes,
        IReadOnlyCollection<string> includedFolderGroups,
        bool excludeArchivesNewerThanExport,
        Action<string> statusCallback = null,
        CancellationToken ct = default,
        string manifestPathOverride = null)
    {
        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            if (!Directory.Exists(outputDirectory))
                throw new DirectoryNotFoundException($"Output directory does not exist: {outputDirectory}");

            statusCallback?.Invoke("Indexing existing exported files on disk...");
            var diskIndex = new Dictionary<string, List<(string RelPath, EBulkType Kind)>>(StringComparer.OrdinalIgnoreCase);
            var diskFilesScanned = 0;
            DateTime newestDiskExportUtc = DateTime.MinValue;

            foreach (var fullPath in Directory.EnumerateFiles(outputDirectory, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(outputDirectory, fullPath).Replace('\\', '/');

                if (rel.StartsWith(".data/", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("Logs/", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("Backups/", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("Mappings/", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("PatchDiff_", StringComparison.OrdinalIgnoreCase))
                    continue;

                var kind = ClassifyDiskExtension(Path.GetExtension(fullPath));
                if (kind == EBulkType.None) continue;

                diskFilesScanned++;
                var writeUtc = File.GetLastWriteTimeUtc(fullPath);
                if (writeUtc > newestDiskExportUtc)
                    newestDiskExportUtc = writeUtc;

                var normalizedRel = rel.StartsWith("Exports/", StringComparison.OrdinalIgnoreCase)
                    ? rel["Exports/".Length..]
                    : rel;

                var keyWithoutExt = StripExtension(normalizedRel);
                if (!diskIndex.TryGetValue(keyWithoutExt, out var list))
                {
                    list = [];
                    diskIndex[keyWithoutExt] = list;
                }
                list.Add((rel, kind));
            }

            var baseArchiveFilter = BuildArchiveFilter(includedFolderGroups, excludeSubfolderFallback: true);
            var excludedNewerArchives = new List<string>();
            DateTime? cutoffUtc = excludeArchivesNewerThanExport && newestDiskExportUtc > DateTime.MinValue
                ? newestDiskExportUtc
                : null;

            bool BaselineArchiveFilter(IAesVfsReader reader)
            {
                if (!baseArchiveFilter(reader)) return false;
                if (cutoffUtc.HasValue && !string.IsNullOrEmpty(reader.Path) && File.Exists(reader.Path))
                {
                    var archiveTimeUtc = File.GetLastWriteTimeUtc(reader.Path);
                    if (archiveTimeUtc > cutoffUtc.Value)
                    {
                        if (!excludedNewerArchives.Contains(reader.Name, StringComparer.OrdinalIgnoreCase))
                            excludedNewerArchives.Add(reader.Name);
                        return false;
                    }
                }
                return true;
            }

            statusCallback?.Invoke($"Indexed {diskFilesScanned:N0} disk files (newest: {(cutoffUtc.HasValue ? cutoffUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "n/a")}). Reading baseline .utoc hashes...");
            var hashIndex = ChunkHashIndex.Build(_provider, BaselineArchiveFilter, ct);
            var baselineFiles = BuildCleanVfsSnapshot(BaselineArchiveFilter, string.Empty, ct);

            var manifestPath = GetManifestPath(outputDirectory, manifestPathOverride);
            var manifest = new SmartSyncManifest
            {
                ProjectName = _projectName,
                GameDirectory = _gameDirectory,
                OutputDirectory = outputDirectory,
                UeVersion = _provider.Versions.Game.ToString(),
                TextureFormat = UserSettings.Default.TextureExportFormat.ToString(),
                MeshFormat = UserSettings.Default.MeshExportFormat.ToString(),
                IncludedFolderGroups = includedFolderGroups?.ToList() ?? [FileItem.RootGroupName],
                CreatedUtc = DateTime.UtcNow,
                LastSyncUtc = cutoffUtc ?? DateTime.UtcNow,
                LastBulkTypes = (int) assumedTypes
            };

            var totalPrimary = 0;
            var matchedPackages = 0;

            foreach (var (path, file) in baselineFiles)
            {
                ct.ThrowIfCancellationRequested();
                if (file.IsUePackagePayload) continue;
                totalPrimary++;

                var fp = hashIndex.GetFingerprint(file, baselineFiles);
                var lookupKey = file.PathWithoutExtension.Replace('\\', '/').TrimStart('/');
                var entry = new SmartSyncEntry
                {
                    Size = fp.TotalSize,
                    ContentHash = fp.ContentHash,
                    ArchiveName = fp.ArchiveName,
                    SyncedCategories = (int) assumedTypes,
                    LastSyncedUtc = cutoffUtc ?? DateTime.UtcNow
                };

                if (diskIndex.TryGetValue(lookupKey, out var foundFiles))
                {
                    matchedPackages++;
                    var detected = EBulkType.None;
                    foreach (var (relPath, kind) in foundFiles)
                    {
                        detected |= kind;
                        entry.OutputFiles.Add(relPath);
                    }
                    entry.DetectedCategories = (int) detected;
                    entry.SyncedCategories |= (int) detected;
                }

                manifest.Entries[path] = entry;
            }

            statusCallback?.Invoke($"Saving baseline manifest ({totalPrimary:N0} packages tracked, {excludedNewerArchives.Count} newer patch archive(s) left pending)...");
            manifest.SaveAtomic(manifestPath);
            sw.Stop();

            return new SeedBaselineResult(
                diskFilesScanned,
                matchedPackages,
                totalPrimary,
                cutoffUtc,
                excludedNewerArchives,
                sw.Elapsed,
                manifestPath);
        }, ct);
    }

    private static EBulkType ClassifyDiskExtension(string ext)
    {
        return ext.ToLowerInvariant() switch
        {
            ".png" or ".tga" or ".dds" or ".hdr" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".svg" => EBulkType.Textures,
            ".uemodel" or ".psk" or ".pskx" or ".gltf" or ".glb" or ".usd" or ".usda" or ".usdc" => EBulkType.Meshes,
            ".ueanim" or ".psa" => EBulkType.Animations,
            ".wav" or ".ogg" or ".wem" or ".flac" or ".mp3" => EBulkType.Audio,
            ".json" => EBulkType.Properties,
            ".uasset" or ".umap" or ".ubulk" or ".uexp" => EBulkType.Raw,
            _ => EBulkType.None
        };
    }

    private static string StripExtension(string path)
    {
        var dot = path.LastIndexOf('.');
        var slash = path.LastIndexOf('/');
        return dot > slash ? path[..dot] : path;
    }

    private static string NormalizeFolderFilter(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return string.Empty;
        return filter.Trim().Replace('\\', '/').Trim('/');
    }

    private static bool MatchesFilter(string assetPath, string normalizedFilter)
    {
        if (string.IsNullOrEmpty(normalizedFilter)) return true;
        var norm = assetPath.Replace('\\', '/').TrimStart('/');
        return norm.StartsWith(normalizedFilter + "/", StringComparison.OrdinalIgnoreCase)
            || norm.Equals(normalizedFilter, StringComparison.OrdinalIgnoreCase);
    }

    private static string MakeRelativeToOutput(string filePath, string outputDir)
    {
        try
        {
            var rel = Path.GetRelativePath(outputDir, filePath).Replace('\\', '/');
            return rel.StartsWith("..", StringComparison.Ordinal) ? filePath : rel;
        }
        catch
        {
            return filePath;
        }
    }
}
