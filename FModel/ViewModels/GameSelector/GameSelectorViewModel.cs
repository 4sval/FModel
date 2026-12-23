using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Data;
using FModel.Framework;
using FModel.Services;
using FModel.Settings;

namespace FModel.ViewModels.GameSelector;

public class GameSelectorViewModel : ViewModel
{
    public ObservableCollection<GameProfileViewModel> Games { get; } = [];
    public ICollectionView Library { get; }
    public GameSettings SelectedDirectory { get; private set; }
    public GameProfileViewModel Initial { get; }

    public GameSelectorViewModel(string gameDirectory)
    {
        var library = UserSettings.Default.PerDirectory;
        foreach (var live in GameDiscoveryService.LiveGames())
        {
            live.AddedUtc = null;
            library.TryAdd(live.GameDirectory, live);
        }

        foreach (var settings in library.Values)
            Games.Add(new GameProfileViewModel(settings));

        Initial = Find(gameDirectory);
        if (Initial == null && GameDiscoveryService.IsGameDirectoryAvailable(gameDirectory))
        {
            Initial = new GameProfileViewModel(ResolveDirectory(gameDirectory));
            Games.Add(Initial);
        }

        Initial?.IsCurrent = true;
        Library = CollectionViewSource.GetDefaultView(Games);
        Library.GroupDescriptions.Add(new SectionGroups());
        Sort(nameof(GameProfileViewModel.Name), ListSortDirection.Ascending);
    }

    private sealed class Section(string title)
    {
        public string Title { get; } = title;
        public bool IsExpanded { get; set; } = true;
    }

    private sealed class SectionGroups : GroupDescription
    {
        private readonly Section _pinned = new("Pinned");
        private readonly Section _recent = new("Recently Added");
        private readonly Section _live = new("Live");
        private readonly Section _all = new("All Games");

        public override object GroupNameFromItem(object item, int level, CultureInfo culture)
        {
            var game = (GameProfileViewModel) item;
            if (game.IsLive) return _live;
            return game.Pinned ? _pinned : game.RecentlyAdded ? _recent : _all;
        }
    }

    public static GameSettings ResolveDirectory(string path) =>
        GameDiscoveryService.LiveGames().FirstOrDefault(x => SamePath(x.GameDirectory, path))
        ?? GameSettings.Default(GameDiscoveryService.GetGameName(path), path, true, GameDiscoveryService.DetectEngineVersion(path));

    private static bool SamePath(string a, string b) =>
        string.Equals(a?.TrimEnd('\\', '/').Replace('/', '\\'), b?.TrimEnd('\\', '/').Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

    public GameProfileViewModel Find(string path, GameProfileViewModel except = null) =>
        Games.FirstOrDefault(x => x != except && SamePath(x.Directory, path));

    public void Sort(string property, ListSortDirection direction)
    {
        using (Library.DeferRefresh())
        {
            Library.SortDescriptions.Clear();
            Library.SortDescriptions.Add(new(nameof(GameProfileViewModel.SectionOrder), ListSortDirection.Ascending));
            Library.SortDescriptions.Add(new(nameof(GameProfileViewModel.Pinned), ListSortDirection.Descending));
            Library.SortDescriptions.Add(new(property, direction));
            if (property != nameof(GameProfileViewModel.Name))
                Library.SortDescriptions.Add(new(nameof(GameProfileViewModel.Name), ListSortDirection.Ascending));
        }
    }

    public GameProfileViewModel SaveProfile(GameProfileViewModel edit, GameProfileViewModel original = null)
    {
        var settings = edit.ToSettings();
        if (original == null)
        {
            settings.AddedUtc = settings.LastVisitedUtc = DateTime.UtcNow;
        }
        else
        {
            settings.IsPinned = original.Pinned;
        }

        var saved = new GameProfileViewModel(settings)
        {
            Summary = edit.Summary,
            IsCurrent = original?.IsCurrent ?? false
        };

        var preferences = UserSettings.Default;
        if (original != null)
        {
            preferences.PerDirectory.Remove(original.Directory);
            if (SamePath(preferences.GameDirectory, original.Directory))
                preferences.GameDirectory = settings.GameDirectory;

            Games.Remove(original);
        }

        preferences.PerDirectory[settings.GameDirectory] = settings;
        Games.Add(saved);
        return saved;
    }

    public void RemoveProfile(GameProfileViewModel game)
    {
        if (game.IsLive)
            return;

        var preferences = UserSettings.Default;
        preferences.PerDirectory.Remove(game.Directory);
        if (SamePath(preferences.GameDirectory, game.Directory))
            preferences.GameDirectory = string.Empty;

        Games.Remove(game);
    }

    public void Commit(GameProfileViewModel selected)
    {
        SelectedDirectory = selected.ToSettings();
        SelectedDirectory.LastVisitedUtc = DateTime.UtcNow;
        UserSettings.Default.PerDirectory[selected.Directory] = SelectedDirectory;
    }

    public bool ApplySelection()
    {
        var current = UserSettings.Default.CurrentDir;
        var next = SelectedDirectory;
        var mapping = (int) EEndpointType.Mapping;
        var sameProvider = current.Equals(next) && current.AesKeys?.MainKey == next.AesKeys?.MainKey &&
                           current.Endpoints[mapping].FilePath == next.Endpoints[mapping].FilePath &&
                           current.Endpoints[mapping].Overwrite == next.Endpoints[mapping].Overwrite;
        UserSettings.Default.CurrentDir = next;
        return sameProvider;
    }
}
