using System;
using System.Collections.Frozen;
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
    private const int MaxResourceSize = 64 * 1024 * 1024;
    private const int MaxIconSize = 16 * 1024 * 1024;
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

    public static readonly FrozenSet<string> Containers = new[] { ".apk", ".xapk", ".obb" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsPackage(string path)
    {
        var extension = Path.GetExtension(path);
        return extension != null && Containers.Contains(extension) && !extension.Equals(".obb", StringComparison.OrdinalIgnoreCase) && File.Exists(path);
    }

    public static bool IsAndroidFile(FileInfo file) =>
        Containers.Contains(file.Extension) ||
        file.Name.Equals(Manifest, StringComparison.OrdinalIgnoreCase) ||
        LibraryNames.Contains(file.Name, StringComparer.OrdinalIgnoreCase);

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

    public static XmlNode ReadBinaryApplication(Stream stream) => ReadBinaryApplication(stream, out _);

    public static XmlNode ReadBinaryApplication(Stream stream, out string package)
    {
        package = null;
        using var manifest = new AxmlFile(new StreamLoader(stream));
        var root = manifest.RootNode;
        if (root.Attributes.ContainsKey("split"))
            return null;

        package = root.Attributes.GetValueOrDefault("package")?.FirstOrDefault();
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
                    var label = ReadApplicationAttribute(stream, "label");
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
                    var label = ReadApplicationAttribute(stream, "label");
                    if (label == null)
                        continue;

                    return ResolveLabel(label, () => ReadResources(apk));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not read the Android application label from {Path}", path);
        }

        return null;
    }

    private static string ReadApplicationAttribute(Stream stream, string name)
    {
        if (IsBinaryManifest(stream))
            return ReadBinaryApplication(stream)?.Attributes.GetValueOrDefault(name)?.FirstOrDefault();

        var manifest = XElement.Load(stream);
        return manifest.Attribute("split") == null ? manifest.Element("application")?.Attribute(XName.Get(name, AndroidNamespace))?.Value : null;
    }

    public static IEnumerable<byte[]> ReadIcons(string path)
    {
        foreach (var apk in OpenApks(path))
        {
            if (apk.GetEntry("icon.png") is { Length: > 0 and <= MaxIconSize } cover)
                yield return ReadBytes(cover);

            var references = IconReferences(apk);
            var icons = from entry in apk.Entries
                        where IsIconImage(entry)
                        let rank = IconRank(entry, references)
                        where rank > 0
                        orderby rank descending, entry.Length descending
                        select entry;

            foreach (var icon in icons.Take(6))
                yield return ReadBytes(icon);
        }
    }

    private static bool IsIconImage(ZipArchiveEntry entry) =>
        entry.Length is > 0 and <= MaxIconSize &&
        entry.FullName.StartsWith("res/", StringComparison.Ordinal) &&
        Path.GetExtension(entry.Name).ToLowerInvariant() is ".png" or ".webp" or ".jpg" or ".jpeg";

    private static int IconRank(ZipArchiveEntry entry, HashSet<string> references)
    {
        var name = Path.GetFileNameWithoutExtension(entry.Name);
        if (references.Contains(entry.FullName) || references.Contains(name)) return 3;
        return name.ToLowerInvariant() switch
        {
            "ic_launcher" or "app_icon" or "appicon" or "icon" or "launcher" or "ic_launcher_round" => 2,
            "ic_launcher_foreground" or "launcher_foreground" => 1,
            _ => 0
        };
    }

    private static HashSet<string> IconReferences(ZipArchive apk)
    {
        if (apk.GetEntry(Manifest) is not { Length: > 0 and <= MaxManifestSize } manifest)
            return [];

        try
        {
            using var stream = new MemoryStream(ReadBytes(manifest));
            var icon = ReadApplicationAttribute(stream, "icon");
            if (string.IsNullOrEmpty(icon))
                return [];
            if (icon.Contains('/'))
                return new(StringComparer.OrdinalIgnoreCase) { Path.GetFileNameWithoutExtension(icon) };

            return ResolveResources(icon, () => ReadResources(apk)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not resolve Android icon resources");
            return [];
        }
    }

    private static byte[] ReadResources(ZipArchive apk) => apk.GetEntry("resources.arsc") is { Length: > 0 and <= MaxResourceSize } table ? ReadBytes(table) : null;

    private static string ResolveLabel(string label, Func<byte[]> readResources) => ResolveResources(label, readResources).FirstOrDefault();

    private static IEnumerable<string> ResolveResources(string value, Func<byte[]> readResources)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];
        if (!value.StartsWith('@'))
            return [value];

        // Compiled resource references are formatted as @7F120046
        if (!int.TryParse(value.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) || readResources() is not { } bytes || !new ArscFile(bytes).ResourceMap.TryGetValue(id, out var rows))
            return [];

        return rows.Select(row => row.Value).Where(text => !string.IsNullOrWhiteSpace(text));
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
