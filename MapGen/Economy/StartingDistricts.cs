using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

/// <summary>A district standing on the start date: its type key, its level, and the buildings in
/// it beside its primary one.</summary>
public sealed record StartingDistrict(string Type, int Level, params string[] Buildings);

/// <summary>
/// The districts a settlement starts with (province history's <c>districts = { }</c>).
///
/// CK3 1.21.1 feeds a settlement from its market: each size level raises <c>food_requirement_add</c>
/// (50 at size 1, 150 at 3, 350 at 5), every missing point of food takes a point off the size
/// baseline (<c>below_food_requirement_modifier</c>), and food comes from a villages district
/// (20 a level) or from the holding buying cereals and meat that resource districts produce.
/// Vanilla's history seeds those districts on nearly every holding. A world without them produces
/// no food at all, so every town written above size 1 starves back down to a Hamlet.
///
/// The sets below are vanilla's commonest for each case (1066 history, measured 2026-12-07 over
/// 7,393 settled provinces):
/// <list type="bullet">
/// <item>the holding district at level 2 on 85% of castles, cities, temples and tribes; hordes and
/// herders have none;</item>
/// <item>size 1: villages 2. Size 2 adds manor houses 1;</item>
/// <item>size 3-4: urban housing 2 with walls 2 (county capitals) or a market 2 (cities), in place
/// of the villages; size 5 adds a market, 6 a guild, and from 7 the main ones stand at level 3;</item>
/// <item>county capitals: one resource district (the only place they work, <c>is_enabled =
/// is_county_capital</c>), level 2, or 3 under a town; tribes level 1;</item>
/// <item>tribes: the hall and the resource, a third with the tribal economy district.</item>
/// </list>
///
/// A great city needs more than a City's set to stay one: size drifts toward a baseline of 150
/// plus what its districts and buildings add, less its unmet food, and a Great City needs that to
/// reach 700. With a City's districts the seats raised by <c>GreatSeatFloors</c> fell about a
/// level a century (observed run, 2026-12-07). So from size 7 a seat gets what vanilla's fifteen
/// largest cities nearly all have: the main districts at level 3, a patrician district (110, the
/// largest single lift beside urban housing), and the housing buildings that carry baseline
/// (communal wells 40, burgage plots 20, noble townhouses 20, a suburb 40). Smaller towns get the
/// wells alone, vanilla's commonest urban building. Whether that set holds a Great City has not
/// been run in game.
///
/// Ports are the one place this departs from vanilla, on purpose (user, 2026-12-07): vanilla's
/// history has a port on 1-2% of its towns and a quarter of its great cities, but a port is among
/// the largest lifts to the size baseline (50-100 from the district, as much again from its
/// buildings), and generated worlds were not growing past a City. So a town on the sea or a major
/// river starts with one: a third of Towns, most Large Towns, every City.
/// </summary>
public static class StartingDistricts
{
    private const int Stream = 0xD157;

    /// <summary>How often a county capital has a resource district on vanilla's start date.</summary>
    private const double ResourceChance = 0.85;

    /// <summary>
    /// Resource districts, the goods that allow each (<c>can_construct_potential</c>), and how often
    /// vanilla has built the district in a county with one of those goods: its count on the start
    /// date over the counties that could hold it.
    /// </summary>
    private static readonly (string District, string[] Goods, double Weight)[] Resources =
    [
        ("cattle_district", ["cattle"], 0.35),
        ("forestry_district", ["wood"], 0.14),
        ("wool_district", ["wool"], 0.18),
        ("fish_district", ["fish"], 0.28),
        ("mine_district", ["alum", "copper", "gems", "gold", "iron", "jade", "salt", "silver"], 0.45),
        ("grain_district", ["grain"], 0.35),
        ("stone_district", ["stone"], 0.24),
        ("honey_district", ["honey"], 0.16),
        ("millet_district", ["millet"], 0.24),
        ("rice_district", ["rice"], 0.28),
        ("fruit_district", ["fruit"], 0.15),
        ("horses_district", ["horses"], 0.12),
        ("furs_district", ["furs"], 0.20),
        ("dyes_district", ["dyes"], 0.32),
        ("wine_district", ["wine"], 0.27),
        ("salt_district", ["salt"], 0.24),
        ("incense_district", ["incense"], 0.30),
        ("ivory_district", ["ivory"], 0.64),
        ("hemp_district", ["hemp"], 0.13),
        ("ceramics_district", ["ceramics"], 0.40),
        ("tea_district", ["tea"], 0.31),
        ("flax_district", ["flax"], 0.10),
        ("cotton_district", ["cotton"], 0.16),
        ("medicaments_district", ["medicaments"], 0.16),
        ("spices_district", ["spices"], 0.23),
        ("oil_district", ["oil"], 0.19),
        ("silk_district", ["silk"], 0.39),
        ("amber_district", ["amber"], 0.56),
        ("sugar_district", ["sugar"], 0.13),
    ];

    /// <summary>The holding district a holding type stands in, or null where vanilla writes none.</summary>
    private static string? HoldingDistrict(string holding) => holding switch
    {
        "castle_holding" => "castle_holding_district",
        "city_holding" => "city_holding_district",
        "church_holding" => "temple_holding_district",
        "tribal_holding" => "tribal_holding_district",
        "temple_citadel_holding" => "temple_citadel_holding_district",
        _ => null,
    };

    /// <summary>
    /// The largest size a holding's districts can feed. Urban housing only works in a county
    /// capital or a city (<c>metropolitan_type_district_trigger</c>), so a castle or temple that is
    /// neither stays a village.
    /// </summary>
    public static int MaxSize(string holding, bool seat) =>
        HoldingDistrict(holding) is null ? 1 : seat ? 10 : holding == "city_holding" ? 4 : 2;

    /// <summary>
    /// The districts of one holding, in vanilla's order of slots. Empty for anything that is not a
    /// built settlement (no holding, a horde's camp, wilderness).
    /// </summary>
    /// <param name="goods">The county's potential trade goods, <c>trade_good_x</c> keys.</param>
    /// <param name="waterside">On the sea or a major river (<c>port_district_trigger</c>).</param>
    public static List<StartingDistrict> For(int seed, int provinceId, string holding, bool seat, int size,
        IReadOnlyList<string>? goods, bool waterside = false)
    {
        var districts = new List<StartingDistrict>();
        if (HoldingDistrict(holding) is not { } hall) return districts;

        var rng = Rng.For(seed, Stream, provinceId);
        bool tribal = holding == "tribal_holding";
        bool town = size >= 3 && !tribal && (seat || holding == "city_holding");
        int grand = size >= 7 ? 3 : 2;

        // Drawn whether or not it is used, so a holding's other rolls do not move with its size.
        bool hallBuiltUp = rng.Chance(0.85), resourceRoll = rng.Chance(ResourceChance), economy = rng.Chance(0.35);
        double portRoll = rng.NextDouble();

        districts.Add(new StartingDistrict(hall, size >= 2 || hallBuiltUp ? grand : 1));

        if (tribal)
        {
            // Walls and the settled districts are closed to tribes (building_requirement_tribal).
            if (economy || size >= 2) districts.Add(new("tribal_economy_prestige_district", 2));
            if (size >= 3) districts.Add(new("tribal_military_district", 1));
        }
        else if (!town)
        {
            districts.Add(new("villages_district", 2));
            if (size >= 2) districts.Add(new("manor_houses_district", 1));
        }
        else
        {
            districts.Add(new("urban_housing_district", size >= 6 ? 3 : 2, size switch
            {
                >= 8 => ["communal_wells_2", "burgage_plots_2", "noble_townhouses_2", "suburb_2"],
                7 => ["communal_wells_2", "burgage_plots_2", "noble_townhouses_2"],
                6 => ["communal_wells_2", "burgage_plots_2"],
                5 => ["communal_wells_2"],
                _ => ["communal_wells_1"],
            }));

            // Walls are a county capital's (is_enabled); a city off the capital trades instead.
            if (seat)
                districts.Add(new("walls_district", size >= 8 ? 3 : 2, size switch
                {
                    >= 7 => ["city_watch_2", "gatehouses_2"],
                    >= 5 => ["city_watch_2"],
                    _ => [],
                }));
            if (!seat || size >= 5) districts.Add(new("market_district", grand));
            if (seat && size >= 7)
                districts.Add(new("patrician_district", 3, "reception_suites_2", "confectionaries_2"));

            // A port is a county capital's too (port_district_trigger). Regular slots run out
            // before the list does (four at a Major City, five to a Metropolis, six above), and a
            // port lifts the baseline more than a guild, so there the port takes the guild's.
            bool port = seat && waterside && portRoll < (size >= 5 ? 1.0 : size == 4 ? 0.6 : 0.35);
            if (port) districts.Add(new("port_district", size >= 7 ? 3 : size >= 5 ? 2 : 1));
            if (size >= (seat ? 6 : 4) && !(port && size is >= 6 and <= 8)) districts.Add(new("guild_district", grand));
            if (seat && size >= 9 && !port) districts.Add(new("temple_district", 3));
        }

        if (seat && (resourceRoll || size >= 2) && Resource(goods, rng) is { } resource)
            districts.Add(new(resource, tribal ? 1 : !town ? 2 : size >= 7 ? 4 : 3));

        return districts;
    }

    private static string? Resource(IReadOnlyList<string>? goods, Rng rng)
    {
        if (goods is null || goods.Count == 0) return null;

        var open = Resources
            .Where(r => r.Goods.Any(g => goods.Contains("trade_good_" + g)))
            .ToList();
        if (open.Count == 0) return null;

        double roll = rng.NextDouble() * open.Sum(r => r.Weight);
        foreach (var r in open)
            if ((roll -= r.Weight) < 0) return r.District;
        return open[^1].District;
    }
}
