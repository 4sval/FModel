using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CUE4Parse.UE4.Versions;
using FModel.Framework;
using FModel.Services;
using FModel.Settings;

namespace FModel.ViewModels;

public class GameSelectorViewModel : ViewModel
{
    private DirectorySettings _selectedDirectory;
    public DirectorySettings SelectedDirectory
    {
        get => _selectedDirectory;
        set => SetProperty(ref _selectedDirectory, value);
    }

    private readonly ObservableCollection<DirectorySettings> _detectedDirectories;
    public ReadOnlyObservableCollection<DirectorySettings> DetectedDirectories { get; }
    public ReadOnlyObservableCollection<EGame> UeGames { get; }

    public GameSelectorViewModel(string gameDirectory)
    {
        var discovery = new GameDiscoveryService();
        _detectedDirectories = new ObservableCollection<DirectorySettings>(discovery.EnumerateInstalledGames());
        foreach (var dir in UserSettings.Default.PerDirectory.Values.Where(x => x.IsManual))
        {
            _detectedDirectories.Add((DirectorySettings) dir.Clone());
        }

        DetectedDirectories = new ReadOnlyObservableCollection<DirectorySettings>(_detectedDirectories);

        if (DetectedDirectories.FirstOrDefault(x => x.GameDirectory == gameDirectory) is { } detectedGame)
            SelectedDirectory = detectedGame;
        else if (GameDiscoveryService.IsGameDirectoryAvailable(gameDirectory))
            AddUndetectedDir(gameDirectory);
        else
            SelectedDirectory = DetectedDirectories.FirstOrDefault();

        UeGames = new ReadOnlyObservableCollection<EGame>(new ObservableCollection<EGame>(EnumerateUeGames()));
    }

    public void AddUndetectedDir(string gameDirectory) => AddUndetectedDir(GameDiscoveryService.GetGameName(gameDirectory), gameDirectory);
    public void AddUndetectedDir(string gameName, string gameDirectory)
    {
        var ueVersion = GameDiscoveryService.DetectEngineVersion(gameDirectory);
        var setting = DirectorySettings.Default(gameName, gameDirectory, true, ueVersion);
        UserSettings.Default.PerDirectory[gameDirectory] = setting;
        _detectedDirectories.Add(setting);
        SelectedDirectory = DetectedDirectories.Last();
    }

    public void DeleteSelectedGame()
    {
        UserSettings.Default.PerDirectory.Remove(SelectedDirectory.GameDirectory); // should not be a problem
        _detectedDirectories.Remove(SelectedDirectory);
        SelectedDirectory = DetectedDirectories.Last();
    }

    public int ClearMissingDirectories()
    {
        var removedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingDirectories = UserSettings.Default.PerDirectory
            .Where(x => !GameDiscoveryService.IsGameDirectoryAvailable(x.Value.GameDirectory))
            .Select(x => new KeyValuePair<string, string>(x.Key, x.Value.GameDirectory))
            .ToArray();

        foreach (var (key, gameDirectory) in missingDirectories)
        {
            UserSettings.Default.PerDirectory.Remove(key);
            removedDirectories.Add(gameDirectory);
        }

        var missingDetectedDirectories = _detectedDirectories
            .Where(x => !GameDiscoveryService.IsGameDirectoryAvailable(x.GameDirectory))
            .ToArray();

        foreach (var directory in missingDetectedDirectories)
        {
            _detectedDirectories.Remove(directory);
            removedDirectories.Add(directory.GameDirectory);
        }

        if (SelectedDirectory is null || !_detectedDirectories.Contains(SelectedDirectory))
            SelectedDirectory = DetectedDirectories.FirstOrDefault();

        return removedDirectories.Count;
    }

    private IEnumerable<EGame> EnumerateUeGames()
        => Enum.GetValues<EGame>()
            .GroupBy(value => (int)value)
            .Select(group => group.First())
            .OrderBy(value => ((int)value & 0xFF) == 0);
}
