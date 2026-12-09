using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DreamMusic.Core;

namespace DreamMusic.Views;

/// <summary>
/// 主播放器界面内嵌频谱。支持四种预设样式（圆角渐变柱状 / 波浪线 / 圆环放射 / 节拍粒子），
/// 独立飘浮光点，以及贴靠位置、倒挂（反向生长）、整体镜像翻转。
/// 渲染由 MainView 共享的 RefreshTimer 驱动，本控件不自建定时器。
/// </summary>
internal sealed class InlineSpectrumView : Control
{
    private float[] _levels = Array.Empty<float>();
    private float[] _peak = Array.Empty<float>();

    private SpectrumPlacement _placement = SpectrumPlacement.Bottom;
    private SpectrumDirection _direction = SpectrumDirection.Forward;
    private SpectrumStyle _style = SpectrumStyle.Bars;
    private RadialRingMode _radialMode = RadialRingMode.FullCircle;
    private double _barWidth = 3;
    private double _barLength = 100;
    private double _spacing = 3;
    private int _offsetX;
    private int _offsetY;
    private bool _inverted;
    private bool _mirrored;
    private bool _floatingParticles = true;

    private Color _color = Color.Parse("#B3FF72C7");
    private IBrush? _solidBrush;
    private IBrush? _vGradBrush;   // 沿 Y 方向（横向贴靠）底部实色→顶部透明
    private IBrush? _hGradBrush;   // 沿 X 方向（纵向贴靠）根部实色→端部透明
    private IPen? _barPen;
    private IPen? _wavePen;

    // 累计秒，用于波浪流动、粒子闪烁等与节拍无关的连续动画
    private double _clock;

    // 独立飘浮光点（不绑定频谱样式）
    private sealed class AmbientParticle
    {
        public double X;
        public double Y;
        public double Radius;
        public double Speed;
        public double Alpha;
        public double Phase;
        public double Drift;
    }

    private AmbientParticle[] _ambient = Array.Empty<AmbientParticle>();
    private static readonly Random Rng = new();

    public void Configure(
        SpectrumPlacement placement,
        SpectrumDirection direction,
        SpectrumStyle style,
        RadialRingMode radialMode,
        double barWidth,
        double barLength,
        double spacing,
        int offsetX,
        int offsetY,
        Color color,
        int barCount,
        bool inverted,
        bool mirrored,
        bool floatingParticles)
    {
        _placement = placement;
        _direction = direction;
        _style = style;
        _radialMode = radialMode;
        _barWidth = Math.Clamp(barWidth, 1, 12);
        _barLength = Math.Clamp(barLength, 20, 300);
        _spacing = Math.Clamp(spacing, 0, 12);
        _offsetX = offsetX;
        _offsetY = offsetY;
        _inverted = inverted;
        _mirrored = mirrored;
        _floatingParticles = floatingParticles;
        _color = color;

        int n = Math.Clamp(barCount, 32, IAudioSpectrumSource.MaxBandCount);
        if (_levels.Length != n)
        {
            _levels = new float[n];
            _peak = new float[n];
        }

        BuildBrushes();
        EnsureAmbient();
        InvalidateVisual();
    }

    private void BuildBrushes()
    {
        byte a = _color.A;
        Color top = Color.FromArgb((byte)(a * 0.25), _color.R, _color.G, _color.B);
        Color root = Color.FromArgb(a, _color.R, _color.G, _color.B);

        _solidBrush = new SolidColorBrush(_color);

        _vGradBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(root, 0), new GradientStop(top, 1) }
        };
        _hGradBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(root, 0), new GradientStop(top, 1) }
        };

        _barPen = new Pen(_solidBrush, _barWidth) { LineCap = PenLineCap.Round };
        _wavePen = new Pen(_solidBrush, Math.Max(1.5, _barWidth * 0.8)) { LineCap = PenLineCap.Round };
    }

    private void EnsureAmbient()
    {
        if (_ambient.Length != 70)
        {
            _ambient = new AmbientParticle[70];
            for (int i = 0; i < _ambient.Length; i++)
                _ambient[i] = NewAmbient(first: true);
        }
    }

    private static AmbientParticle NewAmbient(bool first) => new()
    {
        X = Rng.NextDouble(),
        Y = first ? Rng.NextDouble() : 1.05,
        Radius = 1 + Rng.NextDouble() * 2.6,
        Speed = 0.012 + Rng.NextDouble() * 0.03,
        Alpha = 0.25 + Rng.NextDouble() * 0.55,
        Phase = Rng.NextDouble() * 6.28,
        Drift = (Rng.NextDouble() - 0.5) * 0.01
    };

    public void SetSpectrum(ReadOnlySpan<float> bands, double elapsedSeconds)
    {
        double dt = Math.Clamp(elapsedSeconds, 0, 0.05);
        _clock += dt;

        if (_levels.Length > 0)
        {
            // 快上慢下：上升快速逼近，下降缓慢回落；峰值独立 hold 后缓降
            double rise = 1 - Math.Exp(-Math.Max(0.001, dt) * 20);
            float fall = (float)(dt * 1.7);
            for (int i = 0; i < _levels.Length; i++)
            {
                float target = i < bands.Length ? Math.Clamp(bands[i], 0, 1) : 0;
                _levels[i] = target > _levels[i]
                    ? (float)(_levels[i] + (target - _levels[i]) * rise)
                    : Math.Max(target, _levels[i] - fall);

                if (_levels[i] > _peak[i])
                    _peak[i] = _levels[i];
                else
                    _peak[i] = Math.Max(0, _peak[i] - (float)(dt * 0.9));
            }
        }

        if (_floatingParticles)
        {
            for (int i = 0; i < _ambient.Length; i++)
            {
                var p = _ambient[i];
                p.Y -= p.Speed * dt;
                p.X += (p.Drift + Math.Sin(_clock / 2.5 + p.Phase) * 0.004) * dt;
                if (p.Y < -0.05)
                    _ambient[i] = NewAmbient(first: false);
            }
        }

        InvalidateVisual();
    }

    // 显示下标 → 音源下标（正向 / 反向 / 对称居中，再叠加整体镜像）
    private int SourceIndex(int displayIndex, int n)
    {
        int i = _mirrored ? n - 1 - displayIndex : displayIndex;
        return _direction switch
        {
            SpectrumDirection.Reverse => n - 1 - i,
            SpectrumDirection.Symmetric => Math.Min(i, n - 1 - i),
            _ => i
        };
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_levels.Length == 0)
            return;

        bool horizontal = _placement is SpectrumPlacement.Bottom or SpectrumPlacement.Top;
        double axisLength = horizontal ? Bounds.Width : Bounds.Height;
        if (axisLength <= 0)
            return;

        switch (_style)
        {
            case SpectrumStyle.Wave:
                DrawWave(context, horizontal, axisLength);
                break;
            case SpectrumStyle.Radial:
                DrawRadial(context);
                break;
            case SpectrumStyle.Particles:
                DrawBeatParticles(context, horizontal, axisLength);
                break;
            default:
                DrawBars(context, horizontal, axisLength);
                break;
        }

        if (_floatingParticles)
            DrawAmbient(context);
    }

    private void LayoutMetrics(bool horizontal, double axisLength, out double stride, out double width, out double gap)
    {
        stride = _barWidth + _spacing;
        if (stride * _levels.Length > axisLength)
            stride = axisLength / _levels.Length;
        width = Math.Min(_barWidth, stride);
        gap = Math.Max(0, stride - width);
    }

    // 横向贴靠：baseline 在底/顶，沿 Y 生长；纵向贴靠：沿 X 生长。
    // 返回 (baseline 坐标, 生长方向 -1 向上/1 向下 或 -1 向左/1 向右)
    private (double Baseline, double Grow) Baseline(bool horizontal, double thickness)
    {
        if (horizontal)
        {
            return _placement switch
            {
                // Bottom：默认贴底向上长；倒挂则贴顶向下长
                SpectrumPlacement.Bottom => _inverted
                    ? (_offsetY, 1)
                    : (thickness + _offsetY, -1),
                // Top：默认贴顶向下长；倒挂则贴底向上长
                SpectrumPlacement.Top => _inverted
                    ? (thickness + _offsetY, -1)
                    : (_offsetY, 1),
                _ => (thickness + _offsetY, -1)
            };
        }

        return _placement switch
        {
            // Left：默认贴左向右长；倒挂则贴右向左长
            SpectrumPlacement.Left => _inverted
                ? (thickness + _offsetX, -1)
                : (_offsetX, 1),
            // Right：默认贴右向左长；倒挂则贴左向右长
            SpectrumPlacement.Right => _inverted
                ? (_offsetX, 1)
                : (thickness + _offsetX, -1),
            _ => (thickness + _offsetX, -1)
        };
    }

    private void DrawBars(DrawingContext context, bool horizontal, double axisLength)
    {
        double thickness = horizontal ? Bounds.Height : Bounds.Width;
        double maxLen = Math.Min(_barLength, thickness);
        LayoutMetrics(horizontal, axisLength, out double stride, out double width, out double gap);
        var (baseline, grow) = Baseline(horizontal, thickness);
        var brush = horizontal ? _vGradBrush : _hGradBrush;

        using (context.PushClip(new Rect(Bounds.Size)))
        {
            for (int i = 0; i < _levels.Length; i++)
            {
                int si = SourceIndex(i, _levels.Length);
                // 参考壁纸：h = max(3, min(1.25, v*1.35) * maxH)
                double level = _levels[si];
                double length = Math.Max(3, Math.Min(1.25, level * 1.35) * maxLen);
                double axisPos = i * (width + gap);

                Rect rect;
                if (horizontal)
                {
                    double y = grow < 0 ? baseline - length : baseline;
                    rect = new Rect(axisPos + _offsetX, y, width, length);
                    context.FillRectangle(brush!, rect, width / 2, width / 2);

                    // 峰值顶：hold 后缓降的小圆头
                    double peakLen = Math.Max(3, Math.Min(1.25, _peak[si] * 1.35) * maxLen);
                    double py = grow < 0 ? baseline - peakLen - 2 : baseline + peakLen - 2;
                    context.FillRectangle(_solidBrush!,
                        new Rect(axisPos + _offsetX, py, width, 2), 1, 1);
                }
                else
                {
                    double x = grow < 0 ? baseline - length : baseline;
                    rect = new Rect(x, axisPos + _offsetY, length, width);
                    context.FillRectangle(brush!, rect, width / 2, width / 2);

                    double peakLen = Math.Max(3, Math.Min(1.25, _peak[si] * 1.35) * maxLen);
                    double px = grow < 0 ? baseline - peakLen - 2 : baseline + peakLen - 2;
                    context.FillRectangle(_solidBrush!,
                        new Rect(px, axisPos + _offsetY, 2, width), 1, 1);
                }
            }
        }
    }

    private void DrawWave(DrawingContext context, bool horizontal, double axisLength)
    {
        double thickness = horizontal ? Bounds.Height : Bounds.Width;
        double maxLen = Math.Min(_barLength, thickness);
        LayoutMetrics(horizontal, axisLength, out double stride, out double width, out double gap);
        var (baseline, grow) = Baseline(horizontal, thickness);

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            bool started = false;
            for (int i = 0; i < _levels.Length; i++)
            {
                int si = SourceIndex(i, _levels.Length);
                double level = _levels[si];
                // 流动起伏：叠加缓慢正弦漂移
                double flow = Math.Sin(_clock * 1.6 + i * 0.35) * maxLen * 0.08;
                double len = level * maxLen + flow;
                double axisPos = i * (width + gap) + (horizontal ? _offsetX : _offsetY);
                double along = grow < 0 ? baseline - len : baseline + len;

                Point p = horizontal
                    ? new Point(axisPos, along)
                    : new Point(along, axisPos);

                if (!started) { g.BeginFigure(p, false); started = true; }
                else g.LineTo(p);
            }
        }

        if (_wavePen != null)
            context.DrawGeometry(_wavePen, null, geo);
    }

    private void DrawRadial(DrawingContext context)
    {
        double cx = Bounds.Width / 2 + _offsetX;
        double cy = Bounds.Height / 2 + _offsetY;
        double maxR = Math.Min(Bounds.Width, Bounds.Height) / 2 - 8;
        double innerR = maxR * 0.18;
        int n = _levels.Length;

        for (int i = 0; i < n; i++)
        {
            int si = SourceIndex(i, n);
            double level = _levels[si];
            double t = (double)i / n;
            double angle;
            if (_radialMode == RadialRingMode.Arch)
            {
                // 上半圆拱形：从左(π)到右(0)
                angle = Math.PI * (1 - t);
            }
            else
            {
                angle = t * Math.PI * 2;
            }

            double cos = Math.Cos(angle);
            double sin = Math.Sin(angle);
            double len = level * (maxR - innerR);
            double r0 = innerR;
            double r1 = innerR + len;
            if (_inverted)
                (r0, r1) = (maxR - len, maxR);

            var p1 = new Point(cx + cos * r0, cy + sin * r0);
            var p2 = new Point(cx + cos * r1, cy + sin * r1);
            if (_barPen != null)
                context.DrawLine(_barPen, p1, p2);
        }
    }

    private void DrawBeatParticles(DrawingContext context, bool horizontal, double axisLength)
    {
        double thickness = horizontal ? Bounds.Height : Bounds.Width;
        double maxLen = Math.Min(_barLength, thickness);
        LayoutMetrics(horizontal, axisLength, out double stride, out double width, out double gap);
        var (baseline, grow) = Baseline(horizontal, thickness);

        for (int i = 0; i < _levels.Length; i++)
        {
            int si = SourceIndex(i, _levels.Length);
            double level = _levels[si];
            if (level < 0.03)
                continue;

            double axisPos = i * (width + gap) + (horizontal ? _offsetX : _offsetY);
            double len = level * maxLen;
            double along = grow < 0 ? baseline - len : baseline + len;
            double r = 2 + level * 7;

            Point c = horizontal ? new Point(axisPos + width / 2, along) : new Point(along, axisPos + width / 2);
            var glow = new EllipseGeometry(new Rect(c.X - r * 2, c.Y - r * 2, r * 4, r * 4));
            byte alpha = (byte)(120 * (0.3 + level * 0.7));
            var glowBrush = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(alpha, _color.R, _color.G, _color.B), 0),
                    new GradientStop(Colors.Transparent, 1)
                }
            };
            context.FillGeometry(glowBrush, glow);

            var core = new EllipseGeometry(new Rect(c.X - r / 2, c.Y - r / 2, r, r));
            context.FillGeometry(_solidBrush!, core);
        }
    }

    private void DrawAmbient(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 0 || h <= 0)
            return;

        foreach (var p in _ambient)
        {
            double tw = 0.6 + 0.4 * Math.Sin(_clock / 0.7 + p.Phase);
            byte alpha = (byte)(p.Alpha * tw * 255);
            double r = p.Radius * (h / 1080.0 + 0.4);
            double x = p.X * w;
            double y = p.Y * h;

            var glow = new EllipseGeometry(new Rect(x - r * 4, y - r * 4, r * 8, r * 8));
            var brush = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(alpha, 255, 240, 220), 0),
                    new GradientStop(Colors.Transparent, 1)
                }
            };
            context.FillGeometry(brush, glow);
        }
    }
}
