using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CUE4Parse_Conversion.Textures;
using CUE4Parse_Conversion.Textures.Paper2D;
using CUE4Parse_Conversion.Dto;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.GameTypes.Borderlands3.Assets.Exports;
using CUE4Parse.GameTypes.Borderlands4.Assets.Exports;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.GameTypes.LegoBatman.Assets;
using CUE4Parse.GameTypes.Nascar.Assets.Exports;
using CUE4Parse.GameTypes.RED.Assets.Exports;
using CUE4Parse.GameTypes.SMG.UE4.Assets.Exports.Wwise;
using CUE4Parse.GameTypes.SMG.UE4.Assets.Objects;
using CUE4Parse.GameTypes.SquareEnix.UE4.Assets.Exports;
using CUE4Parse.GameTypes.WarnerBros.GothamKnights.Assets.Exports.Wwise;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.BuildData;
using CUE4Parse.UE4.Assets.Exports.ChaosClothAsset;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Criware;
using CUE4Parse.UE4.Assets.Exports.Criware.Media;
using CUE4Parse.UE4.Assets.Exports.CustomizableObject;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Engine.Font;
using CUE4Parse.UE4.Assets.Exports.Flash;
using CUE4Parse.UE4.Assets.Exports.Fmod;
using CUE4Parse.UE4.Assets.Exports.FMod;
using CUE4Parse.UE4.Assets.Exports.Foliage;
using CUE4Parse.UE4.Assets.Exports.GeometryCollection;
using CUE4Parse.UE4.Assets.Exports.HairStrands;
using CUE4Parse.UE4.Assets.Exports.Houdini;
using CUE4Parse.UE4.Assets.Exports.Internationalization;
using CUE4Parse.UE4.Assets.Exports.Paper2D;
using CUE4Parse.UE4.Assets.Exports.LevelSequence;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Material.Editor;
using CUE4Parse.UE4.Assets.Exports.Nanite;
using CUE4Parse.UE4.Assets.Exports.Niagara;
using CUE4Parse.UE4.Assets.Exports.Rig;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Exports.Wwise;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse.UE4.Objects.Engine.Curves;
using CUE4Parse.UE4.Objects.MediaAssets;
using CUE4Parse.UE4.Objects.Niagara;
using CUE4Parse.UE4.Objects.PhysicsEngine;
using CUE4Parse.UE4.Objects.RigVM;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Objects.UObject.Editor;
using CUE4Parse.UE4.Versions;
using CUE4Parse.Utils;
using FModel.Framework;
using FModel.Extensions;
using FModel.Services;
using FModel.Settings;
using FModel.Views.Resources.Controls;
using Serilog;
using SkiaSharp;
using Svg.Skia;

namespace FModel.ViewModels;

public class GameFileViewModel(GameFile asset) : ViewModel
{
    public const int MaxPreviewSize = 128;

    private ApplicationViewModel _applicationView => ApplicationService.ApplicationView;
    private EGame? GameVersion => _applicationView.CUE4Parse?.Provider.Versions.Game;

    private volatile EResolveCompute _resolved;
    public EResolveCompute Resolved
    {
        get => _resolved;
        private set => _resolved = value;
    }
    public GameFile Asset { get; } = asset;

    private string _resolvedAssetType = asset.Extension;
    public string ResolvedAssetType
    {
        get => _resolvedAssetType;
        private set => SetProperty(ref _resolvedAssetType, value);
    }

    private (string Geometry, string Brush) _iconStyle;
    public (string Geometry, string Brush) IconStyle
    {
        get => _iconStyle;
        private set => SetProperty(ref _iconStyle, value);
    }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    private EAssetCategory _assetCategory = EAssetCategory.All;
    public EAssetCategory AssetCategory
    {
        get => _assetCategory;
        private set
        {
            SetProperty(ref _assetCategory, value);
            Resolved |= EResolveCompute.Category; // blindly assume category is resolved when set, even if unchanged
        }
    }

    private EAssetFamily _assetFamily = EAssetFamily.None;
    public EAssetFamily AssetFamily
    {
        get => _assetFamily;
        private set => SetProperty(ref _assetFamily, value);
    }

    private EBulkType _assetActions = EBulkType.None;
    public EBulkType AssetActions
    {
        get => _assetActions;
        private set
        {
            SetProperty(ref _assetActions, value);
        }
    }

    private string _embeddedFileExtensions = string.Empty;
    public string EmbeddedFileExtensions
    {
        get => _embeddedFileExtensions;
        private set => SetProperty(ref _embeddedFileExtensions, value);
    }

    private ImageSource _previewImage;
    public ImageSource PreviewImage
    {
        get => _previewImage;
        private set => SetProperty(ref _previewImage, value);
    }

    private bool _isRenderedPreview;
    public bool IsRenderedPreview
    {
        get => _isRenderedPreview;
        private set => SetProperty(ref _isRenderedPreview, value);
    }

    public bool RendersPreview => AssetCategory is EAssetCategory.Material or EAssetCategory.Nascar || AssetCategory.IsOfCategory(EAssetCategory.Mesh);

    private int _numTextures = 0;
    public int NumTextures
    {
        get => _numTextures;
        private set => SetProperty(ref _numTextures, value);
    }

    public Task ExtractAsync() => ApplicationService.ThreadWorkerView.Begin(cancellationToken => _applicationView.CUE4Parse.ExtractSelected(cancellationToken, [Asset]));

    private Lock _resolveLock;

    public bool NeedsResolution(EResolveCompute resolve) => (resolve & ~Resolved) != EResolveCompute.None;

    public void Resolve(EResolveCompute resolve, IFileProvider provider) => ResolveCore(resolve, provider);

    public Action ResolveCategory(IFileProvider provider, bool withPreview)
    {
        var export = ResolveCore(EResolveCompute.Category, provider);
        return withPreview && export != null ? () => ResolveCore(EResolveCompute.Preview, provider, export) : null;
    }

    private Lazy<UObject> ResolveCore(EResolveCompute resolve, IFileProvider provider, Lazy<UObject> previewExport = null)
    {
        if (!NeedsResolution(resolve))
            return null;

        lock (LazyInitializer.EnsureInitialized(ref _resolveLock))
        {
            resolve &= ~Resolved;
            if (resolve is EResolveCompute.None)
                return null;

            try
            {
                Lazy<UObject> export = null;
                if (previewExport != null)
                {
                    ResolvePackagePreview(previewExport.Value);
                }
                else if (!Asset.IsUePackage || provider is null)
                {
                    ResolveByExtension(resolve, provider);
                }
                else
                {
                    export = ResolveByPackage(resolve, provider);
                }

                Resolved |= resolve;
                return export;
            }
            catch (Exception e)
            {
                Resolved &= ~resolve;
                Log.Error(e, "Failed to resolve asset {AssetName} ({Resolver})", Asset.Path, resolve.ToStringBitfield());
                return null;
            }
        }
    }

    private Lazy<UObject> ResolveByPackage(EResolveCompute resolve, IFileProvider provider)
    {
        if (Asset.Extension is "umap")
        {
            AssetCategory = EAssetCategory.World;
            AssetActions = EBulkType.Worlds | EBulkType.Textures | EBulkType.Audio | EBulkType.Code;
            ResolvedAssetType = "World";
            Resolved |= EResolveCompute.Preview;
            return null;
        }

        if (Asset.NameWithoutExtension.EndsWith("_BuiltData"))
        {
            AssetCategory = EAssetCategory.BuildData;
            AssetActions = EBulkType.Textures;
            ResolvedAssetType = "MapBuildDataRegistry";
            Resolved |= EResolveCompute.Preview;
            return null;
        }

        var pkg = provider.LoadPackage(Asset);

        var pointer = FindMainExport(pkg);
        if (pointer?.Object is not { } export)
            return null;

        if ((resolve & EResolveCompute.Category) != 0)
            ResolveCategory((AbstractUePackage) pkg, pointer, export);

        if (AssetCategory is not (EAssetCategory.Texture or EAssetCategory.AnimatedTexture or EAssetCategory.ItemDefinitionBase) && !RendersPreview)
        {
            Resolved |= EResolveCompute.Preview;
            return null;
        }

        if ((resolve & EResolveCompute.Preview) == 0)
            return NeedsResolution(EResolveCompute.Preview) ? export : null;

        ResolvePackagePreview(export.Value);
        return null;
    }

    private void ResolveCategory(AbstractUePackage pkg, ResolvedObject pointer, Lazy<UObject> export)
    {
        var dummy = pkg.ConstructObject(pointer.Class, pkg);
        ResolvedAssetType = dummy.ExportType;

        AssetFamily = dummy switch
        {
            UAtomSoundBase or UAtomSoundBank or USoundAtomCue or USoundAtomCueSheet
                or USoundAtomConfig or UAtomDspBusSetting or UAtomRackBase => EAssetFamily.Criware,

            UAkAudioType or UAkAssetData or UAkAssetPlatformData or UAkMediaAssetData
                or UAkMediaAsset or UWwiseAssetLibrary or UWwiseAssetLibraryGroup or UExternalSource or UExternalSourceBank => EAssetFamily.Wwise,

            UFMODEvent or UFMODBank or UFMODBankLookup or UFMODBus
                or UFMODSnapshot or UFMODSnapshotReverb or UFMODVCA => EAssetFamily.FMod,

            UHoudiniAsset or UHoudiniStaticMesh => EAssetFamily.Houdini,

            UPaperTileMap or UPaperTileLayer or UPaperTileSet or UPaperSprite or UPaperFlipbook or UPaperSpriteAtlas => EAssetFamily.Paper2D,

            _ => EAssetFamily.None,
        };

        var (category, actions) = dummy switch
        {
            URigVMBlueprintGeneratedClass => (EAssetCategory.RigVMBlueprintGeneratedClass, EBulkType.Code),
            UAnimBlueprintGeneratedClass => (EAssetCategory.AnimBlueprintGeneratedClass, EBulkType.Code),
            UWidgetBlueprintGeneratedClass => (EAssetCategory.WidgetBlueprintGeneratedClass, EBulkType.Code),
            UFunction => (EAssetCategory.BlueprintGeneratedClass, EBulkType.Code),
            UBlueprintGeneratedClass => (EAssetCategory.BlueprintGeneratedClass, EBulkType.Code | EBulkType.Worlds),

            UUserDefinedEnum => (EAssetCategory.UserDefinedEnum, EBulkType.None),
            UUserDefinedStruct => (EAssetCategory.UserDefinedStruct, EBulkType.Code),
            UBlueprintCore => (EAssetCategory.Blueprint, EBulkType.Code),
            UClassCookedMetaData or UStructCookedMetaData or UEnumCookedMetaData => (EAssetCategory.CookedMetaData, EBulkType.None),

            UStaticMesh => (EAssetCategory.StaticMesh, EBulkType.Meshes),
            UHoudiniStaticMesh => (EAssetCategory.StaticMesh, EBulkType.Meshes),
            USkeletalMesh => (EAssetCategory.SkeletalMesh, EBulkType.Meshes),
            UChaosClothAsset => (EAssetCategory.ChaosClothAsset, EBulkType.Meshes),
            UCustomizableObject => (EAssetCategory.CustomizableObject, EBulkType.None), // TODO: Add support
            UNaniteDisplacedMesh => (EAssetCategory.NaniteDisplacedMesh, EBulkType.None),
            UGeometryCollection => (EAssetCategory.GeometryCollection, EBulkType.Meshes),
            UGroomAsset => (EAssetCategory.GroomAsset, EBulkType.Meshes), // TODO: Add full support
            UGroomBindingAsset => (EAssetCategory.GroomAsset, EBulkType.None), // TODO: Add support

            UHoudiniAsset => (EAssetCategory.Data, EBulkType.None),

            UTexture or UPaperSprite or UPaperSpriteAtlas => (EAssetCategory.Texture, EBulkType.Textures),
            UPaperFlipbook => (EAssetCategory.AnimatedTexture, EBulkType.Textures),

            UMaterialInterface => (EAssetCategory.Material, EBulkType.None),
            UMaterialInterfaceEditorOnlyData => (EAssetCategory.MaterialEditorData, EBulkType.None),
            UMaterialFunction => (EAssetCategory.MaterialFunction, EBulkType.None),
            UMaterialFunctionEditorOnlyData => (EAssetCategory.MaterialFunctionEditorData, EBulkType.None),
            UMaterialParameterCollection => (EAssetCategory.MaterialParameterCollection, EBulkType.None),
            UPhysicalMaterial => (EAssetCategory.PhysicalMaterial, EBulkType.None),

            UAnimationAsset => (EAssetCategory.Animation, EBulkType.Animations),
            USkeleton => (EAssetCategory.Skeleton, EBulkType.Meshes),
            URig => (EAssetCategory.Rig, EBulkType.None),

            UWorld => (EAssetCategory.World, EBulkType.Meshes | EBulkType.Textures | EBulkType.Audio | EBulkType.Code),
            UMapBuildDataRegistry => (EAssetCategory.BuildData, EBulkType.Textures),
            ULevelSequence => (EAssetCategory.LevelSequence, EBulkType.Code),
            UFoliageType => (EAssetCategory.Foliage, EBulkType.None),

            UItemDefinitionBase => (EAssetCategory.ItemDefinitionBase, EBulkType.Textures),
            UDataAsset or UDataTable or UCurveTable or UStringTable => (EAssetCategory.Data, EBulkType.None),
            UCurveBase => (EAssetCategory.CurveBase, EBulkType.None),
            UPhysicsAsset => (EAssetCategory.PhysicsAsset, EBulkType.None),
            UObjectRedirector => (EAssetCategory.ObjectRedirector, EBulkType.None),

            USoundAtomCue or UAtomSoundCue or UAkAudioEvent or USoundCue or UFMODEvent
                or UAkAssetData or UAkAssetPlatformData => (EAssetCategory.AudioEvent, EBulkType.Audio),

            UFileManaMovie => (EAssetCategory.Video, EBulkType.None),

            UFMODBankLookup or USoundAtomConfig or UFMODSnapshotReverb or UFMODBus or UFMODSnapshot
                or UFMODVCA or UAtomDspBusSetting => (EAssetCategory.Data, EBulkType.None),

            USQEXSEADSoundAttenuation => (EAssetCategory.Audio, EBulkType.None),

            UFMODBank or UAkAudioBank or UAtomSoundBank or USoundAtomCueSheet
                or UAkInitBank or USQEXSEADSoundBank => (EAssetCategory.SoundBank, EBulkType.Audio),

            UWwiseAssetLibrary or UWwiseAssetLibraryGroup or UAtomSoundBase or USoundBase or UAkMediaAssetData
                or UExternalSource or UExternalSourceBank or UAkMediaAsset => (EAssetCategory.Audio, EBulkType.Audio),

            UAkAudioType => (EAssetCategory.Data, EBulkType.None),

            UFileMediaSource => (EAssetCategory.Video, EBulkType.None),
            UFont or UFontFace or USMGLocaleFontUMG => (EAssetCategory.Font, EBulkType.None),

            UNiagaraSystem or UNiagaraScriptBase or UParticleSystem => (EAssetCategory.Particle, EBulkType.None),

            USwfMovie => (EAssetCategory.Flash, EBulkType.None),

            // Game specific assets below
            UBorderlandsDialogObject when GameVersion is EGame.GAME_Borderlands3 => (EAssetCategory.Borderlands, EBulkType.None), // Borderlands 3;
            UGbxGraphAsset or UDialogScriptData or UDialogPerformanceData when GameVersion is EGame.GAME_Borderlands4 or EGame.GAME_Borderlands3 => (EAssetCategory.Borderlands, EBulkType.Audio), // Borderlands 4; Borderlands 3;
            UFaceFXAnimSet when GameVersion is EGame.GAME_Borderlands4 => (EAssetCategory.Borderlands, EBulkType.Audio), // Borderlands 4;
            UWubAudioEvent or UWubDialogueEvent when GameVersion is EGame.GAME_LEGOBatmanLegacyoftheDarkKnight => (EAssetCategory.LegoBatman, EBulkType.Audio), // Lego Batman: Legacy of the Dark Knight;
            UREDBinaryObject => (EAssetCategory.ArcSys, EBulkType.None), // Arc System Works games;
            UOrpheusBank or UOrpheusEvent => (EAssetCategory.GothamKnights, EBulkType.Audio), // Gotham Knights;
            UIRMesh => (EAssetCategory.Nascar, EBulkType.Meshes), // iRacing games;
            UPaperTileMap when GameVersion is EGame.GAME_DeadByDaylight => (EAssetCategory.DeadByDaylight, EBulkType.Worlds), // DBD; UPaperTileMap isn't game specific, its use is just non typical

            _ => (EAssetCategory.All, EBulkType.None),
        };

        (AssetCategory, AssetActions) = (category, actions);

        IconStyle = dummy switch
        {
            UGroomBindingAsset => (null, "GroomBindingAssetBrush"),
            USkeletalMesh when export.Value is USkeletalMesh mesh && mesh.AssetUserData?.Any(data => data?.ResolvedObject is { } reference && (reference.IsA<UDNAAsset>() || reference.Class?.Name.Text == "DNAAssetUserData")) == true => ("MetaHumanIcon", null), // Way to detect MetaHumans, for >UE 5.8 DNAAssetUserData is needed since DNAAsset can be standalone asset
            _ => default
        };

        if (EmbeddedFilesDto.Supports(dummy))
        {
            var files = new EmbeddedFilesDto(export.Value).Files;
            EmbeddedFileExtensions = string.Join(", ", files.Select(file => "." + file.Extension).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase));
            if (files.Count > 0)
                AssetActions |= EBulkType.EmbeddedFiles;
        }

    }

    private void ResolvePackagePreview(UObject export)
    {
        var options = UserSettings.GetExportOptions();
        switch (export)
        {
            case UTexture or UPaperSprite or UPaperSpriteAtlas:
            {
                if (export is UTexture2DArray textureArray && textureArray.GetFirstMip() is { SizeZ: > 1 } firstMip)
                    NumTextures = firstMip.SizeZ;

                var img = export switch
                {
                    UTexture texture => texture.Decode(MaxPreviewSize, options),
                    // TODO: PaperSprite preview resolve is really slow, UPaperSpriteAtlas needs to be cached so it doesn't have to decode source texture for each individual sprite
                    // This should probably be done separately for export session and FModel preview so we don't keep them in memory forever
                    UPaperSprite sprite => sprite.Decode(options),
                    UPaperSpriteAtlas atlas => atlas.GetTextures().Select(texture => texture.Decode(MaxPreviewSize, options)).FirstOrDefault(image => image != null),
                    _ => null
                };
                if (img != null)
                {
                    using var bitmap = img.ToSkBitmap();
                    SetPreviewImage(bitmap);
                }
                break;
            }
            case UPaperFlipbook flipbook:
            {
                var preview = ImageAnimation.CreateThumbnail(flipbook, options, MaxPreviewSize);
                if (preview != null)
                    PublishPreview(preview);

                break;
            }
            case UStaticMesh or USkinnedAsset or UGeometryCollection or UHoudiniStaticMesh or UIRMesh or UMaterialInterface:
            {
                var pixels = SnooperViewModel.Instance.RenderMeshPreview(export);
                if (pixels == null)
                    break;

                var image = BitmapSource.Create(MaxPreviewSize, MaxPreviewSize, 96, 96, PixelFormats.Pbgra32, null, pixels, MaxPreviewSize * 4);
                image.Freeze();
                PublishPreview(image, true);
                break;
            }
            case UItemDefinitionBase itemDef:
            {
                if (LookupPreview(itemDef.DataList))
                    break;

                if (itemDef is UAthenaPickaxeItemDefinition pickaxe && pickaxe.WeaponDefinition.TryLoad(out UItemDefinitionBase weaponDef))
                    LookupPreview(weaponDef.DataList);

                break;

                bool LookupPreview(FInstancedStruct[] dataList)
                {
                    foreach (var data in dataList)
                    {
                        if (!data.NonConstStruct.TryGetValue(out FSoftObjectPath icon, "Icon", "LargeIcon") || !icon.TryLoad<UTexture2D>(out var texture))
                            continue;

                        var img = texture.Decode(MaxPreviewSize, options);
                        if (img == null) return false;

                        using var bitmap = img.ToSkBitmap();
                        SetPreviewImage(bitmap);
                        return true;
                    }
                    return false;
                }
            }
        }
    }

    private ResolvedObject FindMainExport(IPackage package)
    {
        var index = package.GetExportIndex(Asset.NameWithoutExtension, StringComparison.OrdinalIgnoreCase);
        if (index < 0) index = package.GetExportIndex($"{Asset.NameWithoutExtension}_C", StringComparison.OrdinalIgnoreCase);
        return new FPackageIndex(package, Math.Max(0, index) + 1).ResolvedObject;
    }

    private void ResolveByExtension(EResolveCompute resolve, IFileProvider provider)
    {
        var lowercaseExtension = Asset.Extension.ToLowerInvariant();

        AssetFamily = lowercaseExtension switch
        {
            "acb" or "acf" or "adx" or "awb" or "hca" or "usm" => EAssetFamily.Criware,
            "bnk" or "pck" or "wem" => EAssetFamily.Wwise,
            "bank" or "fsb" => EAssetFamily.FMod,
            "hda" or "hip" => EAssetFamily.Houdini,
            _ => EAssetFamily.None,
        };

        switch (lowercaseExtension)
        {
            case "uproject":
            case "uefnproject":
            case "upluginmanifest":
            case "uplugin":
            case "ini":
            case "locmeta":
            case "locres":
            case "verse":
            case "lua":
            case "luac":
            case "json5":
            case "json":
            case "bin":
            case "txt":
            case "log":
            case "pem":
            case "xml":
            case "gitignore":
            case "gitattributes":
            case "html":
            case "css":
            case "js":
            case "data":
            case "csv":
            case "sql":
            case "py":
            case "cs":
            case "acf":
                AssetCategory = EAssetCategory.Data;
                break;
            case "stinfo":
            case "ushaderbytecode":
            case "upipelinecache":
            case "dxbc":
                AssetCategory = EAssetCategory.ByteCode;
                break;
            case "wav":
            case "awb": // This is technically soundbank and should be below but I want it to be distinguishable from "acb"
            case "adx":
            case "hca":
            case "xvag":
            case "flac":
            case "at9":
            case "wem":
            case "ogg":
                AssetCategory = EAssetCategory.Audio;
                AssetActions = EBulkType.Audio;
                break;
            case "acb":
            case "bank":
            case "fsb":
            case "bnk":
            case "pck":
                AssetCategory = EAssetCategory.SoundBank;
                AssetActions = EBulkType.Audio;
                break;
            case "ufont":
            case "otf":
            case "ttf":
                AssetCategory = EAssetCategory.Font;
                break;
            case "webm":
            case "mp4":
            case "usm":
                AssetCategory = EAssetCategory.Video;
                break;
            case "jpg":
            case "png":
            case "bmp":
            case "svg":
            {
                AssetCategory = EAssetCategory.Texture;
                AssetActions = EBulkType.Textures;
                if (!resolve.HasFlag(EResolveCompute.Preview))
                    return;

                if (provider == null) return;
                var data = provider.SaveAsset(Asset);
                using var stream = new MemoryStream(data);
                stream.Position = 0;

                SKBitmap bitmap;
                if (lowercaseExtension == "svg")
                {
                    var svg = new SKSvg();
                    svg.Load(stream);
                    if (svg.Picture == null)
                        return;

                    bitmap = new SKBitmap(MaxPreviewSize, MaxPreviewSize);
                    using var canvas = new SKCanvas(bitmap);
                    canvas.Clear(SKColors.Transparent);

                    var bounds = svg.Picture.CullRect;
                    float scale = Math.Min(MaxPreviewSize / bounds.Width, MaxPreviewSize / bounds.Height);
                    canvas.Scale(scale);
                    canvas.Translate(-bounds.Left, -bounds.Top);
                    canvas.DrawPicture(svg.Picture);
                }
                else
                {
                    bitmap = SKBitmap.Decode(stream);
                }

                using (bitmap)
                {
                    if (bitmap != null) SetPreviewImage(bitmap);
                }
                return;
            }
            case "swf":
                AssetCategory = EAssetCategory.Flash;
                break;
            // Game specific extensions below
            case "ace" when GameVersion is EGame.GAME_Borderlands3:
            case "ncs" when GameVersion is EGame.GAME_Borderlands4:
                AssetCategory = EAssetCategory.Borderlands;
                break;
            case "dat" when GameVersion is EGame.GAME_Aion2:
                AssetCategory = EAssetCategory.Aion2;
                break;
            case "bytes" when GameVersion is EGame.GAME_RocoKingdomWorld:
            case "non" when GameVersion is EGame.GAME_RocoKingdomWorld:
            case "cam" when GameVersion is EGame.GAME_RocoKingdomWorld:
                AssetCategory = EAssetCategory.RocoKingdomWorld;
                break;
            case "ustbin" when GameVersion is EGame.GAME_DeltaForce or EGame.GAME_DeltaForceMobile:
                AssetCategory = EAssetCategory.DeltaForce;
                break;
            default:
                AssetCategory = EAssetCategory.All; // just so it sets resolved
                break;
        }

        Resolved |= EResolveCompute.Preview;
    }

    private void SetPreviewImage(SKBitmap bitmap)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
            return;

        var scale = Math.Min(1, (double) MaxPreviewSize / Math.Max(bitmap.Width, bitmap.Height));
        using var pixels = new SKBitmap(new SKImageInfo(Math.Max(1, (int) (bitmap.Width * scale)), Math.Max(1, (int) (bitmap.Height * scale)), SKColorType.Bgra8888, SKAlphaType.Premul));

        if (!bitmap.ScalePixels(pixels, SKFilterQuality.Low))
            return;

        var image = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Pbgra32, null, pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
        image.Freeze();
        PublishPreview(image);
    }

    private void PublishPreview(ImageSource image, bool rendered = false) => Application.Current.Dispatcher.InvokeAsync(() =>
    {
        IsRenderedPreview = rendered;
        PreviewImage = image;
    }, DispatcherPriority.Background);
}

[Flags]
public enum EResolveCompute
{
    None = 0,
    Category = 1 << 0,
    Preview = 1 << 1,

    All = Category | Preview
}
