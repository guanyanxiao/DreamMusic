using DreamMusic.Modules;

namespace DreamMusic.Core;

/// <summary>
/// 管理默认隐藏的“开发者 / 实验性功能”：未启用时不调用网络、外部源或 AI 识别
/// </summary>
public sealed class ExperimentalRegistry
{
    public bool EnableOnlineLyrics { get; set; } = false;
    public bool EnableExternalAudioSource { get; set; } = false;
    public bool EnableExtraBouncePhysics { get; set; } = false;
    public bool EnableSmartLyricAi { get; set; } = false;
    public bool EnableAudioSpectrum { get; set; } = false;

    public List<ILyricSource> LyricSources { get; } = new();
    public List<IAudioSourceProvider> AudioSources { get; } = new();

    public void ApplySettings(AppSettings s)
    {
        EnableOnlineLyrics = s.EnableOnlineLyrics;
        EnableExternalAudioSource = s.EnableExternalAudioSource;
        EnableExtraBouncePhysics = s.EnableExtraBouncePhysics;
        EnableSmartLyricAi = s.EnableSmartLyricAi;
        EnableAudioSpectrum = s.EnableAudioSpectrum;
    }

    /// <summary>
    /// 歌词优先级：内嵌歌词 → 同名 .lrc → 联网(实验) → 同名 .txt + AI(实验) → 占位提示
    /// </summary>
    public async Task<IReadOnlyList<LyricLine>> ResolveLyricsAsync(
        TrackInfo track,
        bool isLyricFeatureActive,
        CancellationToken ct = default)
    {
        if (!isLyricFeatureActive)
            return Array.Empty<LyricLine>();

        if (!string.IsNullOrWhiteSpace(track.EmbeddedLyrics))
        {
            var embedded = await ResolveFromTextAsync(track.EmbeddedLyrics, track, ct);
            if (embedded.Count > 0)
                return embedded;
        }

        var localLines = await LrcParser.TryLoadSiblingLrcAsync(track.SourcePathOrUri, track.Duration);
        if (localLines.Count > 0)
            return localLines;

        if (EnableOnlineLyrics)
        {
            foreach (var src in LyricSources.Where(s => s.IsExperimental && s is not SmartLyricAiModule))
            {
                var onlineLines = await src.LoadLyricsAsync(track, ct);
                if (onlineLines.Count > 0)
                    return onlineLines;
            }
        }

        if (EnableSmartLyricAi)
        {
            foreach (var aiMod in LyricSources.OfType<SmartLyricAiModule>())
            {
                aiMod.OnActivate();
                try
                {
                    var aiLines = await aiMod.LoadLyricsAsync(track, ct);
                    if (aiLines.Count > 0)
                        return aiLines;
                }
                finally
                {
                    aiMod.OnDeactivate(); // 用完立刻休眠（原版唤醒后没有休眠）
                }
            }
        }

        return Placeholder(track);
    }

    /// <summary>
    /// 把一段歌词文本（内嵌歌词 / 用户手动选的 .lrc、.txt）解析成歌词行。
    /// 有时间标签直接解析；纯文本需要开启“小型 AI 歌词识别”。解析不出返回空列表。
    /// </summary>
    public IReadOnlyList<LyricLine> ResolveFromText(string text, TrackInfo track)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<LyricLine>();

        if (LrcParser.LooksLikeLrc(text))
        {
            var lines = LrcParser.ParseLrcContent(text, track.Duration);
            if (lines.Count > 0)
                return lines;
        }

        if (EnableSmartLyricAi)
        {
            foreach (var aiMod in LyricSources.OfType<SmartLyricAiModule>())
            {
                aiMod.OnActivate();
                try
                {
                    var aiLines = aiMod.RecognizeFromRawText(text, track.Duration);
                    if (aiLines.Count > 0)
                        return aiLines;
                }
                finally
                {
                    aiMod.OnDeactivate();
                }
            }
        }

        return Array.Empty<LyricLine>();
    }

    public async Task<IReadOnlyList<LyricLine>> ResolveFromTextAsync(
        string text,
        TrackInfo track,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<LyricLine>();

        if (LrcParser.LooksLikeLrc(text))
        {
            var lines = LrcParser.ParseLrcContent(text, track.Duration);
            if (lines.Count > 0)
                return lines;
        }

        if (EnableSmartLyricAi)
        {
            foreach (var aiMod in LyricSources.OfType<SmartLyricAiModule>())
            {
                aiMod.OnActivate();
                try
                {
                    var aiLines = await aiMod.RecognizeFromRawTextAsync(text, track, ct);
                    if (aiLines.Count > 0)
                        return aiLines;
                }
                finally
                {
                    aiMod.OnDeactivate();
                }
            }
        }

        return Array.Empty<LyricLine>();
    }

    private static IReadOnlyList<LyricLine> Placeholder(TrackInfo track) => new[]
    {
        new LyricLine(TimeSpan.Zero, track.Duration > TimeSpan.Zero ? track.Duration : TimeSpan.FromMinutes(5),
            $"{track.Title} - {track.Artist}（暂无歌词）")
    };
}
