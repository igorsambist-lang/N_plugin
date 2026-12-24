using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Manager.ViewModels;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.Views;

public partial class ClashSchematicPreviewWindow : NPluginWindow
{
    private readonly IReadOnlyList<CandidateRow> _candidates;
    private double _scale = 1;
    private double _offsetX;
    private double _offsetY;
    private double _minU;
    private double _maxV;
    private bool _fit = true;
    private bool _dragging;
    private Point _last;

    public ClashSchematicPreviewWindow(IEnumerable<CandidateRow> candidates, string selectedCandidateId)
    {
        InitializeComponent();
        _candidates = (candidates ?? Enumerable.Empty<CandidateRow>()).ToList();
        CandidateList.ItemsSource = _candidates;
        CandidateList.SelectedItem = _candidates.FirstOrDefault(item => item.Candidate.CandidateId == selectedCandidateId) ?? _candidates.FirstOrDefault();
        ProjectionList.ItemsSource = new[] { "XY · план", "XZ · фронт", "YZ · сбоку" };
        ProjectionList.SelectedIndex = 0;
        Closed += (_, __) => Scene.Children.Clear();
    }

    private void CandidateChanged(object sender, SelectionChangedEventArgs e) { _fit = true; FitScene(); }
    private void ProjectionChanged(object sender, SelectionChangedEventArgs e) { _fit = true; FitScene(); }
    private void SceneSizeChanged(object sender, SizeChangedEventArgs e) { if (_fit) FitScene(); }
    private void Redraw(object sender, RoutedEventArgs e) { if (IsInitialized) Draw(); }
    private void Fit(object sender, RoutedEventArgs e) { _fit = true; FitScene(); }

    private void FitScene()
    {
        if (!IsInitialized) return;
        var candidate = Selected;
        if (candidate == null || Scene.ActualWidth <= 0 || Scene.ActualHeight <= 0) return;
        var points = Points(candidate).ToList();
        if (points.Count == 0) return;
        var minU = points.Min(point => Project(point).Item1);
        var maxU = points.Max(point => Project(point).Item1);
        var minV = points.Min(point => Project(point).Item2);
        var maxV = points.Max(point => Project(point).Item2);
        var width = Math.Max(1, maxU - minU);
        var height = Math.Max(1, maxV - minV);
        _scale = Math.Min(Scene.ActualWidth / width, Scene.ActualHeight / height) * 0.75;
        _minU = minU;
        _maxV = maxV;
        _offsetX = (Scene.ActualWidth - width * _scale) / 2;
        _offsetY = (Scene.ActualHeight - height * _scale) / 2;
        Draw();
    }

    private CandidateRow Selected => CandidateList.SelectedItem as CandidateRow;

    private void Draw()
    {
        Scene.Children.Clear();
        var candidate = Selected;
        if (candidate == null) return;
        var item = candidate.Candidate;
        if (OriginalCheck.IsChecked == true) DrawBox(false, candidate);
        if (ProposedCheck.IsChecked == true) DrawBox(true, candidate);
        DrawArrow(candidate);
        var label = new TextBlock
        {
            Text = "СХЕМА · ортографическая проекция · не 3D mesh viewer\n" + candidate.Display + "\n" + candidate.Translation + "\n" + candidate.Cost,
            Foreground = Brushes.Black,
            Background = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)),
        };
        Canvas.SetLeft(label, 10); Canvas.SetTop(label, 10);
        Scene.Children.Add(label);
        Details.Text = candidate.Checks + (string.IsNullOrWhiteSpace(candidate.Rejections) ? "" : "\n" + candidate.Rejections);
    }

    private void DrawBox(bool proposed, CandidateRow row)
    {
        var candidate = row.Candidate;
        var box = proposed ? candidate.ProposedBounds : candidate.OriginalBounds;
        if (box?.IsValid() != true) return;
        var points = Corners(box).ToList();
        var projected = points.Select(Project).ToList();
        var minU = projected.Min(item => item.Item1);
        var maxU = projected.Max(item => item.Item1);
        var minV = projected.Min(item => item.Item2);
        var maxV = projected.Max(item => item.Item2);
        var color = proposed ? candidate.GeometryValidation == ProposalValidation.Invalid ? Brushes.Firebrick :
            candidate.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot ? Brushes.SeaGreen : Brushes.DarkOrange : Brushes.Gray;
        var rectangle = new Rectangle
        {
            Width = Math.Max(1, (maxU - minU) * _scale),
            Height = Math.Max(1, (maxV - minV) * _scale),
            Stroke = color,
            StrokeThickness = proposed ? 2.5 : 1.5,
            StrokeDashArray = proposed ? null : new DoubleCollection { 4, 3 },
            Fill = Brushes.Transparent,
            ToolTip = proposed ? "Предлагаемое положение · " + candidate.GeometryValidation : "Исходное положение",
        };
        Canvas.SetLeft(rectangle, (minU - _minU) * _scale + _offsetX);
        Canvas.SetTop(rectangle, (_maxV - maxV) * _scale + _offsetY);
        Scene.Children.Add(rectangle);
    }

    private void DrawArrow(CandidateRow row)
    {
        var centerline = row.Candidate.ProposedCenterline;
        if (centerline == null || centerline.Count < 2) return;
        var projected = centerline.Select(Project).ToList();
        var polyline = new Polyline { Stroke = Brushes.SeaGreen, StrokeThickness = 2 };
        foreach (var point in projected) polyline.Points.Add(Screen(point));
        Scene.Children.Add(polyline);
        var first = Screen(projected[0]);
        var last = Screen(projected[projected.Count - 1]);
        var text = new TextBlock { Text = row.Translation, Foreground = Brushes.Black };
        Canvas.SetLeft(text, (first.X + last.X) / 2);
        Canvas.SetTop(text, (first.Y + last.Y) / 2 - 20);
        Scene.Children.Add(text);
    }

    private IEnumerable<ClashPointMillimeters> Points(CandidateRow row)
    {
        var candidate = row.Candidate;
        var points = new List<ClashPointMillimeters>();
        if (candidate.OriginalBounds != null) points.AddRange(Corners(candidate.OriginalBounds));
        if (candidate.ProposedBounds != null) points.AddRange(Corners(candidate.ProposedBounds));
        if (candidate.ProposedCenterline != null) points.AddRange(candidate.ProposedCenterline);
        return points;
    }

    private Tuple<double, double> Project(ClashPointMillimeters point)
    {
        if (ProjectionList.SelectedIndex == 1) return Tuple.Create(point.X, point.Z);
        if (ProjectionList.SelectedIndex == 2) return Tuple.Create(point.Y, point.Z);
        return Tuple.Create(point.X, point.Y);
    }

    private Point Screen(Tuple<double, double> point) => new Point((point.Item1 - _minU) * _scale + _offsetX, (_maxV - point.Item2) * _scale + _offsetY);

    private static IEnumerable<ClashPointMillimeters> Corners(GeometryBoundingBox box)
    {
        foreach (var z in new[] { box.Min.Z, box.Max.Z })
            foreach (var y in new[] { box.Min.Y, box.Max.Y })
                foreach (var x in new[] { box.Min.X, box.Max.X })
                    yield return new ClashPointMillimeters { X = x, Y = y, Z = z };
    }

    private void Zoom(object sender, MouseWheelEventArgs e)
    {
        _fit = false;
        _scale = Math.Max(0.00001, Math.Min(100000, _scale * (e.Delta > 0 ? 1.15 : 1 / 1.15)));
        Draw();
    }

    private void PanStart(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        _last = e.GetPosition(Scene);
        Scene.CaptureMouse();
    }

    private void PanMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var current = e.GetPosition(Scene);
        _offsetX += current.X - _last.X;
        _offsetY += current.Y - _last.Y;
        _last = current;
        _fit = false;
        Draw();
    }

    private void PanEnd(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        Scene.ReleaseMouseCapture();
    }

    public static void RenderProbe(string path)
    {
        var original = new GeometryBoundingBox
        {
            Min = new ClashPointMillimeters { X = 0, Y = 0, Z = 0 },
            Max = new ClashPointMillimeters { X = 1000, Y = 100, Z = 100 },
        };
        var candidate = new SolutionCandidate
        {
            CandidateId = "RENDER-PROBE",
            Kind = ClashDisposition.Move,
            Translation = new ClashVectorMillimeters { X = 0, Y = 250, Z = 0 },
            OriginalBounds = original,
            ProposedBounds = original.Translate(new ClashVectorMillimeters { Y = 250 }),
            ProposedCenterline = new List<ClashPointMillimeters>
            {
                new ClashPointMillimeters { X = 0, Y = 250, Z = 50 },
                new ClashPointMillimeters { X = 1000, Y = 250, Z = 50 },
            },
            GeometryValidation = ProposalValidation.Approximate,
        };
        var window = new ClashSchematicPreviewWindow(new[] { new CandidateRow(candidate) }, candidate.CandidateId);
        window.Show();
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        var bitmap = new RenderTargetBitmap(1100, 720, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)));
        using (var stream = File.Create(path)) new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } }.Save(stream);
        window.Close();
    }
}
