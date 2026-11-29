using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace FModel.Views.Resources.Converters;

public class FileToGeometryConverter : IMultiValueConverter
{
    public static readonly FileToGeometryConverter Instance = new();

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [EAssetCategory category, string resolvedAssetType, EAssetFamily family, ValueTuple<string, string> iconStyle])
            return null;

        resolvedAssetType = resolvedAssetType.ToLowerInvariant();

        var (geometry, brush) = category switch
        {
            EAssetCategory.Blueprint => ("BlueprintIcon", "BlueprintBrush"),
            EAssetCategory.BlueprintGeneratedClass => ("BlueprintIcon", "BlueprintBrush"),
            EAssetCategory.WidgetBlueprintGeneratedClass => ("BlueprintIcon", "BlueprintWidgetBrush"),
            EAssetCategory.AnimBlueprintGeneratedClass => ("BlueprintIcon" , "BlueprintAnimBrush"),
            EAssetCategory.RigVMBlueprintGeneratedClass => ("BlueprintIcon", "BlueprintRigVMBrush"),
            EAssetCategory.UserDefinedEnum => ("BlueprintIcon", "UserDefinedEnumBrush"),
            EAssetCategory.UserDefinedStruct => ("BlueprintIcon", "UserDefinedStructBrush"),
            EAssetCategory.CookedMetaData => ("BlueprintIcon", "CookedMetaDataBrush"),

            EAssetCategory.Texture or EAssetCategory.AnimatedTexture => ("TextureIconAlt", "TextureBrush"),

            EAssetCategory.StaticMesh => ("StaticMeshIconAlt", "NeutralBrush"),
            EAssetCategory.SkeletalMesh => ("SkeletalMeshIconAlt", "NeutralBrush"),
            EAssetCategory.ChaosClothAsset => ("ChaosClothIcon", "ChaosClothBrush"),
            EAssetCategory.CustomizableObject => ("StaticMeshIconAlt", "CustomizableObjectBrush"),
            EAssetCategory.NaniteDisplacedMesh => ("StaticMeshIconAlt", "NaniteDisplacedMeshBrush"),
            EAssetCategory.GeometryCollection => ("GeometryCollectionIcon", "NeutralBrush"),
            EAssetCategory.GroomAsset => ("GroomAssetIcon", "GroomAssetBrush"),

            EAssetCategory.Material => ("MaterialIcon", "MaterialBrush"),
            EAssetCategory.MaterialEditorData => ("MaterialIcon", "MaterialEditorBrush"),
            EAssetCategory.MaterialParameterCollection => ("MaterialParameterCollectionIcon", "MaterialParameterBrush"),
            EAssetCategory.MaterialFunction => ("MaterialFunctionIcon", "MaterialFunctionBrush"),
            EAssetCategory.MaterialFunctionEditorData => ("MaterialFunctionIcon", "MaterialEditorBrush"),
            EAssetCategory.PhysicalMaterial => ("PhysicalMaterialIcon", "NeutralBrush"),

            EAssetCategory.Animation => ("AnimationIconAlt", "AnimationBrush"),
            EAssetCategory.Skeleton => ("SkeletonIcon", "NeutralBrush"),
            EAssetCategory.Rig => ("AnimationIconAlt", "NeutralBrush"),

            EAssetCategory.World => ("WorldIcon", "WorldBrush"),
            EAssetCategory.BuildData => ("MapIconAlt", "BuildDataBrush"),
            EAssetCategory.LevelSequence => ("ClapperIcon", "LevelSequenceBrush"),
            EAssetCategory.Foliage => ("FoliageIcon", "FoliageBrush"),

            EAssetCategory.ItemDefinitionBase => ("DataTableIcon", "NeutralBrush"),
            EAssetCategory.CurveBase => ("CurveIcon", "CurveBrush"),
            EAssetCategory.PhysicsAsset => ("PhysicsIcon", "NeutralBrush"),
            EAssetCategory.ObjectRedirector => ("RedirectorIcon", "ConfigBrush"),

            EAssetCategory.Audio => ("AudioIconAlt", "AudioBrush"),
            EAssetCategory.SoundBank => ("AudioIconAlt", "SoundBankBrush"),
            EAssetCategory.AudioEvent => ("AudioIconAlt", "AudioEventBrush"),

            EAssetCategory.Video => ("VideoIcon", "VideoBrush"),
            EAssetCategory.Font => ("FontIcon", "NeutralBrush"),

            EAssetCategory.Particle => ("ParticleIcon", "ParticleBrush"),

            EAssetCategory.Data => resolvedAssetType switch
            {
                "uplugin" or "upluginmanifest" => ("PluginIcon", "PluginBrush"),
                "uproject" or "uefnproject" => ("PluginIcon", "ProjectBrush"),
                "ini" => ("ConfigIcon", "ConfigBrush"),
                "locmeta" or "locres" => ("LocaleIcon", "LocalizationBrush"),
                "lua" or "luac" => ("LuaIcon", "LuaBrush"),
                "json5" or "json" => ("JsonIcon", "JsonXmlBrush"),
                "txt" or "log" => ("TxtIcon", "NeutralBrush"),
                "pem" => ("CertificateIcon", "NeutralBrush"),
                "verse" => ("VerseIcon", "NeutralBrush"),
                "function" => ("FunctionIcon", "NeutralBrush"),
                "bin" => ("DataTableIcon", "BinaryBrush"),
                "xml" => ("XmlIcon", "JsonXmlBrush"),
                "gitignore" => ("GitIcon", "GitBrush"),
                "gitattributes" => ("GitIcon", "GitBrush"),
                "html" => ("HtmlIcon", "HtmlBrush"),
                "js" => ("JavaScriptIcon", "JavaScriptBrush"),
                "css" => ("CssIcon", "CssBrush"),
                "csv" => ("CsvIcon", "CsvBrush"),
                "sql" => ("SQLIcon", "SQLBrush"),
                "py" => ("PythonIcon", "PythonBrush"),
                "cs" => ("CSharpIcon", "CSharpBrush"),
                "swf" => ("FlashIcon", "FlashBrush"),
                _ => ("DataTableIcon", "NeutralBrush")
            },

            EAssetCategory.ByteCode => ("CodeIcon", "CodeBrush"),

            EAssetCategory.Flash => ("FlashIcon", "FlashBrush"),

            // Game specific below
            EAssetCategory.Borderlands => ("BorderlandsIcon", "BorderlandsBrush"),
            EAssetCategory.Aion2 => ("AionIcon", "AionBrush"),
            EAssetCategory.RocoKingdomWorld => ("RocoKingdomWorldIcon", "RocoKingdomWorldBrush"),
            EAssetCategory.DeltaForce => ("DeltaForceIcon", "DeltaForceBrush"),
            EAssetCategory.LegoBatman or EAssetCategory.GothamKnights => ("BatmanIcon", "BatmanBrush"),
            EAssetCategory.ArcSys => ("ArcSysIcon", "ArcSysBrush"),
            EAssetCategory.Nascar => ("NascarIcon", "NascarBrush"),
            EAssetCategory.DeadByDaylight => ("DbdIcon", "DbdBrush"),

            _ => ("AssetIcon", "NeutralBrush")
        };

        (geometry, brush) = (family, category) switch
        {
            (EAssetFamily.Criware, EAssetCategory.Data) => ("CriwareIcon", "CriwareBrush"),
            (EAssetFamily.Criware, _) => ("CriwareIcon", brush),

            (EAssetFamily.Wwise, EAssetCategory.Data) => ("WwiseIcon", "WwiseBrush"),
            (EAssetFamily.Wwise, _) => ("WwiseIcon", brush),

            (EAssetFamily.FMod, EAssetCategory.Data) => ("FModIcon", "FModBrush"),
            (EAssetFamily.FMod, _) => ("FModIcon", brush),

            (EAssetFamily.Houdini, _) => ("HoudiniIcon", "HoudiniBrush"),

            (EAssetFamily.Paper2D, not EAssetCategory.DeadByDaylight) => ("Paper2DIcon", brush),

            _ => (geometry, brush),
        };

        var (geometryOverride, brushOverride) = iconStyle;

        if (targetType == typeof(Geometry))
            return Application.Current.FindResource(geometryOverride ?? geometry) as Geometry;
        if (targetType == typeof(Brush))
            return Application.Current.FindResource(brushOverride ?? brush) as Brush;

        return null;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
