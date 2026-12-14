namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Результат классификации конструкции по правилу перепада температур (ТЗ п. 3.7).</summary>
public enum ConstructionClass
{
    /// <summary>Наружная ограждающая (граничит с наружным воздухом).</summary>
    Exterior,

    /// <summary>Внутренняя конструкция (перепад ≤ порога): учитывается для обоих помещений.</summary>
    Interior,

    /// <summary>Перепад &gt; порога: учитывается как ограждающая для более тёплого помещения.</summary>
    ForWarmerRoom,

    /// <summary>Нет смежного пространства или не заполнена температура — требует проверки.</summary>
    RequiresCheck,
}

/// <summary>Вид ограждающей конструкции в эталонном перечне типов (ТЗ п. 3.5.2).</summary>
public enum ConstructionKind
{
    Wall,
    Roof,
    Floor,
    InteriorWall,
    Window,
    Skylight,
    Door,
    Gate,
    GroundFloor,
    GroundWall,
}
