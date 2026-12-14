using System;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace NPlugin.Core.Calc;

/// <summary>
/// Доступ к встроенным нормативным таблицам (JSON-ресурсы сборки).
/// Источники данных: СП 131.13330.2025 (табл. 5.1, 6.1), СП 50.13330.2024 (прил. Е),
/// таблицы КМС воздуховодных фитингов, ASHRAE Handbook — Fundamentals (гл. 31),
/// прил. В СП 271.1325800.2016, Prado Classic (select.ru), VOLCANO (каталог производителя).
/// </summary>
internal static class CalcData
{
    private static readonly Assembly Asm = typeof(CalcData).Assembly;

    private static JsonDocument _climate;
    private static JsonDocument _warm;
    private static JsonDocument _solar;
    private static JsonDocument _zetaAir;
    private static JsonDocument _glycol;
    private static JsonDocument _silRound;
    private static JsonDocument _silRect;
    private static JsonDocument _silPlate;
    private static JsonDocument _silChannel;
    private static JsonDocument _prado;
    private static JsonDocument _volcano;
    private static double[] _solarLat;

    public static JsonDocument Climate => _climate ?? (_climate = Load("climate.json"));
    public static JsonDocument Warm => _warm ?? (_warm = Load("warm.json"));
    public static JsonDocument Solar => _solar ?? (_solar = Load("solar.json"));
    public static JsonDocument ZetaAir => _zetaAir ?? (_zetaAir = Load("zeta_air.json"));
    public static JsonDocument Glycol => _glycol ?? (_glycol = Load("glycol.json"));
    public static JsonDocument SilencersRound => _silRound ?? (_silRound = Load("silencers_round.json"));
    public static JsonDocument SilencersRect => _silRect ?? (_silRect = Load("silencers_rect.json"));
    public static JsonDocument SilencersPlate => _silPlate ?? (_silPlate = Load("silencers_plate.json"));
    public static JsonDocument SilencersChannel => _silChannel ?? (_silChannel = Load("silencers_channel.json"));
    public static JsonDocument RadiatorsPrado => _prado ?? (_prado = Load("radiators_prado.json"));
    public static JsonDocument AirheatVolcano => _volcano ?? (_volcano = Load("airheat_volcano.json"));

    public static double[] SolarLat
    {
        get
        {
            if (_solarLat == null)
            {
                using var doc = Load("solar_lat.json");
                var el = doc.RootElement;
                var arr = new double[el.GetArrayLength()];
                for (var i = 0; i < arr.Length; i++)
                    arr[i] = el[i].GetDouble();
                _solarLat = arr;
            }
            return _solarLat;
        }
    }

    private static JsonDocument Load(string name)
    {
        var resName = "NPlugin.Core.Calc.Data." + name;
        using var stream = Asm.GetManifestResourceStream(resName);
        if (stream == null)
            throw new InvalidOperationException("Не найден ресурс " + resName);
        return JsonDocument.Parse(stream);
    }
}
