using System;
using System.Globalization;
using System.Windows.Data;

namespace FModel.Views.Resources.Converters;

public sealed class FolderTreeIconConverter : IValueConverter
{
    public static readonly FolderTreeIconConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var name = value as string;

        // This should get reworked to be aligned with asset explorer somehow

        return name?.ToLowerInvariant() switch
        {
            "config" => "/CModel;component/Resources/gear.png",
            "plugins" => "/CModel;component/Resources/puzzle.png",

            "windows" => "/CModel;component/Resources/windows.png",
            "android" => "/CModel;component/Resources/android.png",
            "ios" or "mac" => "/CModel;component/Resources/apple.png",
            "linux" or "linuxaarch64" => "/CModel;component/Resources/linux.png",
            "unix" => "/CModel;component/Resources/unix.png",
            "platforms" => "/CModel;component/Resources/pc.png",

            "weapons" => "/CModel;component/Resources/weapon.png",
            "localization" or "internationalization" => "/CModel;component/Resources/localization.png",
            "ui" => "/CModel;component/Resources/ui.png",
            "sounds" or "audio" => "/CModel;component/Resources/sound.png",
            "2dassets" or "textures" => "/CModel;component/Resources/texture.png",
            "engine" or "enginecontent" => "/CModel;component/Resources/engine.png",
            "materials" => "/CModel;component/Resources/materialicon.png",
            "blueprints" => "/CModel;component/Resources/blueprint.png",
            "cinematics" or "movies" => "/CModel;component/Resources/cinematics.png",

            "fortnite" => "/CModel;component/Resources/fortnite.png",
            "fortnitegame" => "/CModel;component/Resources/fortnitebr.png",
            "worldexplorers" => "/CModel;component/Resources/battlebreakers.png",
            "oakgame" => "/CModel;component/Resources/borderlands.png",
            "shootergame" => "/CModel;component/Resources/valorant.png",
            "roguecompany" => "/CModel;component/Resources/roguecompany.png",
            "g3" => "/CModel;component/Resources/spellbreak.png",
            "swgame" => "/CModel;component/Resources/fallenorder.png",
            "prospect" => "/CModel;component/Resources/thecycle.png",
            "creative" => "/CModel;component/Resources/creative.png",
            "athena" => "/CModel;component/Resources/athena.png",
            "stateofdecay2" => "/CModel;component/Resources/stateofdecay2.png",
            _ => null
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
