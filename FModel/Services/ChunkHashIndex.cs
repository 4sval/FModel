using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Pak.Objects;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.VirtualFileSystem;
using FModel.ViewModels;
using Serilog;

namespace FModel.Services;

public readonly record struct AssetFingerprint(string ContentHash, long TotalSize, string ArchiveName);

/// <summary>
/// Fast, zero-decompression cryptographic fingerprint index built directly from mounted
/// UE5 IoStore (.utoc ChunkMetas) and UE4 Pak metadata.
/// Tracks the combined hash + total size of each package (.uasset/.umap) AND its companion
/// BulkData (.ubulk), OptionalBulkData (.uptnl), and MemoryMappedBulkData (.m.ubulk) chunks
/// so even same-size 1-pixel texture updates are detected accurately.
/// </summary>
public sealed class ChunkHashIndex
{
    private readonly record struct ChunkMetaInfo(string HashHex, long Size, string ArchiveName);

    // Keyed by (PackageId, NormalizedChunkSlot) where slot: 0=ExportBundle, 1=Bulk, 2=OptBulk, 3=MemMappedBulk, 4=Other
    private readonly Dictionary<(ulong ChunkId, byte Slot), ChunkMetaInfo> _ioChunks = new();

    public int IndexedArchives { get; private set; }
    public int IndexedChunks => _ioChunks.Count;

    public static ChunkHashIndex Build(
        AbstractVfsFileProvider provider,
        bool excludeSubfolderMods,
        CancellationToken ct = default)
        => Build(
            provider,
            r => !excludeSubfolderMods || (!FileItem.IsModPath(r.Path) && !FileItem.IsInsideSubfolder(r.Path)),
            ct);

    public static ChunkHashIndex Build(
        AbstractVfsFileProvider provider,
        Func<IAesVfsReader, bool> includeArchive,
        CancellationToken ct = default)
    {
        var index = new ChunkHashIndex();

        // Process in ascending ReadOrder so higher-priority official patches overwrite base chunk hashes
        var readers = provider.MountedVfs
            .Where(r => includeArchive == null || includeArchive(r))
            .OrderBy(r => r.ReadOrder)
            .ToList();

        foreach (var vfs in readers)
        {
            ct.ThrowIfCancellationRequested();
            if (vfs is not IoStoreReader ioReader)
                continue;

            try
            {
                index.IndexIoStoreReader(ioReader, ct);
                index.IndexedArchives++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning(ex, "ChunkHashIndex: failed to read ChunkMetas from '{Archive}'", ioReader.Name);
            }
        }

        return index;
    }

    private void IndexIoStoreReader(IoStoreReader reader, CancellationToken ct)
    {
        var toc = reader.TocResource;
        var entryCount = (int) toc.Header.TocEntryCount;
        if (entryCount <= 0 || toc.ChunkIds == null || toc.ChunkOffsetLengths == null)
            return;

        var chunkIds = toc.ChunkIds;
        var offsetLengths = toc.ChunkOffsetLengths;
        var count = Math.Min(entryCount, Math.Min(chunkIds.Length, offsetLengths.Length));
        var isUe5 = reader.Game >= EGame.GAME_UE5_0;
        var archiveName = reader.Name;

        if (toc.ChunkMetas is { Length: > 0 } existingMetas)
        {
            var metaCount = Math.Min(count, existingMetas.Length);
            for (var i = 0; i < metaCount; i++)
            {
                var slot = NormalizeChunkSlot(chunkIds[i].ChunkType, isUe5);
                if (slot == byte.MaxValue) continue;

                var hashHex = HashToHex(existingMetas[i].ChunkHash);
                _ioChunks[(chunkIds[i].ChunkId, slot)] = new ChunkMetaInfo(hashHex, (long) offsetLengths[i].Length, archiveName);
            }
            return;
        }

        // Fast path: seek directly to ChunkMetas tail on disk without re-parsing headers or reading .ucas!
        var utocPath = reader.Path;
        if (string.IsNullOrWhiteSpace(utocPath) || !File.Exists(utocPath))
            return;

        var replacedHash = toc.Header.Version >= EIoStoreTocVersion.ReplaceIoChunkHashWithIoHash;
        var stride = replacedHash ? 24 : 33; // 20B FSHAHash + 1B Flags + 3B Pad, or 32B FIoChunkHash + 1B Flags
        var hashLen = replacedHash ? 20 : 20; // First 20 bytes carry the cryptographic digest (SHA1/IoHash)
        var totalMetaBytes = (long) count * stride;

        if (toc.DirectoryIndexBufferOffset >= 0)
        {
            var metaOffset = toc.DirectoryIndexBufferOffset + toc.Header.DirectoryIndexSize;
            using var fs = new FileStream(utocPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.SequentialScan);
            if (metaOffset + totalMetaBytes <= fs.Length)
            {
                fs.Position = metaOffset;
                var buffer = new byte[totalMetaBytes];
                ReadExact(fs, buffer);

                var span = buffer.AsSpan();
                for (var i = 0; i < count; i++)
                {
                    if ((i & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();

                    var slot = NormalizeChunkSlot(chunkIds[i].ChunkType, isUe5);
                    if (slot == byte.MaxValue) continue;

                    var hashHex = Convert.ToHexString(span.Slice(i * stride, hashLen));
                    _ioChunks[(chunkIds[i].ChunkId, slot)] = new ChunkMetaInfo(hashHex, (long) offsetLengths[i].Length, archiveName);
                }
                return;
            }
        }

        // Fallback: let CUE4Parse parse full TOC with ReadTocMeta (still zero .ucas reads)
        var rawUtoc = File.ReadAllBytes(utocPath);
        using var ar = new FByteArchive(utocPath, rawUtoc, reader.Versions);
        var fullToc = new FIoStoreTocResource(ar, EIoStoreTocReadOptions.ReadTocMeta);
        if (fullToc.ChunkMetas is { Length: > 0 } fallbackMetas)
        {
            var metaCount = Math.Min(count, fallbackMetas.Length);
            for (var i = 0; i < metaCount; i++)
            {
                var slot = NormalizeChunkSlot(chunkIds[i].ChunkType, isUe5);
                if (slot == byte.MaxValue) continue;

                var hashHex = HashToHex(fallbackMetas[i].ChunkHash);
                _ioChunks[(chunkIds[i].ChunkId, slot)] = new ChunkMetaInfo(hashHex, (long) offsetLengths[i].Length, archiveName);
            }
        }
    }

    public AssetFingerprint GetFingerprint(GameFile entry, IReadOnlyDictionary<string, GameFile> allCleanFiles = null)
    {
        if (entry is FIoStoreEntry ioEntry)
        {
            var chunkId = ioEntry.ChunkId.ChunkId;
            var isUe5 = ioEntry.IoStoreReader.Game >= EGame.GAME_UE5_0;
            var primarySlot = NormalizeChunkSlot(ioEntry.ChunkId.ChunkType, isUe5);

            var hasPkg = _ioChunks.TryGetValue((chunkId, primarySlot), out var pkgMeta);
            var hasBulk = _ioChunks.TryGetValue((chunkId, 1), out var bulkMeta);
            var hasOpt = _ioChunks.TryGetValue((chunkId, 2), out var optMeta);
            var hasMm = _ioChunks.TryGetValue((chunkId, 3), out var mmMeta);

            var totalSize = (hasPkg ? pkgMeta.Size : ioEntry.Size)
                            + (hasBulk ? bulkMeta.Size : 0)
                            + (hasOpt ? optMeta.Size : 0)
                            + (hasMm ? mmMeta.Size : 0);

            var archiveName = hasPkg ? pkgMeta.ArchiveName : ioEntry.Vfs.Name;
            if (hasBulk && !string.Equals(bulkMeta.ArchiveName, archiveName, StringComparison.OrdinalIgnoreCase))
            {
                // Surface patch archive name if bulk payload was patched separately
                archiveName = bulkMeta.ArchiveName;
            }

            if (hasPkg || hasBulk || hasOpt || hasMm)
            {
                var composite = $"{(hasPkg ? pkgMeta.HashHex : ioEntry.Size.ToString())}|{(hasBulk ? bulkMeta.HashHex : "")}|{(hasOpt ? optMeta.HashHex : "")}|{(hasMm ? mmMeta.HashHex : "")}";
                return new AssetFingerprint(Sha256Short(composite), totalSize, archiveName);
            }

            return new AssetFingerprint(Sha256Short($"IO|{ioEntry.Vfs.Name}|{ioEntry.Offset}|{ioEntry.Size}"), ioEntry.Size, ioEntry.Vfs.Name);
        }

        if (entry is FPakEntry pakEntry)
        {
            var totalSize = pakEntry.Size;
            var sb = new StringBuilder(128);
            sb.Append("PAK|").Append(pakEntry.Vfs.Name).Append('|').Append(pakEntry.Offset)
              .Append('|').Append(pakEntry.Size).Append('|').Append(pakEntry.CompressedSize);

            if (allCleanFiles != null)
            {
                foreach (var suffix in new[] { ".uexp", ".ubulk", ".uptnl" })
                {
                    if (allCleanFiles.TryGetValue(entry.PathWithoutExtension + suffix, out var payload) && payload is FPakEntry p)
                    {
                        totalSize += p.Size;
                        sb.Append('|').Append(suffix).Append(':').Append(p.Offset).Append(':').Append(p.Size).Append(':').Append(p.CompressedSize);
                    }
                }
            }

            return new AssetFingerprint(Sha256Short(sb.ToString()), totalSize, pakEntry.Vfs.Name);
        }

        // Loose file fallback
        var looseArchive = entry is VfsEntry ve ? ve.Vfs.Name : "Loose";
        return new AssetFingerprint(Sha256Short($"FILE|{entry.Path}|{entry.Size}"), entry.Size, looseArchive);
    }

    private static byte NormalizeChunkSlot(byte chunkType, bool isUe5)
    {
        if (isUe5)
        {
            return (EIoChunkType5) chunkType switch
            {
                EIoChunkType5.ExportBundleData => 0,
                EIoChunkType5.BulkData => 1,
                EIoChunkType5.OptionalBulkData => 2,
                EIoChunkType5.MemoryMappedBulkData => 3,
                EIoChunkType5.ExternalFile or EIoChunkType5.ShaderCodeLibrary or EIoChunkType5.ShaderCode => 4,
                _ => byte.MaxValue
            };
        }

        return (EIoChunkType) chunkType switch
        {
            EIoChunkType.ExportBundleData => 0,
            EIoChunkType.BulkData => 1,
            EIoChunkType.OptionalBulkData => 2,
            EIoChunkType.MemoryMappedBulkData => 3,
            _ => byte.MaxValue
        };
    }

    private static string HashToHex(CUE4Parse.UE4.Objects.Core.Misc.FSHAHash hash)
    {
        return Convert.ToHexString(hash.Hash);
    }

    private static string Sha256Short(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes.AsSpan(0, 16)); // 32 hex chars = 128-bit digest
    }

    private static void ReadExact(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read == 0)
                throw new EndOfStreamException("Unexpected end of .utoc stream while reading ChunkMetas.");
            offset += read;
        }
    }
}
