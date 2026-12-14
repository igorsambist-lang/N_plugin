using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Нормативные таблицы и правила: СП 60.13330.2020 (прил. В, И, К, Л), СП 54.13330.2022 (табл. 7.1),
/// типовые температуры помещений (ГОСТ 30494), правила воздухообмена по ключевым словам.
/// </summary>
public static class DesignNorms
{
    /* СП 60, табл. И.1: допустимая скорость воды, м/с (шаровые краны / регулирующая арматура) */
    private static readonly double[] WaterVNoise = { 25, 30, 35, 40 };
    private static readonly double[] WaterVZeta = { 5, 10, 15, 20, 30 };
    private static readonly double[][] WaterVBall =
    {
        new[] { 1.5, 1.1, 0.9, 0.75, 0.6 },
        new[] { 1.5, 1.5, 1.2, 1.0, 0.85 },
        new[] { 1.5, 1.5, 1.5, 1.2, 1.0 },
        new[] { 1.5, 1.5, 1.5, 1.5, 1.3 }
    };
    private static readonly double[][] WaterVValve =
    {
        new[] { 1.5, 0.7, 0.55, 0.5, 0.4 },
        new[] { 1.5, 1.2, 1.0, 0.8, 0.65 },
        new[] { 1.5, 1.5, 1.1, 0.95, 0.8 },
        new[] { 1.5, 1.5, 1.5, 1.5, 1.2 }
    };

    /// <summary>Допустимая скорость воды, м/с (СП 60, табл. И.1).</summary>
    public static double WaterVmax(double noiseDbA, double sumZeta, bool valves)
    {
        var r = 0;
        var c = WaterVZeta.Length - 1;
        for (var i = 0; i < WaterVNoise.Length; i++) if (noiseDbA >= WaterVNoise[i]) r = i;
        for (var i = WaterVZeta.Length - 1; i >= 0; i--) if (sumZeta <= WaterVZeta[i]) c = i;
        return (valves ? WaterVValve : WaterVBall)[r][c];
    }

    /* СП 60, прил. Л.1–Л.4: рекомендуемые скорости воздуха [мин, макс], м/с */
    public static readonly Dictionary<string, Dictionary<string, double[]>> DuctV = new Dictionary<string, Dictionary<string, double[]>>
    {
        ["res"] = new Dictionary<string, double[]> { ["room"] = new[] { 1.5, 2.5 }, ["transit"] = new[] { 2.5, 3.5 }, ["shaft"] = new[] { 4.0, 5.0 } },
        ["pub"] = new Dictionary<string, double[]> { ["room"] = new[] { 1.5, 3.0 }, ["transit"] = new[] { 3.0, 4.0 }, ["shaft"] = new[] { 4.0, 6.0 } },
        ["natRes"] = new Dictionary<string, double[]> { ["satellite"] = new[] { 1.0, 1.5 }, ["collector"] = new[] { 1.5, 2.0 }, ["shaft"] = new[] { 0, 1.5 } },
        ["ind"] = new Dictionary<string, double[]> { ["natSupply"] = new[] { 0.5, 1.0 }, ["natExhaust"] = new[] { 0.5, 1.5 }, ["mechSupply"] = new[] { 4.0, 7.0 }, ["mechExhaust"] = new[] { 4.0, 8.0 } }
    };

    /// <summary>Правило эксперта курса: магистраль 6 м/с, ответвления 4 м/с, у воздухораспределителей 2 м/с.</summary>
    public static class CourseDuctV
    {
        public const double Main = 6, Branch = 4, Terminal = 2;
    }

    /// <summary>СП 60, прил. К.2: минимальная толщина стали воздуховодов (t ≤ 80 °C), мм.</summary>
    public static double DuctThickness(string shape, double size)
    {
        if (shape == "round")
        {
            if (size <= 200) return 0.5;
            if (size <= 450) return 0.6;
            if (size <= 800) return 0.7;
            if (size <= 1250) return 1.0;
            if (size <= 1600) return 1.2;
            return 1.4;
        }
        if (shape == "oval") { if (size <= 555) return 0.6; if (size <= 1015) return 0.7; return 0.9; }
        if (size <= 250) return 0.5;
        if (size <= 1000) return 0.7;
        return 0.9;
    }

    /* СП 60, прил. В, табл. В.1: наружный воздух на 1 человека, м³/ч [без естеств. проветривания, с ним] */
    public static readonly Dictionary<string, double[]> PerPerson = new Dictionary<string, double[]>
    {
        ["ind"] = new[] { 30.0, 60.0 },
        ["pub"] = new[] { 40.0, 60.0 },
        ["pubShort"] = new[] { 20.0, 20.0 },
        ["resLarge"] = new[] { 30.0, 45.0 }
    };

    /// <summary>Правило воздухообмена.</summary>
    public class AirRule
    {
        public string Id;
        public string[] Words;
        public string Type;      // 'flow' | 'fixture' | 'ach' | 'person' | 'area' | 'balance'
        public double? Sup;
        public double? Exh;
        public double? PerPerson;
        public double? AreaPerPerson;
        public string Src;
    }

    /// <summary>Правила воздухообмена по ключевым словам в имени помещения (СП 54.13330.2022 табл. 7.1, СП 60, таблица курса).</summary>
    public static readonly List<AirRule> AirRules = new List<AirRule>
    {
        new AirRule { Id = "kitchen_gas", Words = new[] { "кухня с газ", "газовая плита" }, Type = "flow", Exh = 100, Src = "СП 54.13330.2022, табл. 7.1" },
        new AirRule { Id = "kitchen", Words = new[] { "кухня", "кухня-ниша", "кухня-столовая" }, Type = "flow", Exh = 60, Src = "СП 54.13330.2022, табл. 7.1 (электроплита)" },
        new AirRule { Id = "bath", Words = new[] { "ванная", "душевая", "совмещенный санузел", "с/у", "санузел", "с.у." }, Type = "fixture", Exh = 50, Src = "СП 54.13330.2022, табл. 7.1" },
        new AirRule { Id = "wc", Words = new[] { "уборная", "туалет", "постирочная", "wc" }, Type = "fixture", Exh = 25, Src = "СП 54.13330.2022, табл. 7.1" },
        new AirRule { Id = "pantry", Words = new[] { "кладовая", "бельевая", "гардеробная" }, Type = "ach", Exh = 0.2, Src = "СП 54.13330.2022, табл. 7.1" },
        new AirRule { Id = "refuse", Words = new[] { "мусоросбор", "мусорокамера" }, Type = "ach", Exh = 1.0, Src = "СП 54.13330.2022, табл. 7.1" },
        new AirRule { Id = "pui", Words = new[] { "пуи", "уборочн", "лапомойка" }, Type = "fixture", Exh = 75, Src = "Таблица воздухообмена курса (75 м3/ч на прибор)" },
        new AirRule { Id = "stroller", Words = new[] { "колясочная", "велосипедн" }, Type = "ach", Sup = 1, Exh = 1, Src = "Таблица воздухообмена курса (1/1)" },
        new AirRule { Id = "tp", Words = new[] { "тп", "трансформатор", "электрощитов" }, Type = "ach", Sup = 1, Exh = 1, Src = "Таблица воздухообмена курса (1/1)" },
        new AirRule { Id = "office", Words = new[] { "офис", "кабинет", "нежилое", "охрана", "помещение охраны", "переговорн", "администрац" }, Type = "person", PerPerson = 60, AreaPerPerson = 6, Src = "СП 60.13330.2020, табл. В.1 (без естественного проветривания 60 м3/ч на чел.)" },
        new AirRule { Id = "corridor", Words = new[] { "коридор", "холл", "лифтовой холл", "вестибюль" }, Type = "balance", Src = "По балансу" },
        new AirRule { Id = "living", Words = new[] { "жилая", "спальня", "гостиная", "детская", "комната" }, Type = "area", Sup = 3, Src = "СП 60.13330.2020, табл. В.1 (3 м3/ч на 1 м2 жилой площади)" }
    };

    /// <summary>Короткие слова (до 3 букв) — только целым словом, длинные — как подстрока.</summary>
    public static bool MatchAny(string text, string[] words)
    {
        var t = LowerE(text);
        foreach (var word in words)
        {
            var w = LowerE(word);
            if (w.Length <= 3)
            {
                var re = new System.Text.RegularExpressions.Regex("(^|[^а-яa-z0-9])" + System.Text.RegularExpressions.Regex.Escape(w) + "($|[^а-яa-z0-9])");
                if (re.IsMatch(t)) return true;
            }
            else if (t.IndexOf(w, StringComparison.Ordinal) >= 0) return true;
        }
        return false;
    }

    public static AirRule FindRule(string name, List<AirRule> rules = null)
    {
        var list = rules ?? AirRules;
        foreach (var r in list)
            if (MatchAny(name, r.Words)) return r;
        return null;
    }

    /* Внутренняя температура по умолчанию, °C (ГОСТ 30494, СП 60, таблица курса) */
    private static readonly (string[] Words, double T)[] TInTable =
    {
        (new[] { "ванная", "душевая", "с/у", "санузел" }, 25),
        (new[] { "лестни", "л.к." }, 16),
        (new[] { "угловая" }, 22),
        (new[] { "кухня", "жилая", "спальня", "гостиная", "комната", "детская" }, 20),
        (new[] { "коридор", "холл", "пуи", "тп", "колясочная", "нежилое", "офис", "кабинет" }, 18),
        (new[] { "итп", "насосная", "венткамера" }, 16),
        (new[] { "гараж", "автостоянк", "парковк" }, 5)
    };

    /// <summary>Температура внутри помещения по умолчанию, °C (по наименованию).</summary>
    public static double TIn(string name, double def = 20)
    {
        foreach (var row in TInTable)
            if (MatchAny(name, row.Words)) return row.T;
        return def;
    }

    private static string LowerE(string s) => (s ?? string.Empty).ToLowerInvariant().Replace('ё', 'е');
}
