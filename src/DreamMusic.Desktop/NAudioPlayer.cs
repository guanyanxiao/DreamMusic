using DreamMusic.Core;
using NAudio.Wave;

namespace DreamMusic.Desktop;

/// <summary>
/// Windows 播放器：NAudio。mp3/wav 走内置解码，m4a/aac/flac 走 Windows 自带的 Media Foundation。
/// （ogg 需要额外解码器，Windows 默认不支持。）
/// </summary>
public sealed class NAudioPlayer : IAudioPlayer, IAudioSpectrumSource, IAudioEnergyAnalyzer,
    IAudioEqualizer, IAudioDiagnosticsAnalyzer
{
    private const int LatencyMs = 120;
    private const int SpectrumFftSize = 1024;

    private AudioFileReader? _reader;
    private WaveOutEvent? _out;
    private GraphicEqualizerSampleProvider? _equalizer;
    private SpectrumTapSampleProvider? _spectrumTap;
    private AudioSpectrumAnalyzer? _spectrumAnalyzer;
    private float[]? _spectrumWindow;
    private bool _equalizerEnabled;
    private double[] _equalizerGainsDb = new double[10];
    private bool _disposing;

    public event EventHandler? Ended;

    public void Load(string localFilePath)
    {
        Release();
        _disposing = false;

        _reader = new AudioFileReader(localFilePath);
        _equalizer = new GraphicEqualizerSampleProvider(_reader);
        _equalizer.Configure(_equalizerEnabled, _equalizerGainsDb);
        _spectrumTap = new SpectrumTapSampleProvider(_equalizer);
        _out = new WaveOutEvent { DesiredLatency = LatencyMs };
        _out.Init(_spectrumTap);
        _out.PlaybackStopped += OnPlaybackStopped;
    }

    public void SetSpectrumEnabled(bool enabled)
    {
        if (_spectrumTap == null) return;

        if (enabled)
        {
            _spectrumWindow ??= new float[SpectrumFftSize];
            _spectrumAnalyzer ??= new AudioSpectrumAnalyzer(SpectrumFftSize);
            _spectrumTap.SetEnabled(true);
            return;
        }

        _spectrumTap.SetEnabled(false);
        _spectrumWindow = null;
        _spectrumAnalyzer = null;
    }

    public bool TryGetSpectrum(Span<float> bands)
    {
        if (bands.Length < IAudioSpectrumSource.BandCount ||
            bands.Length > IAudioSpectrumSource.MaxBandCount ||
            _spectrumWindow == null ||
            _spectrumAnalyzer == null ||
            _spectrumTap?.CopyLatest(_spectrumWindow) != true)
            return false;

        _spectrumAnalyzer.CalculateBands(
            _spectrumWindow,
            bands);
        return true;
    }

    public Task<AudioEnergyProfile> AnalyzeEnergyAsync(
        string localFilePath,
        CancellationToken ct = default)
    {
        return Task.Run(() => NAudioEnergyAnalyzer.Analyze(localFilePath, ct), ct);
    }

    public bool TrySetEqualizer(bool enabled, IReadOnlyList<double> bandGainsDb)
    {
        if (bandGainsDb.Count != AudioEqualizerPresets.FrequenciesHz.Count)
            return false;

        _equalizerEnabled = enabled;
        _equalizerGainsDb = AudioEqualizerPresets.NormalizeGains(bandGainsDb);
        _equalizer?.Configure(_equalizerEnabled, _equalizerGainsDb);
        return true;
    }

    public Task<AudioDiagnosticReport> AnalyzeAsync(
        string localFilePath,
        CancellationToken ct = default)
    {
        return Task.Run(() => NAudioAudioDiagnosticsAnalyzer.Analyze(localFilePath, ct), ct);
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        // Pause() 不会触发这个事件；只有播到结尾或出错才会
        if (_disposing || _reader == null) return;
        if (_reader.CurrentTime >= _reader.TotalTime - TimeSpan.FromMilliseconds(300))
            Ended?.Invoke(this, EventArgs.Empty);
    }

    public void Play()
    {
        if (_reader == null || _out == null) return;
        if (_reader.Position >= _reader.Length) _reader.Position = 0;
        _out.Play();
    }

    public void Pause() => _out?.Pause();

    public void Seek(TimeSpan position)
    {
        if (_reader == null) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        if (position > _reader.TotalTime) position = _reader.TotalTime;
        _reader.CurrentTime = position;
    }

    // 音频缓冲会提前读取一小段，减去延迟让歌词与听到的声音对齐
    public TimeSpan Position
    {
        get
        {
            if (_reader == null) return TimeSpan.Zero;
            var t = _reader.CurrentTime - TimeSpan.FromMilliseconds(LatencyMs);
            return t < TimeSpan.Zero ? TimeSpan.Zero : t;
        }
    }

    public TimeSpan Duration => _reader?.TotalTime ?? TimeSpan.Zero;

    public bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;

    private void Release()
    {
        _disposing = true;
        _spectrumTap?.SetEnabled(false);
        _spectrumTap = null;
        _equalizer = null;
        _spectrumWindow = null;
        _spectrumAnalyzer = null;
        if (_out != null)
        {
            _out.PlaybackStopped -= OnPlaybackStopped;
            _out.Dispose();
            _out = null;
        }
        _reader?.Dispose();
        _reader = null;
    }

    public void Dispose() => Release();
}
