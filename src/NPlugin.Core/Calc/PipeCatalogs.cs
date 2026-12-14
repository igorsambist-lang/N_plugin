using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>Сортаменты труб: dn — условный проход, dOut×s — наружный диаметр и стенка, к — шероховатость, мм.</summary>
public static class PipeCatalogs
{
    public class PipeItem
    {
        public double Dn;
        public double DOut;
        public double S;
    }

    public class Catalog
    {
        public string Name;
        public double K;
        public List<PipeItem> Items = new List<PipeItem>();
    }

    private static readonly Dictionary<string, Catalog> Catalogs = new Dictionary<string, Catalog>
    {
        ["steel_vgp"] = new Catalog
        {
            Name = "Сталь ВГП обыкновенная, ГОСТ 3262-75", K = 0.2,
            Items = new List<PipeItem>
            {
                new PipeItem { Dn = 10, DOut = 17.0, S = 2.2 }, new PipeItem { Dn = 15, DOut = 21.3, S = 2.8 },
                new PipeItem { Dn = 20, DOut = 26.8, S = 2.8 }, new PipeItem { Dn = 25, DOut = 33.5, S = 3.2 },
                new PipeItem { Dn = 32, DOut = 42.3, S = 3.2 }, new PipeItem { Dn = 40, DOut = 48.0, S = 3.5 },
                new PipeItem { Dn = 50, DOut = 60.0, S = 3.5 }, new PipeItem { Dn = 65, DOut = 75.5, S = 4.0 },
                new PipeItem { Dn = 80, DOut = 88.5, S = 4.0 }, new PipeItem { Dn = 100, DOut = 114.0, S = 4.5 }
            }
        },
        ["steel_ew"] = new Catalog
        {
            Name = "Сталь электросварная, ГОСТ 10704-91", K = 0.2,
            Items = new List<PipeItem>
            {
                new PipeItem { Dn = 50, DOut = 57, S = 3.5 }, new PipeItem { Dn = 65, DOut = 76, S = 3.5 },
                new PipeItem { Dn = 80, DOut = 89, S = 3.5 }, new PipeItem { Dn = 100, DOut = 108, S = 4.0 },
                new PipeItem { Dn = 125, DOut = 133, S = 4.0 }, new PipeItem { Dn = 150, DOut = 159, S = 4.5 },
                new PipeItem { Dn = 200, DOut = 219, S = 6.0 }
            }
        },
        ["copper"] = new Catalog
        {
            Name = "Медь, ГОСТ Р 52318-2005", K = 0.01,
            Items = new List<PipeItem>
            {
                new PipeItem { Dn = 12, DOut = 15, S = 1.0 }, new PipeItem { Dn = 15, DOut = 18, S = 1.0 },
                new PipeItem { Dn = 20, DOut = 22, S = 1.0 }, new PipeItem { Dn = 25, DOut = 28, S = 1.0 },
                new PipeItem { Dn = 32, DOut = 35, S = 1.5 }, new PipeItem { Dn = 40, DOut = 42, S = 1.5 },
                new PipeItem { Dn = 50, DOut = 54, S = 1.5 }
            }
        },
        ["pex"] = new Catalog
        {
            Name = "Сшитый полиэтилен PE-Xa / PE-RT", K = 0.007,
            Items = new List<PipeItem>
            {
                new PipeItem { Dn = 12, DOut = 16, S = 2.2 }, new PipeItem { Dn = 15, DOut = 20, S = 2.8 },
                new PipeItem { Dn = 20, DOut = 25, S = 3.5 }, new PipeItem { Dn = 25, DOut = 32, S = 4.4 },
                new PipeItem { Dn = 32, DOut = 40, S = 5.5 }, new PipeItem { Dn = 40, DOut = 50, S = 6.9 },
                new PipeItem { Dn = 50, DOut = 63, S = 8.6 }
            }
        },
        ["mp"] = new Catalog
        {
            Name = "Металлополимер PE-RT/AL/PE-RT", K = 0.007,
            Items = new List<PipeItem>
            {
                new PipeItem { Dn = 12, DOut = 16, S = 2.0 }, new PipeItem { Dn = 15, DOut = 20, S = 2.0 },
                new PipeItem { Dn = 20, DOut = 26, S = 3.0 }, new PipeItem { Dn = 25, DOut = 32, S = 3.0 },
                new PipeItem { Dn = 32, DOut = 40, S = 3.5 }, new PipeItem { Dn = 40, DOut = 50, S = 4.0 },
                new PipeItem { Dn = 50, DOut = 63, S = 4.5 }
            }
        },
        ["ppr"] = new Catalog
        {
            Name = "Полипропилен PP-R армированный PN25", K = 0.007,
            Items = new List<PipeItem>
            {
                new PipeItem { Dn = 15, DOut = 20, S = 3.4 }, new PipeItem { Dn = 20, DOut = 25, S = 4.2 },
                new PipeItem { Dn = 25, DOut = 32, S = 5.4 }, new PipeItem { Dn = 32, DOut = 40, S = 6.7 },
                new PipeItem { Dn = 40, DOut = 50, S = 8.3 }, new PipeItem { Dn = 50, DOut = 63, S = 10.5 }
            }
        },
        ["course"] = new Catalog
        {
            Name = "Шаблон курса (d = DN)", K = 0.3,
            Items = new List<PipeItem>
            {
                new PipeItem { Dn = 15, DOut = 15, S = 0 }, new PipeItem { Dn = 20, DOut = 20, S = 0 },
                new PipeItem { Dn = 25, DOut = 25, S = 0 }, new PipeItem { Dn = 32, DOut = 32, S = 0 },
                new PipeItem { Dn = 40, DOut = 40, S = 0 }, new PipeItem { Dn = 50, DOut = 50, S = 0 }
            }
        }
    };

    /// <summary>Типоразмеры сортамента: внутренние диаметры в метрах + шероховатость в метрах.</summary>
    public static (string Name, double K, List<Hydraulics.PipeSize> Sizes) Sizes(string key)
    {
        var c = Catalogs.TryGetValue(key ?? "steel_vgp", out var cat) ? cat : Catalogs["steel_vgp"];
        var outp = new List<Hydraulics.PipeSize>();
        foreach (var it in c.Items)
            outp.Add(new Hydraulics.PipeSize
            {
                Dn = it.Dn,
                D = (it.DOut - 2 * it.S) / 1000,
                Label = it.S != 0 ? it.DOut + "×" + it.S : "DN" + it.Dn
            });
        return (c.Name, c.K / 1000, outp);
    }

    public static Dictionary<string, string> CatalogNames()
    {
        var outp = new Dictionary<string, string>();
        foreach (var kv in Catalogs) outp[kv.Key] = kv.Value.Name;
        return outp;
    }
}
