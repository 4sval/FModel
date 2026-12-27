using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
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

        foreach (var settings in library.Values.Where(x => !GameDiscoveryService.IsLiveGame(x.GameDirectory)))
            Games.Add(new GameProfileViewModel(settings));

        foreach (var live in GameDiscoveryService.LiveGames())
        {
            live.AddedUtc = null;
            library.TryAdd(live.GameDirectory, live);
            Games.Add(new GameProfileViewModel(library[live.GameDirectory]));
        }

        Initial = Find(gameDirectory);
        if (Initial == null && GameDiscoveryService.IsGameDirectoryAvailable(gameDirectory))
        {
            Initial = new GameProfileViewModel(ResolveDirectory(gameDirectory));
            Games.Add(Initial);
        }

        Initial?.IsCurrent = true;
        Library = CollectionViewSource.GetDefaultView(Games);
        Library.GroupDescriptions.Add(new PropertyGroupDescription(nameof(GameProfileViewModel.Section)));
        Sort(nameof(GameProfileViewModel.Name), ListSortDirection.Ascending);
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
            Library.SortDescriptions.Add(new(nameof(GameProfileViewModel.Section), ListSortDirection.Ascending));
            Library.SortDescriptions.Add(new(nameof(GameProfileViewModel.Pinned), ListSortDirection.Descending));
            Library.SortDescriptions.Add(new(property, direction));
            if (property != nameof(GameProfileViewModel.Name))
                Library.SortDescriptions.Add(new(nameof(GameProfileViewModel.Name), ListSortDirection.Ascending));
        }
    }

    public readonly record struct SaveProfileResult(GameProfileViewModel Game, bool ReloadAes, bool ReloadMappings);

    public SaveProfileResult SaveProfile(GameProfileViewModel edit, GameProfileViewModel original = null)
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

        var current = preferences.CurrentDir;
        var active = saved.IsCurrent && current != null && SamePath(current.GameDirectory, settings.GameDirectory);
        var reloadAes = active && edit.KeyChanged;
        var reloadMappings = active && edit.MappingChanged && current.UeVersion == saved.Version;
        if (reloadMappings)
            current.SaveMapping(saved.Mapping);

        if (reloadAes)
        {
            current.AesKeys = settings.AesKeys;
            current.LastAesReload = settings.LastAesReload;
        }

        return new SaveProfileResult(saved, reloadAes, reloadMappings);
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
