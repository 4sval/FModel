using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Fmod;
using CUE4Parse.UE4.Assets.Exports.GeometryCollection;
using CUE4Parse.UE4.Assets.Exports.HairStrands;
using CUE4Parse.UE4.Assets.Exports.Houdini;
using CUE4Parse.UE4.Assets.Exports.Paper2D;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Exports.Wwise;
using CUE4Parse.GameTypes.Nascar.Assets.Exports;
using CUE4Parse.GameTypes.SMG.UE4.Assets.Exports.Wwise;
using CUE4Parse.UE4.Criware.Readers;
using CUE4Parse.UE4.FMod;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.Wwise;
using CUE4Parse.Utils;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Exporters;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Sounds;
using FModel.Settings;
using FModel.ViewModels;
using Newtonsoft.Json;
using Serilog;

namespace FModel.Services;

public sealed record StreamingExportOptions
{
    public required EBulkType BulkTypes { get; init; }
    public required string OutputDirectory { get; init; }
    public string PropertiesDirectory { get; init; }
    public string AudioDirectory { get; init; }
    public string PatchMirrorDirectory { get; init; }
    public ExportOptions ExportOptions { get; init; }
    public int Concurrency { get; init; }
    public int QueueCapacity { get; init; } = 1024;
    public int TotalExpectedCount { get; init; }
}

public sealed record StreamingItemResult(
    GameFile Entry,
    EBulkType DetectedCategories,
    IReadOnlyList<string> OutputFiles,
    bool Exported,
    bool Failed,
    string ErrorMessage = null);

public sealed record StreamingExportProgress(
    int Scanned,
    int Processed,
    int TotalExpected,
    int ExportedAssets,
    int ExportedFiles,
    int SkippedAssets,
    int FailedAssets,
    double ItemsPerSecond,
    double WorkingSetMb,
    string CurrentPath);

public sealed record StreamingExportSummary(
    int Processed,
    int ExportedAssets,
    int ExportedFiles,
    int SkippedAssets,
    int FailedAssets,
    TimeSpan Elapsed,
    bool Canceled);

/// <summary>
/// Bounded producer-consumer streaming exporter built on System.Threading.Channels.
/// Consumer workers begin decoding and writing assets on item #1 while scanning continues,
/// keeping CPU cores and NVMe I/O saturated while bounding live UPackage/UObject memory.
/// </summary>
public sealed class StreamingExportService
{
    private readonly CUE4ParseViewModel _cue4Parse;
    private readonly AbstractVfsFileProvider _provider;

    public StreamingExportService(CUE4ParseViewModel cue4Parse)
    {
        _cue4Parse = cue4Parse;
        _provider = cue4Parse.Provider;
    }

    public StreamingExportService(AbstractVfsFileProvider provider)
    {
        _provider = provider;
    }

    public static int ResolveConcurrency(int requested)
    {
        if (requested > 0)
            return Math.Clamp(requested, 1, Math.Max(1, Environment.ProcessorCount * 2));
        if (UserSettings.Default?.StreamingExportConcurrency > 0)
            return Math.Clamp(UserSettings.Default.StreamingExportConcurrency, 1, Math.Max(1, Environment.ProcessorCount * 2));
        return Math.Max(1, Environment.ProcessorCount);
    }

    public static int CountFolderAssets(TreeItem folder)
    {
        var count = folder.AssetsList.Assets.Count;
        foreach (var child in folder.Folders)
            count += CountFolderAssets(child);
        return count;
    }

    public static IEnumerable<GameFile> EnumerateFolderAssets(TreeItem folder)
    {
        foreach (var entry in folder.AssetsList.Assets)
            yield return entry.Asset;

        foreach (var child in folder.Folders)
        {
            foreach (var asset in EnumerateFolderAssets(child))
                yield return asset;
        }
    }

    public async Task<StreamingExportSummary> RunAsync(
        IEnumerable<GameFile> source,
        StreamingExportOptions options,
        Action<StreamingItemResult> onItemCompleted = null,
        IProgress<StreamingExportProgress> progress = null,
        CancellationToken ct = default)
    {
        var concurrency = ResolveConcurrency(options.Concurrency);
        var queueCapacity = Math.Max(concurrency * 32, options.QueueCapacity);
        var exportOptions = options.ExportOptions ?? UserSettings.GetExportOptions();
        var outputDir = options.OutputDirectory;
        var propertiesDir = string.IsNullOrWhiteSpace(options.PropertiesDirectory) ? outputDir : options.PropertiesDirectory;
        var audioDir = string.IsNullOrWhiteSpace(options.AudioDirectory) ? outputDir : options.AudioDirectory;

        Directory.CreateDirectory(outputDir);
        if (!string.IsNullOrWhiteSpace(options.PatchMirrorDirectory))
            Directory.CreateDirectory(options.PatchMirrorDirectory);

        var channel = Channel.CreateBounded<GameFile>(new BoundedChannelOptions(queueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = false
        });

        var sw = Stopwatch.StartNew();
        var scanned = 0;
        var processed = 0;
        var exportedAssets = 0;
        var exportedFiles = 0;
        var skippedAssets = 0;
        var failedAssets = 0;
        string currentPath = string.Empty;
        long lastProgressTick = 0;
        long lastGcCheckProcessed = 0;

        var totalMemBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var softGcThresholdBytes = Math.Clamp((long) (totalMemBytes * 0.25), 2L * 1024 * 1024 * 1024, 6L * 1024 * 1024 * 1024);

        void ReportProgress(bool force)
        {
            if (progress == null) return;
            var now = sw.ElapsedMilliseconds;
            var prev = Interlocked.Read(ref lastProgressTick);
            if (!force && now - prev < 120) return;
            if (!force && Interlocked.CompareExchange(ref lastProgressTick, now, prev) != prev) return;

            var procCount = Volatile.Read(ref processed);
            var elapsedSec = Math.Max(0.001, sw.Elapsed.TotalSeconds);
            var workingSetMb = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);
            progress.Report(new StreamingExportProgress(
                Volatile.Read(ref scanned),
                procCount,
                options.TotalExpectedCount,
                Volatile.Read(ref exportedAssets),
                Volatile.Read(ref exportedFiles),
                Volatile.Read(ref skippedAssets),
                Volatile.Read(ref failedAssets),
                procCount / elapsedSec,
                workingSetMb,
                Volatile.Read(ref currentPath)));
        }

        // Producer: streams GameFile pointers into bounded channel immediately (zero upfront parsing)
        var producer = Task.Run(async () =>
        {
            try
            {
                foreach (var entry in source)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry == null || entry.IsUePackagePayload)
                        continue;

                    Interlocked.Increment(ref scanned);
                    await channel.Writer.WriteAsync(entry, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }, ct);

        // Consumers: N parallel workers decode & write to disk immediately as items arrive
        var consumers = new Task[concurrency];
        for (var w = 0; w < concurrency; w++)
        {
            consumers[w] = Task.Run(async () =>
            {
                await foreach (var entry in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    ct.ThrowIfCancellationRequested();
                    Volatile.Write(ref currentPath, entry.Path);

                    StreamingItemResult itemResult;
                    try
                    {
                        itemResult = await ProcessEntryAsync(entry, options, exportOptions, outputDir, propertiesDir, audioDir, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Streaming export failed for '{Path}'", entry.Path);
                        itemResult = new StreamingItemResult(entry, EBulkType.None, [], false, true, ex.Message);
                    }

                    var done = Interlocked.Increment(ref processed);
                    if (itemResult.Failed)
                    {
                        Interlocked.Increment(ref failedAssets);
                    }
                    else if (itemResult.Exported)
                    {
                        Interlocked.Increment(ref exportedAssets);
                        Interlocked.Add(ref exportedFiles, itemResult.OutputFiles.Count);
                    }
                    else
                    {
                        Interlocked.Increment(ref skippedAssets);
                    }

                    onItemCompleted?.Invoke(itemResult);
                    ReportProgress(false);

                    // Non-stalling memory hygiene: only nudge GC if heap actually climbs past 25% RAM (2–6 GB)
                    if (done - Interlocked.Read(ref lastGcCheckProcessed) >= 1500)
                    {
                        if (Interlocked.Exchange(ref lastGcCheckProcessed, done) <= done - 1500 &&
                            GC.GetTotalMemory(false) > softGcThresholdBytes)
                        {
                            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
                        }
                    }
                }
            }, ct);
        }

        var canceled = false;
        try
        {
            await Task.WhenAll(consumers.Prepend(producer)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        finally
        {
            sw.Stop();
            ReportProgress(true);
        }

        return new StreamingExportSummary(
            Volatile.Read(ref processed),
            Volatile.Read(ref exportedAssets),
            Volatile.Read(ref exportedFiles),
            Volatile.Read(ref skippedAssets),
            Volatile.Read(ref failedAssets),
            sw.Elapsed,
            canceled);
    }

    private async Task<StreamingItemResult> ProcessEntryAsync(
        GameFile entry,
        StreamingExportOptions options,
        ExportOptions exportOptions,
        string outputDir,
        string propertiesDir,
        string audioDir,
        CancellationToken ct)
    {
        var requested = options.BulkTypes;
        var writtenPaths = new List<string>();
        var detected = EBulkType.None;
        var anyFailed = false;
        string firstError = null;

        // 1. Raw data export (writes .uasset/.ubulk/.uexp/.uptnl or arbitrary raw files directly)
        if (HasFlag(requested, EBulkType.Raw))
        {
            detected |= EBulkType.Raw;
            var rawSession = new ExportSession { MaxDegreeOfParallelism = 1 };
            rawSession.Add(new RawDataExporter(entry, _provider));
            var rawResults = await rawSession.RunAsync(outputDir, exportOptions, null, ct).ConfigureAwait(false);
            foreach (var r in rawResults)
            {
                if (r.Success && r.DiskFilePaths is { Count: > 0 })
                    writtenPaths.AddRange(r.DiskFilePaths);
                else if (!r.Success)
                {
                    anyFailed = true;
                    firstError ??= r.Error?.Message;
                }
            }
        }

        var ext = entry.Extension.ToLowerInvariant();
        if (ext is "uasset" or "umap")
        {
            var needPackage = HasAnyFlag(requested,
                EBulkType.Properties | EBulkType.Textures | EBulkType.Meshes |
                EBulkType.Animations | EBulkType.Worlds | EBulkType.Audio | EBulkType.EmbeddedFiles);

            if (needPackage)
            {
                if (!_provider.TryLoadPackage(entry, out var pkg) || pkg is not AbstractUePackage uePkg)
                {
                    return new StreamingItemResult(entry, detected, writtenPaths, writtenPaths.Count > 0, anyFailed, firstError);
                }

                // Properties JSON
                if (HasFlag(requested, EBulkType.Properties))
                {
                    detected |= EBulkType.Properties;
                    var jsonPath = BuildOutputPath(propertiesDir, entry.PathWithoutExtension, "json");
                    Directory.CreateDirectory(Path.GetDirectoryName(jsonPath)!);
                    var json = JsonConvert.SerializeObject(pkg.GetExports(), Formatting.Indented);
                    await File.WriteAllTextAsync(jsonPath, json, ct).ConfigureAwait(false);
                    writtenPaths.Add(jsonPath);
                }

                var needExports = HasAnyFlag(requested,
                    EBulkType.Textures | EBulkType.Meshes | EBulkType.Animations |
                    EBulkType.Worlds | EBulkType.Audio | EBulkType.EmbeddedFiles);

                if (needExports)
                {
                    ExportSession localSession = null;
                    for (var i = 0; i < pkg.ExportMapLength; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var pointer = new FPackageIndex(pkg, i + 1).ResolvedObject;
                        if (pointer?.Object is null) continue;

                        // Cheap class-only classification BEFORE deserializing heavy bulk/object data!
                        var dummy = uePkg.ConstructObject(pointer.Class, pkg);
                        if (dummy is null) continue;

                        var category = ClassifyDummyObject(dummy, _provider.Versions.Game);
                        if (category == EBulkType.None) continue;

                        detected |= category;
                        if ((category & requested) == 0) continue;

                        var obj = pointer.Object.Value;
                        if (obj is null) continue;

                        if (category == EBulkType.Audio)
                        {
                            ExtractAudioObject(obj, entry, audioDir, writtenPaths, ct);
                        }
                        else if (category == EBulkType.EmbeddedFiles)
                        {
                            if (EmbeddedFilesDto.Supports(dummy) && new EmbeddedFilesDto(obj).Files.Count > 0)
                            {
                                localSession ??= new ExportSession { MaxDegreeOfParallelism = 1 };
                                localSession.Add(obj);
                            }
                        }
                        else
                        {
                            localSession ??= new ExportSession { MaxDegreeOfParallelism = 1 };
                            try
                            {
                                localSession.Add(obj);
                            }
                            catch (NotSupportedException)
                            {
                                // Ignore non-exportable subtype
                            }
                        }
                    }

                    if (localSession is { TotalQueued: > 0 })
                    {
                        var results = await localSession.RunAsync(outputDir, exportOptions, null, ct).ConfigureAwait(false);
                        foreach (var r in results)
                        {
                            if (r.Success && r.DiskFilePaths is { Count: > 0 })
                                writtenPaths.AddRange(r.DiskFilePaths);
                            else if (!r.Success)
                            {
                                var msg = r.Error?.Message ?? string.Empty;
                                // Treat unexportable/empty-mip cooked textures as non-fatal skips rather than permanent retry failures
                                var isUnexportableStub = msg.Contains("Format produced no files", StringComparison.OrdinalIgnoreCase)
                                    || msg.Contains("no valid bulk data", StringComparison.OrdinalIgnoreCase)
                                    || msg.Contains("Failed to decode texture mip", StringComparison.OrdinalIgnoreCase)
                                    || msg.Contains("not supported", StringComparison.OrdinalIgnoreCase);
                                if (!isUnexportableStub)
                                {
                                    anyFailed = true;
                                    firstError ??= msg;
                                }
                            }
                        }
                    }
                }
            }
        }
        else if (ext is "png" or "jpg" or "bmp" or "svg" && HasFlag(requested, EBulkType.Textures))
        {
            detected |= EBulkType.Textures;
            var data = _provider.SaveAsset(entry);
            var outPath = BuildOutputPath(outputDir, entry.PathWithoutExtension, ext);
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            await File.WriteAllBytesAsync(outPath, data, ct).ConfigureAwait(false);
            writtenPaths.Add(outPath);
        }
        else if (ext is "wem" or "wav" or "ogg" or "flac" or "at9" or "xvag" && HasFlag(requested, EBulkType.Audio))
        {
            detected |= EBulkType.Audio;
            var data = _provider.SaveAsset(entry);
            var saved = SaveAudioBytes(audioDir, entry.PathWithoutExtension, ext, data);
            if (saved != null) writtenPaths.Add(saved);
        }
        else if (ext is "bnk" or "pck" && HasFlag(requested, EBulkType.Audio) && _cue4Parse != null)
        {
            detected |= EBulkType.Audio;
            var archive = entry.CreateReader();
            var wwise = new WwiseReader(new FWwiseArchive(archive), new WwiseGameFileSource(entry));
            foreach (var media in _cue4Parse.WwiseProvider.ExtractBankSounds(wwise))
            {
                var saved = SaveAudioBytes(audioDir, media.OutputPath, media.Extension, media.Data?.GetData() ?? []);
                if (saved != null) writtenPaths.Add(saved);
            }
        }
        else if (ext is "bank" && HasFlag(requested, EBulkType.Audio) && _cue4Parse != null)
        {
            detected |= EBulkType.Audio;
            var archive = entry.CreateReader();
            if (_cue4Parse.FmodProvider.TryLoadBank(archive, entry.NameWithoutExtension, out var fmodReader))
            {
                var dir = Path.GetDirectoryName(entry.Path) ?? "/FMOD/Desktop/";
                foreach (var sound in _cue4Parse.FmodProvider.ExtractBankSounds(fmodReader))
                {
                    var saved = SaveAudioBytes(audioDir, Path.Combine(dir, sound.Name), sound.Extension, sound.Data);
                    if (saved != null) writtenPaths.Add(saved);
                }
            }
        }
        else if (ext is "awb" or "acb" && HasFlag(requested, EBulkType.Audio) && _cue4Parse != null)
        {
            detected |= EBulkType.Audio;
            var archive = entry.CreateReader();
            var dir = Path.GetDirectoryName(archive.Name) ?? "/Criware/";
            var sounds = ext == "awb"
                ? _cue4Parse.CriWareProvider.ExtractCriWareSounds(new AwbReader(archive), archive.Name)
                : _cue4Parse.CriWareProvider.ExtractCriWareSounds(new AcbReader(archive), archive.Name);
            foreach (var sound in sounds)
            {
                var saved = SaveAudioBytes(audioDir, Path.Combine(dir, sound.Name), sound.Extension, sound.Data);
                if (saved != null) writtenPaths.Add(saved);
            }
        }

        // Mirror written files into PatchDiff_<timestamp> if requested (zero-byte NTFS hardlink when on same volume)
        if (!string.IsNullOrWhiteSpace(options.PatchMirrorDirectory) && writtenPaths.Count > 0)
        {
            foreach (var file in writtenPaths)
            {
                TryMirrorFile(file, outputDir, propertiesDir, audioDir, options.PatchMirrorDirectory);
            }
        }

        return new StreamingItemResult(entry, detected, writtenPaths, writtenPaths.Count > 0, anyFailed && writtenPaths.Count == 0, firstError);
    }

    private void ExtractAudioObject(UObject obj, GameFile entry, string audioDir, List<string> writtenPaths, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var shouldDecompress = UserSettings.Default.CompressedAudioMode == ECompressedAudio.PlayDecompressed;
        var baseDir = entry.PathWithoutExtension.Replace('\\', '/').SubstringBeforeLast('/');

        switch (obj)
        {
            case USoundWave:
            case UAkMediaAssetData dataObj when dataObj.Outer?.Object?.Value is not UAkMediaAsset:
            {
                obj.Decode(shouldDecompress, out var audioFormat, out var data);
                if (data is { Length: > 0 } && !string.IsNullOrEmpty(audioFormat))
                {
                    var saved = SaveAudioBytes(audioDir, entry.PathWithoutExtension.Replace('\\', '/'), audioFormat, data);
                    if (saved != null) writtenPaths.Add(saved);
                }
                break;
            }
            case UAkMediaAsset akMedia:
            {
                if (akMedia.CurrentMediaAssetData?.ResolvedObject?.Object?.Value is UAkMediaAssetData akData)
                {
                    akData.Decode(shouldDecompress, out var audioFormat, out var data);
                    if (data is { Length: > 0 } && !string.IsNullOrEmpty(audioFormat))
                    {
                        var audioName = akMedia.MediaName ?? akMedia.Name;
                        var saved = SaveAudioBytes(audioDir, Path.Combine(baseDir, audioName), audioFormat, data);
                        if (saved != null) writtenPaths.Add(saved);
                    }
                }
                break;
            }
            case UAkAudioBank bank when _cue4Parse != null:
            {
                foreach (var sound in _cue4Parse.WwiseProvider.ExtractBankSounds(bank))
                {
                    var saved = SaveAudioBytes(audioDir, sound.OutputPath, sound.Extension, sound.Data?.GetData() ?? []);
                    if (saved != null) writtenPaths.Add(saved);
                }
                break;
            }
            case UAkAudioEvent evt when _cue4Parse != null:
            {
                foreach (var sound in _cue4Parse.WwiseProvider.ExtractAudioEventSounds(evt))
                {
                    var saved = SaveAudioBytes(audioDir, sound.OutputPath, sound.Extension, sound.Data?.GetData() ?? []);
                    if (saved != null) writtenPaths.Add(saved);
                }
                break;
            }
            case UFMODEvent fmodEvt when _cue4Parse != null:
            {
                var dir = Path.GetDirectoryName(_provider.FixPath(fmodEvt.Owner?.Name ?? "/FMOD/Desktop/")) ?? "FMOD/Desktop";
                foreach (var sound in _cue4Parse.FmodProvider.ExtractEventSounds(fmodEvt))
                {
                    var saved = SaveAudioBytes(audioDir, Path.Combine(dir, sound.Name), sound.Extension, sound.Data);
                    if (saved != null) writtenPaths.Add(saved);
                }
                break;
            }
            case UFMODBank fmodBank when _cue4Parse != null:
            {
                var dir = Path.GetDirectoryName(_provider.FixPath(fmodBank.Owner?.Name ?? "/FMOD/Desktop/")) ?? "FMOD/Desktop";
                foreach (var sound in _cue4Parse.FmodProvider.ExtractBankSounds(fmodBank))
                {
                    var saved = SaveAudioBytes(audioDir, Path.Combine(dir, sound.Name), sound.Extension, sound.Data);
                    if (saved != null) writtenPaths.Add(saved);
                }
                break;
            }
        }
    }

    private static string SaveAudioBytes(string audioDir, string relativePath, string ext, byte[] data)
    {
        if (data is not { Length: > 0 } || string.IsNullOrEmpty(ext)) return null;
        var extLower = ext.ToLowerInvariant().TrimStart('.');
        var savedPath = BuildOutputPath(audioDir, relativePath, extLower);
        Directory.CreateDirectory(Path.GetDirectoryName(savedPath)!);

        if (UserSettings.Default.ConvertAudioOnBulkExport && extLower is not "wav")
        {
            if (AudioPlayerViewModel.TryConvert(savedPath, data, extLower, out var wavPath))
                return wavPath;
            return null;
        }

        File.WriteAllBytes(savedPath, data);
        return savedPath;
    }

    public static EBulkType ClassifyDummyObject(UObject dummy, EGame game)
    {
        return dummy switch
        {
            // Skip runtime/render-target/lightmap textures that contain no exportable cooked texture mips
            UTexture when dummy.ExportType is "TextureRenderTarget2D" or "TextureRenderTargetCube" or "TextureRenderTargetVolume"
                or "TextureRenderTarget2DArray" or "CanvasRenderTarget2D" or "MediaTexture" or "WebBrowserTexture"
                or "Texture2DDynamic" or "LightMapTexture2D" or "ShadowMapTexture2D" or "RuntimeVirtualTexture" => EBulkType.None,
            UTexture or UPaperSprite or UPaperFlipbook => EBulkType.Textures,
            UStaticMesh or UIRMesh or UHoudiniStaticMesh or UGeometryCollection or USkinnedAsset or UGroomAsset => EBulkType.Meshes,
            USkeleton when UserSettings.Default?.SaveSkeletonAsMesh == true => EBulkType.Meshes,
            UAnimationAsset => EBulkType.Animations,
            UWorld or UBlueprintGeneratedClass => EBulkType.Worlds,
            UPaperTileMap when game is EGame.GAME_DeadByDaylight => EBulkType.Worlds,
            USoundWave or UAkMediaAsset or UAkMediaAssetData or UAkAudioBank or UAkAudioEvent or UAkAudioEventData
                or UFMODEvent or UFMODBank or UExternalSource => EBulkType.Audio,
            _ when EmbeddedFilesDto.Supports(dummy) => EBulkType.EmbeddedFiles,
            _ => EBulkType.None
        };
    }

    private static string BuildOutputPath(string baseDir, string pathWithoutExt, string ext)
    {
        var clean = pathWithoutExt.Replace('\\', '/').TrimStart('/');
        if (!UserSettings.Default.KeepDirectoryStructure)
            clean = clean.SubstringAfterLast('/');
        var full = Path.Combine(baseDir, clean.Replace('/', Path.DirectorySeparatorChar));
        return Path.ChangeExtension(full, ext);
    }

    private static void TryMirrorFile(string filePath, string outputDir, string propertiesDir, string audioDir, string mirrorRoot)
    {
        try
        {
            string rel = null;
            foreach (var root in new[] { outputDir, propertiesDir, audioDir })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                var candidate = Path.GetRelativePath(root, filePath);
                if (!candidate.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(candidate))
                {
                    rel = candidate;
                    break;
                }
            }

            rel ??= Path.GetFileName(filePath);
            var dest = Path.Combine(mirrorRoot, rel);
            var destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);

            if (File.Exists(dest))
                File.Delete(dest);

            if (!CreateHardLinkW(dest, filePath, IntPtr.Zero))
            {
                File.Copy(filePath, dest, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not mirror exported file '{File}' to patch diff folder", filePath);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    private static bool HasFlag(EBulkType value, EBulkType flag) => (value & flag) == flag;
    private static bool HasAnyFlag(EBulkType value, EBulkType flags) => (value & flags) != 0;
}
