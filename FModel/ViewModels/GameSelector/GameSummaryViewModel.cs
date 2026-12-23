using System;
using System.Collections.Frozen;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.Utils;
using FModel.Extensions;
using FModel.Integrations;
using FModel.Services;
using Serilog;
using SkiaSharp;

namespace FModel.ViewModels.GameSelector;

public enum EGamePlatform
{
    PC,
    Mobile
}

public readonly struct GameSummaryViewModel
{
    private static readonly FrozenSet<string> _gameFiles = GameFile.UeKnownExtensions
        .Select(extension => "." + extension)
        .Concat(AndroidPackage.Containers)
        .Concat([".pak", ".utoc", ".ucas"])
        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public EGamePlatform? Platform { get; }
    public bool Missing { get; }
    public int? Files { get; }
    public long? Bytes { get; }
    public BitmapSource Icon { get; }

    public string Size => Bytes is { } bytes ? StringUtils.GetReadableSize(bytes) : "—";

    public GameSummaryViewModel(string path, string iconPath, CancellationToken token)
    {
        Missing = !GameDiscoveryService.IsGameDirectoryAvailable(path);
        Icon = LoadIcon(iconPath);

        if (Missing)
            return;

        if (path is Constants._FN_LIVE_TRIGGER or Constants._VAL_LIVE_TRIGGER)
        {
            Platform = EGamePlatform.PC;
            return;
        }

        try
        {
            if (AndroidPackage.IsPackage(path))
            {
                Platform = EGamePlatform.Mobile;
                Files = 1;
                Bytes = new FileInfo(path).Length;
                Icon ??= ReadPackageIcon(path, token);
                return;
            }

            var root = new DirectoryInfo(path);
            var android = GameDiscoveryService.HasAndroidManifest(path);
            var windows = false;
            foreach (var (executable, isGameBinary) in GameDiscoveryService.IconExecutables(root))
            {
                token.ThrowIfCancellationRequested();
                if (IsHelperExecutable(executable))
                    continue;

                windows |= isGameBinary;
                Icon ??= LoadIcon(executable);
                if (Icon != null)
                    break;
            }

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            long bytes = 0;
            var count = 0;
            foreach (var file in root.EnumerateFiles("*", options))
            {
                token.ThrowIfCancellationRequested();

                android = android || AndroidPackage.IsAndroidFile(file);

                if (!_gameFiles.Contains(file.Extension))
                    continue;

                count++;
                bytes += file.Length;
            }

            if (android != windows)
                Platform = android ? EGamePlatform.Mobile : EGamePlatform.PC;

            Files = count;
            Bytes = bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Cannot read game folder {Directory}", path);
        }
    }

    private static BitmapSource ReadPackageIcon(string path, CancellationToken token)
    {
        try
        {
            foreach (var bytes in AndroidPackage.ReadIcons(path))
            {
                token.ThrowIfCancellationRequested();
                using var data = SKData.CreateCopy(bytes);
                using var codec = SKCodec.Create(data);
                if (codec == null || codec.Info.Width is < 1 or > 2048 || codec.Info.Height is < 1 or > 2048)
                    continue;

                using var bitmap = SKBitmap.Decode(codec);
                if (bitmap?.ToBitmapSource(128) is { } image)
                    return image;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug(ex, "Could not load Android icon from {Path}", path);
        }

        return null;
    }

    private static bool IsHelperExecutable(string executable)
    {
        var name = Path.GetFileName(executable);
        return name.Contains("CrashReport", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("AntiCheat", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("unins", StringComparison.OrdinalIgnoreCase);
    }

    public static BitmapSource LoadIcon(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            if (!Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = File.OpenRead(path);
                return stream.ToBitmapImage(128);
            }

            using var icon = System.Drawing.Icon.ExtractIcon(path, 0, 96);
            if (icon == null)
                return null;

            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Cannot load game icon {Icon}", path);
            return null;
        }
    }
}
