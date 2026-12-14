using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Проверки модели. Вход собирает адаптер Revit; каждое замечание содержит id элемента
/// для «Показать в модели». Нормы: СП 7.13130.2013 п. 6.2, 7.1; СП 41-101-95 п. 2.15, 2.16;
/// СП 60.13330 прил. И, Л; правила курса по скоростям.
/// </summary>
public static class ProjectChecks
{
    public class Finding
    {
        public string Level;     // 'error' | 'warn' | 'info'
        public string Code;
        public string Text;
        public string Id;
        public string Room;
        public string System;
        public List<string> Ids;
    }

    public class RoomCheck
    {
        public string Id;
        public string Name;
        public string Number;
        public string Apartment;
        public string Level;
        public double Q, Qdev;
        public double? SupReq, ExhReq;
        public double Sup, Exh;
        public bool NoHeat;
        public bool IsItp;
        public double ItpLength, ItpDistExit, ItpExitsOutside, ItpExitsTotal;
    }

    public class DuctCheck
    {
        public string Id;
        public string System;
        public double V;
        public double Vmax;
        public string Kind;      // 'main' | 'branch' | 'terminal' | ...
    }

    public class PipeCheck
    {
        public string Id;
        public string System;
        public double V;
        public double? Vmax;
    }

    public class SystemCheck
    {
        public string Id;
        public string Name;
        public string Kind;      // 'vent' | 'smoke' | 'smokeSupply'
        public List<string> FireComps = new List<string>();
        public bool ForStairs;
        public bool ForAtrium;
    }

    public class CrossingCheck
    {
        public string Id;
        public string System;
        public bool IsFireWall;
        public bool HasDamper;
    }

    public class ModelInput
    {
        public List<RoomCheck> Rooms = new List<RoomCheck>();
        public List<DuctCheck> Ducts = new List<DuctCheck>();
        public List<PipeCheck> Pipes = new List<PipeCheck>();
        public List<SystemCheck> Systems = new List<SystemCheck>();
        public List<CrossingCheck> Crossings = new List<CrossingCheck>();
    }

    public class CheckResult
    {
        public List<Finding> Items = new List<Finding>();
        public Dictionary<string, int> Count = new Dictionary<string, int> { ["error"] = 0, ["warn"] = 0, ["info"] = 0 };
    }

    /// <summary>Запуск проверок модели.</summary>
    public static CheckResult Run(ModelInput m, double qTol = 0.05, double airTol = 0.05, string balanceBy = "apartment")
    {
        m = m ?? new ModelInput();
        var outp = new CheckResult();
        void Add(string level, string code, string text, string id, string room = null, string system = null, List<string> ids = null)
        {
            outp.Items.Add(new Finding { Level = level, Code = code, Text = text, Id = id, Room = room, System = system, Ids = ids });
            outp.Count[level] = outp.Count.TryGetValue(level, out var c) ? c + 1 : 1;
        }

        var rooms = m.Rooms ?? new List<RoomCheck>();
        foreach (var r in rooms)
        {
            var nm = (string.IsNullOrEmpty(r.Number) ? string.Empty : r.Number + " ") + (r.Name ?? string.Empty);
            if (!r.NoHeat && r.Q > 0 && r.Qdev <= 0)
                Add("error", "heat.none", "Нет отопительного прибора, теплопотери " + Math.Round(r.Q) + " Вт", r.Id, nm);
            else if (!r.NoHeat && r.Q > 0 && r.Qdev < r.Q * (1 - qTol))
                Add("warn", "heat.low", "Мощность приборов " + Math.Round(r.Qdev) + " Вт меньше теплопотерь " + Math.Round(r.Q) + " Вт", r.Id, nm);
            if ((r.ExhReq ?? 0) > 0 && r.Exh < r.ExhReq.Value * (1 - airTol))
                Add("error", "air.exh", "Вытяжка " + Math.Round(r.Exh) + " м³/ч меньше требуемой " + Math.Round(r.ExhReq.Value) + " м³/ч", r.Id, nm);
            if ((r.SupReq ?? 0) > 0 && r.Sup < r.SupReq.Value * (1 - airTol))
                Add("error", "air.sup", "Приток " + Math.Round(r.Sup) + " м³/ч меньше требуемого " + Math.Round(r.SupReq.Value) + " м³/ч", r.Id, nm);
            if (r.IsItp)
            {
                if (r.ItpDistExit > 12)
                    Add("warn", "itp.dist", "ИТП дальше 12 м от выхода из здания (" + OvMath.Round(r.ItpDistExit, 1) + " м), СП 41-101-95 п. 2.15", r.Id, nm);
                if (r.ItpLength > 12 && (r.ItpExitsTotal < 2 || r.ItpExitsOutside < 1))
                    Add("error", "itp.exits", "Длина ИТП " + OvMath.Round(r.ItpLength, 1) + " м > 12 м: нужно два выхода, один непосредственно наружу (СП 41-101-95 п. 2.16)", r.Id, nm);
                else if (r.ItpLength <= 12 && r.ItpDistExit > 12 && r.ItpExitsOutside < 1)
                    Add("error", "itp.exits", "ИТП дальше 12 м от выхода: нужен самостоятельный выход наружу (СП 41-101-95 п. 2.16)", r.Id, nm);
            }
        }

        /* Баланс воздуха по квартире / этажу */
        if (!string.IsNullOrEmpty(balanceBy))
        {
            var grp = new Dictionary<string, (double Sup, double Exh, List<string> Ids)>();
            var keys = new List<string>();
            foreach (var r in rooms)
            {
                var k = balanceBy == "apartment" ? r.Apartment : balanceBy == "level" ? r.Level : null;
                if (string.IsNullOrEmpty(k)) continue;
                if (!grp.TryGetValue(k, out var g))
                {
                    grp[k] = g = (0, 0, new List<string>());
                    keys.Add(k);
                }
                grp[k] = (g.Sup + r.Sup, g.Exh + r.Exh, g.Ids);
                g.Ids.Add(r.Id);
            }
            foreach (var k in keys)
            {
                var g = grp[k];
                var mx = Math.Max(g.Sup, g.Exh);
                if (mx > 0 && g.Sup > 0 && Math.Abs(g.Sup - g.Exh) > airTol * mx)
                    Add("warn", "air.balance", (balanceBy == "apartment" ? "Квартира " : "Группа ") + k
                        + ": приток " + Math.Round(g.Sup) + ", вытяжка " + Math.Round(g.Exh) + " м³/ч", g.Ids[0], ids: g.Ids);
            }
        }

        foreach (var d in m.Ducts ?? new List<DuctCheck>())
        {
            double vm;
            if (d.Vmax != 0) vm = d.Vmax;
            else if (d.Kind == "main") vm = DesignNorms.CourseDuctV.Main;
            else if (d.Kind == "branch") vm = DesignNorms.CourseDuctV.Branch;
            else if (d.Kind == "terminal") vm = DesignNorms.CourseDuctV.Terminal;
            else vm = 0;
            if (vm > 0 && d.V > vm + 1e-6)
                Add("warn", "duct.v", "Скорость в воздуховоде " + OvMath.Round(d.V, 2) + " м/с > " + vm + " м/с (система " + (d.System ?? "-") + ")", d.Id);
        }

        foreach (var p in m.Pipes ?? new List<PipeCheck>())
        {
            var pv = p.Vmax ?? 1.5;
            if (p.V > pv + 1e-6)
                Add("warn", "pipe.v", "Скорость воды " + OvMath.Round(p.V, 2) + " м/с > " + pv + " м/с (СП 60, прил. И), система " + (p.System ?? "-"), p.Id);
        }

        foreach (var s in m.Systems ?? new List<SystemCheck>())
        {
            var fc = s.FireComps ?? new List<string>();
            if (fc.Count > 1)
            {
                if (s.Kind == "vent")
                    Add("error", "fire.vent", "Система " + s.Name + " обслуживает несколько пожарных отсеков (" + string.Join(", ", fc) + "): СП 7.13130.2013 п. 6.2", s.Id, system: s.Name);
                else if (s.Kind == "smoke" && !s.ForAtrium)
                    Add("error", "fire.smoke", "Система " + s.Name + " противодымной вентиляции обслуживает несколько отсеков: СП 7.13130.2013 п. 7.1", s.Id, system: s.Name);
                else if (s.Kind == "smokeSupply" && !s.ForStairs)
                    Add("error", "fire.smoke", "Система " + s.Name + " приточной противодымной вентиляции обслуживает несколько отсеков (кроме ЛК и лифтовых шахт): СП 7.13130.2013 п. 7.1", s.Id, system: s.Name);
            }
        }

        foreach (var cr in m.Crossings ?? new List<CrossingCheck>())
            if (cr.IsFireWall && !cr.HasDamper)
                Add("error", "fire.damper", "Воздуховод системы " + (cr.System ?? "-") + " пересекает противопожарную преграду без противопожарного клапана (СП 7.13130.2013, раздел 6)", cr.Id);

        return outp;
    }
}
