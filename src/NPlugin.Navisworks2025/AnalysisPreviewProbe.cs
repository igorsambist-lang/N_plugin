using System;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;

namespace NPlugin.Navisworks2025;

public sealed partial class ClashAutomationAddIn
{
    private static int ExecutePreviewRenderProbe(NavisworksAdapterRequest request, NavisworksAdapterResponse response)
    {
        VerifyExpectedNwfHash(request);
        var document = Application.ActiveDocument;
        document.Clear();
        if (!TryOpenWorkingNwf(document, request, request.WorkingNwfPath)) throw new IOException("NWF preview не открывается.");
        VerifyModelFiles(document, request);
        if (!string.IsNullOrWhiteSpace(request.PreviewSourcePath))
            Environment.SetEnvironmentVariable("NPLUGIN_PREVIEW_PATH", request.PreviewSourcePath, EnvironmentVariableTarget.Process);
        var previewPath = ClashPreviewPath.Current();
        var preview = Json.Deserialize<ClashPreviewDocument>(File.ReadAllText(previewPath));
        if (preview?.Item?.OriginalBounds == null || preview.Item.ProposedBounds == null) throw new InvalidDataException("Нет активного preview для probe.");
        var record = Application.Plugins.FindPlugin("NPlugin.ClashAnalysisPreview.NPLG") as RenderPluginRecord;
        if (record == null || record.LoadPlugin() == null) throw new InvalidOperationException("RenderPlugin NPlugin.ClashAnalysisPreview.NPLG не загружен.");

        var factor = UnitConversion.ScaleFactor(Units.Millimeters, document.Units);
        var min = preview.Item.OriginalBounds.Min;
        var max = preview.Item.ProposedBounds.Max;
        using (var camera = document.CurrentViewpoint.CreateCopy())
        {
            camera.ZoomBox(new BoundingBox3D(new Point3D(min.X * factor, min.Y * factor, min.Z * factor),
                new Point3D(max.X * factor, max.Y * factor, max.Z * factor)));
            document.ActiveView.CopyViewpointFrom(camera, ViewChange.JumpCut);
        }
        ClashPreviewRenderPlugin.ClearForProbe();
        SaveImage(document.ActiveView, request.PreviewBaselineImagePath);
        ClashPreviewRenderPlugin.ReloadForProbe(document);
        document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.OverlayRender);
        SaveImage(document.ActiveView, request.PreviewImagePath);

        var changed = !File.ReadAllBytes(request.PreviewBaselineImagePath).SequenceEqual(File.ReadAllBytes(request.PreviewImagePath));
        response.UpdateVerified = changed;
        response.WorkingNwfPath = request.WorkingNwfPath;
        response.Succeeded = changed;
        response.Error = changed ? "" : "Baseline и overlay PNG совпали; RenderPlugin не подтвердил визуальное изменение.";
        response.Warnings.Add(changed
            ? "RenderPlugin подтверждён различием baseline/overlay PNG при одинаковой камере; NWF не сохранялся."
            : "Overlay не подтверждён.");
        SaveResponse(request, response);
        return changed ? 0 : 2;
    }

    private static void SaveImage(View view, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using (var image = view.GenerateImage(ImageGenerationStyle.Scene, 800, 600, false))
        {
            if (image == null) throw new InvalidOperationException("Manage не сформировал PNG preview.");
            image.Save(path, ImageFormat.Png);
        }
    }
}
