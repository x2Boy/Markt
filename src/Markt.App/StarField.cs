using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Markt.App;

/// <summary>
/// The "Give it a star" effect on a transparent layer over the whole window: while the pointer rests on the button, little stars drift
/// slowly out from it and dance all over the window; pressing the button makes them burst away and vanish; leaving without pressing
/// lets them fade out gently.
/// </summary>
internal sealed class StarField
{
    private enum Mode { Idle, Dance, Fade, Explode }

    private sealed class Star
    {
        public TextBlock Text = null!;
        public CompositeTransform Transform = null!;
        public double X, Y, VX, VY, Angle, Speed, Phase, Size, Spin, Rotation, Opacity, Delay, Scale = 1;
    }

    private const int Count = 22;
    private readonly Canvas _layer;
    private readonly DispatcherQueueTimer _timer;
    private readonly List<Star> _stars = new();
    private readonly Random _rng = new();
    private Mode _mode = Mode.Idle;
    private Windows.Foundation.Point _origin;
    private DateTime _last;
    private double _time;

    public StarField(Canvas layer, DispatcherQueue queue)
    {
        _layer = layer;
        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>True while the burst is playing (the pointer being over the button must not start a new dance then).</summary>
    public bool IsExploding => _mode == Mode.Explode;

    public void Dance(Windows.Foundation.Point origin)
    {
        if (_mode is Mode.Explode or Mode.Dance) return;
        _origin = origin;
        _mode = Mode.Dance;
        if (_stars.Count == 0) Spawn(Count, 1.6);
        Start();
    }

    public void Calm()
    {
        if (_mode == Mode.Dance) _mode = Mode.Fade;
    }

    public void Explode(Windows.Foundation.Point origin)
    {
        _origin = origin;
        _mode = Mode.Explode;
        if (_stars.Count < Count) Spawn(Count - _stars.Count, 0);                 // a burst even if the dance had only just begun
        foreach (var s in _stars)
        {
            s.Delay = 0;
            var dx = s.X - origin.X;
            var dy = s.Y - origin.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1) { var a = _rng.NextDouble() * Math.PI * 2; dx = Math.Cos(a); dy = Math.Sin(a); length = 1; }
            var power = 380 + _rng.NextDouble() * 520;
            s.VX = dx / length * power;
            s.VY = dy / length * power;
            s.Spin = (_rng.NextDouble() - 0.5) * 900;
            s.Opacity = Math.Max(s.Opacity, 0.9);
        }
        Start();
    }

    private void Spawn(int count, double spreadSeconds)
    {
        for (var i = 0; i < count; i++)
        {
            var size = 12 + _rng.NextDouble() * 14;
            var transform = new CompositeTransform { CenterX = size / 2, CenterY = size / 2 };
            var shade = (byte)(185 + _rng.Next(0, 70));
            var text = new TextBlock
            {
                Text = "★", FontSize = size, Opacity = 0, IsHitTestVisible = false,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, shade, (byte)(30 + _rng.Next(0, 60)))),
                RenderTransform = transform,
            };
            Canvas.SetLeft(text, 0);
            Canvas.SetTop(text, 0);
            _layer.Children.Add(text);
            _stars.Add(new Star
            {
                Text = text, Transform = transform, Size = size,
                X = _origin.X, Y = _origin.Y,
                Angle = _rng.NextDouble() * Math.PI * 2, Speed = 26 + _rng.NextDouble() * 38,
                Phase = _rng.NextDouble() * 6.28, Spin = (_rng.NextDouble() - 0.5) * 70,
                Delay = _rng.NextDouble() * spreadSeconds,
            });
        }
    }

    private void Start()
    {
        _last = DateTime.UtcNow;
        if (!_timer.IsRunning) _timer.Start();
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        var dt = Math.Min(0.05, (now - _last).TotalSeconds);
        _last = now;
        _time += dt;
        double width = _layer.ActualWidth, height = _layer.ActualHeight;

        foreach (var s in _stars)
        {
            if (s.Delay > 0) { s.Delay -= dt; continue; }

            switch (_mode)
            {
                case Mode.Dance:
                    // slow wandering: the heading turns a little all the time, with a gentle sway on top
                    s.Angle += (_rng.NextDouble() - 0.5) * dt * 3.2;
                    s.VX = Math.Cos(s.Angle) * s.Speed + Math.Sin(_time * 1.3 + s.Phase) * 16;
                    s.VY = Math.Sin(s.Angle) * s.Speed + Math.Cos(_time * 1.1 + s.Phase) * 16;
                    s.Opacity = Math.Min(0.95, s.Opacity + dt * 1.4);
                    s.Scale = 0.85 + 0.25 * Math.Sin(_time * 2.2 + s.Phase);
                    break;
                case Mode.Fade:
                    s.Opacity -= dt * 1.6;
                    break;
                case Mode.Explode:
                    var drag = Math.Exp(-2.4 * dt);
                    s.VX *= drag;
                    s.VY *= drag;
                    s.Opacity -= dt * 1.9;
                    s.Scale += dt * 1.2;
                    break;
            }

            s.X += s.VX * dt;
            s.Y += s.VY * dt;
            s.Rotation += s.Spin * dt;

            if (_mode == Mode.Dance && width > 0 && height > 0)
            {
                // stay inside the window: turn around at the edges
                if (s.X < 0) { s.X = 0; s.Angle = Math.PI - s.Angle; }
                else if (s.X > width) { s.X = width; s.Angle = Math.PI - s.Angle; }
                if (s.Y < 0) { s.Y = 0; s.Angle = -s.Angle; }
                else if (s.Y > height) { s.Y = height; s.Angle = -s.Angle; }
            }

            s.Text.Opacity = Math.Clamp(s.Opacity, 0, 1);
            s.Transform.TranslateX = s.X - s.Size / 2;
            s.Transform.TranslateY = s.Y - s.Size / 2;
            s.Transform.Rotation = s.Rotation;
            s.Transform.ScaleX = s.Transform.ScaleY = s.Scale;
        }

        if (_mode is Mode.Fade or Mode.Explode && _stars.All(s => s.Opacity <= 0 && s.Delay <= 0))
        {
            foreach (var s in _stars) _layer.Children.Remove(s.Text);
            _stars.Clear();
            _timer.Stop();
            _mode = Mode.Idle;
        }
    }
}
