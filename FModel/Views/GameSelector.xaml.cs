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
    private GameProfileViewModel _beforeScan;
    private GameProfileViewModel _draft;
    private GameProfileViewModel _editing;
    private string _focusedPath;
    private string _sort = nameof(GameProfileViewModel.Name);
    private ListSortDirection _direction;
    private bool _refreshing;
    private double? _pinOffset;

    private GameProfileViewModel Current => Editor.DataContext as GameProfileViewModel;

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

        if (!_lifetime.IsCancellationRequested && _sort == nameof(GameProfileViewModel.SizeBytes))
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

    private void Refresh()
    {
        var selected = Games.SelectedItem;
        _refreshing = true;
        _model.Library.Refresh();
        Games.SelectedItem = selected != null && Games.Items.Contains(selected) ? selected : null;
        _refreshing = false;

        if (_draft == null && _detection == null && _editing != Games.SelectedItem)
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

        var selected = Games.SelectedItem;
        _refreshing = true;
        _model.Sort(key, _direction);
        Games.SelectedItem = selected;
        _refreshing = false;
    }

    private void Select(GameProfileViewModel game)
    {
        _refreshing = true;
        Games.SelectedItem = game;
        _refreshing = false;

        ShowProfile(game);

        if (game != null)
            Games.ScrollIntoView(game);
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            e.OriginalSource is not DependencyObject source ||
            source.FindAncestor<Button>() != null ||
            ItemsControl.ContainerFromElement(Games, source) is not ListBoxItem { IsSelected: true })
            return;

        e.Handled = true;
        Select(null);
    }

    private void OnResetChanges(object sender, RoutedEventArgs e) => ShowProfile(_editing);

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _draft != null || _detection != null)
            return;

        ShowProfile(Games.SelectedItem as GameProfileViewModel);
    }

    private void ShowProfile(GameProfileViewModel game)
    {
        Current?.PropertyChanged -= OnEditChanged;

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

        Detection.Visibility = detecting ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = !detecting && Current == null ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = !detecting && Current != null ? Visibility.Visible : Visibility.Collapsed;

        Search.IsEnabled = Headers.IsEnabled = !detecting;
        Games.IsEnabled = Actions.IsEnabled = !detecting && _draft == null;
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

                game.Summary = summary;
                if (game == _editing && Current.Directory == path && Current.IconPath == icon)
                    Current.Summary = summary;

                if (!initial && _sort == nameof(GameProfileViewModel.SizeBytes) && _model.Games.Contains(game))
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
        if (_detection != null || !Editor.IsEnabled)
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

    private void OnMapping(object sender, RoutedEventArgs e)
    {
        if (SettingsView.BrowseMappingFile(this) is { } path)
            Current.Mapping = path;
    }

    private async void OnGenerateMapping(object sender, RoutedEventArgs e)
    {
        if (Current is not { CanGenerateMapping: true } game || Compression.SelectedItem is not EUsmapCompressionMethod compression)
            return;

        var path = game.Directory;
        var version = game.Version;
        var previous = game.Mapping;

        Editor.IsEnabled = Games.IsEnabled = Actions.IsEnabled = Search.IsEnabled = Accept.IsEnabled = false;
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
            Editor.IsEnabled = Search.IsEnabled = true;
            Games.IsEnabled = Actions.IsEnabled = _draft == null;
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
        var dialog = new OpenFileDialog { Filter = "Images and applications|*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.exe" };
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

        _refreshing = true;
        var result = _model.SaveProfile(edit, _editing);
        var game = result.Game;
        _refreshing = false;
        _draft = null;

        if (!Matches(game))
            Search.Clear();

        Select(game);
        UpdateEmpty();
        SaveLibrary();

        if (rescan)
            _ = Inspect(game);

        if (!result.ReloadAes)
            return;

        var app = ApplicationService.ApplicationView;
        IsEnabled = false;
        try
        {
            if (!await app.ReloadAes())
                Notice.Text = "Could not reload the game archives.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unable to reload game archives");
            Notice.Text = "Could not reload the game archives.";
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
        _refreshing = true;
        try
        {
            library.EditItem(game);
            game.TogglePin();
            library.CommitEdit();
            Games.SelectedItem = selected;
        }
        finally
        {
            _refreshing = false;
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

    private void OnClear(object sender, RoutedEventArgs e)
    {
        var button = (Button) sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.IsOpen = true;
    }

    private void OnClearAll(object sender, RoutedEventArgs e)
    {
        var games = _model.Games.Where(game => game.CanRemove).ToArray();
        ConfirmRemoval(games);
    }

    private async void OnClearUnavailable(object sender, RoutedEventArgs e)
    {
        var games = _model.Games.Where(game => game.CanRemove).ToArray();
        IsEnabled = false;
        try
        {
            games = await Task.Run(() => games.Where(game => !GameDiscoveryService.IsGameDirectoryAvailable(game.Directory)).ToArray());
        }
        finally
        {
            IsEnabled = true;
        }

        if (!_lifetime.IsCancellationRequested)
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

        foreach (var game in games)
            _model.RemoveProfile(game);

        UpdateEmpty();
        SaveLibrary();
    }

    private async void OnDetect(object sender, RoutedEventArgs e)
    {
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _scan = scan;
        _beforeScan = Games.SelectedItem as GameProfileViewModel;
        _detection = new GameDetectionViewModel(_model);
        Detection.DataContext = _detection;
        Select(null);
        Search.Clear();

        await _detection.ScanAsync((game, token) => Inspect(game, token: token), scan.Token);
        _scan = null;
    }

    private void OnStop(object sender, RoutedEventArgs e) => _scan?.Cancel();

    private void OnConfirmGames(object sender, RoutedEventArgs e)
    {
        var count = _detection.Pending.Count;
        GameProfileViewModel first = null;
        foreach (var candidate in _detection.Pending)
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
        _detection = null;
        Detection.DataContext = null;
        Select(selected);
        UpdateEmpty();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Search.Focus();
            Search.SelectAll();
            e.Handled = true;
        }
    }

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        if (!Accept.IsEnabled || Games.SelectedItem is not GameProfileViewModel selected)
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
