using FModel.Views.Resources.Controls.Explorer;
using System;
using System.Collections;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FModel.Extensions;
using FModel.Services;
using FModel.Settings;
using FModel.ViewModels;
using FModel.Views;
using FModel.Views.Resources.Controls;
using ICSharpCode.AvalonEdit.Editing;
using FormsCursor = System.Windows.Forms.Cursor;
using RectangleF = System.Drawing.RectangleF;
using Screen = System.Windows.Forms.Screen;

namespace FModel;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow
{
    public static MainWindow Instance => (MainWindow) Application.Current.MainWindow;
    private ThreadWorkerViewModel _threadWorkerView => ApplicationService.ThreadWorkerView;
    private ApplicationViewModel _applicationView => ApplicationService.ApplicationView;
    private DiscordService _discordService => DiscordService.Instance;
    private readonly AssetExplorerPreviewResolver _previewResolver;

    public MainWindow()
    {
        CommandBindings.Add(new CommandBinding(new RoutedCommand("ReloadMappings", typeof(MainWindow), new InputGestureCollection { new KeyGesture(Key.F12) }), OnMappingsReload));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) => OnOpenAvalonFinder()));
        CommandBindings.Add(new CommandBinding(NavigationCommands.BrowseBack, (_, _) =>
        {
            if (!_applicationView.IsAssetsExplorerVisible)
            {
                // back browsing the json view will reopen the assets explorer
                _applicationView.IsAssetsExplorerVisible = true;
                return;
            }

            if (LeftTabControl.SelectedIndex == 2)
            {
                LeftTabControl.SelectedIndex = 1;
            }
            else if (LeftTabControl.SelectedIndex == 1 && AssetsFolderName.SelectedItem is TreeItem { Parent: TreeItem parent })
            {
                AssetsFolderName.Focus();
                SelectFolder(parent);
            }
        }));

        DataContext = _applicationView;
        InitializeComponent();

        if (!TryRestoreWindowPlacement())
        {
            var workArea = Screen.FromPoint(FormsCursor.Position).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            Width = workArea.Width / dpi.DpiScaleX * 0.90;
            Height = workArea.Height / dpi.DpiScaleY * 0.95;
        }

        _previewResolver = new AssetExplorerPreviewResolver(_applicationView, AssetsExplorer, AssetsListExplorer, AssetsListName);

        AssetsExplorer.SelectionChanged += (_, e) => SyncSelection(AssetsListName, e);
        AssetsListExplorer.SelectionChanged += (_, e) => SyncSelection(AssetsListName, e);
        AssetsListName.SelectionChanged += (_, e) => SyncSelection(AssetsExplorer, e);

        FLogger.Logger = LogRtbName;
    }

    private bool TryRestoreWindowPlacement()
    {
        var settings = UserSettings.Default;
        if (settings.MainWindowBounds is not { IsEmpty: false } bounds || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height))
            return false;

        var dpi = VisualTreeHelper.GetDpi(this);
        var captionHeight = Math.Min(bounds.Height, SystemParameters.WindowCaptionHeight);
        var titleBarX = (float)((bounds.Left + bounds.Width / 2) * dpi.DpiScaleX);
        var titleBarY = (float)((bounds.Top + captionHeight / 2) * dpi.DpiScaleY);
        if (!Screen.AllScreens.Any(screen => ((RectangleF) screen.WorkingArea).Contains(titleBarX, titleBarY)))
            return false;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;

        if (settings.MainWindowMaximized)
            WindowState = WindowState.Maximized;

        return true;
    }

    // Hack to sync selection between packages tab and explorer
    private void SyncSelection(ListBox target, SelectionChangedEventArgs e)
    {
        foreach (var added in e.AddedItems.OfType<GameFileViewModel>())
        {
            if (!target.SelectedItems.Contains(added))
                target.SelectedItems.Add(added);
        }

        foreach (var removed in e.RemovedItems.OfType<GameFileViewModel>())
        {
            if (target.SelectedItems.Contains(removed))
                target.SelectedItems.Remove(removed);
        }
    }

    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (RestoreBounds is { IsEmpty: false } bounds)
        {
            UserSettings.Default.MainWindowBounds = bounds;
            UserSettings.Default.MainWindowMaximized = WindowState == WindowState.Maximized;
        }

        _previewResolver.Dispose();
        _discordService.Dispose();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var newOrUpdated = UserSettings.Default.ShowChangelog;
#if !DEBUG
        UpdateService.CheckForUpdates();
#endif

        switch (UserSettings.Default.AesReload)
        {
            case EAesReload.Always:
                await _applicationView.CUE4Parse.RefreshAes();
                break;
            case EAesReload.OncePerDay when UserSettings.Default.CurrentDir.LastAesReload != DateTime.Today:
                UserSettings.Default.CurrentDir.LastAesReload = DateTime.Today;
                await _applicationView.CUE4Parse.RefreshAes();
                break;
        }

        await Task.WhenAll(
            ApplicationViewModel.InitOodle(),
            ApplicationViewModel.InitZlib()
        );

        await _applicationView.CUE4Parse.Initialize();
        await _applicationView.AesManager.InitAes();
        await _applicationView.UpdateProvider(true);
#if !DEBUG
        await _applicationView.CUE4Parse.InitInformation();
#endif

        await Task.WhenAll(
            _applicationView.CUE4Parse.VerifyConsoleVariables(),
            _applicationView.CUE4Parse.VerifyOnDemandArchives(),
            _applicationView.CUE4Parse.InitMappings(),
            ApplicationViewModel.InitVgmStream(),
            Task.Run(() =>
            {
                if (UserSettings.Default.DiscordRpc == EDiscordRpc.Always)
                    _discordService.Initialize(_applicationView.GameDisplayName);
            }),
            UserSettings.Default.DecompileLua ? ApplicationViewModel.InitUnluac() : Task.CompletedTask
        ).ConfigureAwait(false);

#if DEBUG
        // await _threadWorkerView.Begin(cancellationToken =>
        //     _applicationView.CUE4Parse.Extract(cancellationToken,
        //         _applicationView.CUE4Parse.Provider["Marvel/Content/Marvel/Wwise/Assets/Events/Music/music_new/event/Entry.uasset"]));
#endif
    }

    private void OnGridSplitterDoubleClick(object sender, MouseButtonEventArgs e)
    {
        RootGrid.ColumnDefinitions[0].Width = GridLength.Auto;
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || e.OriginalSource is TextArea && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            return;

        if (_threadWorkerView.CanBeCanceled && e.Key == Key.Escape)
        {
            _applicationView.Status.SetStatus(EStatusKind.Stopping);
            _threadWorkerView.Cancel();
        }
        else if (_applicationView.Status.IsReady && e.Key == Key.F && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            OnSearchViewClick(null, null);
        else if (_applicationView.Status.IsReady && e.Key == Key.R && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            OnRefViewClick(null, null);
        else if (e.Key == Key.F3)
            OnOpenAvalonFinder();
        else if (e.Key == Key.Left && !_applicationView.IsAssetsExplorerVisible && _applicationView.CUE4Parse.TabControl.SelectedTab is { HasImage: true })
            _applicationView.CUE4Parse.TabControl.SelectedTab.GoPreviousImage();
        else if (e.Key == Key.Right && !_applicationView.IsAssetsExplorerVisible && _applicationView.CUE4Parse.TabControl.SelectedTab is { HasImage: true })
            _applicationView.CUE4Parse.TabControl.SelectedTab.GoNextImage();
        else if (_applicationView.Status.IsReady && _applicationView.IsAssetsExplorerVisible && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            var categoryIndex = e.SystemKey switch
            {
                Key.D0 or Key.NumPad0 => 0,
                Key.D1 or Key.NumPad1 => 1,
                Key.D2 or Key.NumPad2 => 2,
                Key.D3 or Key.NumPad3 => 3,
                Key.D4 or Key.NumPad4 => 4,
                Key.D5 or Key.NumPad5 => 5,
                Key.D6 or Key.NumPad6 => 6,
                Key.D7 or Key.NumPad7 => 7,
                Key.D8 or Key.NumPad8 => 8,
                Key.D9 or Key.NumPad9 => 9,
                _ => -1
            };

            if (categoryIndex < 0)
                return;

            CategoriesSelector.SelectedIndex = categoryIndex;
        }
        else if (_applicationView.Status.IsReady && UserSettings.Default.ExportData.IsTriggered(e.Key))
            OnExportHotkey("Save_Data");
        else if (_applicationView.Status.IsReady && UserSettings.Default.ExportEmbeddedFiles.IsTriggered(e.Key))
            OnExportHotkey("Save_EmbeddedFiles");
        else if (_applicationView.Status.IsReady && UserSettings.Default.ExportProperties.IsTriggered(e.Key))
            OnExportHotkey("Save_Properties");
        else if (_applicationView.Status.IsReady && UserSettings.Default.ExportTextures.IsTriggered(e.Key))
            OnExportHotkey("Save_Textures");
        else if (_applicationView.Status.IsReady && UserSettings.Default.ExportModels.IsTriggered(e.Key))
            OnExportHotkey("Save_Models");
        else if (_applicationView.Status.IsReady && UserSettings.Default.ExportWorlds.IsTriggered(e.Key))
            OnExportHotkey("Save_Worlds");
        else if (_applicationView.Status.IsReady && UserSettings.Default.ExportAnimations.IsTriggered(e.Key))
            OnExportHotkey("Save_Animations");
        else if (_applicationView.Status.IsReady && UserSettings.Default.ExportAudio.IsTriggered(e.Key))
            OnExportHotkey("Save_Audio");
        else if (_applicationView.Status.IsReady && UserSettings.Default.ExportCode.IsTriggered(e.Key))
            OnExportHotkey("Save_Code");
        else if (_applicationView.Status.IsReady && UserSettings.Default.SwitchAssetExplorer.IsTriggered(e.Key))
            _applicationView.IsAssetsExplorerVisible = !_applicationView.IsAssetsExplorerVisible;
        else if (UserSettings.Default.AssetAddTab.IsTriggered(e.Key))
            _applicationView.CUE4Parse.TabControl.AddTab();
        else if (UserSettings.Default.AssetRemoveTab.IsTriggered(e.Key))
            _applicationView.CUE4Parse.TabControl.RemoveTab();
        else if (UserSettings.Default.AssetLeftTab.IsTriggered(e.Key))
            _applicationView.CUE4Parse.TabControl.GoLeftTab();
        else if (UserSettings.Default.AssetRightTab.IsTriggered(e.Key))
            _applicationView.CUE4Parse.TabControl.GoRightTab();
        else if (UserSettings.Default.DirLeftTab.IsTriggered(e.Key) && _applicationView.SelectedLeftTabIndex > 0)
            _applicationView.SelectedLeftTabIndex--;
        else if (UserSettings.Default.DirRightTab.IsTriggered(e.Key) && _applicationView.SelectedLeftTabIndex < LeftTabControl.Items.Count - 1)
            _applicationView.SelectedLeftTabIndex++;
        else
            return;

        e.Handled = true;
    }

    private void OnSearchViewClick(object sender, RoutedEventArgs e)
    {
        var searchView = Helper.GetWindow<SearchView>("Search For Packages", () => new SearchView().Show());
        searchView.FocusTab(ESearchViewTab.SearchView);
    }

    private void OnRefViewClick(object sender, RoutedEventArgs e)
    {
        var searchView = Helper.GetWindow<SearchView>("Search For Packages", () => new SearchView().Show());
        searchView.FocusTab(ESearchViewTab.RefView);
    }

    private void OnTabItemChange(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource is not TabControl tabControl)
            return;

        switch (tabControl.SelectedIndex)
        {
            case 0:
                DirectoryFilesListBox.Focus();
                break;
            case 1:
                AssetsFolderName.FocusSelection();
                break;
            case 2:
                AssetsListName.Focus();
                break;
        }
    }

    private async void OnMappingsReload(object sender, ExecutedRoutedEventArgs e)
    {
        await _applicationView.CUE4Parse.InitMappings(true);
        _applicationView.RefreshAssetResolution();
    }

    private void OnOpenAvalonFinder()
    {
        if (_applicationView.IsAssetsExplorerVisible)
        {
            AssetsExplorerSearch.TextBox.Focus();
            AssetsExplorerSearch.TextBox.SelectAll();
        }
        else if (_applicationView.CUE4Parse.TabControl.SelectedTab is { } tab)
        {
            tab.HasSearchOpen = true;
            AvalonEditor.YesWeSearch.Focus();
            AvalonEditor.YesWeSearch.SelectAll();
        }
    }

    private void OnFolderOpenAssets(object sender, EventArgs e) => _applicationView.SelectedLeftTabIndex = 2;

    private void OnAssetsTreeSelectedItemChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: TreeItem })
            return;

        _applicationView.IsAssetsExplorerVisible = true;
        _applicationView.SelectedLeftTabIndex = 1;
    }

    public void SelectFolder(TreeItem folder)
    {
        _applicationView.SelectedLeftTabIndex = 1;
        AssetsFolderName.SelectFolder(folder);
        AssetsFolderName.FocusSelection();
    }

    public void SelectAsset(GameFileViewModel asset)
    {
        _applicationView.SelectedLeftTabIndex = 1;
        _applicationView.IsAssetsExplorerVisible = true;

        var list = UserSettings.Default.ExplorerViewMode == EExplorerViewMode.List ? AssetsListExplorer : AssetsExplorer;
        list.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.UpdateTarget();
        list.UnselectAll();
        list.SelectedItem = asset;
        UpdateLayout();
        var container = list.RevealItem(asset);
        Activate();
        container?.Focus();
    }

    private async void OnAssetsListMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox listBox) return;

        var selectedItems = listBox.SelectedItems.OfType<GameFileViewModel>().Select(gvm => gvm.Asset).ToArray();
        if (selectedItems.Length == 0) return;

        await _threadWorkerView.Begin(cancellationToken => { _applicationView.CUE4Parse.ExtractSelected(cancellationToken, selectedItems); });
    }

    private void OnClearFilterClick(object sender, RoutedEventArgs e)
    {
        if (AssetsFolderName.SelectedItem is TreeItem folder)
        {
            folder.SearchText = string.Empty;
            folder.SelectedCategory = EAssetCategory.All;
        }
    }

    private void OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!_applicationView.Status.IsReady || sender is not ListBox listBox) return;
        if (listBox.SelectedItem is FileItem { IsFolder: true } folder)
        {
            _applicationView.CUE4Parse.GameDirectory.ToggleFolder(folder);
            e.Handled = true;
            return;
        }

        UserSettings.Default.LoadingMode = ELoadingMode.Multiple;
        _applicationView.LoadingModes.LoadCommand.Execute(listBox.SelectedItems);
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_applicationView.Status.IsReady || sender is not ListBox listBox)
            return;
        if (e.Key != Key.Enter)
            return;
        if (listBox.SelectedItem == null)
            return;

        switch (listBox.SelectedItem)
        {
            case GameFileViewModel file:
                _applicationView.IsAssetsExplorerVisible = false;
                ApplicationService.ApplicationView.SelectedLeftTabIndex = 2;
                await _threadWorkerView.Begin(cancellationToken => _applicationView.CUE4Parse.ExtractSelected(cancellationToken, [file.Asset]));
                break;
            case TreeItem folder:
                e.Handled = true;
                ApplicationService.ApplicationView.SelectedLeftTabIndex = 1;

                var childFolder = folder;
                while (childFolder.Folders.Count == 1 && childFolder.AssetsList.Assets.Count == 0)
                {
                    _applicationView.CUE4Parse.AssetsFolder.Expand(childFolder);
                    childFolder = childFolder.Folders[0];
                }

                _applicationView.CUE4Parse.AssetsFolder.Expand(childFolder);
                SelectFolder(childFolder);
                break;
        }
    }

    private void OnExportHotkey(string trigger)
    {
        if (!_applicationView.Status.IsReady || Keyboard.FocusedElement is not DependencyObject focused)
            return;

        IList selection = focused.FindAncestor<ListBox>() == AssetsFolderName
            ? new[] { AssetsFolderName.SelectedItem }
            : focused.FindAncestor<ListBox>()?.SelectedItems;

        var exportable = selection?.OfType<object>().Where(static item => item is TreeItem or GameFileViewModel).ToArray() ?? [];
        if (exportable.Length == 0)
            return;

        _applicationView.RightClickMenuCommand.Execute(new object[] { trigger, exportable });
    }

    private void OnArchiveSortHeaderClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string column })
        {
            _applicationView.CUE4Parse.GameDirectory.ToggleSortColumn(column);
        }
    }

    private CustomPopupPlacement[] OnQueueToastCustomPopupPlacement(Size popupSize, Size targetSize, Point offset)
    {
        return
        [
            new CustomPopupPlacement(
                new Point((targetSize.Width - popupSize.Width) / 2, -popupSize.Height - 10),
                PopupPrimaryAxis.Horizontal
            )
        ];
    }
}
