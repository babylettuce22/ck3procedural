using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

/// <summary>
/// The trade-good tastes of a generated heritage: the <c>parameters</c> of its pillar.
///
/// CK3 1.21 hangs a layer of its economy on heritage parameters. A building's
/// <c>trade_good_need = { culture_parameter = X }</c> is only there when the county's culture has
/// X, and <c>market_culture_modifier = { parameter = X }</c> raises that good's price in its
/// market. Every one of vanilla's 59 heritages (1.21.1, <c>00_heritage.txt</c>) has exactly one
/// parameter from each of three families, and about three in five have one to four regional
/// customs besides:
/// <list type="bullet">
/// <item>housing comfort (urban housing and manor houses; popular opinion when met): fruit 20,
/// cheese 12, tea 10, olive oil 10, honey 7;</item>
/// <item>court finery (royal palace and patrician buildings; prosperity): silk 20, furs 20,
/// textiles 19;</item>
/// <item>votive (temples and mandala capitals; popular opinion): silver 17, gold 11, incense 10,
/// copper 9, ivory 3, lacquerware, gems and amber 2, spices, medicaments and ceramics 1.</item>
/// </list>
/// A heritage written with an empty block, as every generated one was until 2026-12-09, has none
/// of those needs: nothing to chase in its housing, palaces and temples, and no price pull on the
/// goods.
///
/// So each generated heritage gets one of each family and up to two customs. A people comes to
/// want what its homeland has: each choice is a seeded weighted draw, weighted by vanilla's own
/// popularity and by how much richer the heritage's home counties are in the good (or in what the
/// good is made from) than the world at large. It stays a draw, so some peoples want what they
/// must import. A fantasy race leans the draw (<see cref="Tastes"/>) and is promised a custom of
/// its own.
///
/// Only vanilla's parameter keys are used, so vanilla's buildings and vanilla's
/// <c>culture_parameter_*</c> text do the rest; nothing here needs a building overridden.
/// Left out: <c>hetaireia_guard</c> (a Byzantine guard), <c>chinese_ceramics_barter</c>,
/// <c>song_horse_shortage</c> (the same need as <c>imported_war_horses</c>) and the two nomad
/// customs, which need a horde this class is not told about.
/// </summary>
public static class HeritageDemands
{
    private const int Stream = 0x4844;

    /// <summary>The most a home's richness or poverty in a good can move its weight.</summary>
    private const double MaxLift = 8.0;

    /// <summary>How rich a home must be in a custom's good before the custom is on the table.</summary>
    private const double CustomLift = 1.5;

    /// <summary>Mean development under which a heritage counts as rustic: vanilla's tribal customs
    /// hang on tribal buildings, and would do nothing for a people of castles.</summary>
    private const double RusticDevelopment = 7.0;

    /// <summary>One choice: the parameter, vanilla's count of heritages with it, and the land goods
    /// that supply it (the good itself, or what a building makes it from). No sources: a good made
    /// only in buildings from nothing the land decides, weighed by popularity alone.</summary>
    private sealed record Option(string Parameter, double Prior, params string[] Sources);

    private static readonly Option[] Housing =
    [
        new("housing_fruit_demand", 20, "fruit"),
        new("housing_cheese_demand", 12, "cattle", "wool"),
        new("housing_tea_demand", 10, "tea"),
        new("housing_olive_oil_demand", 10, "oil"),
        new("housing_honey_demand", 7, "honey"),
    ];

    private static readonly Option[] Finery =
    [
        new("court_finery_silk_demand", 20, "silk"),
        new("court_finery_furs_demand", 20, "furs"),
        new("court_finery_textiles_demand", 19, "wool", "flax", "cotton", "hemp"),
    ];

    private static readonly Option[] Votive =
    [
        new("votive_silver_demand", 17, "silver"),
        new("votive_gold_demand", 11, "gold"),
        new("votive_incense_demand", 10, "incense"),
        new("votive_copper_demand", 9, "copper"),
        new("votive_ivory_demand", 3, "ivory"),
        new("votive_lacquerware_demand", 2),
        new("votive_gems_demand", 2, "gems"),
        new("votive_amber_demand", 2, "amber"),
        new("votive_spices_demand", 1, "spices"),
        new("votive_medicaments_demand", 1, "medicaments"),
        new("votive_ceramics_demand", 1, "ceramics"),
    ];

    /// <summary>A regional custom. <see cref="Rustic"/>: its need sits on tribal buildings.</summary>
    private sealed record Custom(string Parameter, double Prior, bool Rustic, params string[] Sources);

    private static readonly Custom[] Customs =
    [
        // Castles and cities.
        new("fur_trimmed_finery", 7, false, "furs"),
        new("castle_wine_demand", 4, false, "wine"),
        new("cattle_wealth", 2, false, "cattle"),
        new("northern_beer_imports", 2, false, "grain"),
        new("spiced_cuisine", 2, false, "spices"),
        new("imported_porcelain_display", 2, false, "ceramics"),
        new("ivory_carving_patronage", 2, false, "ivory"),
        new("silver_ingot_currency", 2, false, "silver"),
        new("saharan_gold_minting", 2, false, "gold"),
        new("imported_war_horses", 3, false, "horses"),
        new("fustian_weaving", 2, false, "cotton"),
        new("cloth_mordant_alum", 4, false, "alum"),
        // Temples.
        new("temple_silver_offerings", 2, false, "silver"),
        new("gilded_temples", 2, false, "gold"),
        new("butter_tea_drinking", 2, false, "tea"),
        // The sea: fish stands in for a coast, which is where both needs are.
        new("northern_salt_curing", 6, false, "fish"),
        new("fleet_timber_imports", 3, false, "fish"),
        // Tribal halls and districts.
        new("amber_amulets", 5, true, "amber"),
        new("copper_casting", 2, true, "copper"),
        new("dyed_finery_demand", 6, true, "dyes"),
        new("war_paint_dyes_demand", 4, true, "dyes"),
        new("saharan_salt_reliance", 4, true, "salt"),
        new("saharan_cloth_imports", 3, true, "wool", "flax", "cotton", "hemp"),
    ];

    /// <summary>
    /// What a race leans towards: a multiplier on some choices, and the custom it is promised
    /// whatever its land holds (the second is used by a rustic people when given).
    /// </summary>
    private sealed record Taste(Dictionary<string, double> Leans, string Signature, string? RusticSignature = null);

    private static readonly Dictionary<RaceArchetype, Taste> Tastes = new()
    {
        // Hoards, mints and halls under the mountain.
        [RaceArchetype.Dwarf] = new(new()
        {
            ["votive_gold_demand"] = 3, ["votive_gems_demand"] = 4, ["votive_silver_demand"] = 2,
            ["housing_cheese_demand"] = 1.5, ["housing_honey_demand"] = 1.5, ["court_finery_furs_demand"] = 1.5,
        }, "saharan_gold_minting"),
        [RaceArchetype.Orc] = new(new()
        {
            ["votive_copper_demand"] = 3, ["votive_ivory_demand"] = 3, ["court_finery_furs_demand"] = 2,
            ["housing_cheese_demand"] = 1.5,
        }, "cattle_wealth", "war_paint_dyes_demand"),
        [RaceArchetype.HighElf] = new(new()
        {
            ["court_finery_silk_demand"] = 3, ["votive_incense_demand"] = 2, ["votive_gems_demand"] = 2,
            ["housing_fruit_demand"] = 1.5, ["housing_tea_demand"] = 1.5,
        }, "castle_wine_demand"),
        [RaceArchetype.WoodElf] = new(new()
        {
            ["housing_honey_demand"] = 3, ["housing_fruit_demand"] = 1.5, ["votive_amber_demand"] = 5,
            ["court_finery_furs_demand"] = 1.5, ["court_finery_textiles_demand"] = 1.5,
        }, "fur_trimmed_finery", "amber_amulets"),
        [RaceArchetype.DuskElf] = new(new()
        {
            ["votive_silver_demand"] = 3, ["votive_gems_demand"] = 2, ["court_finery_silk_demand"] = 2,
        }, "temple_silver_offerings"),
        // Workshops and kilns.
        [RaceArchetype.Gnome] = new(new()
        {
            ["votive_copper_demand"] = 3, ["votive_ceramics_demand"] = 4, ["court_finery_textiles_demand"] = 2,
            ["housing_tea_demand"] = 2,
        }, "fustian_weaving"),
        [RaceArchetype.Giantkin] = new(new()
        {
            ["housing_cheese_demand"] = 2, ["court_finery_furs_demand"] = 2, ["votive_ivory_demand"] = 3,
        }, "cattle_wealth"),
        [RaceArchetype.Hornkin] = new(new()
        {
            ["votive_copper_demand"] = 2, ["votive_amber_demand"] = 2, ["court_finery_furs_demand"] = 1.5,
        }, "imported_war_horses", "war_paint_dyes_demand"),
    };

    /// <summary>What one heritage was given, and what the choice stood on, for the log and the
    /// comment written above its block.</summary>
    public sealed record Pick(List<string> Parameters, int HomeCounties, string Reason);

    /// <summary>
    /// Every declared heritage's parameters, in the order written: housing, finery, votive, customs.
    /// </summary>
    /// <param name="tradeGoods">Each county's potential goods (<see cref="TradeGoods.Assign"/>).
    /// Null or empty: nothing is known about the land, and every draw is on popularity and race.</param>
    /// <param name="raceOf">The heritage's race, or null in a world without fantasy races.</param>
    public static Dictionary<Heritage, Pick> Assign(int seed, CultureMap cultures,
        IReadOnlyDictionary<Title, List<string>>? tradeGoods, Func<Heritage, RaceArchetype>? raceOf)
    {
        var world = new Dictionary<string, int>(StringComparer.Ordinal);
        var home = new Dictionary<Heritage, Dictionary<string, int>>();
        var homeCount = new Dictionary<Heritage, int>();
        int worldCount = 0;

        if (tradeGoods is { Count: > 0 })
        {
            // Counts only, so the order the dictionary hands the counties over in does not matter.
            foreach (var (county, culture) in cultures.ByCounty)
            {
                if (!tradeGoods.TryGetValue(county, out var goods)) continue;

                worldCount++;
                var heritage = culture.Heritage;
                homeCount[heritage] = homeCount.GetValueOrDefault(heritage) + 1;
                if (!home.TryGetValue(heritage, out var mine)) home[heritage] = mine = new(StringComparer.Ordinal);

                foreach (string good in goods)
                {
                    string name = good.StartsWith("trade_good_", StringComparison.Ordinal) ? good["trade_good_".Length..] : good;
                    world[name] = world.GetValueOrDefault(name) + 1;
                    mine[name] = mine.GetValueOrDefault(name) + 1;
                }
            }
        }

        var picks = new Dictionary<Heritage, Pick>();
        foreach (var heritage in cultures.Heritages)
        {
            var rng = Rng.For(seed, Stream, Rng.StableHash(heritage.Key));
            int counties = homeCount.GetValueOrDefault(heritage);
            var mine = home.GetValueOrDefault(heritage);

            // How much richer this home is in a good than the world, smoothed towards 1 by two
            // counties' worth of the world's own share so a two-county people is not all noise.
            double Lift(string good)
            {
                if (worldCount == 0 || counties == 0) return 1.0;
                double share = world.GetValueOrDefault(good) / (double)worldCount;
                if (share <= 0) return 0.1; // nobody has it: reachable only if the game adds it later
                double here = ((mine?.GetValueOrDefault(good) ?? 0) + 2 * share) / (counties + 2);
                return Math.Clamp(here / share, 0.1, MaxLift);
            }
            // No land source: half weight, or a small people whose home lacks every rarer good
            // would land on the one choice nothing can count against (lacquerware, on the first run).
            double Best(string[] sources) => sources.Length == 0 ? 0.5 : sources.Max(Lift);

            var race = raceOf?.Invoke(heritage) ?? RaceArchetype.Human;
            Tastes.TryGetValue(race, out var taste);
            double Lean(string parameter) => taste?.Leans.GetValueOrDefault(parameter, 1.0) ?? 1.0;

            string Draw(Option[] family)
            {
                var weights = family.Select(o => Math.Sqrt(o.Prior) * Math.Pow(Best(o.Sources), 1.5) * Lean(o.Parameter)).ToArray();
                return family[Weighted(rng, weights)].Parameter;
            }

            var parameters = new List<string> { Draw(Housing), Draw(Finery), Draw(Votive) };

            bool rustic = heritage.Cultures.Count > 0 && heritage.Cultures.Average(c => c.MeanDevelopment) < RusticDevelopment;

            // The race's own custom first, whatever the land holds.
            string? signature = taste is null ? null : rustic && taste.RusticSignature is { } r ? r : taste.Signature;
            if (signature is not null) parameters.Add(signature);
            string[] signatureSources = Customs.FirstOrDefault(c => c.Parameter == signature)?.Sources ?? [];

            // Then what the land suggests. Vanilla: 23 heritages of 59 with none, 13 with one, 13
            // with two, 10 with more. Two is the most given here, on top of a race's own.
            double roll = rng.NextDouble();
            int wanted = roll < 0.35 ? 0 : roll < 0.70 ? 1 : 2;

            var table = Customs
                .Where(c => c.Parameter != signature && (rustic || !c.Rustic) && !c.Sources.Intersect(signatureSources).Any())
                .Select(c => (Custom: c, Lift: Best(c.Sources)))
                .Where(c => c.Lift >= CustomLift)
                .ToList();

            for (int i = 0; i < wanted && table.Count > 0; i++)
            {
                int at = Weighted(rng, table.Select(c => Math.Sqrt(c.Custom.Prior) * c.Lift).ToArray());
                parameters.Add(table[at].Custom.Parameter);
                // One custom per good: castles needing furs twice over is one custom, said twice.
                var taken = table[at].Custom.Sources;
                table.RemoveAll(c => c.Custom.Sources.Intersect(taken).Any());
            }

            string rich = mine is null
                ? "no home counties"
                : string.Join(", ", mine.Keys.Select(g => (Good: g, Lift: Lift(g))).Where(g => g.Lift >= CustomLift)
                    .OrderByDescending(g => g.Lift).ThenBy(g => g.Good, StringComparer.Ordinal).Take(5)
                    .Select(g => $"{g.Good} x{g.Lift.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}"));
            string reason = $"{counties} home counties"
                            + (race == RaceArchetype.Human ? "" : $", {race}")
                            + (rustic ? ", rustic" : "")
                            + (rich.Length > 0 && mine is not null ? $"; rich in {rich}" : mine is null ? "; land unknown" : "");

            picks[heritage] = new Pick(parameters, counties, reason);
        }

        return picks;
    }

    /// <summary>An index drawn in proportion to its weight. All-zero weights draw the first.</summary>
    private static int Weighted(Rng rng, double[] weights)
    {
        double total = weights.Sum();
        if (total <= 0) return 0;

        double at = rng.NextDouble() * total;
        for (int i = 0; i < weights.Length; i++)
        {
            at -= weights[i];
            if (at < 0) return i;
        }
        return weights.Length - 1;
    }

    /// <summary>A line per family for the run log: how the world's heritages split.</summary>
    public static IEnumerable<string> Summary(IReadOnlyDictionary<Heritage, Pick> picks)
    {
        if (picks.Count == 0) yield break;

        string Tally(Func<string, bool> belongs, string strip) => string.Join(", ", picks.Values
            .SelectMany(p => p.Parameters).Where(belongs)
            .GroupBy(p => p, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{Shorten(g.Key, strip)} {g.Count()}"));

        static string Shorten(string key, string strip)
            => (strip.Length > 0 && key.StartsWith(strip, StringComparison.Ordinal) ? key[strip.Length..] : key).Replace("_demand", "");

        static bool IsCustom(string p) => !p.StartsWith("housing_", StringComparison.Ordinal)
                                          && !p.StartsWith("court_finery_", StringComparison.Ordinal)
                                          && !p.StartsWith("votive_", StringComparison.Ordinal);

        yield return $"housing: {Tally(p => p.StartsWith("housing_", StringComparison.Ordinal), "housing_")}";
        yield return $"court finery: {Tally(p => p.StartsWith("court_finery_", StringComparison.Ordinal), "court_finery_")}";
        yield return $"votive: {Tally(p => p.StartsWith("votive_", StringComparison.Ordinal), "votive_")}";

        string customs = Tally(IsCustom, "");
        int with = picks.Values.Count(p => p.Parameters.Any(IsCustom));
        yield return $"customs ({with} of {picks.Count} heritages): {(customs.Length > 0 ? customs : "none")}";
    }
}
