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

public sealed class GameDetectionViewModel(GameSelectorViewModel library) : ViewModel
{
    public sealed record Result(GameProfileViewModel Game, EDetectionStatus Status);

    public ObservableCollection<Result> Results { get; } = [];
    public List<GameProfileViewModel> Pending { get; } = [];

    public sealed record ScanProgress(int Completed, int Total, string Status, string CurrentPath = "", int? Ready = null)
    {
        public bool IsReviewing => Ready.HasValue;
        public bool CanConfirm => Ready > 0;
        public string Title => IsReviewing ? "Review detected games" : "Detecting Games";
        public bool IsScanning => !IsReviewing;
        public bool IsDiscovering => IsScanning && Total == 0;
    }

    private ScanProgress _progress = new(0, 0, "Looking for installations..");
    public ScanProgress Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    public async Task ScanAsync(Func<GameProfileViewModel, CancellationToken, Task> inspect, CancellationToken token)
    {
        var completed = 0;
        var total = 0;
        string status;
        try
        {
            var candidates = await Task.Run(() => GameDiscoveryService.DiscoverGames()
                .TakeWhile(_ => !token.IsCancellationRequested)
                .Select(settings => new GameProfileViewModel(settings)).ToArray(), token);
            token.ThrowIfCancellationRequested();

            total = candidates.Length;
            foreach (var game in candidates)
                Results.Add(new Result(game, EDetectionStatus.Queued));

            foreach (var candidate in candidates)
            {
                Progress = new(completed, total, $"{completed} of {total} scanned", candidate.Directory);
                var existing = library.Find(candidate.Directory);
                if (existing == null)
                    await inspect(candidate, token);

                token.ThrowIfCancellationRequested();
                Record(completed++, candidate, existing);
            }
            status = $"{completed} scanned / {Pending.Count} ready to add";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            status = $"Stopped / {Pending.Count} ready to add";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Game detection failed");
            status = "Detection failed. Check launcher access or add a game manually.";
        }

        while (Results.Count > completed)
            Results.RemoveAt(Results.Count - 1);

        Progress = new(completed, total, status, Ready: Pending.Count);
    }

    private void Record(int index, GameProfileViewModel candidate, GameProfileViewModel existing)
    {
        if (existing != null)
        {
            Results[index] = new Result(existing, EDetectionStatus.Existing);
        }
        else if (candidate.Summary is not { Missing: false })
        {
            Results[index] = new Result(candidate, EDetectionStatus.Failed);
        }
        else
        {
            Results.RemoveAt(index);
            Results.Insert(Pending.Count, new Result(candidate, EDetectionStatus.Ready));
            Pending.Add(candidate);
        }
    }
}
