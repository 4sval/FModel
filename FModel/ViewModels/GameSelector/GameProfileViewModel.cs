using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using FModel.Api.Models;
using FModel.Framework;
using FModel.Integrations;
using FModel.Services;
using FModel.Settings;

namespace FModel.ViewModels.GameSelector;

public enum EGameSection
{
    [Description("Pinned")] Pinned,
    [Description("Recently Added")] RecentlyAdded,
    [Description("All Games")] AllGames,
    [Description("Live")] Live,
    [Description("Inactive")] Inactive
}

public sealed class GameProfileViewModel : ViewModel
{
    private readonly record struct ProfileFields(string Name, string Directory, EGame Version, string IconPath, string Aes, string Mapping);

    private readonly GameSettings _original;
    private ProfileFields _saved;
    private ProfileFields Fields => new(Name, Directory, Version, IconPath, Aes, Mapping);

    public bool IsNew => _original == null;
    public bool IsSaved => !IsNew;
    public bool IsCurrent { get; internal set; }
    public bool IsLive => GameDiscoveryService.IsLiveGame(OriginalDirectory);
    public bool CanRemove => IsSaved && !IsLive;
    public bool CanChangeDirectory => !IsLive;

    public string OriginalDirectory => _original?.GameDirectory;
    public string VersionLabel => Version.GetVersionLabel();
    public long? SizeBytes => Summary?.Bytes;
    public DateTime? LastVisited => _original?.LastVisitedUtc.ToLocalTime();
    public DateTime? RecentUntil => _original?.AddedUtc?.AddDays(1); // Recently added profiles are considered "recent" for 24 hours after being added to the list
    public EGameSection Section => this switch
    {
        { IsLive: true } => EGameSection.Live,
        { Summary.Missing: true } => EGameSection.Inactive,
        { Pinned: true } => EGameSection.Pinned,
        _ when RecentUntil > DateTime.UtcNow => EGameSection.RecentlyAdded,
        _ => EGameSection.AllGames
    };

    public bool KeyChanged => Aes != _saved.Aes && (Key == null || Helper.FixKey(_saved.Aes) != Helper.FixKey(Aes));
    public bool MappingChanged => Mapping != _saved.Mapping;
    public bool HasChanges => IsSaved && Fields != _saved;

    private bool _pinned;
    public bool Pinned
    {
        get => _pinned;
        set => SetProperty(ref _pinned, value);
    }

    private string _iconPath;
    public string IconPath
    {
        get => _iconPath;
        set => SetProperty(ref _iconPath, value);
    }

    private string _mapping;
    public string Mapping
    {
        get => _mapping;
        set => SetProperty(ref _mapping, value);
    }

    private string _aes;
    public string Aes
    {
        get => _aes;
        set
        {
            if (SetProperty(ref _aes, value))
                _key = null;
        }
    }

    private FAesKey _key;
    public FAesKey Key
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Aes))
                return null;

            try
            {
                return _key ??= new FAesKey(Aes.Trim().ToLowerInvariant());
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                return null;
            }
        }
    }

    private string _name;
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    private string _directory;
    public string Directory
    {
        get => _directory;
        set
        {
            if (SetProperty(ref _directory, value))
                RaisePropertyChanged(nameof(CanGenerateMapping));
        }
    }

    private EGame _version;
    public EGame Version
    {
        get => _version;
        set
        {
            if (SetProperty(ref _version, value))
                RaisePropertyChanged(nameof(CanGenerateMapping));
        }
    }

    public bool CanGenerateMapping =>
        Version >= EGame.GAME_UE4_18 &&
        !string.IsNullOrWhiteSpace(Directory) &&
        GameDiscoveryService.IsGameDirectoryAvailable(Directory);

    public EGamePlatform? Platform => _original?.TexturePlatform is null or ETexturePlatform.DesktopMobile ? Summary?.Platform : null;

    private GameSummaryViewModel? _summary;
    public GameSummaryViewModel? Summary
    {
        get => _summary;
        set
        {
            if (SetProperty(ref _summary, value))
                RaisePropertyChanged(nameof(Platform));
        }
    }

    public GameProfileViewModel(GameSettings settings = null)
    {
        _original = settings;
        Name = settings?.GameName ?? "";
        Directory = settings?.GameDirectory ?? "";
        Version = settings?.UeVersion ?? EGame.GAME_UE4_LATEST;
        Pinned = settings?.IsPinned ?? false;
        IconPath = settings?.IconPath;
        Aes = settings?.AesKeys?.MainKey ?? "";

        var endpoint = settings?.Endpoints?[(int) EEndpointType.Mapping];
        Mapping = endpoint?.Overwrite == true ? endpoint.FilePath ?? "" : "";
        _saved = Fields;
    }

    public void TogglePin()
    {
        Pinned = !Pinned;

        if (_original == null)
            return;

        // We save only pin state, other edits need to be saved explicitly via SaveProfile()
        _original.IsPinned = Pinned;
        UserSettings.Default.PerDirectory.TryAdd(_original.GameDirectory, _original);
    }

    public GameProfileViewModel EditCopy() => new(_original) { Summary = Summary };

    public void SaveMapping(string path)
    {
        _original.SaveMapping(path);
        AcceptMapping(path);
    }

    public void AcceptMapping(string path)
    {
        _saved = _saved with { Mapping = path };
        ClearValidationErrors(nameof(Mapping));
        Mapping = path;
    }

    public bool Validate(bool directoryInUse)
    {
        SetError(nameof(Name), string.IsNullOrWhiteSpace(Name) ? "Enter a game name." : null);
        SetError(nameof(Directory), DirectoryError(directoryInUse));
        SetError(nameof(Aes), KeyChanged && !string.IsNullOrWhiteSpace(Aes) && Key == null ? "Enter a 64-digit hexadecimal AES key or leave it blank." : null);
        SetError(nameof(Mapping), MappingChanged && !string.IsNullOrWhiteSpace(Mapping) && !File.Exists(Mapping.Trim()) ? "Choose an existing mapping file or clear the path." : null);

        return !HasErrors;
    }

    private void SetError(string property, string error)
    {
        ClearValidationErrors(property);
        if (error != null)
            AddValidationError(property, error);
    }

    private string DirectoryError(bool directoryInUse)
    {
        if (string.IsNullOrWhiteSpace(Directory))
            return "Choose a game folder or android package (.apk/.xapk).";

        if (!IsLive && !GamePath.IsAllowed(Directory))
            return GamePath.Warning;

        if (Directory != OriginalDirectory && !GameDiscoveryService.IsGameDirectoryAvailable(Directory))
            return "Choose an existing folder or android package (.apk/.xapk).";

        return directoryInUse ? "Another profile already uses this directory." : null;
    }

    public GameSettings ToSettings()
    {
        var result = _original == null ? GameSettings.Default(Name.Trim(), Directory, true) : (GameSettings) _original.Clone();

        result.GameName = Name.Trim();
        result.GameDirectory = Directory;
        result.UeVersion = Version;
        result.IsPinned = Pinned;
        result.IconPath = IconPath;

        if (KeyChanged || IsNew)
        {
            result.AesKeys = new AesResponse
            {
                MainKey = Key?.KeyString ?? "",
                DynamicKeys = result.AesKeys?.DynamicKeys
            };

            if (Key != null)
                result.LastAesReload = DateTime.Today;
        }

        if (MappingChanged)
        {
            result.Endpoints = [.. result.Endpoints];
            var index = (int) EEndpointType.Mapping;
            var old = result.Endpoints[index];
            result.Endpoints[index] = new EndpointSettings(old.Url, old.Path) { IsValid = old.IsValid };
            result.SaveMapping(Mapping.Trim());
        }

        return result;
    }
}
