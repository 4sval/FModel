using System.IO;
using CUE4Parse_Conversion.Options;
using FModel.Framework;
using Newtonsoft.Json;

namespace FModel.Settings;

public class OutputDirectorySettings : ViewModel
{
    private string _outputDirectory;
    public string OutputDirectory
    {
        get => _outputDirectory;
        set => SetProperty(ref _outputDirectory, value);
    }

    [JsonIgnore] public string ExportsDirectory => Path.Combine(OutputDirectory, "Exports");

    private string _rawDataDirectory;
    public string RawDataDirectory
    {
        get => _rawDataDirectory;
        set => SetProperty(ref _rawDataDirectory, value);
    }

    private string _propertiesDirectory;
    public string PropertiesDirectory
    {
        get => _propertiesDirectory;
        set => SetProperty(ref _propertiesDirectory, value);
    }

    private string _textureDirectory;
    public string TextureDirectory
    {
        get => _textureDirectory;
        set => SetProperty(ref _textureDirectory, value);
    }

    private string _audioDirectory;
    public string AudioDirectory
    {
        get => _audioDirectory;
        set => SetProperty(ref _audioDirectory, value);
    }

    private string _codeDirectory;
    public string CodeDirectory
    {
        get => _codeDirectory;
        set => SetProperty(ref _codeDirectory, value);
    }

    private string _modelDirectory;
    public string ModelDirectory
    {
        get => _modelDirectory;
        set => SetProperty(ref _modelDirectory, value);
    }

    public ExportDirectories GetExportDirectories()
    {
        var defaultDirectory = ExportsDirectory;

        string CustomDirectory(string path) => string.IsNullOrWhiteSpace(path) || path == defaultDirectory ? null : path;

        return new ExportDirectories
        {
            RawDataDirectory = CustomDirectory(RawDataDirectory),
            PropertiesDirectory = CustomDirectory(PropertiesDirectory),
            TextureDirectory = CustomDirectory(TextureDirectory),
            AudioDirectory = CustomDirectory(AudioDirectory),
            CodeDirectory = CustomDirectory(CodeDirectory),
            ModelDirectory = CustomDirectory(ModelDirectory)
        };
    }

    public void CopyDirectoriesFrom(OutputDirectorySettings source)
    {
        OutputDirectory = source.OutputDirectory;
        RawDataDirectory = source.RawDataDirectory;
        PropertiesDirectory = source.PropertiesDirectory;
        TextureDirectory = source.TextureDirectory;
        AudioDirectory = source.AudioDirectory;
        CodeDirectory = source.CodeDirectory;
        ModelDirectory = source.ModelDirectory;
    }
}
