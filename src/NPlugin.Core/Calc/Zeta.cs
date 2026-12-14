using System;
using System.Collections.Generic;
using System.Text.Json;

namespace NPlugin.Core.Calc;

/// <summary>
/// Коэффициенты местных сопротивлений (КМС): вода (таблица курса), тройники и фитинги воздуховодов
/// по таблицам с двумерной интерполяцией, отводы по Идельчику, внезапные расширение/сужение.
/// </summary>
public static class Zeta
{
    /* Вода: таблица курса по DN 15/20/25/32/40 */
    public static readonly double[] WaterDn = { 15, 20, 25, 32, 40 };

    public class WaterZeta
    {
        public string Label;
        public double[] V;
        public string Src;
    }

    public static readonly Dictionary<string, WaterZeta> WaterTable = new Dictionary<string, WaterZeta>
    {
        ["tee_pass"] = new WaterZeta { Label = "Тройник на проход", V = new[] { 1.0, 1, 1, 1, 1 }, Src = "шаблон курса" },
        ["tee_branch"] = new WaterZeta { Label = "Тройник на ответвление", V = new[] { 1.5, 1.5, 1.5, 1.5, 1.5 }, Src = "справочное значение" },
        ["tee_counter"] = new WaterZeta { Label = "Тройник на противоток", V = new[] { 3.0, 3, 3, 3, 3 }, Src = "справочное значение" },
        ["cross_pass"] = new WaterZeta { Label = "Крестовина на проход", V = new[] { 2.0, 2, 2, 2, 2 }, Src = "справочное значение" },
        ["cross_branch"] = new WaterZeta { Label = "Крестовина на ответвление", V = new[] { 3.0, 3, 3, 3, 3 }, Src = "справочное значение" },
        ["valve"] = new WaterZeta { Label = "Вентиль обыкновенный", V = new[] { 16.0, 10, 9, 9, 8 }, Src = "шаблон курса" },
        ["elbow90"] = new WaterZeta { Label = "Отвод 90°", V = new[] { 0.8, 0.6, 0.5, 0.5, 0.4 }, Src = "шаблон курса" },
        ["control"] = new WaterZeta { Label = "Кран регулирующий", V = new[] { 3.5, 3, 3, 3, 3 }, Src = "шаблон курса (DN15–20), далее принято как DN20" },
        ["rad_ci"] = new WaterZeta { Label = "Радиатор чугунный", V = new[] { 1.3, 1.3, 1.3, 1.3, 1.3 }, Src = "шаблон курса" },
        ["ball"] = new WaterZeta { Label = "Кран шаровой полнопроходной", V = new[] { 0.5, 0.5, 0.5, 0.5, 0.5 }, Src = "справочное значение, уточнить по паспорту" },
        ["expand"] = new WaterZeta { Label = "Внезапное расширение", V = new[] { 1.0, 1, 1, 1, 1 }, Src = "справочное значение" },
        ["contract"] = new WaterZeta { Label = "Внезапное сужение", V = new[] { 0.5, 0.5, 0.5, 0.5, 0.5 }, Src = "справочное значение" }
    };

    public static double Water(string kind, double dnMm)
    {
        if (!WaterTable.TryGetValue(kind, out var t)) return 0;
        var idx = 0;
        for (var i = 0; i < WaterDn.Length; i++)
            if (dnMm >= WaterDn[i] - 0.5) idx = i;
        return t.V[idx];
    }

    /* Воздух: таблицы КМС (JSON-ресурс) */
    private static JsonDocument _t;

    private static JsonDocument T => _t ?? (_t = CalcData.ZetaAir);

    private static double Tab2(JsonElement tb, double x, double y)
    {
        var xs = ToDoubleArray(tb.GetProperty("x"));
        var ys = ToDoubleArray(tb.GetProperty("y"));
        var tEl = tb.GetProperty("t");
        var table = ToNullableMatrix(tEl);
        return OvMath.Interp2(xs, ys, table, x, y);
    }

    private static double Tab2(JsonElement tb, JsonElement ysEl, double x, double y)
    {
        var xs = ToDoubleArray(tb.GetProperty("x"));
        var ys = ToDoubleArray(ysEl);
        var table = ToNullableMatrix(tb.GetProperty("t"));
        return OvMath.Interp2(xs, ys, table, x, y);
    }

    /// <summary>Тройник воздуховода. mode: 'supply' | 'exhaust'; path: 'pass' | 'branch'.</summary>
    public static double Tee(string mode, string path, string shape, double loLc, double foFc, double fpFc)
    {
        var t = T.RootElement;
        loLc = OvMath.Clamp(loLc, 0.05, 0.95);
        if (mode == "supply")
        {
            if (path == "pass")
                return Tab2(t.GetProperty("supply").GetProperty("pass"), loLc, OvMath.Clamp(fpFc, 0.5, 1));
            var tb = t.GetProperty("supply").GetProperty(shape == "rect" ? "branchRect" : "branchRound");
            return Tab2(tb, loLc, foFc);
        }
        var tb2 = t.GetProperty("suction").GetProperty((path == "pass" ? "pass" : "branch") + (shape == "rect" ? "Rect" : "Round"));
        var gs = tb2.GetProperty("groups");
        var ysEl = tb2.GetProperty("y");
        var xs = new List<double>();
        var vs = new List<double>();
        foreach (var g in gs.EnumerateArray())
        {
            var v = Tab2(g, ysEl, OvMath.Clamp(loLc, 0.05, 0.8), foFc);
            if (!double.IsNaN(v)) { xs.Add(g.GetProperty("fp").GetDouble()); vs.Add(v); }
        }
        return xs.Count > 0 ? OvMath.Interp(xs, vs, OvMath.Clamp(fpFc, 0.5, 1)) : 0;
    }

    /// <summary>Отвод прямоугольный 90°: b — ширина, h — сторона поворота, мм.</summary>
    public static double ElbowRect(double b, double h) => Tab2(T.RootElement.GetProperty("other").GetProperty("elbowRect"), b, h);

    /// <summary>Отвод круглый: по Идельчику ζ = A1·B1 (A1 по углу, B1 по R/d).</summary>
    public static double ElbowRound(double angle, double rd)
    {
        var A = OvMath.Interp(new[] { 0.0, 20, 30, 45, 60, 75, 90, 110, 130, 150, 180 },
            new[] { 0.0, 0.31, 0.45, 0.6, 0.78, 0.9, 1.0, 1.13, 1.2, 1.28, 1.4 }, angle == 0 ? 90 : angle);
        var B = OvMath.Interp(new[] { 0.5, 0.6, 0.7, 0.8, 0.9, 1.0, 1.25, 1.5, 2.0, 4.0, 6.0 },
            new[] { 1.18, 0.77, 0.51, 0.37, 0.28, 0.21, 0.19, 0.17, 0.15, 0.11, 0.09 }, rd == 0 ? 1 : rd);
        return A * B;
    }

    /// <summary>Внезапное изменение сечения (к скорости в меньшем сечении): ratio = Fм/Fб.</summary>
    public static double Sudden(string type, double ratio)
    {
        var tb = T.RootElement.GetProperty("other").GetProperty("sudden");
        var xs = ToDoubleArray(tb.GetProperty("x"));
        var ys = ToDoubleArray(tb.GetProperty(type == "exp" ? "exp" : "con"));
        return OvMath.Interp(xs, ys, OvMath.Clamp(ratio, 0, 1));
    }

    public class AirZeta
    {
        public string Label;
        public double Z;
        public string Src;
    }

    public static readonly Dictionary<string, AirZeta> AirTable = new Dictionary<string, AirZeta>
    {
        ["grille_sup"] = new AirZeta { Label = "Решётка приточная", Z = 1.8, Src = "справочно, уточнить по каталогу производителя" },
        ["grille_exh"] = new AirZeta { Label = "Решётка вытяжная", Z = 2.0, Src = "справочно, уточнить по каталогу производителя" },
        ["louver"] = new AirZeta { Label = "Жалюзийная решётка наружная", Z = 2.5, Src = "справочно" },
        ["exit"] = new AirZeta { Label = "Выход из воздуховода (потеря выхода)", Z = 1.0, Src = "Идельчик" },
        ["entry"] = new AirZeta { Label = "Вход в воздуховод с острыми кромками", Z = 0.5, Src = "Идельчик" },
        ["umbrella"] = new AirZeta { Label = "Зонт над шахтой", Z = 1.3, Src = "справочно" },
        ["damper_open"] = new AirZeta { Label = "Клапан открытый", Z = 0.2, Src = "справочно" }
    };

    private static double[] ToDoubleArray(JsonElement el)
    {
        var arr = new double[el.GetArrayLength()];
        for (var i = 0; i < arr.Length; i++) arr[i] = el[i].GetDouble();
        return arr;
    }

    private static double?[][] ToNullableMatrix(JsonElement el)
    {
        var rows = new double?[el.GetArrayLength()][];
        for (var i = 0; i < rows.Length; i++)
        {
            var r = el[i];
            var row = new double?[r.GetArrayLength()];
            for (var j = 0; j < row.Length; j++)
                row[j] = r[j].ValueKind == JsonValueKind.Null ? (double?)null : r[j].GetDouble();
            rows[i] = row;
        }
        return rows;
    }
}
