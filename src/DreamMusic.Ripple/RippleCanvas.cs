using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace DreamMusic.Ripple;

/// <summary>
/// 涟漪画布：内部用"只在渲染时累加"的时钟，pause 停定时器即冻结波纹，resume 从冻结点继续，
/// 不会因挂起期间真实时间流逝而在恢复瞬间集体淡出。
/// </summary>
internal sealed class RippleCanvas : Control
{
    private const double GrowMs = 450;          // 0 → 目标半径的扩散时长
    private readonly List<RippleInstance> _ripples = new();
    private readonly DispatcherTimer _timer;
    private double _elapsed;                    // 进程内累计渲染毫秒（pause 时冻结）
    private double _radius = 90;
    private double _fadeMs = 900;

    public RippleCanvas()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += OnTick;
    }

    public void ApplyPreset(double radius, double fadeMs)
    {
        _radius = radius;
        _fadeMs = fadeMs;
    }

    public void AddClick(double x, double y)
    {
        lock (_ripples)
            _ripples.Add(new RippleInstance(_elapsed, x, y, _radius, _fadeMs));
        StartRendering();
    }

    /// <summary>开始 / 恢复渲染（窗口激活 resume 或新点击）。</summary>
    public void StartRendering()
    {
        if (!_timer.IsEnabled) _timer.Start();
    }

    /// <summary>挂起渲染（pause）：定时器停掉，不再绘制、不占 GPU，波纹冻结。</summary>
    public void StopRendering() => _timer.Stop();

    private void OnTick(object? sender, EventArgs e)
    {
        _elapsed += 16;
        lock (_ripples)
            _ripples.RemoveAll(r => _elapsed - r.BirthAt > GrowMs + r.FadeMs + 80);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        lock (_ripples)
        {
            foreach (var r in _ripples)
            {
                double age = _elapsed - r.BirthAt;
                double t = Clamp(age / GrowMs, 0, 1);
                double radius = r.TargetRadius * t;
                double alpha = age <= GrowMs
                    ? 0.85
                    : Clamp(1.0 - (age - GrowMs) / r.FadeMs, 0, 1);
                if (radius < 1 || alpha <= 0) continue;

                var center = new Point(r.X, r.Y);
                var ringPen = new Pen(
                    new SolidColorBrush(Color.FromArgb((byte)(alpha * 130), 135, 205, 255)), 2.5);
                context.DrawEllipse(null, ringPen, center, radius, radius);

                var fill = new SolidColorBrush(Color.FromArgb((byte)(alpha * 55), 150, 215, 255));
                context.DrawEllipse(fill, null, center, radius * 0.55, radius * 0.55);
            }
        }
    }

    private static double Clamp(double v, double min, double max)
        => v < min ? min : v > max ? max : v;
}

/// <summary>一条波纹：以进程内累计渲染时钟记录出生点。</summary>
internal sealed record RippleInstance(double BirthAt, double X, double Y, double TargetRadius, double FadeMs);
