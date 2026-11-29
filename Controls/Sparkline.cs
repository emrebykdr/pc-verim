using System.Windows;
using System.Windows.Media;

namespace PcVerim.Controls;

/// <summary>0-100 arası değerlerin son bir dakikasını çizen küçük alan grafiği.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public int Capacity { get; set; } = 60;

    private readonly List<double> _values = new();

    public void Push(double value)
    {
        _values.Add(Math.Clamp(value, 0, 100));
        if (_values.Count > Capacity) _values.RemoveAt(0);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || _values.Count < 2) return;

        double step = w / (Capacity - 1);
        double x0 = w - (_values.Count - 1) * step;
        Point At(int i) => new(x0 + i * step, h - _values[i] / 100 * (h - 2) - 1);

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(x0, h), true, true);
            for (int i = 0; i < _values.Count; i++) ctx.LineTo(At(i), false, false);
            ctx.LineTo(new Point(w, h), false, false);
        }
        area.Freeze();

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(At(0), false, false);
            for (int i = 1; i < _values.Count; i++) ctx.LineTo(At(i), true, true);
        }
        line.Freeze();

        Brush fill = Brushes.Transparent;
        if (Stroke is SolidColorBrush solid)
        {
            var c = solid.Color;
            fill = new SolidColorBrush(Color.FromArgb(40, c.R, c.G, c.B));
            fill.Freeze();
        }
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round }, line);
    }
}
