using System;
using System.Collections.Generic;
using System.Threading;
using CSCore.DSP;
using CSCore.Utils;

namespace FModel.Views.Resources.Controls.Aup;

public class SpectrumProvider : FftProvider
{
    private readonly int _sampleRate;
    private readonly List<object> _contexts = [];
    private readonly Lock _fftLock = new();

    public SpectrumProvider(int channels, int sampleRate, FftSize fftSize) : base(channels, fftSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);

        _sampleRate = sampleRate;
    }

    public int GetFftBandIndex(float frequency)
    {
        var f = _sampleRate / 2.0;
        return (int) (frequency / f * ((int) FftSize / 2));
    }

    public bool GetFftData(float[] fftResultBuffer, object context)
    {
        lock (_fftLock)
        {
            if (_contexts.Contains(context))
                return false;

            _contexts.Add(context);
            GetFftData(fftResultBuffer);
            return true;
        }
    }

    // CSCore reads the buffer offset multiple times while copying the samples
    public override bool GetFftData(Complex[] fftResultBuffer)
    {
        lock (_fftLock)
        {
            return base.GetFftData(fftResultBuffer);
        }
    }

    public override void Add(float[] samples, int count)
    {
        lock (_fftLock)
        {
            base.Add(samples, count);
            if (count > 0)
                _contexts.Clear();
        }
    }

    public override void Add(float left, float right)
    {
        lock (_fftLock)
        {
            base.Add(left, right);
            _contexts.Clear();
        }
    }
}
