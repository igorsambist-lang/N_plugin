using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.Views.HeatLoss;

/// <summary>
/// Роза ветров (ТЗ п. 3.8.5, вариант C): 8 секторов по данным SectorTable на обычных WPF-фигурах.
/// Перетаскивание вращает опорный азимут «С» (синхронный сдвиг секторов через двустороннюю привязку).
/// </summary>
public partial class WindRoseControl : NPluginUserControl
{
    public static readonly DependencyProperty BaseAzimuthProperty = DependencyProperty.Register(
        nameof(BaseAzimuth), typeof(double), typeof(WindRoseControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (s, e) => ((WindRoseControl)s).Redraw()));

    public static readonly DependencyProperty SectorsProperty = DependencyProperty.Register(
        nameof(Sectors), typeof(IList<Sector>), typeof(WindRoseControl),
        new FrameworkPropertyMetadata(null, (s, e) => ((WindRoseControl)s).Redraw()));

    public double BaseAzimuth
    {
        get => (double)GetValue(BaseAzimuthProperty);
        set => SetValue(BaseAzimuthProperty, value);
    }

    public IList<Sector> Sectors
    {
        get => (IList<Sector>)GetValue(SectorsProperty);
        set => SetValue(SectorsProperty, value);
    }

    private bool _dragging;

    public WindRoseControl()
    {
        InitializeComponent();
        Loaded += (s, e) => Redraw();
        SizeChanged += (s, e) => Redraw();
    }

    public void Redraw()
    {
        var canvas = RoseCanvas;
        canvas.Children.Clear();

        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (width < 60 || height < 60)
            return;

        var cx = width / 2.0;
        var cy = height / 2.0;
        var radius = Math.Min(width, height) / 2.0 - 34.0;
        if (radius < 20.0)
            return;

        AddEllipse(canvas, cx, cy, radius + 4, new SolidColorBrush(Color.FromRgb(0xD5, 0xDD, 0xE8)), Brushes.White);
        AddEllipse(canvas, cx, cy, radius, new SolidColorBrush(Color.FromRgb(0xB4, 0xC2, 0xD4)), null);

        var sectors = Sectors;
        if (sectors != null && sectors.Count > 0)
        {
            for (var i = 0; i < sectors.Count; i++)
            {
                var start = sectors[i].Start;
                var end = NextStart(sectors, i);
                var points = new PointCollection { new Point(cx, cy) };
                var span = ClockwiseSpan(start, end);
                for (var a = 0.0; a <= span + 0.001; a += 5.0)
                    points.Add(OnCircle(cx, cy, radius, start + a));

                var wedge = new Polygon
                {
                    Points = points,
                    Fill = new SolidColorBrush(i % 2 == 0
                        ? Color.FromRgb(0xD6, 0xE9, 0xFF)
                        : Color.FromRgb(0xED, 0xF6, 0xFF)),
                    Stroke = Brushes.White,
                    StrokeThickness = 1,
                };
                canvas.Children.Add(wedge);

                var mid = OnCircle(cx, cy, radius * 0.72, start + span / 2.0);
                var label = new TextBlock
                {
                    Text = sectors[i].Rumb.ToRussian(),
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(label, mid.X - label.DesiredSize.Width / 2.0);
                Canvas.SetTop(label, mid.Y - label.DesiredSize.Height / 2.0);
                canvas.Children.Add(label);
            }
        }

        // Опорный «С»: стрелка и ручка
        var north = OnCircle(cx, cy, radius, BaseAzimuth);
        var arrow = new Line
        {
            X1 = cx, Y1 = cy,
            X2 = north.X, Y2 = north.Y,
            Stroke = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
            StrokeThickness = 2.5,
        };
        canvas.Children.Add(arrow);

        var handle = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
            Stroke = Brushes.White,
            StrokeThickness = 1,
        };
        Canvas.SetLeft(handle, north.X - 7);
        Canvas.SetTop(handle, north.Y - 7);
        canvas.Children.Add(handle);

        var northLabel = new TextBlock { Text = "С", FontSize = 12, FontWeight = FontWeights.Bold };
        Canvas.SetLeft(northLabel, north.X - 6);
        Canvas.SetTop(northLabel, north.Y - 24);
        canvas.Children.Add(northLabel);

        var caption = new TextBlock
        {
            Text = Loc.Get("Sector_BaseAzimuthCaption") + Math.Round(BaseAzimuth, 1) + "°",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x5D, 0x6B, 0x7E)),
        };
        Canvas.SetLeft(caption, Math.Max(4, cx - 70));
        Canvas.SetTop(caption, height - 18);
        canvas.Children.Add(caption);
    }

    private static void AddEllipse(Canvas canvas, double cx, double cy, double radius, Brush stroke, Brush fill)
    {
        var ellipse = new Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            Stroke = stroke,
            StrokeThickness = 1,
            Fill = fill,
        };
        Canvas.SetLeft(ellipse, cx - radius);
        Canvas.SetTop(ellipse, cy - radius);
        canvas.Children.Add(ellipse);
    }

    private static Point OnCircle(double cx, double cy, double radius, double azimuthDeg)
    {
        var rad = azimuthDeg * Math.PI / 180.0;
        return new Point(cx + radius * Math.Sin(rad), cy - radius * Math.Cos(rad));
    }

    private static double NextStart(IList<Sector> sectors, int index)
    {
        var start = sectors[index].Start;
        double best = double.MaxValue;
        for (var j = 0; j < sectors.Count; j++)
        {
            if (j == index)
                continue;
            var span = ClockwiseSpan(start, sectors[j].Start);
            if (span < best)
                best = span;
        }

        return best == double.MaxValue ? start + 360.0 : start + best;
    }

    private static double ClockwiseSpan(double from, double to)
    {
        var span = (to - from) % 360.0;
        if (span < 0.0)
            span += 360.0;
        return span == 0.0 ? 360.0 : span;
    }

    private void RoseMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        RoseCanvas.CaptureMouse();
        UpdateBase(e.GetPosition(RoseCanvas));
        e.Handled = true;
    }

    private void RoseMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging)
            UpdateBase(e.GetPosition(RoseCanvas));
    }

    private void RoseMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        RoseCanvas.ReleaseMouseCapture();
    }

    private void UpdateBase(Point point)
    {
        var width = RoseCanvas.ActualWidth;
        var height = RoseCanvas.ActualHeight;
        var dx = point.X - width / 2.0;
        var dy = height / 2.0 - point.Y; // экранный Y вниз — север вверх
        if (Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6)
            return;

        BaseAzimuth = (Math.Atan2(dx, dy) * 180.0 / Math.PI + 360.0) % 360.0;
    }
}
