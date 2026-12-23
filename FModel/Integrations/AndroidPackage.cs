using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using AlphaOmega.Debug;
using Serilog;

namespace FModel.Integrations;

public static class AndroidPackage
{
    public const int MaxManifestSize = 16 * 1024 * 1024;
    public const string AndroidNamespace = "http://schemas.android.com/apk/res/android";
    public const string Manifest = "AndroidManifest.xml";
    public const string Arm64 = "arm64-v8a";
    public const string LibraryDirectory = "lib/" + Arm64;
    public static readonly string[] LibraryNames = ["libUnreal.so", "libUE4.so"];
    public static readonly string[] AndroidLibraryDirectories =
    [
        "", Arm64, LibraryDirectory,
        "base/" + LibraryDirectory,
        "split_config.arm64_v8a/" + LibraryDirectory,
        "config.arm64_v8a/" + LibraryDirectory
    ];

    public static bool IsPackage(string path) => (Path.GetExtension(path)?.ToLowerInvariant() is ".apk" or ".xapk") && File.Exists(path);

    public static IEnumerable<string> Enumerate(string path)
    {
        if (IsPackage(path))
            return [path];
        if (!Directory.Exists(path))
            return [];

        return Directory.EnumerateFiles(path, "*apk").Where(IsPackage);
    }

    public static bool IsBinaryManifest(Stream stream)
    {
        var binary = stream.ReadByte() == 3; // RES_XML_TYPE
        stream.Position = 0;
        return binary;
    }

    public static XmlNode ReadBinaryApplication(Stream stream)
    {
        using var manifest = new AxmlFile(new StreamLoader(stream));
        var root = manifest.RootNode;
        if (root.Attributes.ContainsKey("split"))
            return null;

        return root.ChildNodes.GetValueOrDefault("application")?.FirstOrDefault();
    }

    public static string GetDisplayName(string path) => ReadApplicationLabel(path) ?? (IsPackage(path) ? Path.GetFileNameWithoutExtension(path) : null);

    // I know this is a lot but proper name is stored in resources.arsc
    private static string ReadApplicationLabel(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                foreach (var root in new[] { path, Path.Combine(path, "base") })
                {
                    var manifest = new FileInfo(Path.Combine(root, Manifest));
                    if (!manifest.Exists || manifest.Length > MaxManifestSize)
                        continue;

                    using var stream = manifest.OpenRead();
                    var label = ReadLabel(stream);
                    if (label == null)
                        continue;

                    return ResolveLabel(label, () => File.ReadAllBytes(Path.Combine(root, "resources.arsc")));
                }
            }

            foreach (var package in Enumerate(path))
            {
                foreach (var apk in OpenApks(package))
                {
                    var manifest = apk.GetEntry(Manifest);
                    if (manifest == null || manifest.Length > MaxManifestSize)
                        continue;

                    using var stream = new MemoryStream(ReadBytes(manifest));
                    var label = ReadLabel(stream);
                    if (label == null)
                        continue;

                    return ResolveLabel(label, () => apk.GetEntry("resources.arsc") is { } table ? ReadBytes(table) : null);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not read the Android application label from {Path}", path);
        }

        return null;
    }

    private static string ReadLabel(Stream stream)
    {
        if (IsBinaryManifest(stream))
            return ReadBinaryApplication(stream)?.Attributes.GetValueOrDefault("label")?.FirstOrDefault();

        var manifest = XElement.Load(stream);
        return manifest.Attribute("split") == null ? manifest.Element("application")?.Attribute(XName.Get("label", AndroidNamespace))?.Value : null;
    }

    private static string ResolveLabel(string label, Func<byte[]> readResources)
    {
        if (string.IsNullOrWhiteSpace(label))
            return null;
        if (!label.StartsWith('@'))
            return label;

        // Compiled resource references are formatted as @7F120046
        if (!int.TryParse(label.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
            return null;

        var bytes = readResources();
        if (bytes == null)
            return null;

        var table = new ArscFile(bytes);
        return table.ResourceMap.TryGetValue(id, out var values) ? values.Select(row => row.Value).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) : null;
    }

    public static IEnumerable<byte[]> ReadManifests(string path)
    {
        foreach (var apk in OpenApks(path))
        {
            var manifest = apk.GetEntry(Manifest);
            if (manifest != null && manifest.Length <= MaxManifestSize)
                yield return ReadBytes(manifest);
        }
    }

    public static byte[] ReadArm64Library(string path)
    {
        foreach (var apk in OpenApks(path))
        {
            foreach (var name in LibraryNames)
            {
                var library = apk.GetEntry($"{LibraryDirectory}/{name}");
                if (library != null)
                    return ReadBytes(library);
            }
        }

        return null;
    }

    private static IEnumerable<ZipArchive> OpenApks(string path)
    {
        using var package = ZipFile.OpenRead(path);
        yield return package;

        var splits = package.Entries.Where(entry => entry.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)).OrderBy(entry => entry.Length);
        foreach (var split in splits)
        {
            using var stream = split.Open();
            using var apk = new ZipArchive(stream, ZipArchiveMode.Read);
            yield return apk;
        }
    }

    private static byte[] ReadBytes(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        var buffer = new byte[checked((int) entry.Length)];
        input.ReadExactly(buffer);
        return buffer;
    }
}
