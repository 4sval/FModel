using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FModel.Extensions;
using FModel.Settings;
using FModel.ViewModels;

namespace FModel.Services;

public sealed class AssetExplorerPreviewResolver : IDisposable
{
    private readonly ApplicationViewModel _applicationView;
    private readonly (ListBox Grid, ListBox List, ListBox Packages) _views;
    private readonly UserSettings _settings = UserSettings.Default;

    private ListBox Explorer => _views.Grid.IsVisible ? _views.Grid : _views.List;
    private readonly DispatcherTimer _resolutionTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private int _assetResolutionVersion;
    private int _startedAssetResolutionVersion;
    private bool _resolvingAssets;
    private bool _closing;
    private ConcurrentQueue<GameFileViewModel> _previews = new();
    private GameFileViewModel _hoveredPreview;
    private int _resolvingPreviews;

    public AssetExplorerPreviewResolver(ApplicationViewModel applicationView, ListBox grid, ListBox list, ListBox packages)
    {
        _applicationView = applicationView;
        _views = (grid, list, packages);

        _resolutionTimer.Tick += OnResolutionTick;
        _settings.PropertyChanged += OnSettingsChanged;
        _applicationView.AssetResolutionRequested += OnAssetResolutionRequested;
        foreach (var view in new[] { grid, list, packages })
        {
            view.ItemContainerGenerator.StatusChanged += OnContainersGenerated;
            view.IsVisibleChanged += OnVisibilityChanged;
            view.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
        }

        grid.MouseMove += OnMouseMove;
        list.MouseMove += OnMouseMove;
        ScheduleAssetResolution();
    }

    public void Dispose()
    {
        if (_closing)
            return;

        _closing = true;
        Interlocked.Increment(ref _assetResolutionVersion);
        _resolutionTimer.Stop();
        _resolutionTimer.Tick -= OnResolutionTick;
        _settings.PropertyChanged -= OnSettingsChanged;
        _applicationView.AssetResolutionRequested -= OnAssetResolutionRequested;
        foreach (var view in new[] { _views.Grid, _views.List, _views.Packages })
        {
            view.ItemContainerGenerator.StatusChanged -= OnContainersGenerated;
            view.IsVisibleChanged -= OnVisibilityChanged;
            view.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
        }

        _views.Grid.MouseMove -= OnMouseMove;
        _views.List.MouseMove -= OnMouseMove;
        SnooperViewModel.Instance.CloseMeshPreviews();
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => ScheduleAssetResolution();

    private void OnContainersGenerated(object sender, EventArgs e)
    {
        if (sender is not ItemContainerGenerator { Status: GeneratorStatus.ContainersGenerated } generator)
            return;

        var (grid, list, packages) = _views;
        var view = packages;
        if (ReferenceEquals(generator, grid.ItemContainerGenerator))
        {
            view = grid;
        }
        else if (ReferenceEquals(generator, list.ItemContainerGenerator))
        {
            view = list;
        }

        if (view.IsVisible)
            ScheduleAssetResolution();
    }

    private void OnAssetResolutionRequested(object sender, EventArgs e) => ScheduleAssetResolution();

    private void ScheduleAssetResolution()
    {
        if (_closing)
            return;

        Interlocked.Increment(ref _assetResolutionVersion);
        RestartResolutionTimer();
    }

    private void RestartResolutionTimer()
    {
        _resolutionTimer.Stop();
        _resolutionTimer.Start();
    }

    private void OnResolutionTick(object sender, EventArgs e)
    {
        _resolutionTimer.Stop();
        if (_closing)
            return;

        if (!_resolvingAssets && _startedAssetResolutionVersion != _assetResolutionVersion)
            ResolveVisibleAssets();
    }

    private void ResolveVisibleAssets()
    {
        var version = _startedAssetResolutionVersion = _assetResolutionVersion;
        var explorer = Explorer;
        var withPreviews = explorer.IsVisible && _settings.ExplorerPreviewMode is not EExplorerPreviewMode.None;

        var previews = new ConcurrentQueue<GameFileViewModel>(withPreviews ? GetVisibleAssets(explorer, NeedsPreview) : []);
        Volatile.Write(ref _previews, previews);
        ResolvePreviews();

        var visible = GetVisibleAssets(explorer, file => file.NeedsResolution(EResolveCompute.Category))
            .Select(file => (File: file, Preview: withPreviews))
            .Concat(GetVisibleAssets(_views.Packages, file => file.NeedsResolution(EResolveCompute.Category))
                .Select(file => (File: file, Preview: false)))
            .DistinctBy(request => request.File)
            .ToArray();
        if (visible.Length == 0)
            return;

        var provider = _applicationView.CUE4Parse?.Provider;
        var dispatcher = explorer.Dispatcher;
        _resolvingAssets = true;
        _ = Task.Run(() =>
        {
            try
            {
                foreach (var (file, preview) in visible)
                {
                    if (Volatile.Read(ref _assetResolutionVersion) != version)
                        break;

                    file.Resolve(EResolveCompute.Category, provider);
                    if (!preview || !NeedsPreview(file))
                        continue;

                    previews.Enqueue(file);
                    ResolvePreviews();
                }
            }
            finally
            {
                dispatcher.InvokeAsync(() =>
                {
                    _resolvingAssets = false;
                    if (!_closing && version != _assetResolutionVersion && !_resolutionTimer.IsEnabled)
                        _resolutionTimer.Start();
                }, DispatcherPriority.Background);
            }
        });
    }

    private static IEnumerable<GameFileViewModel> GetVisibleAssets(ListBox list, Predicate<GameFileViewModel> include)
    {
        if (!list.IsVisible || list.FindVisualChild<ScrollContentPresenter>() is not { } viewport || viewport.FindVisualChild<VirtualizingPanel>() is not { } panel)
            yield break;

        var viewportBounds = new Rect(viewport.RenderSize);
        foreach (var child in panel.Children)
        {
            if (child is not ListBoxItem { IsVisible: true, DataContext: GameFileViewModel file } container || !include(file))
                continue;

            var bounds = container.TransformToAncestor(viewport).TransformBounds(new Rect(container.RenderSize));
            bounds.Intersect(viewportBounds);
            if (bounds.Width > 0 && bounds.Height > 0)
                yield return file;
        }
    }

    private bool NeedsPreview(GameFileViewModel file) => !file.NeedsResolution(EResolveCompute.Category) && file.NeedsResolution(EResolveCompute.Preview) &&
        !(file.RendersPreview && _settings.ExplorerPreviewMode is EExplorerPreviewMode.MeshesOnHover);

    private bool HasPreviews => !Volatile.Read(ref _previews).IsEmpty || Volatile.Read(ref _hoveredPreview) != null;

    private void ResolvePreviews()
    {
        if (!HasPreviews || Interlocked.Exchange(ref _resolvingPreviews, 1) != 0)
            return;

        _ = Task.Run(() =>
        {
            var provider = _applicationView.CUE4Parse?.Provider;
            do
            {
                while (!_closing && TakePreview() is { } file)
                {
                    file.Resolve(EResolveCompute.Preview, provider);
                }

                Volatile.Write(ref _resolvingPreviews, 0);
            }
            while (!_closing && HasPreviews && Interlocked.Exchange(ref _resolvingPreviews, 1) == 0);
        });
    }

    private GameFileViewModel TakePreview()
    {
        if (Interlocked.Exchange(ref _hoveredPreview, null) is { } hovered && hovered.NeedsResolution(EResolveCompute.Preview))
            return hovered;

        while (Volatile.Read(ref _previews).TryDequeue(out var file))
        {
            if (file.NeedsResolution(EResolveCompute.Preview))
                return file;
        }

        return null;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_settings.ExplorerPreviewMode is not EExplorerPreviewMode.MeshesOnHover || sender is not ListBox list || e.OriginalSource is not DependencyObject element ||
            ItemsControl.ContainerFromElement(list, element) is not ListBoxItem { DataContext: GameFileViewModel { RendersPreview: true } file } ||
            file.NeedsResolution(EResolveCompute.Category) || !file.NeedsResolution(EResolveCompute.Preview))
            return;

        Volatile.Write(ref _hoveredPreview, file);
        ResolvePreviews();
    }

    private void OnSettingsChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UserSettings.ExplorerPreviewMode))
            ScheduleAssetResolution();
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is ListBox { IsVisible: true } && (e.VerticalChange != 0 || e.HorizontalChange != 0 || e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0))
            ScheduleAssetResolution();
    }
}
