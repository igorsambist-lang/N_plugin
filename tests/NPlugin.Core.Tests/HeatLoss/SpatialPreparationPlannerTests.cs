using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class SpatialPreparationPlannerTests
{
    [Fact]
    public void Пересечение_Прямоугольников_ТочнаяПлощадь()
    {
        var first = Rectangle(0, 0, 10, 10);
        var second = Rectangle(5, 2, 15, 8);

        Assert.Equal(30.0, PlanarPolygonGeometry.IntersectionArea(first, second), 8);
    }

    [Fact]
    public void Пересечение_ВнутреннийКонтур_НеУчитываетсяКакПлощадь()
    {
        var first = RectangleWithHole();
        var second = Rectangle(0, 0, 10, 10);

        Assert.Equal(96.0, PlanarPolygonGeometry.Area(first), 8);
        Assert.Equal(96.0, PlanarPolygonGeometry.IntersectionArea(first, second), 8);
        Assert.Equal(0.0, PlanarPolygonGeometry.IntersectionArea(first, Rectangle(4, 4, 6, 6)), 8);
        Assert.Equal(24.0, PlanarPolygonGeometry.IntersectionArea(first, Rectangle(0, 0, 5, 5)), 8);
    }

    [Fact]
    public void Пересечение_ТреугольникИНевыпуклыйКонтур_БезПотериУчастков()
    {
        var triangle = new PlanarPolygon
        {
            Loops = new List<PlanarLoop>
            {
                Loop(false, new PlanarPoint(0, 0), new PlanarPoint(4, 0), new PlanarPoint(0, 4)),
            },
        };
        var concave = new PlanarPolygon
        {
            Loops = new List<PlanarLoop>
            {
                Loop(false, new PlanarPoint(0, 0), new PlanarPoint(4, 0), new PlanarPoint(4, 1),
                    new PlanarPoint(1, 1), new PlanarPoint(1, 4), new PlanarPoint(0, 4)),
            },
        };

        Assert.Equal(1.0, PlanarPolygonGeometry.IntersectionArea(triangle, Rectangle(0, 0, 1, 1)), 8);
        Assert.Equal(7.0, PlanarPolygonGeometry.IntersectionArea(triangle, Rectangle(0, 0, 3, 3)), 8);
        Assert.Equal(7.0, PlanarPolygonGeometry.Area(concave), 8);
        Assert.Equal(7.0, PlanarPolygonGeometry.IntersectionArea(concave, Rectangle(0, 0, 4, 4)), 8);
        Assert.Equal(0.0, PlanarPolygonGeometry.IntersectionArea(concave, Rectangle(1, 1, 4, 4)), 8);
    }

    [Fact]
    public void СовпадающаяГеометрия_СоздаётПаруБезОпераций()
    {
        var room = Room("r1");
        var space = Space("s1");

        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { space });

        Assert.Single(plan.Matches);
        Assert.Empty(plan.Operations);
        Assert.Equal("r1", plan.Bindings.Single().RoomId);
        Assert.Equal("s1", plan.Bindings.Single().SpaceId);
    }

    [Fact]
    public void ДругойЭтаж_НеИспользуетсяКакЗапаснойВариант()
    {
        var room = Room("r1");
        var space = Space("s1");
        space.ZMin = 4;
        space.ZMax = 7;
        space.LevelId = "level-2";

        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { space });

        Assert.Empty(plan.Matches);
        Assert.DoesNotContain(plan.Operations, operation => operation.Kind == SpacePreparationOperationKind.CreateSpace);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.VerticalMismatch);
    }

    [Fact]
    public void ДругаяФаза_НеСопоставляетсяИНеСоздаётДубликат()
    {
        var room = Room("r1");
        var space = Space("s1");
        space.PhaseId = "other-phase";
        space.PhaseName = "Existing";

        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { space });

        Assert.Empty(plan.Matches);
        Assert.DoesNotContain(plan.Operations, operation => operation.Kind == SpacePreparationOperationKind.CreateSpace);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.PhaseMismatch);
    }

    [Fact]
    public void ДваПересекающихсяПространства_НеоднозначностьБезАвтовыбора()
    {
        var room = Room("r1");
        var first = Space("s1");
        var second = Space("s2");

        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { first, second });

        Assert.Empty(plan.Matches);
        Assert.Empty(plan.Operations);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.AmbiguousMatch);
    }

    [Fact]
    public void МалоеПересечение_НеПривязываетсяПоБлижайшейТочке()
    {
        var room = Room("r1");
        var space = Space("s1");
        space.Boundary = Rectangle(9.5, 0, 19.5, 10);
        space.Location = new PlanarPoint(14.5, 5);

        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { space });

        Assert.Empty(plan.Matches);
        Assert.Empty(plan.Operations);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.InsufficientOverlap);
    }

    [Fact]
    public void ОтсутствующееПространство_ОднаЦелеваяОперацияNewSpace()
    {
        var room = Room("r1");
        room.Number = "101";
        room.Name = "Кухня";

        var plan = SpatialPreparationPlanner.Build(new[] { room }, Array.Empty<SpatialElementSnapshot>());

        var operation = Assert.Single(plan.Operations);
        Assert.Equal(SpacePreparationOperationKind.CreateSpace, operation.Kind);
        Assert.Equal("host-level", operation.HostLevelId);
        Assert.Equal("host-phase", operation.HostPhaseId);
        Assert.Equal("101", operation.RoomNumber);
        Assert.Equal(5, operation.LocationX);
    }

    [Fact]
    public void БезОднозначногоУровняХоста_СозданиеЗаблокировано()
    {
        var room = Room("r1");
        room.HostLevelId = null;

        var plan = SpatialPreparationPlanner.Build(new[] { room }, Array.Empty<SpatialElementSnapshot>());

        Assert.Empty(plan.Operations);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.MissingHostLevel);
    }

    [Fact]
    public void РасхождениеИмени_ТолькоПредпросмотрОбновления()
    {
        var room = Room("r1");
        var space = Space("s1");
        space.Number = "old";
        space.Name = "Старое имя";

        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { space });

        var operation = Assert.Single(plan.Operations);
        Assert.Equal(SpacePreparationOperationKind.UpdateIdentity, operation.Kind);
        Assert.Equal("old", operation.ExpectedSpaceNumber);
        Assert.Equal("1", operation.RoomNumber);
    }

    [Fact]
    public void РучнаяСвязь_ПоддерживаетОдинКМногимИМногиеКОдному()
    {
        var firstRoom = Room("r1");
        var secondRoom = Room("r2");
        secondRoom.Number = "2";
        var firstSpace = Space("s1");
        var secondSpace = Space("s2");
        var bindings = new[]
        {
            Manual(firstRoom, firstSpace),
            Manual(firstRoom, secondSpace),
            Manual(secondRoom, firstSpace),
        };

        var plan = SpatialPreparationPlanner.Build(new[] { firstRoom, secondRoom }, new[] { firstSpace, secondSpace }, bindings);

        Assert.Equal(3, plan.Matches.Count);
        Assert.All(plan.Matches, match => Assert.True(match.IsManual));
        Assert.DoesNotContain(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.SpaceWithoutRoom);
    }

    [Fact]
    public void НоваяРучнаяСвязь_СохраняетПровереннуюАвтоматическуюДляГруппы1N()
    {
        var room = Room("r1");
        var firstSpace = Space("s1");
        var secondSpace = Space("s2");
        var automatic = Manual(room, firstSpace);
        automatic.IsManual = false;

        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { firstSpace, secondSpace },
            new[] { automatic, Manual(room, secondSpace) });

        Assert.Equal(2, plan.Matches.Count);
        Assert.Contains(plan.Matches, match => match.SpaceKey == firstSpace.Key && !match.IsManual);
        Assert.Contains(plan.Matches, match => match.SpaceKey == secondSpace.Key && match.IsManual);
    }

    [Fact]
    public void ПовторныйЗапуск_СохранённыеПарыНеСоздаютНовыхОпераций()
    {
        var room = Room("r1");
        var space = Space("s1");
        var first = SpatialPreparationPlanner.Build(new[] { room }, new[] { space });

        var repeated = SpatialPreparationPlanner.Build(new[] { room }, new[] { space }, first.Bindings);

        Assert.Single(repeated.Matches);
        Assert.Empty(repeated.Operations);
        Assert.Equal(first.Bindings.Single().RoomKey, repeated.Bindings.Single().RoomKey);
    }

    [Fact]
    public void ИзменениеГеометрии_РучнаяСвязьНеПерезаписываетсяАвтоматически()
    {
        var room = Room("r1");
        var space = Space("s1");
        var binding = Manual(room, space);
        SpatialElementFingerprint.Refresh(space);
        space.ZMax += 1;

        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { space }, new[] { binding });

        Assert.Empty(plan.Matches);
        Assert.Empty(plan.Operations);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.StaleManualBinding);
    }

    [Fact]
    public void ОдинаковыеНомера_НеЯвляютсяКлючами()
    {
        var firstRoom = Room("r1");
        var secondRoom = Room("r2");
        var firstSpace = Space("s1");
        var secondSpace = Space("s2");
        secondRoom.Boundary = Rectangle(20, 0, 30, 10);
        secondRoom.Location = new PlanarPoint(25, 5);
        secondSpace.Boundary = Rectangle(20, 0, 30, 10);
        secondSpace.Location = new PlanarPoint(25, 5);

        var plan = SpatialPreparationPlanner.Build(new[] { firstRoom, secondRoom }, new[] { firstSpace, secondSpace });

        Assert.Equal(2, plan.Matches.Count);
        Assert.NotEqual(firstRoom.Key, secondRoom.Key);
        Assert.Equal(2, plan.Bindings.Select(binding => binding.SpaceKey).Distinct().Count());
    }

    [Fact]
    public void ПространствоБезПомещения_СохраняетсяБезОперацииУдаления()
    {
        var plan = SpatialPreparationPlanner.Build(Array.Empty<SpatialElementSnapshot>(), new[] { Space("s1") });

        Assert.Empty(plan.Operations);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.SpaceWithoutRoom);
    }

    [Fact]
    public void ПрименениеВыбранныхОпераций_СнятаяОперацияНеДобавляетсяДляРучнойСвязи()
    {
        var room = Room("r1");
        var space = Space("s1");
        space.Number = "old";
        space.Name = "Старое имя";
        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { space }, new[] { Manual(room, space) });
        var operation = Assert.Single(plan.Operations);

        var noneSelected = SpatialPreparationPlanner.SelectOperations(plan, Array.Empty<string>());
        var selected = SpatialPreparationPlanner.SelectOperations(plan, new[] { operation.OperationId });

        Assert.Empty(noneSelected);
        Assert.Equal(operation.OperationId, Assert.Single(selected).OperationId);
    }

    [Fact]
    public void ПустыеRoomИSpace_ПолучаютРаздельныеДиагностикиБезУдаления()
    {
        var unplacedRoom = Room("r-unplaced");
        unplacedRoom.IsPlaced = false;
        unplacedRoom.Location = null;
        unplacedRoom.HasVolume = false;
        unplacedRoom.Boundary = new PlanarPolygon();
        var unplacedSpace = Space("s-unplaced");
        unplacedSpace.IsPlaced = false;
        unplacedSpace.Location = null;
        unplacedSpace.HasVolume = false;
        unplacedSpace.Boundary = new PlanarPolygon();
        var spaceWithoutBoundary = Space("s-open");
        spaceWithoutBoundary.HasVolume = false;
        spaceWithoutBoundary.Boundary = new PlanarPolygon();
        var userSpace = Space("s-user");
        userSpace.Boundary = Rectangle(20, 0, 30, 10);
        userSpace.Location = new PlanarPoint(25, 5);

        var plan = SpatialPreparationPlanner.Build(
            new[] { unplacedRoom },
            new[] { unplacedSpace, spaceWithoutBoundary, userSpace });

        Assert.Empty(plan.Operations);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.UnplacedRoom);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.RoomWithoutVolume);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.UnplacedSpace);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.SpaceWithoutBoundary);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.SpaceWithoutVolume);
        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == SpacePreparationDiagnosticCode.SpaceWithoutRoom
            && diagnostic.SpaceKey == userSpace.Key);
    }

    [Fact]
    public void ЭкземплярыОднойСвязи_РазличаютсяВКлючеНезависимоОтUniqueId()
    {
        var first = SpatialElementKey.Create("document", "link-a", "same-room", "phase");
        var second = SpatialElementKey.Create("document", "link-b", "same-room", "phase");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void СлабоеКасаниеПоКраюНеБлокируетОднозначнуюПару()
    {
        var room = Room("r1");
        var space = Space("s1");
        var sliver = Space("s2");
        sliver.Boundary = Rectangle(9.997, 0, 20, 10);
        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { space, sliver });
        Assert.Equal(space.Key, Assert.Single(plan.Matches).SpaceKey);
    }

    [Fact]
    public void НезависимыйЭтажНеБлокируетСозданиеНаДругойПодтверждённойОтметке()
    {
        var room = Room("r1");
        var existing = Space("s1");
        room.HostLevelId = "level-1";
        existing.LevelId = "level-2";
        existing.LevelElevation = 4;
        existing.ZMin = 4;
        existing.ZMax = 7;
        var plan = SpatialPreparationPlanner.Build(new[] { room }, new[] { existing });
        Assert.Equal(SpacePreparationOperationKind.CreateSpace, Assert.Single(plan.Operations).Kind);
    }

    private static SpaceBindingRecord Manual(SpatialElementSnapshot room, SpatialElementSnapshot space)
    {
        SpatialElementFingerprint.Refresh(room);
        SpatialElementFingerprint.Refresh(space);
        return new SpaceBindingRecord
        {
            RoomKey = room.Key,
            SpaceKey = space.Key,
            RoomId = room.UniqueId,
            SpaceId = space.UniqueId,
            IsManual = true,
            RoomGeometryHash = room.GeometryHash,
            SpaceGeometryHash = space.GeometryHash,
        };
    }

    private static SpatialElementSnapshot Room(string id) => Element(id, "room");
    private static SpatialElementSnapshot Space(string id) => Element(id, "space");

    private static SpatialElementSnapshot Element(string id, string prefix)
    {
        return new SpatialElementSnapshot
        {
            Key = SpatialElementKey.Create("document", "link", id, "phase"),
            UniqueId = id,
            PhaseId = "phase",
            PhaseName = "New Construction",
            LevelId = "level",
            LevelName = "Level 1",
            ZMin = 0,
            ZMax = 3,
            Area = 100,
            Volume = 300,
            IsPlaced = true,
            HasVolume = true,
            Number = "1",
            Name = "Помещение",
            Boundary = Rectangle(0, 0, 10, 10),
            Location = new PlanarPoint(5, 5),
            HostLevelId = "host-level",
            HostLevelName = "Level 1",
            HostPhaseId = "host-phase",
            HostPhaseName = "New Construction",
        };
    }

    private static PlanarPolygon Rectangle(double minX, double minY, double maxX, double maxY)
    {
        return new PlanarPolygon
        {
            Loops = new List<PlanarLoop>
            {
                Loop(false, new PlanarPoint(minX, minY), new PlanarPoint(maxX, minY), new PlanarPoint(maxX, maxY), new PlanarPoint(minX, maxY)),
            },
        };
    }

    private static PlanarPolygon RectangleWithHole()
    {
        var polygon = Rectangle(0, 0, 10, 10);
        polygon.Loops.Add(Loop(true, new PlanarPoint(4, 4), new PlanarPoint(6, 4), new PlanarPoint(6, 6), new PlanarPoint(4, 6)));
        return polygon;
    }

    private static PlanarLoop Loop(bool hole, params PlanarPoint[] points)
    {
        return new PlanarLoop { IsHole = hole, Points = points.ToList() };
    }
}
