using System;
using System.Collections.Generic;
using System.IO;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class RevitTopologyMergerTests
{
    [Fact]
    public void Sidecar_MatchingRvtHashAndExportTime_EnablesRevisionVerified()
    {
        var snapshot = Snapshot("R1", "rev1");
        var geometry = Geometry();
        var sidecar = Sidecar("R1", "rev1", "hash-a", new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc));
        var configuration = Configuration("hash-a", new DateTime(2026, 12, 20, 11, 0, 0, DateTimeKind.Utc));

        RevitTopologyMerger.Apply(snapshot, geometry, sidecar, configuration);

        var element = geometry.Elements[0];
        Assert.True(element.RevisionVerified);
        Assert.True(element.ConnectorTopologyVerified);
        Assert.True(element.RoutingPreferencesVerified);
        Assert.Equal("Synthetic elbow", Assert.Single(element.PreferredFittingTypes));
        Assert.Equal(100, element.NominalDiameterMillimeters);
        Assert.Equal("Rectangular", element.ProfileShape);
        Assert.Equal(200, element.WidthMillimeters);
        Assert.Equal(100, element.HeightMillimeters);
        Assert.Equal(100, element.RoutingPrimarySizeMillimeters);
        Assert.Equal("NPlugin Routing Primary Size", element.SourceQuality["routingSize"]);
        Assert.Equal(0.2, element.FlowCubicMetersPerSecond);
        Assert.Equal(20, element.AirTemperatureCelsius);
        Assert.Equal("RevitSidecar", element.SourceQuality["aerodynamics"]);
        Assert.Equal(0.09, element.RoughnessMillimeters);
        Assert.False(element.IsFlexibleDuct);
        Assert.True(element.SystemCriticalPathVerified);
        Assert.Equal(1200, element.SystemCriticalPathPressureLossPascals);
        Assert.Equal("MEPSystem.GetCriticalPathSectionNumbers", element.SourceQuality["criticalPath"]);
        Assert.Equal(0.6, element.RoutingPreferences[0].LossCoefficient);
        Assert.Equal("RevitSidecar", element.SourceQuality["routingPreferences"]);
        var match = RoutingPreferenceEvaluator.MatchPrimarySize(element.RoutingPreferences, "Elbows", element.NominalDiameterMillimeters);
        Assert.Equal("Synthetic elbow", Assert.Single(match.MatchingRules).PartName);
        Assert.True(element.EndpointsAllowTranslation);
        Assert.True(element.IsStraightSegment);
        Assert.Equal("RevitSidecar", element.AxisSource);
        Assert.Equal("Verified", element.SourceQuality["revision"]);
        Assert.Equal(1000, element.SegmentEnd.X - element.SegmentStart.X);
        Assert.Equal("RevitSidecar", snapshot.Results[0].Record.ElementA.SourceQuality["topology"]);
    }

    [Fact]
    public void Sidecar_ChangedRvtOrWrongRun_CannotBeVerified()
    {
        var snapshot = Snapshot("R1", "rev1");
        var geometry = Geometry();
        var changed = Sidecar("R1", "rev1", "hash-b", new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc));

        RevitTopologyMerger.Apply(snapshot, geometry, changed, Configuration("hash-a", new DateTime(2026, 12, 20, 11, 0, 0, DateTimeKind.Utc)));

        Assert.False(geometry.Elements[0].RevisionVerified);
        Assert.Equal("Mismatch", geometry.Elements[0].SourceQuality["revision"]);
        Assert.Throws<InvalidDataException>(() => RevitTopologyMerger.Apply(snapshot, geometry, Sidecar("R2", "rev1", "hash-a", null), Configuration("hash-a", null)));
    }

    [Fact]
    public void GoldenTopologyExample_ReadsWithoutGrantingExecution()
    {
        var path = Locate("revit-topology.example.json");
        var sidecar = Json.Deserialize<RevitTopologySidecar>(File.ReadAllText(path));

        var record = Assert.Single(sidecar.Elements);
        Assert.Equal("Resolved", record.ResolutionQuality);
        Assert.True(record.ConnectorTopologyVerified);
        Assert.True(record.IsStraightSegment);
        Assert.Equal(1000, record.SegmentEnd.X - record.SegmentStart.X);
        Assert.Equal(2, record.Connectors.Count);
        Assert.Null(record.NominalDiameterMillimeters);
        Assert.Equal("Rectangular", record.ProfileShape);
        Assert.Equal(200, record.WidthMillimeters);
        Assert.Equal(100, record.HeightMillimeters);
        Assert.Equal(100, record.RoutingPrimarySizeMillimeters);
        Assert.Contains("project-defined", record.RoutingPrimarySizeSource);
        var preference = Assert.Single(record.RoutingPreferences);
        Assert.True(preference.CriteriaVerified);
        Assert.Equal(150, Assert.Single(preference.Criteria).MaximumSizeMillimeters);
        Assert.Equal(new[] { 45.0, 90.0 }, preference.SupportedAnglesDegrees);
        Assert.Contains("project-declared", preference.SupportedAnglesSource);
        Assert.Equal(0.6, preference.LossCoefficient);
        Assert.Contains("DuctLossMethodType.Coefficient", preference.LossCoefficientSource);
        Assert.Equal(0.2, record.FlowCubicMetersPerSecond);
        Assert.Equal(20, record.AirTemperatureCelsius);
        Assert.Equal(0.09, record.RoughnessMillimeters);
        Assert.False(record.IsFlexibleDuct);
        Assert.True(record.SystemCriticalPathVerified);
        Assert.Equal(1200, record.SystemCriticalPathPressureLossPascals);
        Assert.Contains("kgf/ft²", record.SystemCriticalPathSource);
        Assert.Contains("draft/2020-12", File.ReadAllText(Locate("revit-topology.schema.json")));
    }

    private static ClashAnalysisSnapshot Snapshot(string run, string revision) => new ClashAnalysisSnapshot
    {
        Manifest = new ClashAnalysisRunManifest { ProjectId = "P1", SourceRunId = run },
        Results = new List<AnalyticalResult>
        {
            new AnalyticalResult
            {
                Record = new ClashRecord
                {
                    Source = new ClashResultRecord { SourceRevision = revision },
                    ElementA = new ClashElementAnalysis { Identity = new ClashElementIdentity { ModelId = "M1", UniqueId = "element-1" } },
                },
            },
        },
    };

    private static AnalysisGeometrySnapshot Geometry() => new AnalysisGeometrySnapshot
    {
        Elements = new List<AnalysisGeometryElement>
        {
            new AnalysisGeometryElement
            {
                StableKey = "revit:M1::element-1",
                Identity = new ClashElementIdentity { ModelId = "M1", UniqueId = "element-1" },
            },
        },
    };

    private static RevitTopologySidecar Sidecar(string run, string revision, string hash, DateTime? writeTime) => new RevitTopologySidecar
    {
        ProjectId = "P1",
        SourceRunId = run,
        SourceRevision = revision,
        Elements = new List<RevitTopologyRecord>
        {
            new RevitTopologyRecord
            {
                ModelId = "M1",
                UniqueId = "element-1",
                ResolutionQuality = "Resolved",
                SourceFileSha256 = hash,
                SourceWriteTimeUtc = writeTime,
                IsStraightSegment = true,
                SegmentStart = new ClashPointMillimeters(),
                SegmentEnd = new ClashPointMillimeters { X = 1000 },
                ConnectorTopologyVerified = true,
                EndpointsAllowTranslation = true,
                NominalDiameterMillimeters = 100,
                ProfileShape = "Rectangular",
                WidthMillimeters = 200,
                HeightMillimeters = 100,
                RoutingPrimarySizeMillimeters = 100,
                RoutingPrimarySizeSource = "NPlugin Routing Primary Size",
                FlowCubicMetersPerSecond = 0.2,
                FlowSource = "RBS_DUCT_FLOW_PARAM",
                AirTemperatureCelsius = 20,
                AirTemperatureSource = "NPlugin Air Temperature Celsius",
                RoughnessMillimeters = 0.09,
                RoughnessSource = "DuctType roughness",
                IsFlexibleDuct = false,
                SystemCriticalPathVerified = true,
                SystemCriticalPathPressureLossPascals = 1200,
                SystemCriticalPathSource = "MEPSystem.GetCriticalPathSectionNumbers",
                RoutingPreferencesVerified = true,
                RoutingPreferences = new List<RoutingPreferenceRecord>
                {
                    new RoutingPreferenceRecord
                    {
                        GroupType = "Elbows",
                        PartName = "Synthetic elbow",
                        PartId = 42,
                        LossCoefficient = 0.6,
                        LossCoefficientSource = "ParameterTypeId.RbsLossCoefficient",
                        CriteriaVerified = true,
                        Criteria = new List<RoutingCriterionRecord>
                        {
                            new RoutingCriterionRecord { CriterionType = "PrimarySizeCriterion", RangeSemantics = "Explicit", MinimumSizeMillimeters = 50, MaximumSizeMillimeters = 150 },
                        },
                    },
                },
            },
        },
    };

    private static CoordinationTask Configuration(string hash, DateTime? exported) => new CoordinationTask
    {
        Models = new List<CoordinationModel>
        {
            new CoordinationModel { ModelId = "M1", RvtSha256 = hash, ExportedAtUtc = exported },
        },
    };

    private static string Locate(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, "contracts", name);
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException(name);
    }
}
