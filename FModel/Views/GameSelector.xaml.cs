using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using CUE4Parse.MappingsProvider.Usmap;
using FModel.Extensions;
using FModel.Integrations;
using FModel.Services;
using FModel.Settings;
using FModel.ViewModels;
using FModel.ViewModels.GameSelector;
using Microsoft.Win32;
using Serilog;
using Adonis = AdonisUI.Controls;

namespace FModel.Views;

public partial class GameSelector
{
    private readonly GameSelectorViewModel _model;
    private readonly HashSet<EGameSection> _collapsedSections = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _workers = new(3);

    private CancellationTokenSource _scan;

    private GameDetectionViewModel _detection;

    private DetectedGameViewModel _detectionAnchor;
    private GameProfileViewModel _removalAnchor;

    private GameProfileViewModel _beforeScan;
    private GameProfileViewModel _draft;
    private GameProfileViewModel _editing;
    private string _focusedPath;
    private string _sort = nameof(GameProfileViewModel.Name);
    private ListSortDirection _direction;
    private bool _suppressSelectionChanged;
    private double? _pinOffset;

    private GameProfileViewModel Current => Editor.DataContext as GameProfileViewModel;
    private bool IsRemoving => Games.SelectionMode == SelectionMode.Multiple;

    public GameSelector(GameSelectorViewModel model)
    {
        _model = model;
        InitializeComponent();
        DataContext = model;

        Versions.ItemsSource = SettingsViewModel.EnumerateUeGames().ToArray();
        Compression.ItemsSource = SettingsViewModel.EnumerateMappingCompressions();
        Compression.SelectedItem = UserSettings.Default.MappingCompression;
        if (Compression.SelectedIndex < 0)
            Compression.SelectedIndex = 0;

        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 24);

        _model.Library.Filter = Matches;
        ShowProfile(null);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_draft == null && _model.Initial != null)
            Select(_model.Initial);

        UpdateEmpty();
        _ = RefreshRecentGames();

        await Task.WhenAll(_model.Games.Select(game => Inspect(game, initial: true)));

        if (!_lifetime.IsCancellationRequested && (_sort == nameof(GameProfileViewModel.SizeBytes) || _model.Games.Any(game => game.Section == EGameSection.Inactive)))
            Refresh();
    }

    private async Task RefreshRecentGames()
    {
        var previous = DateTime.UtcNow;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));

        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
            {
                var now = DateTime.UtcNow;
                if (_model.Games.Any(game => game.RecentUntil > previous && game.RecentUntil <= now))
                    Refresh();

                previous = now;
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // The selector was closed
        }
    }

    private void OnClosed(object sender, EventArgs e) => _lifetime.Cancel();

    private bool Matches(object item)
    {
        var game = (GameProfileViewModel) item;
        var query = Search.Text.Trim();

        return game.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               game.Directory.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               game.Version.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateEmpty()
    {
        NoGames.Visibility = _model.Games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoMatches.Visibility = _model.Games.Count > 0 && _model.Library.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        Refresh();
    }

    private void OnClearSearch(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        Search.Focus();
    }

    private void OnViewportChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_pinOffset is { } offset && e.OriginalSource is ScrollViewer viewer && Math.Abs(e.VerticalOffset - Math.Min(offset, viewer.ScrollableHeight)) > 0.5)
            Games.FindVisualChild<VirtualizingStackPanel>().SetVerticalOffset(offset);

        if (e.ViewportWidthChange != 0 && e.ViewportWidth > 0)
            HeaderViewport.Width = e.ViewportWidth;
    }

    private void OnClearSelection(object sender, RoutedEventArgs e) => Select(null);

    private SelectionScope SuppressSelectionChanged() => new(this);

    private readonly struct SelectionScope : IDisposable
    {
        private readonly GameSelector _selector;
        private readonly bool _previous;

        public SelectionScope(GameSelector selector)
        {
            _selector = selector;
            _previous = selector._suppressSelectionChanged;
            selector._suppressSelectionChanged = true;
        }

        public void Dispose() => _selector._suppressSelectionChanged = _previous;
    }

    private void Refresh(Action refresh = null)
    {
        var selected = Games.SelectedItem;
        using (SuppressSelectionChanged())
        {
            (refresh ?? _model.Library.Refresh)();
            if (IsRemoving)
            {
                foreach (var game in RemovalList.Items)
                {
                    if (Games.Items.Contains(game) && !Games.SelectedItems.Contains(game))
                        Games.SelectedItems.Add(game);
                }
            }
            else
            {
                Games.SelectedItem = selected != null && Games.Items.Contains(selected) ? selected : null;
            }
        }

        if (!IsRemoving && _draft == null && _detection == null && _editing != Games.SelectedItem)
            ShowProfile(Games.SelectedItem as GameProfileViewModel);

        UpdateEmpty();
    }

    private void OnSectionLoaded(object sender, RoutedEventArgs e) => RestoreSection((ToggleButton) sender);

    private void OnSectionChanged(object sender, DependencyPropertyChangedEventArgs e) => RestoreSection((ToggleButton) sender);

    private void RestoreSection(ToggleButton header)
    {
        if (header.DataContext is CollectionViewGroup { Name: EGameSection section })
            header.IsChecked = !_collapsedSections.Contains(section);
    }

    private void OnSectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: CollectionViewGroup { Name: EGameSection section } } header)
            return;

        if (header.IsChecked == true)
        {
            _collapsedSections.Remove(section);
        }
        else
        {
            _collapsedSections.Add(section);
        }
    }

    private void OnSort(object sender, RoutedEventArgs e)
    {
        var column = (Button) sender;
        var key = (string) column.Tag;
        var descending = key == _sort
            ? _direction == ListSortDirection.Ascending
            : key is nameof(GameProfileViewModel.LastVisited) or nameof(GameProfileViewModel.SizeBytes);

        _direction = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        _sort = key;

        foreach (Button header in Headers.Children)
            header.CommandParameter = header == column ? _direction.ToString() : null;

        Refresh(() => _model.Sort(key, _direction));
    }

    private void Select(GameProfileViewModel game)
    {
        using (SuppressSelectionChanged())
            Games.SelectedItem = game;

        ShowProfile(game);

        if (game != null)
            Games.ScrollIntoView(game);
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            e.OriginalSource is not DependencyObject source ||
            source.FindAncestor<Button>() != null ||
            ItemsControl.ContainerFromElement(Games, source) is not ListBoxItem row)
            return;

        if (IsRemoving)
        {
            if (row.DataContext is not GameProfileViewModel { CanRemove: true } game)
                return;

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                e.Handled = ToggleRemovalRange(game);

            if (!e.Handled)
                _removalAnchor = game;
        }
        else if (row.IsSelected)
        {
            e.Handled = true;
            Select(null);
        }
    }

    private static bool ApplyRange<T>(System.Collections.IList items, T anchor, T target, Action<T> apply) where T : class
    {
        if (anchor == null)
            return false;

        var start = items.IndexOf(anchor);
        var end = items.IndexOf(target);
        if (start < 0 || end < 0)
            return false;

        for (var i = Math.Min(start, end); i <= Math.Max(start, end); i++)
            apply((T) items[i]);

        return true;
    }

    private bool ToggleRemovalRange(GameProfileViewModel target)
    {
        if (_removalAnchor == null || _collapsedSections.Contains(_removalAnchor.Section))
            return false;

        var select = !Games.SelectedItems.Contains(target);
        return ApplyRange(Games.Items, _removalAnchor, target, game =>
        {
            if (!game.CanRemove || _collapsedSections.Contains(game.Section) || Games.SelectedItems.Contains(game) == select)
                return;

            if (select)
            {
                Games.SelectedItems.Add(game);
            }
            else
            {
                Games.SelectedItems.Remove(game);
            }
        });
    }

    private void OnResetChanges(object sender, RoutedEventArgs e) => ShowProfile(_editing);

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChanged || _draft != null || _detection != null)
            return;

        if (IsRemoving)
        {
            foreach (var game in e.RemovedItems)
            {
                RemovalList.Items.Remove(game);
            }

            foreach (GameProfileViewModel game in e.AddedItems)
            {
                if (game.CanRemove)
                    RemovalList.Items.Add(game);
            }

            return;
        }

        ShowProfile(Games.SelectedItem as GameProfileViewModel);
    }

    private void ShowProfile(GameProfileViewModel game)
    {
        Current?.PropertyChanged -= OnEditChanged;

        Versions.ClearFilter();

        _editing = _draft == null ? game : null;
        Editor.DataContext = _draft ?? _editing?.EditCopy();

        if (_editing != null)
            Current.PropertyChanged += OnEditChanged;

        UpdatePanel();
        UpdateEditorActions();
        Editor.ScrollToTop();
    }

    private void UpdatePanel()
    {
        Notice.Text = "";
        var detecting = _detection != null;
        var adding = _draft != null;
        var browsing = !detecting && !adding && !IsRemoving;

        Detection.Visibility = DetectionActions.Visibility = detecting ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = browsing && Current == null ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = !detecting && !IsRemoving && Current != null ? Visibility.Visible : Visibility.Collapsed;
        Removal.Visibility = RemovalActions.Visibility = IsRemoving ? Visibility.Visible : Visibility.Collapsed;
        AddActions.Visibility = adding ? Visibility.Visible : Visibility.Collapsed;
        GameActions.Visibility = browsing ? Visibility.Visible : Visibility.Collapsed;

        LibraryPanel.IsEnabled = !detecting && !adding;
        Actions.IsEnabled = browsing;
    }

    private void OnEditChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GameProfileViewModel.Summary) or nameof(GameProfileViewModel.Platform))
            return;

        Notice.Text = "";
        UpdateEditorActions();
    }

    private void UpdateEditorActions()
    {
        var dirty = _editing != null && Current.HasChanges;
        SaveChanges.IsEnabled = dirty;
        Accept.IsEnabled = _editing != null && !dirty && GameDiscoveryService.IsGameDirectoryAvailable(_editing.Directory);
    }

    private async Task Inspect(GameProfileViewModel game, bool infer = false, bool initial = false, CancellationToken token = default)
    {
        if (token == default)
            token = _lifetime.Token;

        var path = game.Directory;
        var icon = game.IconPath;

        try
        {
            await _workers.WaitAsync(token);
            try
            {
                if (infer)
                    await InferProfile(game, path, token);

                if (path != game.Directory || icon != game.IconPath)
                    return;

                var summary = await Task.Run(() => new GameSummaryViewModel(path, icon, token), token);
                if (path != game.Directory || icon != game.IconPath || token.IsCancellationRequested)
                    return;

                var previousSection = game.Section;
                game.Summary = summary;
                if (game == _editing && Current.Directory == path && Current.IconPath == icon)
                    Current.Summary = summary;

                if (!initial && (game.Section != previousSection || _sort == nameof(GameProfileViewModel.SizeBytes)) && _model.Games.Contains(game))
                    Refresh();
            }
            finally
            {
                _workers.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The selector was closed or the scan was stopped.
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Unable to inspect {Path}", path);
            if (Current == game)
                Notice.Text = "Could not scan this path.";
        }
    }

    private async Task InferProfile(GameProfileViewModel game, string path, CancellationToken token)
    {
        var name = game.Name;
        var version = game.Version;
        if (!await Task.Run(() => GameDiscoveryService.IsGameDirectoryAvailable(path), token))
            return;

        var guess = await Task.Run(() =>
        {
            var title = GameDiscoveryService.GetGameName(path);
            return (Name: title, Version: GameDiscoveryService.DetectEngineVersion(path));
        }, token);

        token.ThrowIfCancellationRequested();
        if (path != game.Directory || game != _draft)
            return;

        if (game.Name == name && string.IsNullOrWhiteSpace(name))
            game.Name = guess.Name;

        if (game.Version == version)
            game.Version = guess.Version;
    }

    private void OnAdd(object sender, RoutedEventArgs e) => AddManualGame("");

    public void AddManualGame(string directory)
    {
        if (IsRemoving || _detection != null || !Editor.IsEnabled)
            return;

        if (directory.Length > 0 && !GamePath.IsAllowed(directory))
        {
            Notice.Text = GamePath.Warning;
            return;
        }

        _draft = new GameProfileViewModel { Directory = directory };
        ShowProfile(_draft);
        GameName.Focus();

        if (directory.Length > 0)
            InspectDraft();
    }

    private async void InspectDraft()
    {
        var draft = _draft;
        var path = draft.Directory;

        Create.IsEnabled = false;
        ScanSpinner.Visibility = Visibility.Visible;

        await Inspect(draft, infer: true);
        if (draft != _draft || path != draft.Directory)
            return;

        ScanSpinner.Visibility = Visibility.Collapsed;
        Create.IsEnabled = true;
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var configured = GameDiscoveryService.IsGameDirectoryAvailable(Current.Directory)
            ? Current.Directory
            : Current.OriginalDirectory ?? Current.Directory;

        if (GamePathDialog.Browse(this, configured) is not { } path)
            return;

        Current.Directory = path;
        InspectPath(Current);
    }

    private void OnPathFocused(object sender, KeyboardFocusChangedEventArgs e) => _focusedPath = DirectoryBox.Text;

    private void OnPathChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Current is not { } game || _focusedPath == game.Directory)
            return;

        game.Directory = game.Directory.Trim().Trim('"');
        InspectPath(game);
    }

    private void InspectPath(GameProfileViewModel game)
    {
        if (!game.IsLive && game.Directory.Length > 0 && !GamePath.IsAllowed(game.Directory))
        {
            Notice.Text = GamePath.Warning;
            game.Summary = null;

            if (game == _draft)
            {
                Create.IsEnabled = true;
                ScanSpinner.Visibility = Visibility.Collapsed;
            }

            return;
        }

        if (game == _draft)
            InspectDraft();
        else
            _ = Inspect(game);
    }

    public GameProfileViewModel MappingDropTarget => Editor.IsVisible && Editor.IsEnabled ? Current : null;
    public GameSettings ActiveMappingTarget => Empty.IsVisible && IsEnabled ? UserSettings.Default.CurrentDir : null;

    public void OnMappingApplied(string path)
    {
        if (ActiveMappingTarget is not { } active)
            return;

        _model.Find(active.GameDirectory)?.SaveMapping(path);
        Notice.Text = $"Applied {Path.GetFileName(path)} to {active.GameName}.";
        SaveLibrary();
    }

    private void OnMapping(object sender, RoutedEventArgs e)
    {
        if (SettingsView.BrowseMappingFile(this, Current.Mapping) is { } path)
            Current.Mapping = path;
    }

    private async void OnGenerateMapping(object sender, RoutedEventArgs e)
    {
        if (Current is not { CanGenerateMapping: true } game || Compression.SelectedItem is not EUsmapCompressionMethod compression)
            return;

        var path = game.Directory;
        var version = game.Version;
        var previous = game.Mapping;

        Editor.IsEnabled = LibraryPanel.IsEnabled = Actions.IsEnabled = Accept.IsEnabled = false;
        MappingSpinner.Visibility = Visibility.Visible;
        Notice.Text = "";

        try
        {
            var result = await MappingService.GenerateAsync(
                path,
                UserSettings.Default.MappingsDirectory,
                version,
                compression,
                game.Name,
                folder => IsVisible ? SettingsView.BrowseGameBinary(this, folder) : null);

            if (result == null || _lifetime.IsCancellationRequested)
                return;

            if (game == Current && game.Directory == path && game.Version == version && game.Mapping == previous)
            {
                game.Mapping = result;
                Notice.Text = $"Generated {Path.GetFileName(result)}";
                if (_editing != null && _editing.Directory == path && _editing.Version == version)
                    SaveGeneratedMapping(game, result);
            }
            else
            {
                Notice.Text = $"Profile changed. Mapping saved to {result}";
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Mapping generation failed for {Directory}", path);
            Notice.Text = "Mapping generation failed. It's expected for protected games.";
        }
        finally
        {
            MappingSpinner.Visibility = Visibility.Collapsed;
            Editor.IsEnabled = true;
            LibraryPanel.IsEnabled = Actions.IsEnabled = _draft == null;
            UpdateEditorActions();
        }
    }

    private void SaveGeneratedMapping(GameProfileViewModel edit, string path)
    {
        _editing.SaveMapping(path);
        edit.AcceptMapping(path);
        SaveLibrary();

        var current = UserSettings.Default.CurrentDir;
        if (!_editing.IsCurrent || current?.GameDirectory != edit.Directory || current.UeVersion != edit.Version)
            return;

        try
        {
            var app = ApplicationService.ApplicationView;
            app.CUE4Parse.ApplyMappingFile(path);
            app.RefreshAssetResolution();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unable to apply generated mapping {Path}", path);
        }
    }

    private void OnIcon(object sender, RoutedEventArgs e)
    {
        var directory = Current.Directory;
        if (File.Exists(directory))
            directory = Path.GetDirectoryName(directory);

        var dialog = new OpenFileDialog
        {
            InitialDirectory = Directory.Exists(directory) ? directory : string.Empty,
            Filter = "Images and applications|*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.exe"
        };
        if (dialog.ShowDialog(this) != true)
            return;
        if (GameSummaryViewModel.LoadIcon(dialog.FileName) == null)
        {
            Notice.Text = "Unable to read the selected icon.";
            return;
        }

        Current.IconPath = dialog.FileName;
        _ = Inspect(Current);
    }

    private void OnResetIcon(object sender, RoutedEventArgs e)
    {
        Current.IconPath = null;
        _ = Inspect(Current);
    }

    private async void OnSaveProfile(object sender, RoutedEventArgs e)
    {
        var edit = Current;
        edit.Directory = edit.Directory.Trim().Trim('"');
        var directoryInUse = _model.Find(edit.Directory, _editing) != null;

        if (!edit.Validate(directoryInUse))
        {
            Notice.Text = edit.Error;
            return;
        }

        var rescan = edit.Summary == null || edit.Directory != edit.OriginalDirectory || edit.IconPath != _editing?.IconPath;

        GameSelectorViewModel.SaveProfileResult result;
        using (SuppressSelectionChanged())
            result = _model.SaveProfile(edit, _editing);

        var game = result.Game;
        _draft = null;

        if (!Matches(game))
            Search.Clear();

        Select(game);
        UpdateEmpty();
        SaveLibrary();

        if (rescan)
            _ = Inspect(game);

        if (!result.ReloadAes && !result.ReloadMappings)
            return;

        var app = ApplicationService.ApplicationView;
        IsEnabled = false;
        try
        {
            if (result.ReloadMappings)
            {
                await app.CUE4Parse.InitMappings();
                app.RefreshAssetResolution();
            }

            if (result.ReloadAes && !await app.ReloadAes())
                Notice.Text = "Could not reload the game archives.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unable to reload active game settings");
            Notice.Text = "Profile saved, but the active game settings could not be reloaded.";
        }
        finally
        {
            IsEnabled = true;
            if (!_lifetime.IsCancellationRequested)
                app.Status.SetStatus(EStatusKind.Configuring);
        }
    }

    private void OnDiscard(object sender, RoutedEventArgs e)
    {
        _draft = null;
        Create.IsEnabled = true;
        ScanSpinner.Visibility = Visibility.Collapsed;
        ShowProfile(Games.SelectedItem as GameProfileViewModel);
    }

    private void OnPin(object sender, RoutedEventArgs e)
    {
        var button = (Button) sender;
        var game = (GameProfileViewModel) button.DataContext;
        var library = (IEditableCollectionView) _model.Library;
        var selected = Games.SelectedItem;

        // Keep the viewport anchored during regrouping, before WPF renders the new rows
        _pinOffset = button.FindAncestor<ScrollViewer>().VerticalOffset;
        try
        {
            using var selection = SuppressSelectionChanged();
            library.EditItem(game);
            game.TogglePin();
            library.CommitEdit();
            Games.SelectedItem = selected;
        }
        finally
        {
            Dispatcher.InvokeAsync(() => _pinOffset = null, DispatcherPriority.ContextIdle);
        }

        SaveLibrary();
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        var game = (GameProfileViewModel) ((Button) sender).DataContext;
        var path = game.Directory;
        if (game.IsLive || !GameDiscoveryService.IsGameDirectoryAvailable(path))
            return;

        if (AndroidPackage.IsPackage(path))
            path = Path.GetDirectoryName(path);

        if (!Directory.Exists(path))
        {
            Notice.Text = "This folder is unavailable.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(Path.GetFullPath(path)) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            Notice.Text = ex.Message;
        }
    }

    private void SaveLibrary()
    {
        try
        {
            UserSettings.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error(ex, "Unable to save the game library");
            Notice.Text = "Could not save your library.";
        }
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        var game = sender == RemoveProfile ? _editing : (GameProfileViewModel) ((Button) sender).DataContext;
        if (game.CanRemove)
        {
            ConfirmRemoval([game]);
        }
    }

    private void OnOpenMenu(object sender, RoutedEventArgs e)
    {
        var button = (Button) sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.IsOpen = true;
    }

    private void OnChooseRemoval(object sender, RoutedEventArgs e)
    {
        if (!_model.Games.Any(game => game.CanRemove))
        {
            Notice.Text = "No profiles to remove.";
            return;
        }

        SetRemovalMode(true);
    }

    private void OnCancelRemoval(object sender, RoutedEventArgs e) => SetRemovalMode(false);

    private void SetRemovalMode(bool enabled)
    {
        _removalAnchor = null;
        using (SuppressSelectionChanged())
        {
            Games.UnselectAll();
            Games.SelectionMode = enabled ? SelectionMode.Multiple : SelectionMode.Single;
            RemovalList.Items.Clear();

            if (!enabled && _editing != null && Games.Items.Contains(_editing))
                Games.SelectedItem = _editing;
        }

        if (!enabled && _editing != Games.SelectedItem)
        {
            ShowProfile(null);
        }
        else
        {
            UpdatePanel();
        }
    }

    private void OnRemoveSelected(object sender, RoutedEventArgs e) => ConfirmRemoval([.. RemovalList.Items.Cast<GameProfileViewModel>()]);

    private void OnClearAll(object sender, RoutedEventArgs e)
    {
        var games = _model.Games.Where(game => game.CanRemove).ToArray();
        ConfirmRemoval(games);
    }

    private void OnClearUnavailable(object sender, RoutedEventArgs e)
    {
        var games = _model.Games.Where(game => game.CanRemove && game.Summary is { Missing: true }).ToArray();
        ConfirmRemoval(games, unavailable: true);
    }

    private void ConfirmRemoval(GameProfileViewModel[] games, bool unavailable = false)
    {
        if (games.Length == 0)
        {
            Notice.Text = "No matching profiles.";
            return;
        }

        var message = (games.Length, unavailable) switch
        {
            (1, true) => $"Remove the unavailable profile for {games[0].Name}?",
            (1, false) => $"Remove the profile for {games[0].Name}?",
            (_, true) => $"Remove {games.Length} unavailable game profiles?",
            _ when IsRemoving => $"Remove {games.Length} selected game profiles?",
            _ => $"Remove all {games.Length} game profiles?"
        };

        var dialog = new Adonis.MessageBoxModel
        {
            Caption = "Game Selector",
            Text = message + "\nGame files will stay on disk.",
            Icon = Adonis.MessageBoxImage.Question,
            Buttons = [Adonis.MessageBoxButtons.Yes("Remove"), Adonis.MessageBoxButtons.Cancel()],
            IsSoundEnabled = false
        };

        dialog.SetDefaultButton(Adonis.MessageBoxResult.Cancel);
        Adonis.MessageBox.Show(this, dialog);
        if (dialog.Result != Adonis.MessageBoxResult.Yes)
            return;

        if (IsRemoving)
            SetRemovalMode(false);

        foreach (var game in games)
            _model.RemoveProfile(game);

        UpdateEmpty();
        SaveLibrary();
    }

    private async void OnDetect(object sender, RoutedEventArgs e)
    {
        BeginDetection();
        await ScanGames();
    }

    private void OnDetectFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose a folder to scan for games",
            InitialDirectory = _detection?.Progress.CurrentPath ?? ""
        };

        if (dialog.ShowDialog(this) != true)
            return;

        if (!GamePath.IsAllowed(dialog.FolderName))
        {
            Notice.Text = GamePath.Warning;
            return;
        }

        BeginDetection(dialog.FolderName);
    }

    private void BeginDetection(string folder = null)
    {
        if (_detection == null)
            _beforeScan = Games.SelectedItem as GameProfileViewModel;

        _detection = new GameDetectionViewModel(_model, folder);
        Detection.DataContext = _detection;
        Select(null);
        Search.Clear();
    }

    private async void OnScanFolder(object sender, RoutedEventArgs e) => await ScanGames();

    private async Task ScanGames()
    {
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _scan = scan;
        await _detection.ScanAsync((int) ScanDepth.Value, (game, token) => Inspect(game, token: token), scan.Token);
        _scan = null;
    }

    private void OnStop(object sender, RoutedEventArgs e) => _scan?.Cancel();

    private void OnDetectionRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: DetectedGameViewModel { CanSelect: true } target })
            return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            var select = !target.IsSelected;
            e.Handled = ApplyRange(_detection.Results, _detectionAnchor, target, result => result.IsSelected = select);
        }

        if (!e.Handled)
            _detectionAnchor = target;
    }

    private void OnToggleAllGames(object sender, RoutedEventArgs e)
    {
        _detectionAnchor = null;
        _detection.AllSelected = !_detection.AllSelected;
    }

    private void OnConfirmGames(object sender, RoutedEventArgs e)
    {
        var count = _detection.SelectedCount;
        if (count == 0)
            return;

        GameProfileViewModel first = null;
        foreach (var candidate in _detection.SelectedGames)
        {
            var game = _model.SaveProfile(candidate).Game;
            first ??= game;
        }
        EndReview(first);
        Notice.Text = count == 1 ? "Added 1 game." : $"Added {count} games.";
        SaveLibrary();
    }

    private void OnDeclineGames(object sender, RoutedEventArgs e) => EndReview(_beforeScan);

    private void EndReview(GameProfileViewModel selected)
    {
        _detectionAnchor = null;
        _detection = null;
        Detection.DataContext = null;
        Select(selected);
        UpdateEmpty();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (IsRemoving && e.Key == Key.Escape)
        {
            e.Handled = true;
            SetRemovalMode(false);
            return;
        }

        if (Search.IsEnabled && e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Search.Focus();
            Search.SelectAll();
            e.Handled = true;
        }
    }

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        if (IsRemoving || !Accept.IsEnabled || Games.SelectedItem is not GameProfileViewModel selected)
            return;

        if (!GameDiscoveryService.IsGameDirectoryAvailable(selected.Directory))
        {
            UpdateEditorActions();
            Notice.Text = "Choose an existing folder or android package (.apk/.xapk) and save the profile.";
            return;
        }

        _model.Commit(selected);
        DialogResult = true;
    }
}
