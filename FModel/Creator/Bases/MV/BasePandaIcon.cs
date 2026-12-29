using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using SkiaSharp;

namespace FModel.Creator.Bases.MV;

public class BasePandaIcon : UCreator
{
    private float _y_offset;
    private ERewardRarity _rarity;
    private string _type;

    protected readonly List<(SKBitmap, string)> Pictos;

    public BasePandaIcon(UObject uObject, EIconStyle style) : base(uObject, style)
    {
        Width = 1024;
        Margin = 30;
        DisplayNamePaint.Font.Size = 50;
        DisplayNamePaint.TextAlign = SKTextAlign.Left;
        DisplayNamePaint.Paint.Color = SKColor.Parse("#191C33");
        DescriptionPaint.Font.Size = 25;
        DefaultPreview = Utils.GetBitmap("/Game/Panda_Main/UI/PreMatch/Images/DiamondPortraits/0010_Random.0010_Random");

        _y_offset = Height / 2 + DescriptionPaint.Font.Size;
        Pictos = new List<(SKBitmap, string)>();
    }

    public override void ParseForInfo()
    {
        var category = Object.GetOrDefault("Category", EPerkCategory.Offense);
        _rarity = Object.GetOrDefault("Rarity", ERewardRarity.None);

        _type = Object.ExportType;
        var t = _type switch // ERewardType like
        {
            "StatTrackingBundleData" => EItemType.Badge,
            "AnnouncerPackData" => EItemType.Announcer,
            "CharacterGiftData" => EItemType.ExperiencePoints,
            "ProfileIconData" => EItemType.ProfileIcon,
            "RingOutVfxData" => EItemType.Ringout,
            "BannerData" => EItemType.Banner,
            "EmoteData" => EItemType.Sticker,
            "QuestData" => EItemType.Mission,
            "TauntData" => EItemType.Emote,
            "SkinData" => EItemType.Variant,
            "PerkData" when category == EPerkCategory.CharacterSpecific => EItemType.SignaturePerk,
            "PerkData" => EItemType.Perk,
            _ => EItemType.Unknown
        };

        if (t == EItemType.SignaturePerk) _rarity = ERewardRarity.Legendary;
        Background = GetRarityBackground(_rarity);

        if (Object.TryGetValue(out FSoftObjectPath rewardThumbnail, "RewardThumbnail", "DisplayTextureRef", "Texture"))
            Preview = Utils.GetBitmap(rewardThumbnail);
        else if (Object.TryGetValue(out FPackageIndex icon, "Icon"))
            Preview = Utils.GetBitmap(icon);

        if (Object.TryGetValue(out FText displayName, "DisplayName", "QuestName"))
            DisplayName = displayName.Text;
        if (Object.TryGetValue(out FText description, "Description", "QuestDescription"))
            Description = Utils.RemoveHtmlTags(description.Text);

        var unlockLocation = Object.GetOrDefault("UnlockLocation", EUnlockLocation.None);
        if (t == EItemType.Unknown && unlockLocation == EUnlockLocation.CharacterMastery) t = EItemType.MasteryLevel;

        Pictos.Add((Utils.GetBitmap("/Game/Panda_Main/UI/Assets/Icons/ui_icons_unlocked.ui_icons_unlocked"), Utils.GetLocalizedResource(unlockLocation)));
        if (Object.TryGetValue(out string slug, "Slug"))
        {
            t = _type switch
            {
                "HydraSyncedDataAsset" when slug == "gold" => EItemType.Gold,
                "HydraSyncedDataAsset" when slug == "gleamium" => EItemType.Gleamium,
                "HydraSyncedDataAsset" when slug == "match_toasts" => EItemType.Toast,
                _ => t
            };
            Pictos.Add((Utils.GetBitmap("/Game/Panda_Main/UI/Assets/Icons/ui_icons_link.ui_icons_link"), slug));
        }

        if (Object.TryGetValue(out int xpValue, "XPValue"))
            DisplayName += $" (+{xpValue})";

        if (Utils.TryLoadObject("/Game/Panda_Main/UI/Prototype/Foundation/Types/DT_EconomyGlossary.DT_EconomyGlossary", out UDataTable dataTable))
        {
            if (t != EItemType.Unknown &&
                dataTable.RowMap.ElementAt((int) t).Value.TryGetValue(out FText name, "Name_14_7F75AD6047CBDEA7B252B1BD76EF84B9"))
                _type = name.Text;
        }
    }

    public override SKBitmap[] Draw()
    {
        var ret = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(ret);

        DrawBackground(c);
        DrawPreview(c);
        DrawDisplayName(c);
        DrawDescription(c);
        DrawPictos(c);

        return new[] { ret };
    }

    private SKColor[] GetRarityBackground(ERewardRarity rarity)
    {
        return rarity switch // the colors here are the base color and brighter color that the game uses for rarities from the "Rarity to Color" blueprint function
        {
            ERewardRarity.Common => new[]
            {
                SKColor.Parse(new FLinearColor(0.068478f, 0.651406f, 0.016807f, 1.000000f).Hex),
                SKColor.Parse(new FLinearColor(0.081422f, 1.000000f, 0.000000f, 1.000000f).Hex)
            },
            ERewardRarity.Rare => new[]
            {
                SKColor.Parse(new FLinearColor(0.035911f, 0.394246f, 0.900000f, 1.000000f).Hex),
                SKColor.Parse(new FLinearColor(0.033333f, 0.434207f, 1.000000f, 1.000000f).Hex)
            },
            ERewardRarity.Epic => new[]
            {
                SKColor.Parse(new FLinearColor(0.530391f, 0.060502f, 0.900000f, 1.000000f).Hex),
                SKColor.Parse(new FLinearColor(0.579907f, 0.045833f, 1.000000f, 1.000000f).Hex)
            },
            ERewardRarity.Legendary => new[]
            {
                SKColor.Parse(new FLinearColor(1.000000f, 0.223228f, 0.002428f, 1.000000f).Hex),
                SKColor.Parse(new FLinearColor(1.000000f, 0.479320f, 0.030713f, 1.000000f).Hex)
            },
            _ => new[]
            {
                SKColor.Parse(new FLinearColor(0.194618f, 0.651406f, 0.630757f, 1.000000f).Hex),
                SKColor.Parse(new FLinearColor(0.273627f, 0.955208f, 0.914839f, 1.000000f).Hex)
            }
        };
    }

    private new void DrawBackground(SKCanvas c)
    {
        c.DrawRect(new SKRect(0, 0, Width, Height),
            new SKPaint
            {
                IsAntialias = true, Color = SKColor.Parse("#F3FCF0")
            });

        var has_tr = _rarity != ERewardRarity.None;
        var tr = Utils.GetLocalizedResource(_rarity);
        using var tr_paint = new TextStyle
        {
            Font = { Size = 35, Typeface = Utils.Typefaces.DisplayName },
            Paint = { Color = SKColors.White },
            TextAlign = SKTextAlign.Right
        };

        using var pathBuilder = new SKPathBuilder { FillType = SKPathFillType.EvenOdd };
        pathBuilder.MoveTo(0, Height);
        pathBuilder.LineTo(14, Height);
        pathBuilder.LineTo(20, 20);
        if (has_tr)
        {
            const int margin = 15;
            var width = tr_paint.MeasureText(tr);
            pathBuilder.LineTo(Width - width - margin * 2, 15);
            pathBuilder.LineTo(Width - width - margin * 2.5f, 60);
            pathBuilder.LineTo(Width, 55);
        }
        else
        {
            pathBuilder.LineTo(Width, 14);
        }
        pathBuilder.LineTo(Width, 0);
        pathBuilder.LineTo(0, 0);
        pathBuilder.LineTo(0, Height);
        pathBuilder.Close();
        using var path = pathBuilder.Detach();
        c.DrawPath(path, new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(Width / 2, Height), new SKPoint(Width, Height / 4), Background, SKShaderTileMode.Clamp)
        });

        if (has_tr)
        {
            var x = Width - 20f;
            foreach (var a in tr.Select(character => character.ToString()).Reverse())
            {
                tr_paint.DrawText(c, a, x, 40);
                x -= tr_paint.MeasureText(a) - 2;
            }
        }
    }

    private new void DrawPreview(SKCanvas c)
    {
        const int size = 384;
        var y = Height - size - Margin * 2;
        c.DrawBitmap(Preview ?? DefaultPreview, new SKRect(Margin, y, size + Margin, y + size), Utils.ImageSampling, ImagePaint);
    }

    private new void DrawDisplayName(SKCanvas c)
    {
        if (string.IsNullOrWhiteSpace(DisplayName))
            return;

        var x = 450f;
        while (DisplayNamePaint.MeasureText(DisplayName) > Width - x / 1.25)
        {
            DisplayNamePaint.Font.Size -= 1;
        }

        var y = Height / 2 - DisplayNamePaint.Font.Size / 4;
        foreach (var a in DisplayName.Select(character => character.ToString()))
        {
            DisplayNamePaint.DrawText(c, a, x, y);
            x += DisplayNamePaint.MeasureText(a) - 4;
        }
    }

    private new void DrawDescription(SKCanvas c)
    {
        const int x = 450;
        DescriptionPaint.Paint.Color = Background[0];
        DescriptionPaint.DrawText(c, _type.ToUpper(), x, 170);

        if (string.IsNullOrWhiteSpace(Description)) return;

        DescriptionPaint.Paint.Color = SKColor.Parse("#191C33");
        Utils.DrawMultilineText(c, Description, Width - x, Margin, SKTextAlign.Left,
            new SKRect(x, _y_offset, Width - Margin, Height - Margin), DescriptionPaint, out _y_offset);
    }

    private void DrawPictos(SKCanvas c)
    {
        if (Pictos.Count < 1) return;

        const float x = 450f;
        const int size = 24;
        var color = SKColor.Parse("#495B6E");
        using var paint = new TextStyle
        {
            Font = { Size = 27, Typeface = Utils.Typefaces.Default },
            Paint = { Color = color }
        };

        ImagePaint.ColorFilter = SKColorFilter.CreateBlendMode(color, SKBlendMode.SrcIn);

        foreach (var picto in Pictos)
        {
            c.DrawBitmap(picto.Item1, new SKRect(x, _y_offset + 10, x + size, _y_offset + 10 + size), Utils.ImageSampling, ImagePaint);
            paint.DrawText(c, picto.Item2, x + size + 10, _y_offset + size + 6);
            _y_offset += size + 5;
        }
    }
}

public enum ERewardRarity : byte
{
    [Description("0D4B15CE4FB6F2BC5E5F5FAA9E8B376C")]
    None = 0, // Default

    [Description("0FCDEF47485E2C3D0D477988C481D8E3")]
    Common = 1,

    [Description("18241CA7441AE16AAFB6EFAB499FF981")]
    Rare = 2,

    [Description("D999D9CB4754D1078BF9A1B34A231005")]
    Epic = 3,

    [Description("705AE967407D6EF8870E988A08C6900E")]
    Legendary = 4
}

public enum EUnlockLocation : byte
{
    [Description("0D4B15CE4FB6F2BC5E5F5FAA9E8B376C")]
    None = 0, // Default

    [Description("0AFBCE5F41D930D6E9B5138C8EBCFE87")]
    Shop = 1,

    [Description("062F178B4EE74502C9AD9D878F3D7CEA")]
    AccountLevel = 2,

    [Description("1AE7A5DF477B2B5F4B3CCC8DCD732884")]
    CharacterMastery = 3,

    [Description("0B37731C49DC9AE1EAC566950C1A329D")]
    Battlepass = 4,

    [Description("16F160084187479E5D471786190AE5B7")]
    CharacterAffinity = 5,

    [Description("E5C1E35C406C585E83B5D18A817FA0B4")]
    GuildBoss = 6,

    [Description("4A89F5DD432113750EF52D8B58977DCE")]
    Tutorial = 7
}

public enum EPerkCategory : byte
{
    Offense = 0, // Default
    Defense = 1,
    Utility = 2,
    CharacterSpecific = 3
}

public enum EItemType
{
    Unknown = -1,
    Announcer,
    Badge,
    Banner,
    BattlePassPoints,
    Emote,
    ExperiencePoints,
    Gleamium,
    Gold,
    MasteryLevel,
    Mission,
    Perk,
    PlayerLevel,
    ProfileIcon,
    Rested,
    Ringout,
    SignaturePerk,
    Sticker,
    Toast,
    Variant
}
