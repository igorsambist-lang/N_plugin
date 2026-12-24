using System;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.Navisworks2025;

[Plugin("NPlugin.ClashAnalysisPreview", "NPLG", DisplayName = "N Plugin · Схема анализа коллизий", ToolTip = "Временный read-only слой кандидата Move.")]
public sealed class ClashPreviewRenderPlugin : RenderPlugin
{
    private static readonly object Gate = new object();
    private static readonly DispatcherTimer Timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    private static ClashPreviewDocument _preview;
    private static DateTime _lastWriteUtc = DateTime.MinValue;
    private static bool _modelsMatch;
    private static bool _changed;

    static ClashPreviewRenderPlugin()
    {
        Timer.Tick += (_, __) => CheckForUpdate();
        Timer.Start();
    }

    public override void OverlayRender(View view, Graphics graphics)
    {
        Refresh(view.Document);
        var preview = _preview;
        if (!_modelsMatch || preview?.Item == null) return;
        var factor = UnitConversion.ScaleFactor(Units.Millimeters, view.Document.Units);
        graphics.BeginModelContext();
        try
        {
            graphics.LineWidth(1);
            graphics.Color(Color.FromByteRGB(120, 128, 140), 1);
            graphics.LineStipple(1, 0x00FF);
            DrawBox(graphics, preview.Item.OriginalBounds, factor);
            graphics.LineStipple(1, 0xFFFF);
            graphics.LineWidth(2);
            var color = preview.Item.Validation == ProposalValidation.VerifiedWithinSnapshot
                ? Color.FromByteRGB(0, 150, 110)
                : preview.Item.Validation == ProposalValidation.Invalid ? Color.Red : Color.FromByteRGB(230, 145, 0);
            graphics.Color(color, 1);
            DrawBox(graphics, preview.Item.ProposedBounds, factor);
            DrawCenterline(graphics, preview.Item, factor);
            DrawArrow(graphics, preview.Item, factor);
        }
        finally { graphics.EndModelContext(); }
        graphics.BeginWindowContext();
        try
        {
            graphics.Color(Color.Black, 1);
            graphics.Text2D(new TextFontInfo("Segoe UI", 12, 600, false, false),
                preview.Item.Label + " · picking через таблицу Desktop", new Point2D(15, 30), 0, 0);
        }
        finally { graphics.EndWindowContext(); }
    }

    public override BoundingBox3D MakeRenderBoundingBox(View view)
    {
        Refresh(view.Document);
        var item = _modelsMatch ? _preview?.Item : null;
        if (item?.ProposedBounds == null) return null;
        var factor = UnitConversion.ScaleFactor(Units.Millimeters, view.Document.Units);
        var bounds = item.OriginalBounds ?? item.ProposedBounds;
        var min = new ClashPointMillimeters
        {
            X = Math.Min(bounds.Min.X, item.ProposedBounds.Min.X),
            Y = Math.Min(bounds.Min.Y, item.ProposedBounds.Min.Y),
            Z = Math.Min(bounds.Min.Z, item.ProposedBounds.Min.Z),
        };
        var max = new ClashPointMillimeters
        {
            X = Math.Max(bounds.Max.X, item.ProposedBounds.Max.X),
            Y = Math.Max(bounds.Max.Y, item.ProposedBounds.Max.Y),
            Z = Math.Max(bounds.Max.Z, item.ProposedBounds.Max.Z),
        };
        return new BoundingBox3D(Point(min, factor), Point(max, factor));
    }

    private static void CheckForUpdate()
    {
        try
        {
            var path = PreviewPath();
            var write = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (write == _lastWriteUtc) return;
            _changed = true;
            Application.ActiveDocument?.ActiveView?.RequestDelayedRedraw(ViewRedrawRequests.OverlayRender);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Refresh(Document document)
    {
        lock (Gate)
        {
            var path = PreviewPath();
            var write = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (!_changed && write == _lastWriteUtc) return;
            _lastWriteUtc = write;
            _changed = false;
            _preview = null;
            _modelsMatch = false;
            if (write == DateTime.MinValue || document == null) return;
            try
            {
                var preview = Json.Deserialize<ClashPreviewDocument>(File.ReadAllText(path));
                if (preview?.SchemaVersion != "1.0" || preview.Units != "mm" || preview.Item == null) return;
                var actualHashes = document.Models.Cast<Model>().Where(model => File.Exists(model.FileName))
                    .Select(model => ClashAnalysisHash.File(model.FileName)).ToList();
                if (actualHashes.Count != document.Models.Count || actualHashes.Count != preview.ModelSha256.Count) return;
                if (actualHashes.Any(hash => !preview.ModelSha256.Contains(hash))) return;
                _preview = preview;
                _modelsMatch = true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Text.Json.JsonException) { }
        }
    }

    internal static void ClearForProbe()
    {
        lock (Gate)
        {
            _preview = null;
            _modelsMatch = false;
            _lastWriteUtc = File.Exists(PreviewPath()) ? File.GetLastWriteTimeUtc(PreviewPath()) : DateTime.MinValue;
            _changed = false;
        }
    }

    internal static void ReloadForProbe(Document document)
    {
        lock (Gate) _changed = true;
        Refresh(document);
    }

    private static string PreviewPath() => ClashPreviewPath.Current();

    private static void DrawBox(Graphics graphics, GeometryBoundingBox box, double factor)
    {
        if (box?.IsValid() != true) return;
        var p = new[]
        {
            new ClashPointMillimeters { X = box.Min.X, Y = box.Min.Y, Z = box.Min.Z },
            new ClashPointMillimeters { X = box.Max.X, Y = box.Min.Y, Z = box.Min.Z },
            new ClashPointMillimeters { X = box.Max.X, Y = box.Max.Y, Z = box.Min.Z },
            new ClashPointMillimeters { X = box.Min.X, Y = box.Max.Y, Z = box.Min.Z },
            new ClashPointMillimeters { X = box.Min.X, Y = box.Min.Y, Z = box.Max.Z },
            new ClashPointMillimeters { X = box.Max.X, Y = box.Min.Y, Z = box.Max.Z },
            new ClashPointMillimeters { X = box.Max.X, Y = box.Max.Y, Z = box.Max.Z },
            new ClashPointMillimeters { X = box.Min.X, Y = box.Max.Y, Z = box.Max.Z },
        };
        var edges = new[] { 0, 1, 1, 2, 2, 3, 3, 0, 4, 5, 5, 6, 6, 7, 7, 4, 0, 4, 1, 5, 2, 6, 3, 7 };
        for (var edge = 0; edge < edges.Length; edge += 2)
            graphics.Line(Point(p[edges[edge]], factor), Point(p[edges[edge + 1]], factor));
    }

    private static void DrawCenterline(Graphics graphics, ClashPreviewItem item, double factor)
    {
        if (item.ProposedCenterline == null) return;
        for (var i = 1; i < item.ProposedCenterline.Count; i++)
            graphics.Line(Point(item.ProposedCenterline[i - 1], factor), Point(item.ProposedCenterline[i], factor));
    }

    private static void DrawArrow(Graphics graphics, ClashPreviewItem item, double factor)
    {
        if (item.OriginalBounds == null || item.ProposedBounds == null || item.Translation == null) return;
        var from = item.OriginalBounds.Center();
        var to = item.ProposedBounds.Center();
        graphics.Line(Point(from, factor), Point(to, factor));
        var length = Math.Sqrt(item.Translation.X * item.Translation.X + item.Translation.Y * item.Translation.Y + item.Translation.Z * item.Translation.Z);
        if (length <= 0) return;
        var size = Math.Min(100, length / 5);
        var x = item.Translation.X / length;
        var y = item.Translation.Y / length;
        var z = item.Translation.Z / length;
        var left = new ClashPointMillimeters { X = to.X - x * size - y * size / 2, Y = to.Y - y * size + x * size / 2, Z = to.Z - z * size };
        var right = new ClashPointMillimeters { X = to.X - x * size + y * size / 2, Y = to.Y - y * size - x * size / 2, Z = to.Z - z * size };
        graphics.Line(Point(to, factor), Point(left, factor));
        graphics.Line(Point(to, factor), Point(right, factor));
    }

    private static Point3D Point(ClashPointMillimeters point, double factor) =>
        new Point3D(point.X * factor, point.Y * factor, point.Z * factor);
}
