using System;
using System.Collections.Frozen;
using System.IO;
using Windows.Win32;

namespace FModel.Integrations;

public static class GamePath
{
    public const string Warning = "Choose a game folder below the drive root and outside Windows system folders.";

    private static readonly string _windowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    // Surely people aren't that stupid? Right??
    private static readonly FrozenSet<string> _systemFolders = new[]
    {
        "Windows", "Windows.old", "WinNT", "System Volume Information", "$Recycle.Bin", "Recovery",
        "Boot", "EFI", "$Windows.~BT", "$Windows.~WS"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsAllowed(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return false;

        try
        {
            var fullPath = Path.GetFullPath(path);
            if (fullPath.StartsWith(@"\\?\") || fullPath.StartsWith(@"\\.\") || Path.GetPathRoot(fullPath) == fullPath)
                return false;

            FileSystemInfo item = File.Exists(fullPath) ? new FileInfo(fullPath) : new DirectoryInfo(fullPath);
            return IsAllowed(item, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsAllowed(FileSystemInfo item, int depth)
    {
        if (depth > 16)
            return false;

        var folder = item is FileInfo file ? file.Directory : (DirectoryInfo) item;
        if (folder?.Parent == null)
            return false;

        if (item is FileInfo && !IsAllowedLink(item, depth))
            return false;

        FileSystemInfo child = item as FileInfo;
        for (; folder.Parent != null; child = folder, folder = folder.Parent)
        {
            if (folder.Parent.Parent == null && IsSystemFolder(folder))
                return false;

            if (folder.FullName.Equals(_windowsFolder, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!IsAllowedLink(folder, depth, child))
                return false;
        }

        return true;
    }

    private static bool IsSystemFolder(DirectoryInfo folder) => _systemFolders.Contains(folder.Name.TrimEnd(' ', '.'));

    private static bool IsAllowedLink(FileSystemInfo item, int depth, FileSystemInfo child = null)
    {
        if (!item.Exists || !item.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return true;

        if (item is DirectoryInfo && IsVolumeMountPoint(item.FullName))
        {
            if (child == null)
                return false;

            return child is not DirectoryInfo folder || !IsSystemFolder(folder);
        }

        return item.ResolveLinkTarget(true) is { } target && IsAllowed(target, depth + 1);
    }

    private static bool IsVolumeMountPoint(string path)
    {
        if (!Path.EndsInDirectorySeparator(path))
            path += Path.DirectorySeparatorChar;

        // https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getvolumenameforvolumemountpointw
        // "The length of the output buffer, in TCHARs. A reasonable size for the buffer to accommodate the largest possible volume GUID path is 50 characters."
        return PInvoke.GetVolumeNameForVolumeMountPoint(path, stackalloc char[50]);
    }
}
