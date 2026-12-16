using Ck3MapGen.Config;

namespace Ck3MapGen.AppGUI;

/// <summary>Which way a climate row is pushed. Each row has its own words for the two ends.</summary>
public enum QuickLean { Less, Normal, More }

/// <summary>
/// How a Quick world's climate leans, on top of the latitudes its climate choice spans. Edited in
/// the world step's climate dialog (<see cref="ClimateDialog"/>) and written onto MapConfig's own
/// climate settings by <see cref="ApplyTo"/>, so a world handed to Complex shows the same choice.
///
/// The same shape as <see cref="QuickGovernments"/>: a row table the dialog is drawn from, a default
/// the page drops (<see cref="IsDefault"/>), a few words for the Review row (<see cref="Describe"/>).
/// Only settings that visibly move a world are here; rain shadow strength was tried and shifted no
/// climate by more than a few percent of the land (2026-12-15).
/// </summary>
public sealed class QuickClimateLean
{
    public QuickLean Temperature { get; set; } = QuickLean.Normal;
    public QuickLean Rainfall { get; set; } = QuickLean.Normal;
    public QuickLean Belts { get; set; } = QuickLean.Normal;
    public QuickLean Seasons { get; set; } = QuickLean.Normal;

    public QuickClimateLean Clone() => (QuickClimateLean)MemberwiseClone();

    /// <summary>
    /// One row: its name and what it decides, the words on its two outer steps with a sentence each
    /// for their tooltips, the words the Review row uses for them, and how a step is written.
    /// </summary>
    internal sealed record Row(
        string Key, string Name, string Hint,
        string Less, string More, string LessTip, string MoreTip, string LessWords, string MoreWords,
        Func<QuickClimateLean, QuickLean> Get, Action<QuickClimateLean, QuickLean> Set,
        Action<MapConfig, bool> Apply)
    {
        public string Label(QuickLean lean) => lean switch { QuickLean.Less => Less, QuickLean.More => More, _ => "Normal" };
        public string Tip(QuickLean lean) => lean switch { QuickLean.Less => LessTip, QuickLean.More => MoreTip, _ => "As on Earth." };
    }

    /// <summary>The rows in the dialog's order. <c>Apply</c> is told whether the step is the More one.</summary>
    internal static readonly Row[] Rows =
    [
        new("temperature", "Temperature", "How warm the whole world is.", "Colder", "Warmer",
            "Four degrees cooler at the equator and eight at the poles: more tundra and cold desert, little jungle.",
            "Three degrees warmer at the equator and ten at the poles: next to no tundra, and drier, hotter deserts.",
            "colder", "warmer",
            l => l.Temperature, (l, v) => l.Temperature = v,
            (cfg, more) =>
            {
                cfg.EquatorTemperatureC = more ? 29 : 22;
                cfg.PoleTemperatureC = more ? -10 : -28;
            }),
        new("rainfall", "Rainfall", "How much rain falls over the world as a whole.", "Dry", "Wet",
            "A third less rain: deserts and dry grassland over much of the land.",
            "Two fifths more rain: forest and jungle spread, and deserts shrink to their driest hearts.",
            "dry", "wet",
            l => l.Rainfall, (l, v) => l.Rainfall = v,
            (cfg, more) => cfg.MedianRainfallMm = more ? 850 : 400),
        new("belts", "Wet and dry belts", "How far the rainy tropics stand apart from the desert latitudes.", "Soft", "Sharp",
            "Rain is spread evenly: few true deserts, and broad drylands instead.",
            "The tropics are soaked and the desert latitudes parched, with little dry grassland between.",
            "soft rain belts", "sharp rain belts",
            l => l.Belts, (l, v) => l.Belts = v,
            (cfg, more) => cfg.ConvectiveRainStrength = more ? 12 : 1.5),
        new("seasons", "Seasons", "How far summer and winter lie apart away from the tropics.", "Mild", "Harsh",
            "Soft winters and cool summers. The far north never warms enough for trees.",
            "Hard winters and hot summers: more snow, and forest reaching further north.",
            "mild seasons", "harsh seasons",
            l => l.Seasons, (l, v) => l.Seasons = v,
            (cfg, more) => cfg.SeasonalRangeC = more ? 60 : 28),
    ];

    /// <summary>Nothing moved: the generator's own climate.</summary>
    public bool IsDefault => Rows.All(r => r.Get(this) == QuickLean.Normal);

    /// <summary>Onto the config's climate settings. Normal writes nothing, so call it on a config just reset.</summary>
    public void ApplyTo(MapConfig cfg)
    {
        foreach (var row in Rows)
            if (row.Get(this) is var lean && lean != QuickLean.Normal) row.Apply(cfg, lean == QuickLean.More);
    }

    /// <summary>The choice in a few words, for the Review row and the run log: "warmer, dry, harsh seasons".</summary>
    public string Describe()
    {
        var parts = Rows.Where(r => r.Get(this) != QuickLean.Normal)
            .Select(r => r.Get(this) == QuickLean.More ? r.MoreWords : r.LessWords).ToList();
        return parts.Count == 0 ? "as the latitudes decide" : string.Join(", ", parts);
    }
}
