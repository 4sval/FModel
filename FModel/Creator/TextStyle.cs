using System;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace FModel.Creator;

public sealed class TextStyle : IDisposable
{
    public SKFont Font { get; } = new() { Edging = SKFontEdging.Antialias };
    public SKPaint Paint { get; } = new() { IsAntialias = true };
    public SKTextAlign TextAlign { get; set; }

    public float MeasureText(string text) => Font.MeasureText(text, Paint);
    public void DrawText(SKCanvas canvas, string text, float x, float y) => canvas.DrawText(text, x, y, TextAlign, Font, Paint);
    public void DrawText(SKCanvas canvas, string text, SKPoint point) => DrawText(canvas, text, point.X, point.Y);
    public void DrawShapedText(SKCanvas canvas, SKShaper shaper, string text, float x, float y) => canvas.DrawShapedText(shaper, text, x, y, TextAlign, Font, Paint);

    public void Dispose()
    {
        Paint.Dispose();
        Font.Dispose();
    }
}
