using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FModel.Framework;
using FModel.Services;
using Serilog;

namespace FModel.ViewModels.GameSelector;

public enum EDetectionStatus
{
    Queued,
    Existing,
    Failed,
    Ready
}

public sealed class DetectedGameViewModel(GameProfileViewModel game, EDetectionStatus status) : ViewModel
{
    public GameProfileViewModel Game { get; } = game;
    public EDetectionStatus Status { get; } = status;
    public bool CanSelect => Status == EDetectionStatus.Ready;

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, CanSelect && value);
    }
}

public sealed class GameDetectionViewModel(GameSelectorViewModel library, string folder = null) : ViewModel
{
    public sealed record ScanProgress(int Completed, int Total, string Status, string CurrentPath = "", int? Ready = null, bool IsConfiguring = false)
    {
        public bool IsReviewing => Ready.HasValue;
        public bool HasChoices => Ready > 0;
        public bool IsScanning => !IsConfiguring && !IsReviewing;
        public bool IsDiscovering => IsScanning && Total == 0;
    }

    private int _readyCount;

    public bool IsFolderScan => folder != null;
    public ObservableCollection<DetectedGameViewModel> Results { get; } = [];

    private ScanProgress _progress = new(0, 0, "", folder, IsConfiguring: folder != null);
    public ScanProgress Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    public IEnumerable<GameProfileViewModel> SelectedGames => Results
        .Where(result => result.IsSelected)
        .Select(result => result.Game);

    private int _selectedCount;
    public int SelectedCount
    {
        get => _selectedCount;
        private set
        {
            if (!SetProperty(ref _selectedCount, value))
                return;

            RaisePropertyChanged(nameof(CanConfirm));
            RaisePropertyChanged(nameof(AllSelected));
        }
    }

    public bool CanConfirm => SelectedCount > 0;

    public bool AllSelected
    {
        get => _readyCount > 0 && SelectedCount == _readyCount;
        set
        {
            foreach (var result in Results)
            {
                result.IsSelected = value;
            }
        }
    }

    public async Task ScanAsync(int depth, Func<GameProfileViewModel, CancellationToken, Task> inspect, CancellationToken token)
    {
        Progress = new(0, 0, folder == null ? "Looking for installations.." : "Searching for projects..", folder);

        var completed = 0;
        var total = 0;
        string status;
        try
        {
            var candidates = await Task.Run(() => GameDiscoveryService.DiscoverGames(folder, depth, token)
                .Select(settings => new GameProfileViewModel(settings)).ToArray(), token);
            token.ThrowIfCancellationRequested();

            total = candidates.Length;
            foreach (var game in candidates)
                Results.Add(new DetectedGameViewModel(game, EDetectionStatus.Queued));

            foreach (var candidate in candidates)
            {
                Progress = new(completed, total, $"{completed} of {total} scanned", candidate.Directory);
                var existing = library.Find(candidate.Directory);
                if (existing == null)
                    await inspect(candidate, token);

                token.ThrowIfCancellationRequested();
                Record(completed++, candidate, existing);
            }

            status = completed switch
            {
                0 => "No games found.",
                1 => "1 game found",
                _ => $"{completed} games found"
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            status = $"Stopped ({_readyCount} new)";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Game detection failed");
            status = "Detection failed. Check access to the game folders or add a game manually.";
        }

        while (Results.Count > completed)
            Results.RemoveAt(Results.Count - 1);

        Progress = new(completed, total, status, Ready: _readyCount);
    }

    private void Record(int index, GameProfileViewModel candidate, GameProfileViewModel existing)
    {
        if (existing != null)
        {
            Results[index] = new DetectedGameViewModel(existing, EDetectionStatus.Existing);
        }
        else if (candidate.Summary is not { Missing: false })
        {
            Results[index] = new DetectedGameViewModel(candidate, EDetectionStatus.Failed);
        }
        else
        {
            Results.RemoveAt(index);
            var result = new DetectedGameViewModel(candidate, EDetectionStatus.Ready);
            result.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DetectedGameViewModel.IsSelected))
                    SelectedCount += result.IsSelected ? 1 : -1;
            };
            Results.Insert(_readyCount++, result);
            result.IsSelected = true;
        }
    }
}
