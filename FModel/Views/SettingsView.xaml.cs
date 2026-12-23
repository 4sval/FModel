using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using CUE4Parse.UE4.Lua.unluac;
using FModel.Extensions;
using FModel.Extensions.Themes;
using FModel.Integrations;
using FModel.Services;
using FModel.Settings;
using FModel.ViewModels;
using FModel.Views.Resources.Controls;
using ICSharpCode.AvalonEdit;
using Microsoft.Win32;
using Ookii.Dialogs.Wpf;
using Serilog;

namespace FModel.Views;

public partial class SettingsView
{
    private ApplicationViewModel _applicationView => ApplicationService.ApplicationView;
    private SettingsViewModel _settingsView => _applicationView.SettingsView;

    public SettingsView()
    {
        DataContext = _applicationView;
        _applicationView.SettingsView.Initialize();

        InitializeComponent();

        var i = 0;
        foreach (var item in SettingsTree.Items)
        {
            if (item is not TreeViewItem { Visibility: Visibility.Visible } treeItem) continue;
            treeItem.IsSelected = i == UserSettings.Default.LastOpenedSettingTab;
            i++;
        }
    }

    private async void OnClick(object sender, RoutedEventArgs e)
    {
        var restart = _applicationView.SettingsView.Save(out var whatShouldIDo);
        if (_applicationView.CUE4Parse.HasMappingSettingsChanged())
            whatShouldIDo.Add(SettingsOut.ReloadMappings);
        if (restart)
            _applicationView.RestartWithWarning();

        Close();

        foreach (var dOut in whatShouldIDo)
        {
            switch (dOut)
            {
                case SettingsOut.ReloadLocres:
                    _applicationView.CUE4Parse.LocalizedResourcesCount = 0;
                    _applicationView.CUE4Parse.LocalResourcesDone = false;
                    _applicationView.CUE4Parse.HotfixedResourcesDone = false;
                    await _applicationView.CUE4Parse.LoadLocalizedResources();
                    break;
                case SettingsOut.ReloadMappings:
                    await _applicationView.CUE4Parse.InitMappings();
                    break;
            }
        }

        _applicationView.CUE4Parse.Provider.ReadScriptData = UserSettings.Default.ReadScriptData;
        _applicationView.CUE4Parse.Provider.ReadShaderMaps = UserSettings.Default.ReadShaderMaps;
        _applicationView.CUE4Parse.Provider.Versions.Platform = UserSettings.Default.CurrentDir.TexturePlatform;

        UserSettings.Save();
        ExportSessionViewModel.Instance.Options.ResetToUserDefaults();
        _applicationView.RefreshAssetResolution();
    }

    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (_settingsView.IsGeneratingMapping)
            e.Cancel = true;
    }

    private void OnBrowseOutput(object sender, RoutedEventArgs e)
    {
        if (!TryBrowse(out var path)) return;
        UserSettings.Default.OutputDirectory = path;
        if (_applicationView.SettingsView.UseCustomOutputFolders) return;

        path = UserSettings.Default.ExportsDirectory;
        UserSettings.Default.RawDataDirectory = path;
        UserSettings.Default.PropertiesDirectory = path;
        UserSettings.Default.TextureDirectory = path;
        UserSettings.Default.AudioDirectory = path;
        UserSettings.Default.CodeDirectory = path;
    }

    private void OnBrowseDirectories(object sender, RoutedEventArgs e)
    {
        if (GamePathDialog.Browse(this, UserSettings.Default.GameDirectory) is { } path) UserSettings.Default.GameDirectory = path;
    }

    private void OnBrowseRawData(object sender, RoutedEventArgs e)
    {
        if (TryBrowse(out var path)) UserSettings.Default.RawDataDirectory = path;
    }

    private void OnBrowseProperties(object sender, RoutedEventArgs e)
    {
        if (TryBrowse(out var path)) UserSettings.Default.PropertiesDirectory = path;
    }

    private void OnBrowseTexture(object sender, RoutedEventArgs e)
    {
        if (TryBrowse(out var path)) UserSettings.Default.TextureDirectory = path;
    }

    private void OnBrowseAudio(object sender, RoutedEventArgs e)
    {
        if (TryBrowse(out var path)) UserSettings.Default.AudioDirectory = path;
    }

    private void OnBrowseModels(object sender, RoutedEventArgs e)
    {
        if (TryBrowse(out var path)) UserSettings.Default.ModelDirectory = path;
    }

    private void OnBrowseMappings(object sender, RoutedEventArgs e)
    {
        if (BrowseMappingFile(this) is not { } path)
            return;

        try
        {
            _applicationView.CUE4Parse.ApplyMappingFile(path);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load mapping file {Path}", path);
            FLogger.Append(ELog.Error, () => FLogger.Text($"Failed to load mapping file: {ex.Message}", Constants.WHITE, true));
        }
    }

    private async void OnGenerateMapping(object sender, RoutedEventArgs e)
    {
        await _settingsView.GenerateMappingAsync(_applicationView.CUE4Parse, path => BrowseGameBinary(this, path));
    }

    public static string BrowseMappingFile(Window owner)
    {
        var mappingsDirectory = UserSettings.Default.MappingsDirectory;
        var dialog = new OpenFileDialog
        {
            Title = "Select a mapping file",
            InitialDirectory = Directory.Exists(mappingsDirectory) ? mappingsDirectory : CacheService.MappingsDirectory,
            Filter = "Mapping files (*.usmap, *.jmap, *.jmap.gz)|*.usmap;*.jmap;*.jmap.gz|All Files (*.*)|*.*"
        };

        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public static string BrowseGameBinary(Window owner, string archiveDirectory)
    {
        var openFileDialog = new OpenFileDialog
        {
            Title = "Select Unreal Engine executable or Android library",
            InitialDirectory = Directory.Exists(archiveDirectory) ? archiveDirectory : string.Empty,
            Filter = "Unreal Engine binaries (*.exe, *.so)|*.exe;*.so|Windows executables (*.exe)|*.exe|Android libraries (*.so)|*.so"
        };

        return openFileDialog.ShowDialog(owner) == true ? openFileDialog.FileName : null;
    }

    private bool TryBrowse(out string path)
    {
        var folderBrowser = new VistaFolderBrowserDialog { ShowNewFolderButton = false };
        if (folderBrowser.ShowDialog() == true)
        {
            path = folderBrowser.SelectedPath;
            return true;
        }

        path = string.Empty;
        return false;
    }

    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        var i = 0;
        foreach (var item in SettingsTree.Items)
        {
            if (item is not TreeViewItem { Visibility: Visibility.Visible } treeItem)
                continue;
            if (!treeItem.IsSelected)
            {
                i++;
                continue;
            }

            UserSettings.Default.LastOpenedSettingTab = i;
            break;
        }
    }

    private void OpenCustomVersions(object sender, RoutedEventArgs e)
    {
        var editor = new DictionaryEditor(_applicationView.SettingsView.SelectedCustomVersions, "Versioning Configuration (Custom Versions)");
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Configuring);
        var result = editor.ShowDialog();
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Ready);
        if (!result.HasValue || !result.Value)
            return;

        _applicationView.SettingsView.SelectedCustomVersions = editor.CustomVersions;
    }

    private void OpenOptions(object sender, RoutedEventArgs e)
    {
        var editor = new DictionaryEditor(_applicationView.SettingsView.SelectedOptions, "Versioning Configuration (Options)");
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Configuring);
        var result = editor.ShowDialog();
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Ready);
        if (!result.HasValue || !result.Value)
            return;

        _applicationView.SettingsView.SelectedOptions = editor.Options;
    }

    private void OpenMapStructTypes(object sender, RoutedEventArgs e)
    {
        var editor = new DictionaryEditor(_applicationView.SettingsView.SelectedMapStructTypes, "Versioning Configuration (MapStructTypes)");
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Configuring);
        var result = editor.ShowDialog();
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Ready);
        if (!result.HasValue || !result.Value)
            return;

        _applicationView.SettingsView.SelectedMapStructTypes = editor.MapStructTypes;
    }

    private async void OpenAesEndpoint(object sender, RoutedEventArgs e)
    {
        var editor = new EndpointEditor(
            _applicationView.SettingsView.AesEndpoint, "Endpoint Configuration (AES)", EEndpointType.Aes);
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Configuring);
        editor.ShowDialog();
        if (editor.DialogResult == true)
        {
            await _applicationView.CUE4Parse.RefreshAes();
            await _applicationView.ReloadAes();
        }
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Ready);
    }

    private async void OpenMappingEndpoint(object sender, RoutedEventArgs e)
    {
        var editor = new EndpointEditor(
            _applicationView.SettingsView.MappingEndpoint, "Endpoint Configuration (Mapping)", EEndpointType.Mapping);
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Configuring);
        editor.ShowDialog();
        if (editor.DialogResult == true)
        {
            await _applicationView.CUE4Parse.InitMappings(true);
            if (_applicationView.AesManager.HasChange)
                await _applicationView.ReloadAes();
        }
        if (_applicationView.Status.IsReady)
            _applicationView.Status.SetStatus(EStatusKind.Ready);
    }

    private void CriwareKeyBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox textBox)
            return;

        textBox.Text = _applicationView.SettingsView.CriwareDecryptionKey.ToString();
    }

    private void CriwareKeyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox textBox)
            return;

        var input = textBox.Text.Trim();
        if (string.IsNullOrEmpty(input))
        {
            _applicationView.SettingsView.CriwareDecryptionKey = 0;
        }
        else if (TryParseKey(input, out ulong parsed))
        {
            _applicationView.SettingsView.CriwareDecryptionKey = parsed;
        }
    }

    private static bool TryParseKey(string text, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        bool isHex = false;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            isHex = true;
            text = text[2..];
        }
        else if (text.Any(char.IsLetter))
        {
            isHex = true;
        }

        int numberBase = text.All(Uri.IsHexDigit) ? 16 : 10;
        return ulong.TryParse(
            text,
            isHex ? NumberStyles.HexNumber : NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out value
        );
    }

    private void OnHyperlinkClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Hyperlink hyperlink)
            return;

        Process.Start(new ProcessStartInfo(hyperlink.NavigateUri.AbsoluteUri) { UseShellExecute = true });
    }

    private async void OnDecompileLuaChanged(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { IsChecked: true } && UnluacHelper.Instance is null)
            await ApplicationViewModel.InitUnluac();
    }

    private void OnUnluacFlagChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || cb.Tag is not string name) return;
        if (!Enum.TryParse<EUnluacFlags>(name, true, out var flag)) return;

        var current = UserSettings.Default.UnluacFlags;
        var isChecked = cb.IsChecked == true;

        UserSettings.Default.UnluacFlags = isChecked ? (current | flag) : (current & ~flag);
    }

    private const string JsonThemePreviewText =
    """
    {
      "title": "This is an example JSON",
      "environment": "production",
      "enabled": true,
      "version": 4,
      "scale": 0.92,
      "features": {
        "previewAssets": true,
        "autoSave": false,
        "maxRecentFiles": 12
      },
      "export": {
        "rootDirectory": "C:\\Exports\\Assets",
        "keepDirectoryStructure": true,
        "formats": [
          "json",
          "png",
          "wav"
        ]
      },
      "paths": [
        "/Game/Characters/Hero",
        "/Game/UI/Widgets",
        "/Game/Audio/Music"
      ],
      "metadata": {
        "lastOpened": "2026-06-20T14:30:00Z",
        "experimental": false,
        "fallbackTheme": null,
        "escapeExample": "Line one\nLine two\tTabbed",
        "accentColor": "#FFC857"
      }
    }
    """;

    private void OnJsonThemePreviewLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextEditor editor)
            return;

        editor.SyntaxHighlighting = AvalonExtensions.HighlighterSelector("json");
        editor.Text = JsonThemePreviewText;
        ApplyJsonThemePreview(editor);
    }

    private void OnJsonHighlightThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TextEditor editor })
            Dispatcher.BeginInvoke(() => ApplyJsonThemePreview(editor));
    }

    private void ApplyJsonThemePreview(TextEditor editor)
    {
        editor.SyntaxHighlighting ??= AvalonExtensions.HighlighterSelector("json");
        editor.SyntaxHighlighting.ApplyJsonTheme(_applicationView.SettingsView.SelectedJsonHighlightTheme);
        editor.TextArea.TextView.Redraw();
    }
}
