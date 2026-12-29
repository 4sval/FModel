using System;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace FModel.Views.Resources.Controls.Aup;

public sealed class Timeline : FrameworkElement
{
    private const double Padding = 8;
    private const double TrackRadius = 2;
    private const double PreviewTrackRadius = 3;
    private const double ThumbRadius = 4;
    private const double PreviewThumbRadius = 6;
    private const double MinLabelGap = 10;
    private const double TimeLabelOffset = 9;
    private const double PreviewLabelTop = 2;

    private static readonly Brush _track = new SolidColorBrush(Color.FromRgb(67, 72, 90));

    public static readonly DependencyProperty SourceProperty =
        DependencyProperty.Register(nameof(Source), typeof(ISource), typeof(Timeline));

    public static readonly DependencyProperty PositionProperty =
        DependencyProperty.Register(nameof(Position), typeof(TimeSpan), typeof(Timeline),
            new FrameworkPropertyMetadata(TimeSpan.Zero, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DurationProperty =
        DependencyProperty.Register(nameof(Duration), typeof(TimeSpan), typeof(Timeline),
            new FrameworkPropertyMetadata(TimeSpan.Zero, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ProgressBrushProperty =
        DependencyProperty.Register(nameof(ProgressBrush), typeof(Brush), typeof(Timeline),
            new FrameworkPropertyMetadata(Brushes.Turquoise, FrameworkPropertyMetadataOptions.AffectsRender));

    public ISource Source
    {
        get => (ISource) GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public TimeSpan Position
    {
        get => (TimeSpan) GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    public TimeSpan Duration
    {
        get => (TimeSpan) GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public Brush ProgressBrush
    {
        get => (Brush) GetValue(ProgressBrushProperty);
        set => SetValue(ProgressBrushProperty, value);
    }

    private double TrackWidth => ActualWidth - Padding * 2;
    private double PointerFraction => Math.Clamp((Mouse.GetPosition(this).X - Padding) / Math.Max(1, TrackWidth), 0, 1);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Duration <= TimeSpan.Zero || TrackWidth <= 0)
            return;

        CaptureMouse();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured)
            return;

        try
        {
            Source?.SkipTo(PointerFraction);
        }
        finally
        {
            ReleaseMouseCapture();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e) => InvalidateVisual();
    protected override void OnMouseLeave(MouseEventArgs e) => InvalidateVisual();
    protected override void OnLostMouseCapture(MouseEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        if (TrackWidth <= 0)
            return;

        var active = Duration > TimeSpan.Zero;
        var preview = active && (IsMouseOver || IsMouseCaptured);
        var pointer = preview ? PointerFraction : 0;
        var progress = active ? Math.Clamp(Position / Duration, 0, 1) : 0;
        if (IsMouseCaptured)
            progress = pointer;

        var thumbX = Padding + (preview ? pointer : progress) * TrackWidth;
        var y = ActualHeight / 2;
        var x = Padding + progress * TrackWidth;
        var radius = preview ? PreviewTrackRadius : TrackRadius;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.DrawRoundedRectangle(_track, null, new Rect(Padding, y - radius, TrackWidth, radius * 2), radius, radius);
        dc.DrawRoundedRectangle(ProgressBrush, null, new Rect(Padding, y - radius, x - Padding, radius * 2), radius, radius);
        if (active)
        {
            var thumbRadius = preview ? PreviewThumbRadius : ThumbRadius;
            dc.DrawEllipse(Brushes.White, null, new Point(thumbX, y), thumbRadius, thumbRadius);
        }

        var typeface = new Typeface(TextElement.GetFontFamily(this), TextElement.GetFontStyle(this), TextElement.GetFontWeight(this), TextElement.GetFontStretch(this));
        var elapsed = FormatTime(IsMouseCaptured ? Duration * pointer : Position, typeface);
        var total = FormatTime(Duration, typeface);
        if (elapsed.Width + total.Width + MinLabelGap <= TrackWidth)
        {
            var labelY = y + TimeLabelOffset;
            dc.DrawText(elapsed, new Point(Padding, labelY));
            dc.DrawText(total, new Point(ActualWidth - Padding - total.Width, labelY));
        }

        if (!preview)
            return;

        var label = FormatTime(Duration * pointer, typeface);
        var labelX = Math.Clamp(thumbX - label.Width / 2, 0, Math.Max(0, ActualWidth - label.Width));
        dc.DrawText(label, new Point(labelX, PreviewLabelTop));
    }

    private FormattedText FormatTime(TimeSpan time, Typeface typeface)
    {
        var format = Duration.TotalHours >= 1 ? @"hh\:mm\:ss\.ff" : @"mm\:ss\.ff";
        return new FormattedText(time.ToString(format), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, TextElement.GetFontSize(this), Brushes.LightSteelBlue, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}
