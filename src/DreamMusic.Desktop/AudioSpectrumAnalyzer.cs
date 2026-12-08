namespace DreamMusic.Desktop;

internal sealed class AudioSpectrumAnalyzer
{
    private readonly double[] _real;
    private readonly double[] _imaginary;
    private readonly double[] _window;

    public AudioSpectrumAnalyzer(int fftSize)
    {
        if (fftSize < 2 || (fftSize & (fftSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(fftSize));

        _real = new double[fftSize];
        _imaginary = new double[fftSize];
        _window = new double[fftSize];
        for (int i = 0; i < fftSize; i++)
            _window[i] = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (fftSize - 1)));
    }

    public void CalculateBands(ReadOnlySpan<float> samples, Span<float> bands)
    {
        if (samples.Length != _real.Length)
            throw new ArgumentException("FFT 窗口长度不匹配。", nameof(samples));

        Array.Clear(_real);
        Array.Clear(_imaginary);
        for (int i = 0; i < samples.Length; i++)
            _real[i] = samples[i] * _window[i];

        Transform();

        int halfSize = samples.Length / 2;
        for (int band = 0; band < bands.Length; band++)
        {
            int firstBin = Math.Max(1, (int)Math.Pow(halfSize, band / (double)bands.Length));
            int lastBin = Math.Max(firstBin + 1,
                (int)Math.Pow(halfSize, (band + 1) / (double)bands.Length));
            lastBin = Math.Min(halfSize, lastBin);

            double peak = 0;
            for (int bin = firstBin; bin < lastBin; bin++)
            {
                double magnitude = Math.Sqrt(
                    (_real[bin] * _real[bin]) + (_imaginary[bin] * _imaginary[bin]));
                if (magnitude > peak) peak = magnitude;
            }

            bands[band] = (float)Math.Clamp(peak * 4 / samples.Length, 0, 1);
        }
    }

    private void Transform()
    {
        int size = _real.Length;
        int reversed = 0;

        for (int i = 1; i < size; i++)
        {
            int bit = size >> 1;
            while ((reversed & bit) != 0)
            {
                reversed ^= bit;
                bit >>= 1;
            }
            reversed ^= bit;

            if (i < reversed)
            {
                (_real[i], _real[reversed]) = (_real[reversed], _real[i]);
                (_imaginary[i], _imaginary[reversed]) = (_imaginary[reversed], _imaginary[i]);
            }
        }

        for (int length = 2; length <= size; length <<= 1)
        {
            double angle = -2 * Math.PI / length;
            double stepReal = Math.Cos(angle);
            double stepImaginary = Math.Sin(angle);
            int halfLength = length / 2;

            for (int start = 0; start < size; start += length)
            {
                double factorReal = 1;
                double factorImaginary = 0;

                for (int offset = 0; offset < halfLength; offset++)
                {
                    int even = start + offset;
                    int odd = even + halfLength;
                    double oddReal = _real[odd] * factorReal - _imaginary[odd] * factorImaginary;
                    double oddImaginary = _real[odd] * factorImaginary + _imaginary[odd] * factorReal;

                    _real[odd] = _real[even] - oddReal;
                    _imaginary[odd] = _imaginary[even] - oddImaginary;
                    _real[even] += oddReal;
                    _imaginary[even] += oddImaginary;

                    double nextReal = factorReal * stepReal - factorImaginary * stepImaginary;
                    factorImaginary = factorReal * stepImaginary + factorImaginary * stepReal;
                    factorReal = nextReal;
                }
            }
        }
    }
}
