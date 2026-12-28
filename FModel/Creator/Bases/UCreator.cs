using System;
using System.Windows;
using CUE4Parse.UE4.Assets.Exports;
using FModel.Creator.Bases.FN;
using FModel.Framework;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace FModel.Creator.Bases;

public abstract class UCreator
{
    protected UObject Object { get; }
    protected EIconStyle Style { get; }
    public SKBitmap DefaultPreview { get; set; }
    public SKBitmap Preview { get; set; }
    public SKColor[] Background { get; protected set; }
    public SKColor[] Border { get; protected set; }
    public string DisplayName { get; protected set; }
    public string Description { get; protected set; }
    public int Margin { get; protected set; }
    public int Width { get; protected set; }
    public int Height { get; protected set; }

    public abstract void ParseForInfo();
    public abstract SKBitmap[] Draw();

    protected UCreator(UObject uObject, EIconStyle style)
    {
        DefaultPreview = SKBitmap.Decode(Application.GetResourceStream(new Uri("pack://application:,,,/Resources/T_Placeholder_Item_Image.png"))?.Stream);
        Background = new[] { SKColor.Parse("5BFD00"), SKColor.Parse("003700") };
        Border = new[] { SKColor.Parse("1E8500"), SKColor.Parse("5BFD00") };
        DisplayName = string.Empty;
        Description = string.Empty;
        Width = 512;
        Height = 512;
        Margin = 2;
        Object = uObject;
        Style = style;
    }

    private const int _STARTER_TEXT_POSITION = 380, _NAME_TEXT_SIZE = 45, _BOTTOM_TEXT_SIZE = 15;
    protected readonly TextStyle DisplayNamePaint = new()
    {
        Font = { Typeface = Utils.Typefaces.DisplayName, Size = _NAME_TEXT_SIZE },
        Paint = { Color = SKColors.White },
        TextAlign = SKTextAlign.Center
    };
    protected readonly TextStyle DescriptionPaint = new()
    {
        Font = { Typeface = Utils.Typefaces.Description, Size = 13 },
        Paint = { Color = SKColors.White }
    };
    protected readonly SKPaint ImagePaint = new()
    {
        IsAntialias = true
    };
    private readonly SKPaint _textBackgroundPaint = new()
    {
        IsAntialias = true, Color = new SKColor(0, 0, 50, 75)
    };
    private readonly TextStyle _shortDescriptionPaint = new()
    {
        Paint = { Color = SKColors.White }
    };

    public void DrawBackground(SKCanvas c)
    {
        // reverse doesn't affect basic rarities
        if (Background[0] == Background[1]) Background[0] = Border[0];
        Background[0].ToHsl(out _, out _, out var l1);
        Background[1].ToHsl(out _, out _, out var l2);
        var reverse = l1 > l2;

        // border
        c.DrawRect(new SKRect(0, 0, Width, Height),
            new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(
                    new SKPoint(Width / 2, Height), new SKPoint(Width, Height / 4), Border, SKShaderTileMode.Clamp)
            });

        if (this is BaseIcon { SeriesBackground: { } } baseIcon)
            c.DrawBitmap(baseIcon.SeriesBackground, new SKRect(baseIcon.Margin, baseIcon.Margin, baseIcon.Width - baseIcon.Margin,
                baseIcon.Height - baseIcon.Margin), Utils.ImageSampling, ImagePaint);
        else
        {
            switch (Style)
            {
                case EIconStyle.Flat:
                {
                    c.DrawRect(new SKRect(Margin, Margin, Width - Margin, Height - Margin),
                        new SKPaint
                        {
                            IsAntialias = true,
                            Shader = SKShader.CreateLinearGradient(new SKPoint(Width / 2, Height), new SKPoint(Width, Height / 4),
                                new[] { Background[reverse ? 0 : 1].WithAlpha(150), Border[0] }, SKShaderTileMode.Clamp)
                        });
                    if (string.IsNullOrEmpty(DisplayName) && string.IsNullOrEmpty(Description)) return;

                    using var pathTopBuilder = new SKPathBuilder { FillType = SKPathFillType.EvenOdd };
                    pathTopBuilder.MoveTo(Margin, Margin);
                    pathTopBuilder.LineTo(Margin + Width / 17 * 10, Margin);
                    pathTopBuilder.LineTo(Margin, Margin + Height / 17);
                    pathTopBuilder.Close();
                    using var pathTop = pathTopBuilder.Detach();
                    c.DrawPath(pathTop, new SKPaint
                    {
                        IsAntialias = true,
                        Color = Background[1].WithAlpha(75)
                    });
                    break;
                }
                default:
                {
                    c.DrawRect(new SKRect(Margin, Margin, Width - Margin, Height - Margin),
                        new SKPaint
                        {
                            IsAntialias = true,
                            Shader = SKShader.CreateRadialGradient(new SKPoint(Width / 2, Height / 2), Width / 5 * 4,
                                new[] { Background[reverse ? 0 : 1], Background[reverse ? 1 : 0] },
                                SKShaderTileMode.Clamp)
                        });
                    break;
                }
            }
        }
    }

    protected void DrawPreview(SKCanvas c)
        => c.DrawBitmap(Preview ?? DefaultPreview, new SKRect(Margin, Margin, Width - Margin, Height - Margin), Utils.ImageSampling, ImagePaint);

    protected void DrawTextBackground(SKCanvas c)
    {
        if (string.IsNullOrEmpty(DisplayName) && string.IsNullOrEmpty(Description)) return;
        switch (Style)
        {
            case EIconStyle.Flat:
            {
                using var pathBottomBuilder = new SKPathBuilder { FillType = SKPathFillType.EvenOdd };
                pathBottomBuilder.MoveTo(Margin, Height - Margin);
                pathBottomBuilder.LineTo(Margin, Height - Margin - Height / 17 * 2.5f);
                pathBottomBuilder.LineTo(Width - Margin, Height - Margin - Height / 17 * 4.5f);
                pathBottomBuilder.LineTo(Width - Margin, Height - Margin);
                pathBottomBuilder.Close();
                using var pathBottom = pathBottomBuilder.Detach();
                c.DrawPath(pathBottom, _textBackgroundPaint);
                break;
            }
            default:
                c.DrawRect(new SKRect(Margin, _STARTER_TEXT_POSITION, Width - Margin, Height - Margin), _textBackgroundPaint);
                break;
        }
    }

    protected void DrawDisplayName(SKCanvas c)
    {
        if (string.IsNullOrWhiteSpace(DisplayName)) return;

        while (DisplayNamePaint.MeasureText(DisplayName) > Width - Margin * 2)
        {
            DisplayNamePaint.Font.Size -= 1;
        }

        using var shaper = new CustomSKShaper(DisplayNamePaint.Font.Typeface);
        var shapedText = shaper.Shape(DisplayName, DisplayNamePaint.Font);
        var x = Width / 2f;
        var y = _STARTER_TEXT_POSITION + _NAME_TEXT_SIZE;

        switch (Style)
        {
            case EIconStyle.Flat:
            {
                DisplayNamePaint.TextAlign = SKTextAlign.Right;
                x = Width - Margin * 2;
                break;
            }
        }

#if DEBUG
        var halfWidth = shapedText.Width / 2f;
        c.DrawLine(x - halfWidth, 0, x - halfWidth, Width, new SKPaint { Color = SKColors.Blue, IsStroke = true });
        c.DrawLine(x + halfWidth, 0, x + halfWidth, Width, new SKPaint { Color = SKColors.Blue, IsStroke = true });
        c.DrawRect(new SKRect(Margin, _STARTER_TEXT_POSITION, Width - Margin, y), new SKPaint { Color = SKColors.Blue, IsStroke = true });
#endif

        DisplayNamePaint.DrawShapedText(c, shaper, DisplayName, x, y);
    }

    protected void DrawDescription(SKCanvas c)
    {
        if (string.IsNullOrWhiteSpace(Description)) return;

        var maxLine = string.IsNullOrEmpty(DisplayName) ? 8 : 4;
        var side = SKTextAlign.Center;
        switch (Style)
        {
            case EIconStyle.Flat:
                side = SKTextAlign.Right;
                break;
        }

        Utils.DrawCenteredMultilineText(c, Description, maxLine, Width, Margin, side,
            new SKRect(Margin, string.IsNullOrEmpty(DisplayName) ? _STARTER_TEXT_POSITION : _STARTER_TEXT_POSITION + _NAME_TEXT_SIZE, Width - Margin, Height - _BOTTOM_TEXT_SIZE), DescriptionPaint);
    }

    protected void DrawToBottom(SKCanvas c, SKTextAlign side, string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        _shortDescriptionPaint.TextAlign = side;
        _shortDescriptionPaint.Font.Size = Utils.Typefaces.Bottom == null ? 15 : 13;
        switch (side)
        {
            case SKTextAlign.Left:
            {
                _shortDescriptionPaint.Font.Typeface = Utils.Typefaces.Bottom ?? Utils.Typefaces.DisplayName;
                using var shaper = new CustomSKShaper(_shortDescriptionPaint.Font.Typeface);
                _shortDescriptionPaint.DrawShapedText(c, shaper, text, Margin * 2.5f, Width - Margin * 2.5f);
                break;
            }
            case SKTextAlign.Right:
                _shortDescriptionPaint.Font.Typeface = Utils.Typefaces.Bottom ?? Utils.Typefaces.Default;
                _shortDescriptionPaint.DrawText(c, text, Width - Margin * 2.5f, Width - Margin * 2.5f);
                break;
        }
    }
}
