using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Один сектор румбов: начальный азимут (конец — начало следующего сектора по часовой).</summary>
public class Sector
{
    public Rumb Rumb { get; set; }

    /// <summary>Азимут начала сектора, градусы [0, 360). Азимут, попавший точно на границу,
    /// относится к сектору по часовой стрелке (ТЗ п. 3.8.6).</summary>
    public double Start { get; set; }

    /// <summary>Сектор правился вручную и отвязан от опорного азимута (ТЗ п. 3.8.5).</summary>
    public bool IsManual { get; set; }
}

/// <summary>Таблица 8 секторов румбов; опорное «С» по умолчанию 0° (вертикально вверх), сектора по 45° (ТЗ п. 3.8.4).</summary>
public class SectorTable
{
    /// <summary>Опорный азимут «С», градусы.</summary>
    public double BaseAzimuth { get; set; }

    public List<Sector> Sectors { get; set; }

    public SectorTable()
    {
        BaseAzimuth = 0.0;
        Sectors = CreateStandardSectors(0.0);
    }

    public static SectorTable CreateStandard(double baseAzimuth)
    {
        return new SectorTable { BaseAzimuth = Normalize(baseAzimuth), Sectors = CreateStandardSectors(baseAzimuth) };
    }

    /// <summary>Сдвиг опорного азимута: все не ручные сектора смещаются синхронно (ТЗ п. 3.8.4).</summary>
    public void SetBase(double baseAzimuth)
    {
        BaseAzimuth = Normalize(baseAzimuth);
        for (var i = 0; i < Sectors.Count; i++)
        {
            if (Sectors[i].IsManual)
                continue;
            Sectors[i].Start = Normalize(BaseAzimuth - 22.5 + i * 45.0);
        }
    }

    /// <summary>Ручная правка начала отдельного сектора — сектор отвязывается от опорного угла.</summary>
    public void SetSectorStart(Rumb rumb, double start)
    {
        var sector = Find(rumb);
        sector.Start = Normalize(start);
        sector.IsManual = true;
    }

    /// <summary>Сброс к стандарту: «С» вверх (0°), равные сектора по 45° (ТЗ п. 3.8.5).</summary>
    public void ResetToStandard()
    {
        foreach (var sector in Sectors)
            sector.IsManual = false;
        SetBase(0.0);
    }

    public int GetSectorIndex(double azimuth)
    {
        azimuth = Normalize(azimuth);
        var fallback = 0;
        var fallbackExcess = double.MaxValue;
        for (var i = 0; i < Sectors.Count; i++)
        {
            var start = Normalize(Sectors[i].Start);
            var span = ClockwiseDistance(start, NextStart(i));
            if (span == 0.0)
                span = 360.0;
            var offset = ClockwiseDistance(start, azimuth);
            if (offset == 0.0 || offset < span - 1e-9)
                return i;

            var excess = offset - span;
            if (excess >= 0.0 && excess < fallbackExcess)
            {
                fallbackExcess = excess;
                fallback = i;
            }
        }

        return fallback;
    }

    public Rumb GetRumb(double azimuth)
    {
        return Sectors[GetSectorIndex(azimuth)].Rumb;
    }

    private Sector Find(Rumb rumb)
    {
        foreach (var sector in Sectors)
        {
            if (sector.Rumb == rumb)
                return sector;
        }

        throw new ArgumentException("Сектор не найден: " + rumb, nameof(rumb));
    }

    /// <summary>Ближайший начальный азимут следующего сектора по часовой стрелке.</summary>
    private double NextStart(int index)
    {
        var start = Normalize(Sectors[index].Start);
        double best = double.MaxValue;
        for (var j = 0; j < Sectors.Count; j++)
        {
            if (j == index)
                continue;
            var span = ClockwiseDistance(start, Normalize(Sectors[j].Start));
            if (span < best)
                best = span;
        }

        return best == double.MaxValue ? start + 360.0 : start + best;
    }

    private static List<Sector> CreateStandardSectors(double baseAzimuth)
    {
        var sectors = new List<Sector>(8);
        for (var i = 0; i < 8; i++)
        {
            sectors.Add(new Sector
            {
                Rumb = (Rumb)i,
                Start = Normalize(baseAzimuth - 22.5 + i * 45.0),
                IsManual = false,
            });
        }

        return sectors;
    }

    private static double Normalize(double azimuth)
    {
        var result = azimuth % 360.0;
        if (result < 0.0)
            result += 360.0;
        return result;
    }

    /// <summary>Угловое расстояние от from до to по часовой стрелке, градусы [0, 360).</summary>
    private static double ClockwiseDistance(double from, double to)
    {
        return Normalize(to - from);
    }
}
