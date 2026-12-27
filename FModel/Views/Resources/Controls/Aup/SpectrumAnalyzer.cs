using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using CSCore.SoundOut;

namespace FModel.Views.Resources.Controls.Aup;

public sealed class SpectrumAnalyzer : FrameworkElement
{
    private const double TargetBarPitch = 7;
    private const int MinBarCount = 12;
    private const int MaxBarCount = 144;
    private const double BarWidthRatio = 0.68;
    private const double TrailOpacity = 0.16;
    private const double MinTrailExtension = 0.5;

    private const int MinFrequencyHz = 20;
    private const int MaxFrequencyHz = 20_000;
    private const double FrequencyScale = 64;
    private const double DynamicRangeDb = 78;

    private const int MaxFrameIntervalMs = 50;
    private const double AttackMs = 22;
    private const double ReleaseMs = 145;
    private const double TrailDecayMs = 380;

    public static readonly DependencyProperty SourceProperty =
        DependencyProperty.Register(nameof(Source), typeof(ISource), typeof(SpectrumAnalyzer),
            new PropertyMetadata(null, OnSourceChanged));

    public ISource Source
    {
        get => (ISource) GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public static readonly DependencyProperty FrequencyBarBrushProperty =
        DependencyProperty.Register(nameof(FrequencyBarBrush), typeof(Brush), typeof(SpectrumAnalyzer),
            new FrameworkPropertyMetadata(Brushes.Turquoise, FrameworkPropertyMetadataOptions.AffectsRender, (sender, _) => ((SpectrumAnalyzer) sender)._fill = null));

    public Brush FrequencyBarBrush
    {
        get => (Brush) GetValue(FrequencyBarBrushProperty);
        set => SetValue(FrequencyBarBrushProperty, value);
    }

    private Brush _fill;
    private Brush _trail;
    private int[] _edges = [];
    private double[] _levels = [];
    private double[] _trails = [];
    private bool _framePending;
    private long _lastFrame;

    private ISource _subscribedSource;

    public SpectrumAnalyzer()
    {
        Loaded += (_, _) => Subscribe(Source);
        Unloaded += (_, _) => Subscribe(null);
    }

    private static void OnSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var analyzer = (SpectrumAnalyzer) sender;
        if (analyzer.IsLoaded)
            analyzer.Subscribe((ISource) e.NewValue);
    }

    private void Subscribe(ISource source)
    {
        if (_subscribedSource == source) return;
        if (_subscribedSource != null)
        {
            _subscribedSource.SourceEvent -= OnSourceEvent;
            _subscribedSource.SourcePropertyChangedEvent -= OnPropertyChanged;
        }

        _subscribedSource = source;
        if (source != null)
        {
            source.SourceEvent += OnSourceEvent;
            source.SourcePropertyChangedEvent += OnPropertyChanged;
        }

        Reset();
    }

    private void OnSourceEvent(object sender, SourceEventArgs e) => Reset();

    private void Reset()
    {
        Array.Clear(_levels);
        Array.Clear(_trails);
        _lastFrame = 0;
        UpdateBands();
        InvalidateVisual();
    }

    private void OnPropertyChanged(object sender, SourcePropertyChangedEventArgs e)
    {
        switch (e.Property)
        {
            case ESourceProperty.PlaybackState when (PlaybackState) e.Value == PlaybackState.Stopped:
                Dispatcher.InvokeAsync(Reset);
                break;
            case ESourceProperty.FftData when !Interlocked.Exchange(ref _framePending, true):
                Dispatcher.InvokeAsync(() =>
                {
                    if (!IsVisible || Source?.Spectrum == null)
                    {
                        _framePending = false;
                        return;
                    }

                    InvalidateVisual();
                });
                break;
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateBands();
        _fill = null;
    }

    private void UpdateBands()
    {
        var count = Math.Clamp((int) (RenderSize.Width / TargetBarPitch), MinBarCount, MaxBarCount);
        if (count != _levels.Length)
        {
            _edges = new int[count + 1];
            _levels = new double[count];
            _trails = new double[count];
        }

        if (Source?.Spectrum is not { } spectrum)
            return;

        var end = Math.Min((int) spectrum.FftSize / 2, spectrum.GetFftBandIndex(MaxFrequencyHz) + 1);
        var start = Math.Max(1, spectrum.GetFftBandIndex(MinFrequencyHz));
        // Reserve one bin per bar, then widen the bands toward higher frequencies
        var extra = Math.Max(0, end - start - count);
        for (var i = 0; i <= count; i++)
        {
            var weight = Math.Pow(FrequencyScale, (double) i / count) - 1;
            _edges[i] = start + i + (int) Math.Round(extra * weight / (FrequencyScale - 1));
        }
    }

    private void UpdateLevels(float[] fft)
    {
        var now = Environment.TickCount64;
        var elapsedMs = Math.Clamp(now - _lastFrame, 1, MaxFrameIntervalMs);

        _lastFrame = now;

        var attack = 1 - Math.Exp(-elapsedMs / AttackMs);
        var release = 1 - Math.Exp(-elapsedMs / ReleaseMs);
        var decay = Math.Exp(-elapsedMs / TrailDecayMs);

        for (var i = 0; i < _levels.Length; i++)
        {
            var peak = 0f;
            for (var bin = _edges[i]; bin < _edges[i + 1] && bin < fft.Length; bin++)
            {
                if (fft[bin] > peak)
                    peak = fft[bin];
            }

            var peakDb = 20 * Math.Log10(peak);
            var target = Math.Clamp(1 + peakDb / DynamicRangeDb, 0, 1);
            _levels[i] += (target - _levels[i]) * (target > _levels[i] ? attack : release);
            _trails[i] = Math.Max(_levels[i], _trails[i] * decay);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var pending = Interlocked.Exchange(ref _framePending, false);
        if (_levels.Length == 0 || RenderSize.Height < 1)
            return;
        if (pending && Source?.Spectrum != null && Source.FftData is { } fft)
            UpdateLevels(fft);

        if (_fill == null)
        {
            _fill = FrequencyBarBrush.CloneCurrentValue();
            if (_fill is LinearGradientBrush gradient)
            {
                gradient.MappingMode = BrushMappingMode.Absolute;
                gradient.EndPoint = new Point(RenderSize.Width, 0);
            }
            _fill.Freeze();
            _trail = _fill.Clone();
            _trail.Opacity *= TrailOpacity;
            _trail.Freeze();
        }

        var pitch = RenderSize.Width / _levels.Length;
        var center = RenderSize.Height / 2;
        var radius = Math.Min(pitch * (BarWidthRatio / 2), center);
        for (var i = 0; i < _levels.Length; i++)
        {
            var left = (i + 0.5) * pitch - radius;
            var height = radius + _levels[i] * (center - radius);
            var trail = radius + _trails[i] * (center - radius);
            if (trail - height >= MinTrailExtension)
            {
                dc.DrawRoundedRectangle(_trail, null, new Rect(left, center - trail, radius * 2, trail * 2), radius, radius);
            }
            dc.DrawRoundedRectangle(_fill, null, new Rect(left, center - height, radius * 2, height * 2), radius, radius);
        }
    }
}
