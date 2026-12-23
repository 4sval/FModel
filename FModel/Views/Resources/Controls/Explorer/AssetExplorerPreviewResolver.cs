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
using CUE4Parse.FileProvider;
using FModel.Extensions;
using FModel.Settings;
using FModel.ViewModels;

namespace FModel.Views.Resources.Controls.Explorer;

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
    private volatile bool _closing;
    private volatile PreviewQueue _previews = new();
    private readonly ConcurrentDictionary<GameFileViewModel, byte> _activePreviews = new();
    private GameFileViewModel _hoveredPreview;

    // Snooper rendering would block texture previews on a shared queue
    // therefore we need two separate queues for textures and rendered previews
    private readonly PreviewWorkers _textureWorkers;
    private readonly PreviewWorkers _renderWorkers;

    public AssetExplorerPreviewResolver(ApplicationViewModel applicationView, ListBox grid, ListBox list, ListBox packages)
    {
        _applicationView = applicationView;
        _views = (grid, list, packages);
        _textureWorkers = new(this, rendered: false);
        _renderWorkers = new(this, rendered: true);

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

    private void OnAssetResolutionRequested(object sender, EventArgs e)
    {
        _previews = new();
        ScheduleAssetResolution();
    }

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
        var provider = _applicationView.CUE4Parse?.Provider;

        var previews = new PreviewQueue(provider);
        var uncategorized = new List<(GameFileViewModel File, bool Preview)>();
        foreach (var file in GetVisibleAssets(explorer, file => NeedsCategory(file) || (withPreviews && NeedsPreview(file))))
        {
            if (NeedsCategory(file))
            {
                uncategorized.Add((file, withPreviews));
            }
            else if (withPreviews && NeedsPreview(file))
            {
                GetPreviewWorkers(file).Enqueue(previews, file);
            }
        }

        _previews = previews;
        _textureWorkers.Start();
        _renderWorkers.Start();

        var visible = uncategorized
            .Concat(GetVisibleAssets(_views.Packages, NeedsCategory)
                .Select(file => (File: file, Preview: false)))
            .DistinctBy(request => request.File)
            .ToArray();

        if (visible.Length == 0)
            return;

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

                    var resolvePreview = file.ResolveCategory(provider, preview);
                    if (!preview || !NeedsPreview(file))
                        continue;

                    GetPreviewWorkers(file).Enqueue(previews, file, resolvePreview);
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

    private static bool NeedsCategory(GameFileViewModel file) => file.NeedsResolution(EResolveCompute.Category);

    private bool NeedsPreview(GameFileViewModel file) => !NeedsCategory(file) && file.NeedsResolution(EResolveCompute.Preview) && !(file.RendersPreview && _settings.ExplorerPreviewMode is EExplorerPreviewMode.MeshesOnHover);

    private PreviewWorkers GetPreviewWorkers(GameFileViewModel file) => file.RendersPreview ? _renderWorkers : _textureWorkers;

    private void ProcessPreviews(bool rendered)
    {
        var provider = _applicationView.CUE4Parse?.Provider;
        while (!_closing && TryTakePreview(rendered, provider, out var preview))
        {
            if (!_activePreviews.TryAdd(preview.File, 0))
                continue;

            try
            {
                preview.Resolve();
            }
            finally
            {
                _activePreviews.TryRemove(preview.File, out _);
            }
        }
    }

    private bool TryTakePreview(bool rendered, IFileProvider provider, out PreviewRequest preview)
    {
        if (rendered && Interlocked.Exchange(ref _hoveredPreview, null) is { } hovered && hovered.NeedsResolution(EResolveCompute.Preview))
        {
            preview = new PreviewRequest(hovered, () => hovered.Resolve(EResolveCompute.Preview, provider));
            return true;
        }

        return _previews.GetQueue(rendered).TryDequeue(out preview);
    }

    private readonly struct PreviewRequest(GameFileViewModel file, Action resolve)
    {
        public GameFileViewModel File { get; } = file;
        public Action Resolve { get; } = resolve;
    }

    private sealed class PreviewQueue(IFileProvider provider = null)
    {
        private readonly ConcurrentQueue<PreviewRequest> _textures = new();
        private readonly ConcurrentQueue<PreviewRequest> _rendered = new();

        public ConcurrentQueue<PreviewRequest> GetQueue(bool rendered) => rendered ? _rendered : _textures;

        public void Enqueue(bool rendered, GameFileViewModel file, Action resolve)
        {
            resolve ??= () => file.Resolve(EResolveCompute.Preview, provider);
            GetQueue(rendered).Enqueue(new PreviewRequest(file, resolve));
        }
    }

    private sealed class PreviewWorkers(AssetExplorerPreviewResolver resolver, bool rendered)
    {
        private int _active;

        public void Enqueue(PreviewQueue previews, GameFileViewModel file, Action resolve = null)
        {
            previews.Enqueue(rendered, file, resolve);
            if (ReferenceEquals(previews, resolver._previews))
                Start();
        }

        public void Start()
        {
            var limit = rendered && resolver._settings.ExplorerPreviewMode is EExplorerPreviewMode.All ? 2 : 1;
            while (!resolver._closing && HasWork())
            {
                var active = Volatile.Read(ref _active);
                if (active >= limit)
                    return;

                if (Interlocked.CompareExchange(ref _active, active + 1, active) == active)
                    _ = Task.Run(Run);
            }

            bool HasWork() => rendered && Volatile.Read(ref resolver._hoveredPreview) != null || !resolver._previews.GetQueue(rendered).IsEmpty;
        }


        private void Run()
        {
            try
            {
                resolver.ProcessPreviews(rendered);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
                Start();
            }
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_settings.ExplorerPreviewMode is not EExplorerPreviewMode.MeshesOnHover || sender is not ListBox list || e.OriginalSource is not DependencyObject element ||
            ItemsControl.ContainerFromElement(list, element) is not ListBoxItem { DataContext: GameFileViewModel { RendersPreview: true } file } ||
            file.NeedsResolution(EResolveCompute.Category) || !file.NeedsResolution(EResolveCompute.Preview))
            return;

        Volatile.Write(ref _hoveredPreview, file);
        _renderWorkers.Start();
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
