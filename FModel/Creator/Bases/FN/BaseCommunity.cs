using System.Linq;
using CUE4Parse.GameTypes.FN.Enums;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.GameplayTags;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using FModel.Api.Models;
using FModel.Extensions;
using FModel.Services;
using FModel.Settings;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace FModel.Creator.Bases.FN;

public class BaseCommunity : BaseIcon
{
    private readonly CommunityDesign _design;
    private string _rarityName;
    private string _source;
    private string _season;
    private bool _lowerDrawn;

    public BaseCommunity(UObject uObject, EIconStyle style, string designName) : base(uObject, style)
    {
        Margin = 0;
        _lowerDrawn = false;
        _design = ApplicationService.Api.FModelApi.GetDesign(designName);
    }

    public override void ParseForInfo()
    {
        ParseForReward(UserSettings.Default.CosmeticDisplayAsset);

        if (Object.TryGetValue(out FPackageIndex series, "Series"))
        {
            _rarityName = series.Name;
        }
        else if (Object.TryGetValue(out FInstancedStruct[] dataList, "DataList") &&
                 dataList.FirstOrDefault(d => d.NonConstStruct?.TryGetValue(out FPackageIndex _, "Series") == true) is { } dl)
        {
            _rarityName = dl.NonConstStruct?.Get<FPackageIndex>("Series").Name;
        }
        else if (Object.TryGetValue(out FStructFallback componentContainer, "ComponentContainer") &&
                 componentContainer.TryGetValue(out FPackageIndex[] components, "Components") &&
                 components.FirstOrDefault(c => c.Name.Contains("Series")) is { } seriesDef &&
                 seriesDef.TryLoad(out var seriesDefObj) && seriesDefObj is not null &&
                 seriesDefObj.TryGetValue(out series, "Series"))
        {
            _rarityName = series.Name;
        }
        else
        {
            _rarityName = Object.GetOrDefault("Rarity", EFortRarity.Uncommon).GetDescription();
        }

        if (Object.TryGetValue(out FGameplayTagContainer gameplayTags, "GameplayTags"))
            CheckGameplayTags(gameplayTags);
        else if (Object.TryGetValue(out FInstancedStruct[] dataList, "DataList"))
            CheckGameplayTags(dataList);

        if (Object.TryGetValue(out FPackageIndex cosmeticItem, "cosmetic_item"))
            CosmeticSource = cosmeticItem.Name.ToUpper();

        DisplayName = DisplayName.ToUpper();
        Description = Description.ToUpper();
    }

    public override SKBitmap[] Draw()
    {
        var ret = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(ret);

        if (_design == null)
        {
            base.Draw(c);
        }
        else
        {
            DrawBackground(c);
            DrawPreview(c);
            DrawTextBackground(c);
            DrawDisplayName(c);
            DrawDescription(c);
            if (_design.DrawSeason && _design.Fonts.TryGetValue("Season", out var font))
                DrawToBottom(c, font, _season);
            if (_design.DrawSource && _design.Fonts.TryGetValue("Source", out font))
                DrawToBottom(c, font, _source);
            DrawUserFacingFlags(c, _design.GameplayTags.DrawCustomOnly);
        }

        return new[] { ret };
    }

    protected override void CheckGameplayTags(FGameplayTagContainer gameplayTags)
    {
        if (_design == null) return;
        if (_design.DrawSource)
        {
            if (gameplayTags.TryGetGameplayTag("Cosmetics.Source.", out var source))
                _source = source.Text["Cosmetics.Source.".Length..].ToUpper();
            else if (gameplayTags.TryGetGameplayTag("Athena.ItemAction.", out var action))
                _source = action.Text["Athena.ItemAction.".Length..].ToUpper();
        }

        if (_design.DrawSet && gameplayTags.TryGetGameplayTag("Cosmetics.Set.", out var set))
            Description += GetCosmeticSet(set.Text, _design.DrawSetShort);
        if (_design.DrawSeason && gameplayTags.TryGetGameplayTag("Cosmetics.Filter.Season.", out var season))
            _season = GetCosmeticSeason(season.Text, _design.DrawSeasonShort);

        var triggers = _design.GameplayTags.DrawCustomOnly ? new[] { "Cosmetics.UserFacingFlags." } : new[] { "Cosmetics.UserFacingFlags.", "Homebase.Class.", "NPC.CharacterType.Survivor.Defender." };
        GetUserFacingFlags(gameplayTags.GetAllGameplayTags(triggers));
    }

    private string GetCosmeticSet(string setName, bool bShort)
    {
        return bShort ? setName["Cosmetics.Set.".Length..] : base.GetCosmeticSet(setName);
    }

    private string GetCosmeticSeason(string seasonNumber, bool bShort)
    {
        if (!bShort) return base.GetCosmeticSeason(seasonNumber);
        var s = seasonNumber["Cosmetics.Filter.Season.".Length..];
        (string chapterIdx, string seasonIdx, bool onlySeason) = GetInternalSID(s);
        var prefix = int.TryParse(seasonIdx, out _) ? "S" : "";
        return onlySeason ? $"{prefix}{seasonIdx}" : $"C{chapterIdx} {prefix}{seasonIdx}";
    }

    private new void DrawBackground(SKCanvas c)
    {
        if (_design.Rarities.TryGetValue(_rarityName, out var rarity))
        {
            c.DrawBitmap(rarity.Background, 0, 0, Utils.ImageSampling, ImagePaint);
            c.DrawBitmap(rarity.Upper, 0, 0, Utils.ImageSampling, ImagePaint);
        }
        else
        {
            base.DrawBackground(c);
        }
    }

    private new void DrawTextBackground(SKCanvas c)
    {
        if (!_lowerDrawn && string.IsNullOrEmpty(DisplayName) && string.IsNullOrEmpty(Description)) return;

        _lowerDrawn = true;
        if (_design.Rarities.TryGetValue(_rarityName, out var rarity))
        {
            c.DrawBitmap(rarity.Lower, 0, 0, Utils.ImageSampling, ImagePaint);
        }
        else
        {
            base.DrawTextBackground(c);
        }
    }

    private new void DrawDisplayName(SKCanvas c)
    {
        if (string.IsNullOrEmpty(DisplayName)) return;
        if (_design.Fonts.TryGetValue(nameof(DisplayName), out var font))
        {
            DisplayNamePaint.Font.Size = font.FontSize;
            DisplayNamePaint.Font.ScaleX = font.FontScale;
            DisplayNamePaint.Paint.Color = font.FontColor;
            DisplayNamePaint.Font.SkewX = font.SkewValue;
            DisplayNamePaint.TextAlign = font.Alignment;
            if (font.ShadowValue > 0)
                DisplayNamePaint.Paint.ImageFilter = SKImageFilter.CreateDropShadow(2, 2, 4, 4, new SKColor(0, 0, 0, font.ShadowValue));
            if (font.Typeface.TryGetValue(UserSettings.Default.AssetLanguage, out var path) ||
                font.Typeface.TryGetValue(ELanguage.English, out path))
                DisplayNamePaint.Font.Typeface = Utils.Typefaces.OnTheFly(path);

            while (DisplayNamePaint.MeasureText(DisplayName) > Width - Margin * 2)
            {
                DisplayNamePaint.Font.Size -= 1;
            }

            using var shaper = new CustomSKShaper(DisplayNamePaint.Font.Typeface);
            var x = font.Alignment switch
            {
                SKTextAlign.Center => Width / 2f,
                _ => font.X
            };

            DisplayNamePaint.DrawShapedText(c, shaper, DisplayName, x, font.Y);
        }
        else
        {
            base.DrawDisplayName(c);
        }
    }

    private new void DrawDescription(SKCanvas c)
    {
        if (string.IsNullOrEmpty(Description)) return;
        if (_design.Fonts.TryGetValue(nameof(Description), out var font))
        {
            DescriptionPaint.Font.Size = font.FontSize;
            DescriptionPaint.Font.ScaleX = font.FontScale;
            DescriptionPaint.Paint.Color = font.FontColor;
            DescriptionPaint.Font.SkewX = font.SkewValue;
            DescriptionPaint.TextAlign = font.Alignment;
            if (font.ShadowValue > 0)
                DescriptionPaint.Paint.ImageFilter = SKImageFilter.CreateDropShadow(2, 2, 4, 4, new SKColor(0, 0, 0, font.ShadowValue));
            if (font.Typeface.TryGetValue(UserSettings.Default.AssetLanguage, out var path) ||
                font.Typeface.TryGetValue(ELanguage.English, out path))
                DescriptionPaint.Font.Typeface = Utils.Typefaces.OnTheFly(path);

            while (DescriptionPaint.MeasureText(Description) > Width - Margin * 2)
            {
                DescriptionPaint.Font.Size -= 1;
            }

            using var shaper = new CustomSKShaper(DescriptionPaint.Font.Typeface);
            var x = font.Alignment switch
            {
                SKTextAlign.Center => Width / 2f,
                _ => font.X
            };

            if (font.MaxLineCount < 2)
            {
                DescriptionPaint.DrawShapedText(c, shaper, Description, x, font.Y);
            }
            else
            {
                Utils.DrawMultilineText(c, Description, Width - Margin * 2, Margin, DescriptionPaint.TextAlign,
                    new SKRect(Margin, font.Y, Width - Margin, Height), DescriptionPaint, out _);
            }
        }
        else
        {
            base.DrawDescription(c);
        }
    }

    private void DrawToBottom(SKCanvas c, FontDesign font, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (!_lowerDrawn)
        {
            _lowerDrawn = true;
            DrawTextBackground(c);
        }

        DisplayNamePaint.Font.Size = font.FontSize;
        DisplayNamePaint.Font.ScaleX = font.FontScale;
        DisplayNamePaint.Paint.Color = font.FontColor;
        DisplayNamePaint.Font.SkewX = font.SkewValue;
        DisplayNamePaint.TextAlign = font.Alignment;
        if (font.ShadowValue > 0)
            DisplayNamePaint.Paint.ImageFilter = SKImageFilter.CreateDropShadow(2, 2, 4, 4, new SKColor(0, 0, 0, font.ShadowValue));
        if (font.Typeface.TryGetValue(UserSettings.Default.AssetLanguage, out var path) ||
            font.Typeface.TryGetValue(ELanguage.English, out path))
            DisplayNamePaint.Font.Typeface = Utils.Typefaces.OnTheFly(path);

        using var shaper = new CustomSKShaper(DisplayNamePaint.Font.Typeface);
        var x = font.Alignment switch
        {
            SKTextAlign.Center => Width / 2f,
            _ => font.X
        };

        DisplayNamePaint.DrawShapedText(c, shaper, text, x, font.Y);
    }

    private void DrawUserFacingFlags(SKCanvas c, bool customOnly)
    {
        if (UserFacingFlags == null || UserFacingFlags.Count < 1) return;
        if (customOnly)
        {
            c.DrawBitmap(_design.GameplayTags.Custom, 0, 0, Utils.ImageSampling, ImagePaint);
        }
        else
        {
            // add size to api
            // draw
        }
    }
}
