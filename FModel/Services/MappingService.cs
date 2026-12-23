using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Versions;
using FModel.Integrations;
using Serilog;

namespace FModel.Services;

public static class MappingService
{
    private readonly struct GameBinary(string path, byte[] library = null)
    {
        public string Path { get; } = path;

        public bool Generate(string output, EUsmapCompressionMethod compression) => library == null ? UsmapGenerator.Generate(Path, output, compression) : UsmapGenerator.Generate(library, output, compression);
    }

    public static string Generate(string sourcePath, string mappingsDirectory, EGame game, EUsmapCompressionMethod compression, string gameDisplayName = null)
    {
        if (game < EGame.GAME_UE4_18)
            throw new NotSupportedException("Static mapping generation requires Unreal Engine 4.18 or later.");

        GameBinary binary;
        try
        {
            binary = FindGameBinary(sourcePath);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            Log.Warning("Could not locate the game binary automatically. {Reason}", ex.Message);
            return null;
        }

        var directory = Directory.CreateDirectory(mappingsDirectory).FullName;
        var pendingOutput = Path.Combine(directory, $"{Guid.NewGuid():N}.usmap");

        try
        {
            if (!binary.Generate(pendingOutput, compression))
                throw new InvalidOperationException("UsmapGen could not create the mapping.");

            using var stream = File.OpenRead(pendingOutput);
            var version = new UsmapParser(stream, comparer: StringComparer.Ordinal).EngineVersion ?? game.GetEngineVersion();

            var suffix = compression == EUsmapCompressionMethod.None ? "" : $"_{compression}";
            var name = gameDisplayName == null ? null : string.Join("_", gameDisplayName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            if (string.IsNullOrEmpty(name) || string.Equals(name, "Unknown", StringComparison.OrdinalIgnoreCase))
                name = Path.GetFileNameWithoutExtension(binary.Path);

            // Example: 501_GameName_22-11-2026_ZStandard.usmap (engine version without using "." is intentional)
            var fileName = FormattableString.Invariant($"{version.Major}{version.Minor:D2}_{name}_{DateTime.Today:dd-MM-yyyy}{suffix}.usmap");
            var output = Path.Combine(directory, fileName);
            File.Move(pendingOutput, output, overwrite: true);
            Log.Information("Generated mapping from {Source} at {Path}", binary.Path, output);
            return output;
        }
        finally
        {
            try
            {
                File.Delete(pendingOutput);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning(ex, "Could not remove temporary mapping {Path}", pendingOutput);
            }
        }
    }

    private static GameBinary FindGameBinary(string path)
    {
        if (File.Exists(path) && Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".so")
            return new GameBinary(path);
        if (Directory.Exists(path) && FindLooseBinary(new DirectoryInfo(path)) is { } binary)
            return new GameBinary(binary);

        GameBinary? result = null;
        foreach (var package in AndroidPackage.Enumerate(path))
        {
            if (AndroidPackage.ReadArm64Library(package) is not { } bytes)
                continue;

            if (result != null)
                throw new FileNotFoundException($"Found multiple Android libraries near '{path}'.");

            result = new GameBinary(package, bytes);
        }

        return result ?? throw new FileNotFoundException($"No Win64 shipping executable or Android ARM64 library was found near '{path}'.");
    }

    private static string FindLooseBinary(DirectoryInfo archive)
    {
        string match = null;
        for (var directory = archive; directory.Parent != null; directory = directory.Parent)
        {
            if (FindWindowsExecutable(directory) is { } executable)
                return executable;

            foreach (var relative in AndroidPackage.AndroidLibraryDirectories)
            {
                CheckLibraries(new DirectoryInfo(Path.Combine(directory.FullName, relative)));
            }

            if (match != null)
                return match;
        }

        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var child in Descendants(archive))
        {
            if (Directory.Exists(Path.Combine(child.FullName, "Content", "Paks")) && FindWindowsExecutable(child) is { } exe)
                AddMatch(exe);

            CheckLibraries(child);
        }

        return match;

        void CheckLibraries(DirectoryInfo directory)
        {
            if (directory.Parent?.Name == "lib" && directory.Name != AndroidPackage.Arm64)
                return;

            foreach (var name in AndroidPackage.LibraryNames)
            {
                var path = Path.Combine(directory.FullName, name);
                if (File.Exists(path))
                    AddMatch(path);
            }
        }

        void AddMatch(string path)
        {
            if (match != null)
                throw new FileNotFoundException($"Found multiple game binaries near '{archive.FullName}'.");

            match = path;
        }

        IEnumerable<DirectoryInfo> Descendants(DirectoryInfo directory)
        {
            foreach (var child in directory.EnumerateDirectories("*", options))
            {
                if (child.Name.Equals("Engine", StringComparison.OrdinalIgnoreCase))
                    continue;

                yield return child;
                foreach (var nested in Descendants(child))
                    yield return nested;
            }
        }
    }

    private static string FindWindowsExecutable(DirectoryInfo project)
    {
        var binaries = Path.Combine(project.FullName, "Binaries", "Win64");
        if (!Directory.Exists(binaries))
            return null;

        var preferred = Path.Combine(binaries, $"{project.Name}-Win64-Shipping.exe");
        if (File.Exists(preferred))
            return preferred;

        var projectExecutable = Path.Combine(binaries, $"{project.Name}.exe");
        if (File.Exists(projectExecutable))
            return projectExecutable;

        return Directory.EnumerateFiles(binaries, "*-Shipping.exe").Take(2).ToArray() switch
        {
            [] => Directory.EnumerateFiles(binaries, "*.exe").Take(2).ToArray() is [var single] ? single : null, // For games such as `Ravage/Binaries/Win64/Halloween.exe`, it will only work if there is a single executable in the directory
            [var executable] => executable,
            _ => throw new FileNotFoundException($"Found multiple shipping executables in '{binaries}'.")
        };
    }
}
