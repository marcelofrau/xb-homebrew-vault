#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;

namespace XBVault.Controls;

/// <summary>
/// Nostalgic Xbox-era ambient & interactive ripple overlay used exclusively in
/// the About views: expanding concentric ripples on click/tap, soft breathing
/// orb pulses behind the emblem, drifting emerald motes, and a gentle Blades
/// diagonal sheen sweep. Runs only while attached to the visual tree.
/// </summary>
public sealed class NostalgicRippleLayer : Control
{
    private const int MoteCount = 18;
    private const int MaxActiveRipples = 18;
    private const double AmbientPulseIntervalSec = 3.2;
    private const double SheenCycleSec = 6.0;
    private const double SheenDurationSec = 1.6;

    private static readonly Color XboxGreen = Color.FromRgb(0x9A, 0xCA, 0x3C);
    private static readonly Color XboxLime = Color.FromRgb(0xD4, 0xFF, 0x70);
    private static readonly Color XboxGold = Color.FromRgb(0xFF, 0xE0, 0x66);

    public static readonly StyledProperty<double> PulseOriginYFractionProperty =
        AvaloniaProperty.Register<NostalgicRippleLayer, double>(nameof(PulseOriginYFraction), 0.20);

    public double PulseOriginYFraction
    {
        get => GetValue(PulseOriginYFractionProperty);
        set => SetValue(PulseOriginYFractionProperty, value);
    }

    private struct Ripple
    {
        public Point Center;
        public double Age;
        public double Duration;
        public double StartRadius;
        public double MaxRadius;
        public double StrokeWidth;
        public byte BaseAlpha;
        public Color Color;
        public bool DrawInnerEcho;
    }

    private struct Mote
    {
        public double XFraction;
        public double YFraction;
        public double SpeedY;
        public double SwayPhase;
        public double SwaySpeed;
        public double SwayAmplitude;
        public double Radius;
        public byte BaseAlpha;
        public bool IsWarm;
    }

    private readonly List<Ripple> _ripples = [];
    private readonly Mote[] _motes = new Mote[MoteCount];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private double _lastSeconds;
    private double _elapsed;
    private double _nextAmbientPulse;
    private bool _motesInitialized;

    public NostalgicRippleLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _timer.Tick += OnTick;
    }

    public void TriggerRipple(Point point)
    {
        if (_ripples.Count >= MaxActiveRipples)
            _ripples.RemoveAt(0);

        _ripples.Add(new Ripple
        {
            Center = point,
            Age = 0,
            Duration = 1.05,
            StartRadius = 6,
            MaxRadius = 150,
            StrokeWidth = 2.0,
            BaseAlpha = 165,
            Color = XboxGreen,
            DrawInnerEcho = true
        });
    }

    public void TriggerBurst(Point point)
    {
        AddRipple(point, duration: 1.15, startR: 12, maxR: 185, stroke: 2.4, alpha: 195, XboxLime, echo: true);
        AddRipple(point, duration: 0.90, startR: 8, maxR: 130, stroke: 1.8, alpha: 170, XboxGold, echo: false);
        AddRipple(point, duration: 1.45, startR: 18, maxR: 235, stroke: 1.4, alpha: 120, XboxGreen, echo: false);
    }

    private void AddRipple(Point center, double duration, double startR, double maxR,
        double stroke, byte alpha, Color color, bool echo)
    {
        if (_ripples.Count >= MaxActiveRipples)
            _ripples.RemoveAt(0);

        _ripples.Add(new Ripple
        {
            Center = center,
            Age = 0,
            Duration = duration,
            StartRadius = startR,
            MaxRadius = maxR,
            StrokeWidth = stroke,
            BaseAlpha = alpha,
            Color = color,
            DrawInnerEcho = echo
        });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_motesInitialized)
            InitMotes();

        _elapsed = 0;
        _nextAmbientPulse = 0.6;
        _clock.Restart();
        _lastSeconds = 0;
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
        _clock.Stop();
        _ripples.Clear();
    }

    private void InitMotes()
    {
        var rng = new Random(360);
        for (var i = 0; i < MoteCount; i++)
        {
            _motes[i] = new Mote
            {
                XFraction = rng.NextDouble(),
                YFraction = rng.NextDouble(),
                SpeedY = 0.018 + rng.NextDouble() * 0.028,
                SwayPhase = rng.NextDouble() * Math.PI * 2,
                SwaySpeed = 0.7 + rng.NextDouble() * 0.9,
                SwayAmplitude = 6 + rng.NextDouble() * 14,
                Radius = 1.6 + rng.NextDouble() * 3.2,
                BaseAlpha = (byte)(22 + rng.Next(36)),
                IsWarm = i % 5 == 0
            };
        }
        _motesInitialized = true;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _lastSeconds, 0.001, 0.05);
        _lastSeconds = now;
        _elapsed += dt;

        // Spawn gentle ambient orb pulse from behind the emblem
        if (_elapsed >= _nextAmbientPulse && Bounds.Width > 0 && Bounds.Height > 0)
        {
            _nextAmbientPulse = _elapsed + AmbientPulseIntervalSec;
            var origin = new Point(Bounds.Width * 0.5, Bounds.Height * PulseOriginYFraction);
            AddRipple(origin, duration: 2.6, startR: 26, maxR: Math.Min(Bounds.Width, Bounds.Height) * 0.42,
                stroke: 1.5, alpha: 68, XboxGreen, echo: true);
        }

        // Advance ripples
        for (var i = _ripples.Count - 1; i >= 0; i--)
        {
            var r = _ripples[i];
            r.Age += dt;
            if (r.Age >= r.Duration)
                _ripples.RemoveAt(i);
            else
                _ripples[i] = r;
        }

        // Drift ambient motes upward
        for (var i = 0; i < _motes.Length; i++)
        {
            _motes[i].YFraction -= _motes[i].SpeedY * dt;
            if (_motes[i].YFraction < -0.05)
                _motes[i].YFraction = 1.05;
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        DrawAmbientOrbGlow(context, w, h);
        DrawFloatingMotes(context, w, h);
        DrawBladesSheen(context, w, h);
        DrawRipples(context);
    }

    private void DrawAmbientOrbGlow(DrawingContext context, double w, double h)
    {
        var breath = 0.5 + 0.5 * Math.Sin(_elapsed * 1.4);
        var cx = w * 0.5;
        var cy = h * PulseOriginYFraction;
        var radius = 56 + breath * 14;
        var alpha = (byte)(14 + breath * 16);

        var brush = new ImmutableRadialGradientBrush(
            [
                new ImmutableGradientStop(0.0, Color.FromArgb(alpha, XboxLime.R, XboxLime.G, XboxLime.B)),
                new ImmutableGradientStop(0.55, Color.FromArgb((byte)(alpha / 2), XboxGreen.R, XboxGreen.G, XboxGreen.B)),
                new ImmutableGradientStop(1.0, Color.FromArgb(0, XboxGreen.R, XboxGreen.G, XboxGreen.B))
            ],
            radiusX: new RelativeScalar(0.5, RelativeUnit.Relative),
            radiusY: new RelativeScalar(0.5, RelativeUnit.Relative));
        context.DrawEllipse(brush, null, new Point(cx, cy), radius, radius);
    }

    private void DrawFloatingMotes(DrawingContext context, double w, double h)
    {
        for (var i = 0; i < _motes.Length; i++)
        {
            var m = _motes[i];
            // Smooth fade near top and bottom edges
            var edgeFade = Math.Clamp(Math.Min(m.YFraction / 0.18, (1.0 - m.YFraction) / 0.18), 0.0, 1.0);
            var twinkle = 0.65 + 0.35 * Math.Sin(_elapsed * (m.SwaySpeed * 1.7) + m.SwayPhase);
            var alpha = (byte)(m.BaseAlpha * edgeFade * twinkle);
            if (alpha < 3) continue;

            var x = m.XFraction * w + Math.Sin(_elapsed * m.SwaySpeed + m.SwayPhase) * m.SwayAmplitude;
            var y = m.YFraction * h;
            var c = m.IsWarm ? XboxGold : XboxLime;

            var halo = new ImmutableSolidColorBrush(Color.FromArgb((byte)(alpha / 3), c.R, c.G, c.B));
            var core = new ImmutableSolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            var pt = new Point(x, y);
            context.DrawEllipse(halo, null, pt, m.Radius * 2.2, m.Radius * 2.2);
            context.DrawEllipse(core, null, pt, m.Radius, m.Radius);
        }
    }

    private void DrawBladesSheen(DrawingContext context, double w, double h)
    {
        var phase = _elapsed % SheenCycleSec;
        if (phase > SheenDurationSec) return;

        var t = phase / SheenDurationSec;
        var eased = t * t * (3 - 2 * t); // smoothstep
        var bandWidth = w * 0.28;
        var startX = -bandWidth - h * 0.35 + eased * (w + bandWidth * 2 + h * 0.7);
        var fade = Math.Sin(t * Math.PI);
        var alpha = (byte)(18 * fade);
        if (alpha < 2) return;

        var geom = new StreamGeometry();
        using (var g = geom.Open())
        {
            g.BeginFigure(new Point(startX, h), true);
            g.LineTo(new Point(startX + bandWidth, h));
            g.LineTo(new Point(startX + bandWidth + h * 0.35, 0));
            g.LineTo(new Point(startX + h * 0.35, 0));
            g.EndFigure(true);
        }

        var brush = new ImmutableLinearGradientBrush(
            [
                new ImmutableGradientStop(0.0, Color.FromArgb(0, XboxLime.R, XboxLime.G, XboxLime.B)),
                new ImmutableGradientStop(0.5, Color.FromArgb(alpha, XboxLime.R, XboxLime.G, XboxLime.B)),
                new ImmutableGradientStop(1.0, Color.FromArgb(0, XboxLime.R, XboxLime.G, XboxLime.B))
            ],
            startPoint: new RelativePoint(0, 0.5, RelativeUnit.Relative),
            endPoint: new RelativePoint(1, 0.5, RelativeUnit.Relative));

        context.DrawGeometry(brush, null, geom);
    }

    private void DrawRipples(DrawingContext context)
    {
        for (var i = 0; i < _ripples.Count; i++)
        {
            var r = _ripples[i];
            var t = Math.Clamp(r.Age / r.Duration, 0.0, 1.0);
            var easeOut = 1.0 - Math.Pow(1.0 - t, 3);
            var radius = r.StartRadius + (r.MaxRadius - r.StartRadius) * easeOut;
            var fade = Math.Pow(1.0 - t, 1.6);
            var alpha = (byte)(r.BaseAlpha * fade);
            if (alpha < 2) continue;

            // Soft interior ring glow
            var fillAlpha = (byte)(alpha * 0.14);
            var fill = fillAlpha > 1
                ? new ImmutableSolidColorBrush(Color.FromArgb(fillAlpha, r.Color.R, r.Color.G, r.Color.B))
                : null;

            var strokeThickness = Math.Max(0.7, r.StrokeWidth * (1.0 - t * 0.45));
            var pen = new ImmutablePen(
                new ImmutableSolidColorBrush(Color.FromArgb(alpha, r.Color.R, r.Color.G, r.Color.B)),
                strokeThickness);
            context.DrawEllipse(fill, pen, r.Center, radius, radius);

            if (r.DrawInnerEcho && radius > 16)
            {
                var echoRadius = radius * 0.72;
                var echoAlpha = (byte)(alpha * 0.55);
                if (echoAlpha >= 2)
                {
                    var echoPen = new ImmutablePen(
                        new ImmutableSolidColorBrush(Color.FromArgb(echoAlpha, XboxLime.R, XboxLime.G, XboxLime.B)),
                        Math.Max(0.5, strokeThickness * 0.65));
                    context.DrawEllipse(null, echoPen, r.Center, echoRadius, echoRadius);
                }
            }
        }
    }
}
