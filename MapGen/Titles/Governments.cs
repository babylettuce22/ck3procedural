using Ck3MapGen.Config;
using Ck3MapGen.Core;
using Ck3MapGen.Emit;

namespace Ck3MapGen.MapGen;

public sealed class GovernmentMap
{
    public const string Feudal = "feudal_government";
    public const string Tribal = "tribal_government";
    public const string Clan = "clan_government";
    public const string Republic = "republic_government";

    /// <summary>
    /// The theocracy every theocrat on a generated map is written under: an Azgaar state of the
    /// Theocracy form (<see cref="AzgaarGovernments"/>), a spiritual head of faith, and whatever the
    /// editor puts on it. The generated cascade in <see cref="Governments.Build"/> never assigns it.
    ///
    /// Not <c>ecclesiastical_government</c>, which CK3 1.20 added beside it. The engine does not
    /// choose between the two by doctrine: a religion names its theocratic government in
    /// <c>religion_details.theocracy_government_type</c> (with the matching
    /// <c>theocracy_lease_contract_type</c>), and only vanilla's Christianity names ecclesiastical —
    /// every other faith falls back to this one (_faith_types.info). What the ecclesiastical one
    /// adds is Christian machinery: a treasury fed through clerical regions, cardinals and their
    /// budget, the ecclesiastical estate, a lease whose hierarchy is the clerical region. A
    /// generated world has no clerical regions, so a generated religion's theocrat stays here.
    ///
    /// Everything else 1.20 gives a theocracy comes with the government and needs nothing in
    /// history, which is also how vanilla writes its own: a bare <c>government =</c> line once,
    /// holders after. <c>clerical_appointment_law</c> is picked by its should_start_with for any
    /// theocrat of county tier or above (its candidates are the holder's council, court and clergy,
    /// never his family); <c>church_authority</c> starts at level 0 from the government's flag.
    /// Playing a theocrat at all is By God Alone content (the 1.20 changelog lists Playable
    /// Theocracies among the paid features, and vanilla's one bookmark of prince-bishops carries
    /// <c>requires_dlc_flag = by_god_alone</c>), and so are Designate Theocratic Heir, Establish a
    /// Dynasty and Adopt/Restore Theocratic Rule (<c>has_pam_dlc_trigger</c>). The government, the
    /// succession law and the church authority law group carry no DLC gate in script, so a world
    /// loads and its theocrats rule the same way without the expansion.
    ///
    /// Two rules the generator keeps so that a theocrat is what 1.20 would make of him: his
    /// religion is never lay clergy, because the government refuses a landed theocrat of a
    /// lay-clergy rite (<c>theocratic_lay_clergy_trigger</c>; see Faiths.CreateReligion), and he
    /// is a cleric in his own person — of the sex his clergy is, and single where his clergy may
    /// not marry (<see cref="HistoryWriter.AsClergy"/>, <see cref="HistoryWriter.IsCelibateTheocrat"/>).
    /// </summary>
    public const string Theocracy = "theocracy_government";

    /// <summary>
    /// Never assigned here: the map keeps <see cref="Theocracy"/>, and HistoryWriter writes this
    /// instead for a theocrat whose faith has sees. Anything styling theocrats by government
    /// (flavorization) has to name both, as vanilla does.
    /// </summary>
    public const string Ecclesiastical = "ecclesiastical_government";
    public const string Administrative = "administrative_government";
    public const string Nomad = "nomad_government";

    /// <summary>
    /// All Under Heaven's two portable bureaucracies — the same shape as
    /// <see cref="Administrative"/> with a merit currency and county-tier appointments on top.
    ///
    /// Portable is the operative word, and it is why <c>celestial_government</c> is not here beside
    /// them. Both of these are assigned in vanilla history by a bare <c>government =</c> line and
    /// carry no hardcoded title anywhere; celestial's entire ministry layer hangs off
    /// <c>tgp_has_access_to_ministry_trigger</c>, which tests <c>has_title = title:h_china</c>
    /// literally, so on a generated map it would be a name with nothing behind it. Without the
    /// expansion, vanilla's game-start sweep turns all three into feudal, so nothing here needs a
    /// guard of its own.
    /// </summary>
    public const string Meritocratic = "meritocratic_government";

    /// <inheritdoc cref="Meritocratic"/>
    public const string SteppeAdmin = "steppe_admin_government";

    /// <summary>
    /// The Son of Heaven's government, and the one thing in All Under Heaven that is NOT portable:
    /// its ministry, its Mandate and its Dynastic Cycle all test <c>title:h_china</c> by name.
    /// Assignable since the generated hegemony took that key (<see cref="Titles.HegemonyKey"/>),
    /// and meant for its holder — on any other realm it is a bureaucracy with an empty ministry.
    /// Vanilla history assigns it bare, and the game-start sweep turns it feudal without the
    /// expansion, so nothing here needs a guard of its own.
    /// </summary>
    public const string Celestial = "celestial_government";

    /// <summary>
    /// Ritsuryō — the court bureaucracy of All Under Heaven's Japan, and the same admin family as
    /// the three above: castle seats, noble families, county-tier appointments, a manor for a
    /// domicile.
    ///
    /// Vanilla makes it Japanese twice over and the mod undoes both. The government declares
    /// <c>primary_heritages = { heritage_japonic }</c>, and its <c>can_get_government</c> asks to
    /// be inside a Japanese realm; both objects are re-declared without either in
    /// BaseFilesToCopy/Core/common/governments/zz_gen_japan_government_types.txt, which is what
    /// lets the Adopt-a-Bureaucracy decision offer it on a generated map. History assignment never
    /// consulted those anyway, so here it takes a bare <c>government =</c> line like the rest.
    ///
    /// What stays Japanese is flavour rather than function: the house blocs, the shogunate layer
    /// and the imperial branches all name <c>title:e_japan</c>, which no generated map has. The
    /// government itself loads and plays; those layers simply stay quiet.
    /// </summary>
    public const string JapanAdministrative = "japan_administrative_government";

    /// <summary>
    /// Sōryō — the Japanese feudal government, and the counterpart Ritsuryō's vassals sit on.
    /// Castle-seated, and re-declared beside Ritsuryō in the same file to drop the heritage.
    /// </summary>
    public const string JapanFeudal = "japan_feudal_government";

    /// <summary>
    /// The Southeast Asian mandala: tributary overlordship rather than a hierarchy of vassals, and
    /// the one government here whose seat is not a castle. It declares
    /// <c>primary_holding = temple_citadel_holding</c>, so <see cref="CapitalHolding"/> rebuilds
    /// every capital in the realm as a temple citadel — a holding vanilla itself writes into
    /// province history 114 times, and one feudal's <c>valid_holdings</c> accepts, so the counties
    /// still stand up when the game-start sweep turns the realm feudal without the expansion.
    /// </summary>
    public const string Mandala = "mandala_government";

    /// <summary>
    /// Wanua — the maritime tribal government: barter, cheap embarkation, safer seas. Tribal-seated
    /// like ordinary tribes, and swept to <see cref="Tribal"/> without the expansion.
    ///
    /// Vanilla prefers it for <c>heritage_austronesian</c> and no generated culture carries any
    /// vanilla heritage. That preference is not a gate — history assignment bypasses
    /// <c>can_get_government</c> and the realm loads — but it is the reason a courtier newly landed
    /// inside one may be given an ordinary tribal government rather than this.
    /// </summary>
    public const string Wanua = "wanua_government";

    /// <summary>
    /// Every government a realm can be put on by hand, for the inspector's dropdown.
    ///
    /// Assignment in title history bypasses <c>can_get_government</c> entirely, so what belongs
    /// here is not what a ruler could reach in play but what stands up on a generated map with
    /// nothing else authored for it: a bare <c>government =</c> line and a capital holding of the
    /// right type. That is the seven the cascade above already produces plus all seven of
    /// All Under Heaven's, which vanilla history likewise assigns bare and which its game-start
    /// sweep turns back into feudal or tribal for anyone without the expansion — so not one of them
    /// needs a per-title guard the way <see cref="Administrative"/> does.
    ///
    /// Each of the seven wants one thing beyond the line, and each is met: the two Japanese ones
    /// want <c>heritage_japonic</c>, dropped by the mod's own re-declaration of both objects;
    /// <see cref="Celestial"/> wants <c>title:h_china</c>, which the generated hegemony now is;
    /// <see cref="Mandala"/> wants temple capitals, which <see cref="CapitalHolding"/> builds; and
    /// <see cref="Wanua"/> wants <c>heritage_austronesian</c>, which is a preference rather than a
    /// gate. Celestial and wanua are the two that mean less off their intended realm — a ministry
    /// with nothing behind it on any ruler but the hegemon, and a landing preference no generated
    /// culture answers to.
    ///
    /// Still absent, and for a reason no editor choice can fix: <c>landless_adventurer</c>, which
    /// is not a realm at all, and the four government types the engine hands out itself —
    /// <c>mercenary</c> and <c>holy_order</c>, plus <c>herder</c>, which is a vassal government
    /// under a horde rather than one a realm is put on.
    ///
    /// The generator itself reaches thirteen of the fourteen: the base seven, plus meritocratic,
    /// steppe-admin, mandala, wanua and Sōryō (a martial people's feudal realm) through the variety
    /// pass in <see cref="Governments.Build"/>, and celestial for a crowned hegemon. Ritsuryō is left
    /// to the editor; the Japanese layers of both stay quiet on a generated map. Azgaar imports reach
    /// the same varieties over each state's own government, plus Sōryō and meritocratic from form
    /// words and culture bases (<see cref="AzgaarGovernments"/>).
    ///
    /// Absent from generation is not the same as unreachable in play: meritocratic and Ritsuryō
    /// (and Sōryō through it) can also be ADOPTED on a generated map, because
    /// BaseFilesToCopy/Core/common/scripted_triggers/zz_gen_admin_conversion_triggers.txt
    /// re-points vanilla's decision gates at the generated hegemony and at the player.
    /// </summary>
    public static readonly string[] Assignable =
    [
        Feudal, Clan, Tribal, Republic, Theocracy, Administrative, Nomad, Meritocratic, SteppeAdmin,
        Celestial, JapanAdministrative, JapanFeudal, Mandala, Wanua,
    ];

    /// <summary>
    /// The same fourteen as <see cref="Assignable"/>, in the order to show a person rather than the
    /// order the cascade decides them in: by family, each All Under Heaven government beside the
    /// vanilla one it is a variety of. The editor's dropdown and the map legend both read this, so
    /// a colour sits in the same place in the key as its name does in the list.
    ///
    /// Kept as its own array rather than sorting <see cref="Assignable"/>, because that array's
    /// order is load-bearing in its own right — it is the cascade's, and its doc comment reasons
    /// about it. That the two hold the same fourteen is checked by <c>--verify-world-editor</c>.
    /// </summary>
    public static readonly string[] DisplayOrder =
    [
        Feudal, JapanFeudal, Administrative, Celestial, Meritocratic, SteppeAdmin,
        JapanAdministrative, Clan, Republic, Theocracy, Mandala, Nomad, Tribal, Wanua,
    ];

    /// <summary>
    /// What to call a government on screen — the editor's dropdown, the map legend and both hover
    /// readouts, so all four agree on the name beside a colour instead of one saying "Courtly"
    /// and the next <c>japan_administrative_government</c>.
    ///
    /// Only the names the game's own text uses and a mechanical key would lose are spelled out:
    /// the culturally named governments, generalized by the Procedural set's localization
    /// overrides, and the wilderness, which is not a government anyone plays. Everything
    /// else reads correctly straight from its key, so it is de-suffixed and de-underscored rather
    /// than listed — which also means a government added later gets a serviceable name here
    /// without this switch being the thing that has to remember it.
    /// </summary>
    public static string DisplayName(string government) => government switch
    {
        JapanAdministrative => "Courtly",
        JapanFeudal => "Martial",
        Mandala => "Sacral",
        Wanua => "Maritime",
        Wilderness => "Wilderness",
        "" => "—",
        _ => Sentence(government.Replace("_government", "").Replace('_', ' ')),
    };

    private static string Sentence(string words)
        => words.Length == 0 ? "—" : char.ToUpperInvariant(words[0]) + words[1..];

    private readonly Dictionary<Title, string> byCounty;
    private readonly HashSet<Title> _adminRealms;
    private readonly HashSet<Title> _nomadRealms;

    internal GovernmentMap(
        Dictionary<Title, string> byCounty,
        HashSet<Title>? adminRealms = null,
        HashSet<Title>? nomadRealms = null)
    {
        this.byCounty = byCounty;
        _adminRealms = adminRealms ?? [];
        _nomadRealms = nomadRealms ?? [];
    }

    public string For(Title county) => byCounty.GetValueOrDefault(county, Feudal);

    public bool IsTribal(Title county) => Family(For(county)) == Tribal;
    public bool IsAdministrative(Title county) => For(county) == Administrative;
    public bool IsNomad(Title county) => For(county) == Nomad;

    /// <summary>
    /// The vanilla government a variety is a variety of: Wanua is a tribe, Mandala and Sōryō are
    /// feudal, and every bureaucracy is administrative. The seven base governments answer
    /// themselves.
    ///
    /// For the generator's own calibration — how many holdings a tribe builds, what a ruler studies,
    /// what the bookmark screen calls an age — which was written against the base seven and should
    /// read a wanua chieftain as a chieftain. Never for anything the game checks: a script that
    /// tests <c>has_government</c> wants the real key, and so does the title history.
    /// </summary>
    public static string Family(string government) => government switch
    {
        Wanua => Tribal,
        Mandala or JapanFeudal => Feudal,
        _ when IsAdminFamily(government) => Administrative,
        _ => government,
    };

    /// <summary>
    /// The bureaucracies that behave alike: one government across the whole realm, castle seats, and
    /// noble families rather than ordinary vassals.
    ///
    /// Ritsuryō belongs here on every count — <c>mechanic_type = administrative</c> (the
    /// <c>administrative = yes</c> government rule until 1.20), <c>noble_families</c>,
    /// a castle seat — though the cascade never produces it, so it only answers for the editor.
    /// Sōryō does not: it is the feudal half of that pair, and its vassals are ordinary.
    /// </summary>
    public static bool IsAdminFamily(string government)
        => government is Administrative or Meritocratic or SteppeAdmin or Celestial
            or JapanAdministrative;

    /// <summary>
    /// Whether this government declares <c>noble_families = yes</c> — the six that hand their
    /// house heads a landless family title and run appointments off it.
    ///
    /// Deliberately NOT <see cref="IsAdminFamily"/>, though five of the six are the same. Sōryō
    /// allows noble families too (01_japan_government_types.txt) while being feudal in every other
    /// respect, and folding it into the bureaucracy predicate would also claim it has one
    /// government realm-wide and a castle seat, which it does not.
    /// </summary>
    public static bool AllowsNobleFamilies(string government)
        => government is Administrative or Meritocratic or SteppeAdmin or Celestial
            or JapanAdministrative or JapanFeudal;

    /// <summary>
    /// The tier a family title is minted at, which is the government's own
    /// <c>min_appointment_tier</c>: duchy for the two Byzantine-descended bureaucracies, county for
    /// the four that carry <c>government_has_county_tier_noble_families</c>.
    ///
    /// Returned as the title-key prefix rather than a tier name because that is the only thing the
    /// callers do with it.
    /// </summary>
    public static string NobleFamilyTier(string government)
        => government is Administrative or SteppeAdmin ? "d" : "c";

    public bool IsAdminEmpire(Title title) => _adminRealms.Contains(title);
    public bool IsNomadRealm(Title title) => _nomadRealms.Contains(title);

    /// <summary>
    /// Moves one county onto a different government after the map was built — the editor's
    /// override, and the only thing here that mutates.
    ///
    /// Per county rather than per realm because that is how the map is keyed and how a revert has
    /// to put it back: the counties of one realm do not all share a government even as generated,
    /// since a coastal city and a steppe march are decided county by county on top of whatever
    /// their sovereign got.
    /// </summary>
    public void Set(Title county, string government) => byCounty[county] = government;

    /// <summary>
    /// Whether a realm is listed as one of the two kinds that are tracked whole rather than county
    /// by county. Set alongside <see cref="Set"/> when an override changes what a realm is, so a
    /// realm that has stopped being nomadic stops being listed as one.
    /// </summary>
    public void MarkRealm(Title primary, bool administrative, bool nomad)
    {
        if (administrative) _adminRealms.Add(primary); else _adminRealms.Remove(primary);
        if (nomad) _nomadRealms.Add(primary); else _nomadRealms.Remove(primary);
    }

    public IEnumerable<Title> AdminTitles => _adminRealms;
    public IEnumerable<Title> NomadTitles => _nomadRealms;

    /// <summary>
    /// Whether any county on the map is a horde — a peripheral steppe march counts, which is why
    /// this reads the counties and not <see cref="NomadTitles"/>. What decides whether the nomad
    /// naming override is worth shipping.
    /// </summary>
    public bool AnyNomad => byCounty.Values.Any(g => g == Nomad);

    /// <inheritdoc cref="AnyNomad"/>
    public IEnumerable<Title> NomadCounties => byCounty.Where(kv => kv.Value == Nomad).Select(kv => kv.Key);

    public static string SafeFallback(string government, bool isClanEligible = false) => government switch
    {
        Administrative => isClanEligible ? Clan : Feudal,
        Nomad => isClanEligible ? Clan : Tribal,
        _ => government
    };

    public static string CapitalHolding(string government) => government switch
    {
        // nomad_government declares primary_holding = nomad_holding and requires one in every
        // county it holds; a tribal seat is not a seat it can sit in.
        Nomad => "nomad_holding",
        Tribal => "tribal_holding",
        Republic => "city_holding",
        Theocracy => "church_holding",

        // Wanua is a tribal government with a boat: primary_holding = tribal_holding, the same as
        // any other tribe, and the same holding the game-start sweep leaves it standing on when it
        // reverts the realm to tribal without the expansion.
        Wanua => "tribal_holding",

        // The one seat here that is neither a castle nor an ordinary tribe. Feudal's valid_holdings
        // include temple_citadel_holding, so a mandala realm swept to feudal keeps its capitals.
        Mandala => "temple_citadel_holding",

        // Feudal, clan and every bureaucracy — administrative, meritocratic, steppe-admin,
        // celestial and both Japanese ones all declare primary_holding = castle_holding, so the
        // default is the right answer for them rather than an unconsidered one.
        _ => "castle_holding",
    };

    /// <summary>
    /// The government the dummies' counties are seated under in title history. Never assigned by
    /// <see cref="Governments.Build"/> — the cascade does not know about the wilderness and gives
    /// those counties a terrain guess — so this is reported over it wherever a wild county is
    /// shown or counted, because the history line is what the game actually loads.
    /// </summary>
    public const string Wilderness = "wilderness_government";

    /// <summary>
    /// Counts what the written history will say, county by county. Wild and ruined counties count
    /// as <see cref="Wilderness"/> whatever the cascade assigned them, which is what the history
    /// writer seats them under; an unassigned settled county counts as feudal, the same default
    /// <see cref="For"/> returns.
    /// </summary>
    public IEnumerable<(string Government, int Count)> Tally(IEnumerable<Title> counties, WildernessMap? wilderness)
    {
        var counts = new Dictionary<string, int>();
        foreach (var county in counties)
        {
            string government = wilderness?.Contains(county) == true ? Wilderness : For(county);
            counts[government] = counts.GetValueOrDefault(government) + 1;
        }

        return counts.Where(kv => kv.Value > 0)
                     .OrderByDescending(kv => kv.Value)
                     .Select(kv => (kv.Key, kv.Value));
    }
}

public static class Governments
{
    private const double ClanAridity = 0.40;

    /// <summary>The clan line with <see cref="MapConfig.WiderClanLands"/> on: about a fifth arid ground.
    /// 0.28 moved two counties on a dry test map (h121, 2026-12-04); this is the reach Common promises.</summary>
    private const double WideClanAridity = 0.22;

    private static bool IsArid(TerrainClass t) => t is TerrainClass.Desert or TerrainClass.Drylands
        or TerrainClass.Steppe or TerrainClass.DesertMountains;

    private static double Aridity(Title county, TerrainClass[] provinceTerrain)
    {
        int arid = 0, total = 0;
        foreach (var barony in county.Children)
        {
            if (barony.ProvinceId < 0 || barony.ProvinceId >= provinceTerrain.Length) continue;
            total++;
            if (IsArid(provinceTerrain[barony.ProvinceId])) arid++;
        }

        return total == 0 ? 0 : arid / (double)total;
    }

    /// <summary>
    /// Whether any of the county's baronies touches open sea, from <see cref="ProvinceSurvey.Coastal"/>.
    ///
    /// Not from the terrain: this used to ask for a Beach province, and the province terrain vote
    /// excludes beach pixels by design (a thin shoreline must not decide a province's character),
    /// so no province was ever Beach and no county was ever coastal. Republics and wanua both hung
    /// off it and neither was ever generated.
    /// </summary>
    private static bool IsCoastal(Title county, bool[] coastal)
    {
        foreach (var barony in county.Children)
            if (barony.ProvinceId >= 1 && barony.ProvinceId < coastal.Length && coastal[barony.ProvinceId])
                return true;

        return false;
    }

    public static GovernmentMap Build(
        List<Title> empires,
        List<Title> counties,
        RealmMap realms,
        TerrainClass[] provinceTerrain,
        bool[] coastal,
        Dictionary<Title, int> development,
        CultureMap? cultures,
        WorldCenterMap? worldCenters,
        MapConfig cfg,
        Rng rng,
        AzgaarImport? azgaar = null,
        Dictionary<int, string>? stateGovernments = null)
    {
        var assigned = new Dictionary<Title, string>();
        var adminTitles = new HashSet<Title>();
        var nomadTitles = new HashSet<Title>();

        int salt = rng.Int(1, int.MaxValue - 1);

        // A country's government is Azgaar's to decide when it said one — its form is the whole
        // difference between a Kingdom and a Most Serene Republic, and the terrain-and-development
        // reasoning below has no way to recover it.
        //
        // Highest tier first so that an empire lays its government over its whole span before the
        // kingdoms inside it are considered; a county claimed by a larger state is left alone rather
        // than reassigned, which is what keeps a vassal kingdom from overwriting its suzerain.
        var claimed = new HashSet<Title>();

        if (azgaar is not null && stateGovernments is not null)
        {
            foreach (var (state, title) in azgaar.StateTitles
                         .OrderByDescending(kv => Title.TierRank(kv.Value.Tier))
                         .ThenBy(kv => kv.Key))
            {
                if (!stateGovernments.TryGetValue(state, out string? government)) continue;

                var stateCounties = Titles.Flatten([title]).Where(t => t.Tier == "c").ToList();

                // A bureaucracy below kingdom rank is force-converted by the engine once
                // independent, whatever the state called itself.
                if (GovernmentMap.IsAdminFamily(government) && title.Tier is not ("k" or "e" or "h"))
                    government = GovernmentMap.Feudal;

                // The regional varieties the generated path lays over its own cascade, laid over
                // the state's: a Kingdom in the jungle can be a mandala, a coastal Tribe a wanua, a
                // developed Khaganate a steppe administration, a martial people's Kingdom Sōryō.
                // Variety only ever turns a base government into its own variety, so a form word
                // that already named something specific (a Republic, a Shogunate) passes through.
                if (stateCounties.Count > 0 && realms.HolderCounty.TryGetValue(title, out var seat))
                {
                    double steppe = stateCounties.Count(c => Development.DominantTerrain(c, provinceTerrain) == TerrainClass.Steppe)
                                    / (double)stateCounties.Count;
                    government = Variety(seat, government, stateCounties,
                        Development.DominantTerrain(seat, provinceTerrain),
                        stateCounties.Average(c => (double)development.GetValueOrDefault(c)),
                        steppe, cultures?.For(seat));
                }

                foreach (var county in stateCounties)
                {
                    assigned[county] = government;
                    claimed.Add(county);
                }

                // Listed by what the state ended up as, after the variety (a horde that became a
                // steppe administration is an administrative realm, not a nomad one).
                if (government == GovernmentMap.Nomad) nomadTitles.Add(title); else nomadTitles.Remove(title);
                if (GovernmentMap.IsAdminFamily(government)) adminTitles.Add(title);
            }

            counties = counties.Where(c => !claimed.Contains(c)).ToList();

            // An export that covers the whole map leaves the terrain reasoning below nothing to
            // reason about, and running it over an empty list only risks it inventing a default.
            if (counties.Count == 0) return new GovernmentMap(assigned, adminTitles, nomadTitles);
        }

        // How dry a people or a realm has to be to lean clan, and the tribal cutoffs: Wider Clan
        // Lands and Wider Tribal Lands move them (see MapConfig). Off, they are the constants the
        // cascade always used.
        double clanAridity = cfg.WiderClanLands ? WideClanAridity : ClanAridity;
        int tribalEraLine = cfg.WiderTribalLands ? 1100 : 950;
        int wildTribalEraLine = cfg.WiderTribalLands ? 1250 : 1100;
        double tribalDevBump = cfg.WiderTribalLands ? 3.0 : 0.0;

        // --- 1. Identify Clan-leaning heritages ---
        var clanHeritage = new HashSet<Heritage>();
        if (cultures is not null)
        {
            var aridity = new Dictionary<Heritage, (double Sum, int Count)>();
            foreach (var county in counties)
            {
                var heritage = cultures.For(county).Heritage;
                var (sum, count) = aridity.GetValueOrDefault(heritage);
                aridity[heritage] = (sum + Aridity(county, provinceTerrain), count + 1);
            }

            foreach (var (heritage, (sum, count)) in aridity)
                if (count > 0 && sum / count >= clanAridity) clanHeritage.Add(heritage);
        }

        // --- 2. Group counties by their independent top liege realm ---
        var topLiegeCounties = new Dictionary<Title, List<Title>>();
        foreach (var county in counties)
        {
            var topLiege = TopLiege(county, realms);
            if (!topLiegeCounties.TryGetValue(topLiege, out var list))
                topLiegeCounties[topLiege] = list = [];
            list.Add(county);
        }

        // --- 3. Pre-score and identify Administrative Empires (STRICT QUALITY CRITERIA) ---
        var eligibleAdminRealms = new HashSet<Title>();
        if (cfg.EnableAdministrativeEmpires && !cfg.ShatteredWorld && cfg.AdministrativeEmpireShare > 0)
        {
            var scoredEmpires = new List<(Title TopLiege, double Score)>();

            foreach (var (topLiege, realmCounties) in topLiegeCounties)
            {
                // Empire or above: a crowned hegemon's primary is the hegemony (HistoryWriter.Rank),
                // and his realm is the one the celestial branch below exists for.
                var primary = HistoryWriter.Primary(topLiege, realms);
                if (primary.Tier is not ("e" or "h")) continue;

                bool hasImperialWonder = worldCenters is not null && realmCounties.Any(c =>
                {
                    var center = worldCenters.Centers.FirstOrDefault(wc => wc.County == c);
                    return center != null && center.Wonder.Archetype is WonderArchetype.ImperialPalace or WonderArchetype.GreatLibrary;
                });

                // Temporal & Quality Gate:
                // Must be in 800+ AD (or hold an ancient wonder) AND have high development (avgDev >= 11) or wonder
                double avgDev = realmCounties.Average(c => (double)development.GetValueOrDefault(c));
                if (cfg.EraYear < cfg.AdministrativeMinStartYear && !hasImperialWonder) continue;
                if (avgDev < 11.0 && !hasImperialWonder) continue;

                var capitalCulture = cultures?.For(topLiege);
                double score = avgDev;

                if (capitalCulture is not null)
                {
                    if (capitalCulture.Ethos is "ethos_bureaucratic" or "ethos_courtly") score += 6.0;
                    if (capitalCulture.Traditions.Contains("tradition_city_keepers")) score += 3.0;
                }

                if (hasImperialWonder) score += 10.0;
                scoredEmpires.Add((topLiege, score));
            }

            scoredEmpires.Sort((a, b) => b.Score.CompareTo(a.Score));
            int targetAdmin = (int)Math.Round(scoredEmpires.Count * cfg.AdministrativeEmpireShare);
            if (targetAdmin < 1 && scoredEmpires.Count > 0 && cfg.AdministrativeEmpireShare > 0)
            {
                targetAdmin = 1;
            }

            for (int i = 0; i < Math.Min(targetAdmin, scoredEmpires.Count); i++)
            {
                eligibleAdminRealms.Add(scoredEmpires[i].TopLiege);
                adminTitles.Add(HistoryWriter.Primary(scoredEmpires[i].TopLiege, realms));
            }
        }

        // The seat of a hegemon crowned at the start date, if the world has one. Read here so the
        // cascade below can tell that realm apart; on every other map it stays null and nothing in
        // the loop behaves differently.
        Title? hegemonSeat = cfg.StartingHegemony && Titles.HegemonyOf(empires) is { } crown
            ? realms.HolderCounty.GetValueOrDefault(crown)
            : null;

        // --- 4. Assign Government Realm-by-Realm with Historical Calibration ---
        foreach (var (topLiege, realmCounties) in topLiegeCounties)
        {
            var draw = new Rng(topLiege.Index ^ salt);
            var capitalDomTerrain = Development.DominantTerrain(topLiege, provinceTerrain);
            var capitalCulture = cultures?.For(topLiege);
            double avgDev = realmCounties.Average(c => (double)development.GetValueOrDefault(c));
            double avgAridity = realmCounties.Average(c => Aridity(c, provinceTerrain));

            // Steppe & Arid composition
            int steppeCount = realmCounties.Count(c => Development.DominantTerrain(c, provinceTerrain) == TerrainClass.Steppe);
            int aridCount = realmCounties.Count(c => Development.DominantTerrain(c, provinceTerrain) is TerrainClass.Desert or TerrainClass.Drylands);
            double steppeShare = realmCounties.Count > 0 ? (double)steppeCount / realmCounties.Count : 0.0;
            double aridShare = realmCounties.Count > 0 ? (double)(steppeCount + aridCount) / realmCounties.Count : 0.0;

            // Earlier starts lean harder nomadic: +0.25 at 500, +0.05 at 900, -0.25 at 1250 and
            // later. The floor used to be 0.50, which meant NomadSteppeShare could not express
            // anything below "half of every qualifying realm" — the clamp, not the knob, was
            // setting the outcome. It is low enough now that the setting is honest across its
            // whole range.
            double timeNomadFactor = Math.Clamp((1000 - cfg.EraYear) / 2000.0, -0.25, 0.25);
            double effectiveNomadShare = Math.Clamp(cfg.NomadSteppeShare + timeNomadFactor, 0.0, 0.98);

            string realmGovernment;

            // A. Administrative Empire
            if (eligibleAdminRealms.Contains(topLiege))
            {
                realmGovernment = GovernmentMap.Administrative;
            }
            // B. Nomadic Horde.
            //
            // Steppe is the heartland and qualifies on a modest share. Merely dry ground has to be
            // *mostly* dry: aridShare counts Desert and Drylands as well, so at the old 0.35 nearly
            // every realm on an arid map cleared it and the other two clauses never mattered. The
            // bare "capital is Drylands" clause is gone with it — it carried no share requirement at
            // all, so one dry capital county made a whole settled realm roll for horde.
            else if (cfg.EnableNomadHordes
                     && (steppeShare >= 0.20 || aridShare >= 0.60 || capitalDomTerrain == TerrainClass.Steppe)
                     && draw.Chance(effectiveNomadShare))
            {
                realmGovernment = GovernmentMap.Nomad;
                nomadTitles.Add(HistoryWriter.Primary(topLiege, realms));
            }
            // C. Clan Realm (Arid heritages or dry terrain with decent settlement)
            //
            // A realm that leans clan rolls Clan share for it; one that misses goes on down to the
            // tribal-or-feudal clauses like any other realm.
            else if (((capitalCulture is not null && clanHeritage.Contains(capitalCulture.Heritage)) || avgAridity >= clanAridity)
                     && Keeps(cfg.ClanShare, draw))
            {
                realmGovernment = GovernmentMap.Clan;
            }
            // D. Tribal Realm vs Feudal Realm (Historical Calibration)
            //
            // Early and undeveloped is tribal unless the capital sits on fertile ground. Note the
            // escape hatch is narrower than it reads: cultivation makes Farmlands about 2% of
            // provinces by design and nothing assigns Floodplains at all, so at any start before 950
            // this clause — not the avgDev < 7 one — is what decides tribal-versus-feudal for nearly
            // every realm the nomad and clan clauses did not already take. Then the wild lands
            // (taiga, arctic, jungle, wetland capitals) before 1100, then poverty at any date.
            //
            // A realm that leans tribal rolls Tribal share for it; one that misses is feudal.
            else if (((cfg.EraYear < tribalEraLine && avgDev < 12.0 + tribalDevBump
                          && capitalDomTerrain is not (TerrainClass.Farmlands or TerrainClass.Floodplains))
                      || (capitalDomTerrain is TerrainClass.Taiga or TerrainClass.Arctic or TerrainClass.Jungle or TerrainClass.Wetlands
                          && cfg.EraYear < wildTribalEraLine)
                      || avgDev < 7.0 + tribalDevBump)
                     && Keeps(cfg.TribalShare, draw))
            {
                realmGovernment = GovernmentMap.Tribal;
            }
            // E. Feudal Realm (Settled core, fertile farmlands, or High/Late Medieval start)
            else
            {
                realmGovernment = GovernmentMap.Feudal;
            }

            // A crowned hegemon does not settle for the ordinary bureaucracy. Administrative is what
            // the cascade above can reach; a realm that rules the world should read as something
            // stranger. The hegemony is written as h_china, so the Son of Heaven's own government
            // fits it exactly: the ministry, the Mandate and the Dynastic Cycle all answer to that
            // key. The steppe share keeps the one exception vanilla itself makes, for the same
            // reason the horde clause reads it: a bureaucracy grown out of the grasslands is the
            // Khitan one, and vanilla's 1178 Jin hold the Mandate as steppe-admin. Both degrade to
            // feudal without the expansion.
            if (hegemonSeat is not null
                && realmGovernment == GovernmentMap.Administrative
                && realmCounties.Contains(hegemonSeat))
            {
                realmGovernment = steppeShare >= 0.20
                    ? GovernmentMap.SteppeAdmin
                    : GovernmentMap.Celestial;
            }
            else
            {
                realmGovernment = Variety(topLiege, realmGovernment, realmCounties, capitalDomTerrain,
                    avgDev, steppeShare, capitalCulture);
            }

            // Assign the unified government to all constituent counties
            foreach (var county in realmCounties)
            {
                var countyDraw = new Rng(county.Index ^ salt);
                var countyDomTerrain = Development.DominantTerrain(county, provinceTerrain);
                int cLevel = development.GetValueOrDefault(county);

                // 1. If realm is Nomadic or any bureaucracy, all counties stay unified
                if (realmGovernment == GovernmentMap.Nomad
                    || GovernmentMap.IsAdminFamily(realmGovernment))
                {
                    assigned[county] = realmGovernment;
                }
                // 2. Peripheral Steppe marches in feudal/clan/tribal realms become Nomadic hordes
                else if (cfg.EnableNomadHordes && countyDomTerrain == TerrainClass.Steppe && countyDraw.Chance(effectiveNomadShare))
                {
                    assigned[county] = GovernmentMap.Nomad;
                    nomadTitles.Add(county);
                }
                // 3. Merchant Republic ports
                else if (realmGovernment is GovernmentMap.Feudal or GovernmentMap.Clan
                         && IsRepublic(county, cLevel, countyDraw, realmGovernment == GovernmentMap.Clan))
                {
                    assigned[county] = GovernmentMap.Republic;
                }
                // 4. Default to sovereign's government
                else
                {
                    assigned[county] = realmGovernment;
                }
            }

            // A merchant republic's lands and vassals are republican too. In CK3 1.21 a republic is
            // governed by its assembly: the ruler plus every adult direct vassal of republic
            // government holding a patrician family title (republic_assembly_composition_patrician;
            // vanilla's game start hands the titles out). The draw above flips single ports, so a
            // republic seat could rule feudal vassals, who never qualified: its assembly was the
            // ruler alone until they converted one by one in play (reported from a 1.21 beta game,
            // 2026-11-23). Vanilla's Venice has republican vassals throughout; so does this, at
            // every level, so a republican duke inside a feudal kingdom has republican counts.
            // Repeated until nothing moves, because a vassal made republican makes its own vassals
            // so. Nomad marches keep their own government, as they do under any liege.
            for (bool moved = true; moved;)
            {
                moved = false;
                foreach (var county in realmCounties)
                {
                    if (assigned.GetValueOrDefault(county) is GovernmentMap.Republic or GovernmentMap.Nomad) continue;
                    var held = HistoryWriter.Primary(county, realms);
                    bool republicanHolder = realms.HolderCounty.TryGetValue(held, out var seat)
                                            && assigned.GetValueOrDefault(seat) == GovernmentMap.Republic;
                    bool republicanLiege = realms.Liege.TryGetValue(held, out var liege)
                                           && realms.HolderCounty.TryGetValue(liege, out var liegeSeat)
                                           && assigned.GetValueOrDefault(liegeSeat) == GovernmentMap.Republic;
                    if (!republicanHolder && !republicanLiege) continue;
                    assigned[county] = GovernmentMap.Republic;
                    moved = true;
                }
            }
        }

        return new GovernmentMap(assigned, adminTitles, nomadTitles);

        // A port of some prosperity, or with Inland Republics on, any county of a feudal realm
        // developed well past it. A clan realm's ports roll their own share and its inland counties
        // never do: raising republics should not hollow out the clans (on a dry test map it took
        // clan land from 63 counties to 15, 2026-12-04). Both shares default to 0.1, so the old
        // single share is what a default world still rolls.
        bool IsRepublic(Title county, int level, Rng draw, bool clanRealm)
        {
            double share = clanRealm ? cfg.ClanRealmRepublicShare : cfg.RepublicShare;
            return share > 0
                   && (IsCoastal(county, coastal) ? level >= 10
                       : !clanRealm && cfg.InlandRepublics && level >= MapConfig.InlandRepublicDevelopment)
                   && draw.NextDouble() < share;
        }

        // Whether a realm that leans towards a government takes it. No draw at all at 1, so a world
        // left at the default draws exactly the numbers it always did.
        static bool Keeps(double share, Rng draw)
            => share >= 1 || (share > 0 && draw.Chance(share));

        // All Under Heaven's regional varieties, laid over the government the cascade chose. Each
        // is the vanilla government it varies with a regional twist, so each is only offered to a
        // realm already on that base: a meritocracy is an administrative empire that examines its
        // officials, a mandala a feudal or tribal realm in the jungle, a wanua a tribe that lives
        // on the sea. None of them needs a per-title guard — vanilla's game-start sweep turns every
        // one back into feudal or tribal for anyone without the expansion.
        //
        // Its own stream, salted apart from the realm's: the nomad clause has already drawn from
        // `draw`, and reseeding with the same value would hand this the same first number, so a
        // realm that just missed being a horde would always just miss being a steppe
        // administration too.
        string Variety(Title topLiege, string government, List<Title> realmCounties,
            TerrainClass capitalTerrain, double avgDev, double steppeShare, Culture? capitalCulture)
        {
            var roll = new Rng(topLiege.Index ^ salt ^ 0x41554821);
            var primary = HistoryWriter.Primary(topLiege, realms);

            switch (government)
            {
                // Checked before the meritocracy, so a steppe empire keeps the one exception vanilla
                // makes for the same reason the hegemon branch above does.
                case GovernmentMap.Administrative when steppeShare >= 0.20 && roll.Chance(cfg.SteppeAdminShare):
                    return GovernmentMap.SteppeAdmin;

                case GovernmentMap.Administrative when roll.Chance(cfg.MeritocraticShare):
                    return GovernmentMap.Meritocratic;

                // A horde that has settled enough to run a chancery: the Khitan path. Kingdom tier or
                // higher because an independent bureaucracy below a kingdom is force-converted by the
                // engine, and gated on the same start year as the administrative empires, since it is
                // one. The realm stops being a horde, so it leaves the nomad list and joins the
                // administrative one — both lists are what the editor reads to say what a realm is.
                case GovernmentMap.Nomad
                    when primary.Tier is "k" or "e" or "h"
                         && avgDev >= 8.0
                         && cfg.EraYear >= cfg.AdministrativeMinStartYear
                         && roll.Chance(cfg.SteppeAdminShare):
                    nomadTitles.Remove(primary);
                    adminTitles.Add(primary);
                    return GovernmentMap.SteppeAdmin;

                case GovernmentMap.Feudal or GovernmentMap.Tribal
                    when (capitalTerrain == TerrainClass.Jungle || Share(realmCounties, TerrainClass.Jungle) >= 1 / 3.0)
                         && roll.Chance(cfg.MandalaShare):
                    return GovernmentMap.Mandala;

                // The capital has to be on the water, not merely somewhere in the realm: wanua's
                // cheap embarkation and safe seas are the ruler's, and they mean nothing to a
                // chieftain seated inland.
                case GovernmentMap.Tribal
                    when IsCoastal(topLiege, coastal)
                         && realmCounties.Count(c => IsCoastal(c, coastal)) >= realmCounties.Count / 2.0
                         && roll.Chance(cfg.WanuaShare):
                    return GovernmentMap.Wanua;

                // Sōryō is the warrior houses' feudalism: house aspirations, county noble families,
                // knights, and cheap archer cavalry and heavy infantry. So it goes to a feudal realm
                // of a martial people (the user's rule, 2026-10-01), at duchy rank or above so it
                // reads as a house of note rather than every petty count. After the mandala clause,
                // which keeps the jungle realms. Its Japanese layers name title:e_japan, which no
                // generated map has, so they stay quiet; the mod re-declares it without the
                // Japanese heritage gate, and the game-start sweep makes it feudal without the DLC.
                case GovernmentMap.Feudal
                    when primary.Tier is "d" or "k" or "e" or "h"
                         && capitalCulture?.Ethos == "ethos_bellicose"
                         && roll.Chance(cfg.SoryoShare):
                    return GovernmentMap.JapanFeudal;

                default:
                    return government;
            }
        }

        double Share(List<Title> realmCounties, TerrainClass terrain)
            => realmCounties.Count == 0 ? 0
                : realmCounties.Count(c => Development.DominantTerrain(c, provinceTerrain) == terrain)
                  / (double)realmCounties.Count;
    }

    private static Title TopLiege(Title county, RealmMap realms)
    {
        var primary = HistoryWriter.Primary(county, realms);
        var current = primary;

        while (realms.Liege.TryGetValue(current, out var liege))
        {
            current = liege;
        }

        return realms.HolderCounty.TryGetValue(current, out var topHolder) ? topHolder : county;
    }
}
