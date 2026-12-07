using Ck3MapGen.Config;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// How much of a government a Quick world has, as four steps rather than a number. Steps on purpose:
/// the generator decides governments by where a realm qualifies first (dry land for clans, rich
/// towns for republics, the steppe for hordes) and only then by a share, so no slider could honestly
/// promise "30% republics". Each step is a value of that government's own Complex settings.
/// Normal is whatever the reset left, so it writes nothing.
/// </summary>
public enum QuickAmount { Off, Rare, Normal, Common }

/// <summary>
/// A Quick world's government lean: one <see cref="QuickAmount"/> per government the generator
/// chooses between, Feudal excepted (it takes every realm the others leave, so it cannot be off).
/// Edited in the Politics step's governments dialog (<see cref="GovernmentsDialog"/>) and written
/// onto MapConfig's own government settings by <see cref="ApplyTo"/>, so a world handed to Complex
/// shows the same choice in the grid.
///
/// The same shape as <see cref="QuickRaceMix"/>: a row table the dialog is drawn from, a default
/// the page drops (<see cref="IsDefault"/>), a few words for the Review row (<see cref="Describe"/>).
/// </summary>
public sealed class QuickGovernments
{
    public QuickAmount Clan { get; set; } = QuickAmount.Normal;
    public QuickAmount Tribal { get; set; } = QuickAmount.Normal;
    public QuickAmount Republic { get; set; } = QuickAmount.Normal;
    public QuickAmount Administrative { get; set; } = QuickAmount.Normal;
    public QuickAmount Nomad { get; set; } = QuickAmount.Normal;
    public QuickAmount Theocracy { get; set; } = QuickAmount.Normal;
    public QuickAmount Meritocratic { get; set; } = QuickAmount.Normal;
    public QuickAmount SteppeAdmin { get; set; } = QuickAmount.Normal;
    public QuickAmount Sacral { get; set; } = QuickAmount.Normal;
    public QuickAmount Maritime { get; set; } = QuickAmount.Normal;
    public QuickAmount Martial { get; set; } = QuickAmount.Normal;

    public QuickGovernments Clone() => (QuickGovernments)MemberwiseClone();

    /// <summary>
    /// One government's row: CK3's own name for it, the generator's name where that differs (the
    /// Complex settings call Mandala "Sacral", for one), what it needs first (another row that must
    /// not be off, for a variety laid over a base government), whether it belongs to All Under
    /// Heaven, and how each step is written onto the config.
    /// </summary>
    internal sealed record Row(
        string Key, string Name, string? Ours, bool Expansion,
        Func<QuickGovernments, QuickAmount> Get, Action<QuickGovernments, QuickAmount> Set,
        Action<MapConfig, QuickAmount> Apply,
        Func<QuickGovernments, bool>? Available = null, string? Needs = null)
    {
        /// <summary>What the dialog shows: CK3's name, and ours after it in brackets where they differ.</summary>
        public string Label => Ours is null ? Name : $"{Name} ({Ours})";
    }

    /// <summary>
    /// The governments, in the order the dialog lists them: the base ones, then All Under Heaven's
    /// regional varieties, each of which is only ever laid over a realm already on its base.
    ///
    /// The Rare and Common values sit either side of MapConfig's defaults (Normal): roughly a third
    /// and double. Where the share alone cannot get to "common" — every clan- or tribe-leaning realm
    /// already is one at the default, and the share cannot reach inland — Common also widens where
    /// the government can arise (Wider Clan Lands, Wider Tribal Lands, Inland Republics).
    /// </summary>
    internal static readonly Row[] Rows =
    [
        new("clan", "Clan", null, false,
            g => g.Clan, (g, v) => g.Clan = v,
            (cfg, v) =>
            {
                cfg.ClanShare = v switch { QuickAmount.Off => 0, QuickAmount.Rare => 0.35, _ => cfg.ClanShare };
                if (v == QuickAmount.Common) cfg.WiderClanLands = true;
            }),
        new("tribal", "Tribal", null, false,
            g => g.Tribal, (g, v) => g.Tribal = v,
            (cfg, v) =>
            {
                cfg.TribalShare = v switch { QuickAmount.Off => 0, QuickAmount.Rare => 0.35, _ => cfg.TribalShare };
                if (v == QuickAmount.Common) cfg.WiderTribalLands = true;
            }),
        new("republic", "Republic", null, false,
            g => g.Republic, (g, v) => g.Republic = v,
            (cfg, v) =>
            {
                cfg.RepublicShare = v switch
                {
                    QuickAmount.Off => 0, QuickAmount.Rare => 0.04, QuickAmount.Common => 0.3, _ => cfg.RepublicShare,
                };
                if (v == QuickAmount.Common) cfg.InlandRepublics = true;
                // Off and Rare reach the clans' ports too; Common does not, so more republics come
                // out of feudal land and the clans are left as they were.
                if (v is QuickAmount.Off or QuickAmount.Rare) cfg.ClanRealmRepublicShare = cfg.RepublicShare;
            }),
        new("administrative", "Administrative", null, false,
            g => g.Administrative, (g, v) => g.Administrative = v,
            (cfg, v) =>
            {
                if (v == QuickAmount.Off) cfg.EnableAdministrativeEmpires = false;
                cfg.AdministrativeEmpireShare = v switch
                {
                    QuickAmount.Rare => 0.1, QuickAmount.Common => 0.5, _ => cfg.AdministrativeEmpireShare,
                };
            }),
        new("nomad", "Nomadic", null, false,
            g => g.Nomad, (g, v) => g.Nomad = v,
            (cfg, v) =>
            {
                if (v == QuickAmount.Off) cfg.EnableNomadHordes = false;
                cfg.NomadSteppeShare = v switch
                {
                    QuickAmount.Rare => 0.15, QuickAmount.Common => 0.55, _ => cfg.NomadSteppeShare,
                };
            }),
        // Theocracies are the landed heads of faith and the prince-bishops inside a faith's sees, not
        // a share of realms: Off seats neither (heads stay landless clerics), Rare and Common move only
        // the prince-bishops, as a multiple of vanilla's rate (a lay-clergy faith has neither).
        new("theocracy", "Theocracy", null, false,
            g => g.Theocracy, (g, v) => g.Theocracy = v,
            (cfg, v) =>
            {
                if (v == QuickAmount.Off) cfg.LandedHeadsOfFaith = false;
                cfg.PrinceBishopScale = v switch
                {
                    QuickAmount.Off => 0, QuickAmount.Rare => 0.35, QuickAmount.Common => 2.5, _ => cfg.PrinceBishopScale,
                };
            }),

        new("meritocratic", "Meritocratic", null, true,
            g => g.Meritocratic, (g, v) => g.Meritocratic = v,
            (cfg, v) => cfg.MeritocraticShare = Scaled(cfg.MeritocraticShare, v),
            g => g.Administrative != QuickAmount.Off, "Administrative"),
        new("steppeAdmin", "Meritocratic Khanate", "Steppe Administration", true,
            g => g.SteppeAdmin, (g, v) => g.SteppeAdmin = v,
            (cfg, v) => cfg.SteppeAdminShare = Scaled(cfg.SteppeAdminShare, v),
            g => g.Administrative != QuickAmount.Off || g.Nomad != QuickAmount.Off, "Administrative or Nomadic"),
        new("sacral", "Mandala", "Sacral", true,
            g => g.Sacral, (g, v) => g.Sacral = v,
            (cfg, v) => cfg.MandalaShare = Scaled(cfg.MandalaShare, v)),
        new("maritime", "Wanua", "Maritime", true,
            g => g.Maritime, (g, v) => g.Maritime = v,
            (cfg, v) => cfg.WanuaShare = Scaled(cfg.WanuaShare, v),
            g => g.Tribal != QuickAmount.Off, "Tribal"),
        new("martial", "Sōryō", "Martial", true,
            g => g.Martial, (g, v) => g.Martial = v,
            (cfg, v) => cfg.SoryoShare = Scaled(cfg.SoryoShare, v)),
    ];

    /// <summary>A variety's share at a step: a third of it for Rare, double (at most 0.9) for Common.</summary>
    private static double Scaled(double normal, QuickAmount v) => v switch
    {
        QuickAmount.Off => 0,
        QuickAmount.Rare => Math.Round(normal / 3, 2),
        QuickAmount.Common => Math.Min(0.9, normal * 2),
        _ => normal,
    };

    /// <summary>Nothing moved: the generator's own governments.</summary>
    public bool IsDefault => Rows.All(r => r.Get(this) == QuickAmount.Normal);

    /// <summary>Whether a row can turn up at all, given the rows it is laid over.</summary>
    internal bool IsAvailable(Row row) => row.Available?.Invoke(this) ?? true;

    /// <summary>
    /// Onto the config's government settings. Call it on a config just reset to defaults: Normal
    /// writes nothing, and Rare and Common are read against the defaults.
    /// </summary>
    public void ApplyTo(MapConfig cfg)
    {
        foreach (var row in Rows)
        {
            var amount = row.Get(this);
            if (amount != QuickAmount.Normal) row.Apply(cfg, amount);
        }
    }

    /// <summary>
    /// The choice in a few words, for the Review row, the Politics card and the run log: what is off,
    /// then what is common, then what is rare — "no clan or meritocratic  ·  more republic  ·
    /// fewer tribal". A variety whose base is off is left out; it is off by being unreachable.
    /// </summary>
    public string Describe()
    {
        List<string> Named(QuickAmount amount) => Rows
            .Where(r => r.Get(this) == amount && (amount == QuickAmount.Off || IsAvailable(r)))
            .Select(r => r.Name.ToLowerInvariant())
            .ToList();

        static string Join(List<string> names) => names.Count switch
        {
            <= 2 => string.Join(" or ", names),
            _ => string.Join(", ", names[..^1]) + " or " + names[^1],
        };

        var parts = new List<string>();
        var off = Named(QuickAmount.Off);
        var common = Named(QuickAmount.Common);
        var rare = Named(QuickAmount.Rare);
        if (off.Count > 0) parts.Add("no " + Join(off));
        if (common.Count > 0) parts.Add("more " + Join(common).Replace(" or ", " and "));
        if (rare.Count > 0) parts.Add("fewer " + Join(rare).Replace(" or ", " and "));
        return parts.Count == 0 ? "as the land decides" : string.Join("  ·  ", parts);
    }
}
