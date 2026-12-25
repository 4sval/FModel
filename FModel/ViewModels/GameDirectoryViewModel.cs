using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using CUE4Parse.Compression;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.VirtualFileSystem;
using FModel.Framework;
using FModel.Settings;

namespace FModel.ViewModels;

public class FileItem : ViewModel
{
    public const string RootGroupName = "Game Archives";
    public const string LooseGroupName = "Loose Files";

    private string _name;
    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    public string FullPath { get; }
    public string RelativePath { get; }
    public string RelativeDirectory { get; }
    public string FolderGroup { get; }
    public bool IsSubfolderArchive { get; }
    public bool IsModArchive { get; }

    // Native nested-folder tree support (Explorer-style collapsible subfolders)
    public bool IsFolder { get; }
    public int Depth { get; set; }
    public Thickness IndentMargin => new(Depth * 16, 0, 0, 0);

    internal Action OnExpandedToggled { get; set; }

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                RaisePropertyChanged(nameof(FolderChevron));
                OnExpandedToggled?.Invoke();
            }
        }
    }

    public string FolderChevron => IsExpanded ? "▾" : "▸";

    internal List<FileItem> ChildFolders { get; } = [];
    internal List<FileItem> ChildArchives { get; } = [];

    private long _length;
    public long Length
    {
        get => _length;
        internal set => SetProperty(ref _length, value);
    }

    private int _fileCount;
    public int FileCount
    {
        get => _fileCount;
        set
        {
            if (SetProperty(ref _fileCount, value))
                RaisePropertyChanged(nameof(CountDisplay));
        }
    }

    public string CountDisplay => IsFolder
        ? $"{FileCount:N0} archive{(FileCount == 1 ? "" : "s")}"
        : $"{FileCount:N0} files";

    private string _mountPoint;
    public string MountPoint
    {
        get => _mountPoint;
        set => SetProperty(ref _mountPoint, value);
    }

    private bool _isEncrypted;
    public bool IsEncrypted
    {
        get => _isEncrypted;
        set => SetProperty(ref _isEncrypted, value);
    }

    private bool _isEnabled;
    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }

    private bool _isLooseFilesContainer;
    public bool IsLooseFilesContainer
    {
        get => _isLooseFilesContainer;
        set => SetProperty(ref _isLooseFilesContainer, value);
    }

    private string _key;
    public string Key
    {
        get => _key;
        set => SetProperty(ref _key, value);
    }

    private FGuid _guid;
    public FGuid Guid
    {
        get => _guid;
        set => SetProperty(ref _guid, value);
    }

    private CompressionMethod[] _compressionMethods;
    public CompressionMethod[] CompressionMethods
    {
        get => _compressionMethods;
        set => SetProperty(ref _compressionMethods, value);
    }

    public FileItem(string name, long length)
    {
        Name = name;
        FullPath = name;
        RelativePath = name;
        RelativeDirectory = string.Empty;
        FolderGroup = RootGroupName;
        Length = length;
    }

    public FileItem(string name, int fileCount, long length, bool isLooseFile)
    {
        Name = name;
        FullPath = name;
        RelativePath = name;
        RelativeDirectory = string.Empty;
        FolderGroup = isLooseFile ? LooseGroupName : RootGroupName;
        Length = length;
        FileCount = fileCount;
        IsLooseFilesContainer = isLooseFile;
        IsEnabled = true;
        Key = string.Empty;
        MountPoint = string.Empty;
        CompressionMethods = [];
    }

    /// <summary>Creates a collapsible folder node for subdirectory archives (e.g. ~mods, ~mods/VFX, DLC).</summary>
    public static FileItem CreateFolderNode(string folderName, string relativeDirPath, int depth)
    {
        return new FileItem(folderName, relativeDirPath, depth);
    }

    private FileItem(string folderName, string relativeDirPath, int depth)
    {
        IsFolder = true;
        Depth = depth;
        Name = folderName;
        FullPath = relativeDirPath;
        RelativePath = relativeDirPath;
        RelativeDirectory = relativeDirPath;
        FolderGroup = relativeDirPath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? folderName;
        IsSubfolderArchive = true;
        IsModArchive = IsModPath("/" + relativeDirPath + "/");
        IsEnabled = true;
        Key = string.Empty;
        MountPoint = relativeDirPath;
        CompressionMethods = [];
    }

    public FileItem(IAesVfsReader reader)
    {
        Name = reader.Name;
        FullPath = reader.Path ?? reader.Name;
        RelativePath = ComputeRelativePath(FullPath);
        RelativeDirectory = ResolveRelativeSubdirectory(FullPath);
        IsModArchive = IsModPath(FullPath);
        FolderGroup = string.IsNullOrEmpty(RelativeDirectory)
            ? RootGroupName
            : RelativeDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? RootGroupName;
        IsSubfolderArchive = !string.IsNullOrEmpty(RelativeDirectory);
        Length = reader.Length;
        Guid = reader.EncryptionKeyGuid;
        IsEncrypted = reader.IsEncrypted;
        IsEnabled = false;
        IsLooseFilesContainer = false;
        Key = string.Empty;
        FileCount = reader is IoStoreReader storeReader ? (int) storeReader.TocResource.Header.TocEntryCount - 1 : 0;
        CompressionMethods = reader.CompressionMethods;
    }

    public IEnumerable<FileItem> EnumerateDescendantArchives()
    {
        if (!IsFolder)
        {
            yield return this;
            yield break;
        }

        foreach (var archive in ChildArchives)
            yield return archive;

        foreach (var sub in ChildFolders)
        {
            foreach (var archive in sub.EnumerateDescendantArchives())
                yield return archive;
        }
    }

    public static bool IsModPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/~mods/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/logicmods/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/~mod/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns the relative subfolder path under Paks (e.g. "" for root archives, "~mods" or "~mods/VFX" for nested archives).
    /// </summary>
    public static string ResolveRelativeSubdirectory(string fullPath, string gameDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return string.Empty;

        var root = gameDirectory ?? UserSettings.Default?.GameDirectory;
        if (!string.IsNullOrWhiteSpace(root))
        {
            try
            {
                var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                var parentDir = Path.GetDirectoryName(Path.GetFullPath(fullPath));
                if (!string.IsNullOrEmpty(parentDir))
                {
                    var normalizedParent = Path.TrimEndingDirectorySeparator(parentDir);
                    if (normalizedParent.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                        return string.Empty;

                    if (normalizedParent.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        var relDir = normalizedParent[(normalizedRoot.Length + 1)..].Replace('\\', '/').Trim('/');
                        var paksMarker = relDir.IndexOf("/Paks/", StringComparison.OrdinalIgnoreCase);
                        if (paksMarker >= 0)
                            relDir = relDir[(paksMarker + "/Paks/".Length)..];
                        else if (relDir.EndsWith("/Paks", StringComparison.OrdinalIgnoreCase) || relDir.Equals("Paks", StringComparison.OrdinalIgnoreCase))
                            return string.Empty;

                        return relDir;
                    }
                }
            }
            catch
            {
                // Virtual / streamed archive path
            }
        }

        var norm = fullPath.Replace('\\', '/');
        var idx = norm.IndexOf("/~mods/", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var tail = norm[(idx + 1)..];
            var lastSlash = tail.LastIndexOf('/');
            return lastSlash > 0 ? tail[..lastSlash] : "~mods";
        }

        return string.Empty;
    }

    public static string ResolveFolderGroup(string fullPath, string gameDirectory = null)
    {
        var relDir = ResolveRelativeSubdirectory(fullPath, gameDirectory);
        if (string.IsNullOrEmpty(relDir))
            return RootGroupName;
        return relDir.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? RootGroupName;
    }

    public static bool IsInsideSubfolder(string fullPath, string gameDirectory = null)
        => !string.IsNullOrEmpty(ResolveRelativeSubdirectory(fullPath, gameDirectory));

    private static string ComputeRelativePath(string fullPath)
    {
        var root = UserSettings.Default?.GameDirectory;
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(fullPath))
            return fullPath ?? string.Empty;

        try
        {
            var rel = Path.GetRelativePath(root, fullPath);
            return rel.StartsWith("..", StringComparison.Ordinal) ? fullPath : rel;
        }
        catch
        {
            return fullPath;
        }
    }

    public override string ToString() => $"{Name} | {Key}";
}

public partial class GameDirectoryViewModel : ViewModel
{
    // Flat list of all real archives (kept for Archives Info JSON and direct lookup)
    public readonly ObservableCollection<FileItem> DirectoryFiles = [];

    // Flattened visible tree (root folders + root archives + expanded subfolder children) bound to DirectoryFilesListBox
    public ObservableCollection<FileItem> VisibleItems { get; } = [];

    private readonly Dictionary<string, FileItem> _foldersByRelPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileItem> _rootFolders = [];
    private readonly List<FileItem> _rootArchives = [];
    private FileItem _looseFilesItem;
    private DispatcherTimer _refreshTimer;
    private bool _refreshPending;

    public EArchiveSortMode SortMode
    {
        get => UserSettings.Default.ArchiveSortMode;
        set
        {
            if (UserSettings.Default.ArchiveSortMode == value) return;
            UserSettings.Default.ArchiveSortMode = value;
            RaisePropertyChanged(nameof(SortMode));
            RaiseSortIndicators();
            RebuildVisibleItems();
        }
    }

    public string NameHeaderLabel => SortMode switch
    {
        EArchiveSortMode.NameAscending => "Archive ▲",
        EArchiveSortMode.NameDescending => "Archive ▼",
        _ => "Archive"
    };

    public string FilesHeaderLabel => SortMode switch
    {
        EArchiveSortMode.FileCountDescending => "Files ▼",
        EArchiveSortMode.FileCountAscending => "Files ▲",
        _ => "Files"
    };

    public string SizeHeaderLabel => SortMode switch
    {
        EArchiveSortMode.SizeDescending => "Size ▼",
        EArchiveSortMode.SizeAscending => "Size ▲",
        _ => "Size"
    };

    private readonly Regex _hiddenArchives = ArchivesRegex();

    public void ToggleSortColumn(string column)
    {
        SortMode = column switch
        {
            "Name" => SortMode == EArchiveSortMode.NameAscending
                ? EArchiveSortMode.NameDescending
                : EArchiveSortMode.NameAscending,
            "Files" => SortMode == EArchiveSortMode.FileCountDescending
                ? EArchiveSortMode.FileCountAscending
                : EArchiveSortMode.FileCountDescending,
            "Size" => SortMode == EArchiveSortMode.SizeDescending
                ? EArchiveSortMode.SizeAscending
                : EArchiveSortMode.SizeDescending,
            _ => SortMode
        };
    }

    public void ToggleFolder(FileItem folder)
    {
        if (folder is not { IsFolder: true }) return;
        folder.IsExpanded = !folder.IsExpanded;
    }

    private void RaiseSortIndicators()
    {
        RaisePropertyChanged(nameof(NameHeaderLabel));
        RaisePropertyChanged(nameof(FilesHeaderLabel));
        RaisePropertyChanged(nameof(SizeHeaderLabel));
    }

    public void Add(IAesVfsReader reader)
    {
        if (reader.Game is not EGame.GAME_CinderCity && !_hiddenArchives.IsMatch(reader.Name)) return;

        var fileItem = new FileItem(reader);
        RunOnUi(() =>
        {
            DirectoryFiles.Add(fileItem);
            InsertIntoTree(fileItem);
            ScheduleRebuild();
        });
    }

    public void AddLooseFiles(int fileCount)
    {
        if (fileCount < 1) return;

        RunOnUi(() =>
        {
            if (_looseFilesItem != null)
            {
                _looseFilesItem.FileCount += fileCount;
            }
            else
            {
                _looseFilesItem = new FileItem("Loose Files", fileCount, 0, true);
                DirectoryFiles.Add(_looseFilesItem);
            }
            ScheduleRebuild();
        });
    }

    public void Verify(IAesVfsReader reader)
    {
        RunOnUi(() =>
        {
            var file = DirectoryFiles.FirstOrDefault(x => string.Equals(x.FullPath, reader.Path, StringComparison.OrdinalIgnoreCase))
                       ?? DirectoryFiles.FirstOrDefault(x => x.Name == reader.Name);
            if (file is null) return;

            file.IsEnabled = true;
            file.MountPoint = reader.MountPoint;
            file.FileCount = reader.FileCount;
            if (SortMode is EArchiveSortMode.FileCountDescending or EArchiveSortMode.FileCountAscending)
                ScheduleRebuild();
        });
    }

    public void Disable(IAesVfsReader reader)
    {
        RunOnUi(() =>
        {
            var file = DirectoryFiles.FirstOrDefault(x => string.Equals(x.FullPath, reader.Path, StringComparison.OrdinalIgnoreCase))
                       ?? DirectoryFiles.FirstOrDefault(x => x.Name == reader.Name);
            if (file is null) return;

            file.IsEnabled = false;
        });
    }

    private void InsertIntoTree(FileItem archive)
    {
        if (string.IsNullOrEmpty(archive.RelativeDirectory))
        {
            archive.Depth = 0;
            _rootArchives.Add(archive);
            return;
        }

        var parts = archive.RelativeDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries);
        FileItem parent = null;
        var currentPath = string.Empty;

        for (var i = 0; i < parts.Length; i++)
        {
            currentPath = i == 0 ? parts[i] : $"{currentPath}/{parts[i]}";
            if (!_foldersByRelPath.TryGetValue(currentPath, out var folder))
            {
                folder = FileItem.CreateFolderNode(parts[i], currentPath, i);
                folder.OnExpandedToggled = RebuildVisibleItems;
                _foldersByRelPath[currentPath] = folder;
                if (parent == null) _rootFolders.Add(folder);
                else parent.ChildFolders.Add(folder);
            }

            folder.FileCount++;
            folder.Length += archive.Length;
            parent = folder;
        }

        archive.Depth = parts.Length;
        parent!.ChildArchives.Add(archive);
    }

    private void ScheduleRebuild()
    {
        if (_refreshPending) return;
        _refreshPending = true;

        if (Application.Current?.Dispatcher == null)
        {
            _refreshPending = false;
            RebuildVisibleItems();
            return;
        }

        _refreshTimer ??= new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(60)
        };
        _refreshTimer.Tick -= OnRefreshTimerTick;
        _refreshTimer.Tick += OnRefreshTimerTick;
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void OnRefreshTimerTick(object sender, EventArgs e)
    {
        _refreshTimer?.Stop();
        _refreshPending = false;
        RebuildVisibleItems();
    }

    public void RebuildVisibleItems()
    {
        RunOnUi(() =>
        {
            _refreshPending = false;
            VisibleItems.Clear();

            // 1. Collapsible subfolder nodes first (like Windows Explorer — collapsed by default!)
            foreach (var folder in SortItems(_rootFolders))
                AddFolderRecursive(folder);

            // 2. Root game archives directly below
            foreach (var archive in SortItems(_rootArchives))
                VisibleItems.Add(archive);

            // 3. Loose files container if present
            if (_looseFilesItem != null)
                VisibleItems.Add(_looseFilesItem);
        });
    }

    private void AddFolderRecursive(FileItem folder)
    {
        VisibleItems.Add(folder);
        if (!folder.IsExpanded) return;

        foreach (var childFolder in SortItems(folder.ChildFolders))
            AddFolderRecursive(childFolder);

        foreach (var childArchive in SortItems(folder.ChildArchives))
            VisibleItems.Add(childArchive);
    }

    private IEnumerable<FileItem> SortItems(List<FileItem> items)
    {
        return SortMode switch
        {
            EArchiveSortMode.NameDescending => items.OrderByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase),
            EArchiveSortMode.SizeDescending => items.OrderByDescending(x => x.Length).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            EArchiveSortMode.SizeAscending => items.OrderBy(x => x.Length).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            EArchiveSortMode.FileCountDescending => items.OrderByDescending(x => x.FileCount).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            EArchiveSortMode.FileCountAscending => items.OrderBy(x => x.FileCount).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        };
    }

    private static void RunOnUi(Action action)
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            dispatcher.Invoke(action);
        else
            action();
    }

    [GeneratedRegex(@"^(?!global|pakchunk.+(optional|ondemand)\-).+(pak|utoc)$", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ArchivesRegex();
}
