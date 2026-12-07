using Ck3MapGen.Config;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// A step on one of the religion dialog's rows. Each row offers only the steps that mean something
/// for it and names them its own way (<see cref="QuickReligion.Row.Steps"/>); Normal is always the
/// generator's own and writes nothing. Stored by number, so the numbers stay put.
/// </summary>
public enum QuickLevel { None = 0, Fewer = 1, Normal = 2, More = 3, All = 4 }

/// <summary>
/// A Quick world's religious landscape: how many faiths, how many are organised, how many have a
/// head, how many worship one god, and whether the organised ones get sees.
///
/// No "faiths per religion" row, though MapConfig has the setting: the generator reads it only to
/// decide how many religions there are, and each religion then splits into one to four faiths by
/// its own archetype roll. Fewer faiths per religion therefore made more religions and so more
/// faiths in all (34 to 43 on h121 seed 303, 2026-12-07), the opposite of what the row promised. Edited in the Cultures &amp; faiths step's religion dialog (<see cref="ReligionDialog"/>)
/// and written onto MapConfig's own faith settings by <see cref="ApplyTo"/>, so a world handed to
/// Complex shows the same choice in the grid. Only for invented peoples: real CK3 peoples keep
/// vanilla's faiths (<see cref="QuickChoices.ReligionInWorld"/>).
///
/// The same shape as <see cref="QuickGovernments"/>: a row table the dialog is drawn from, a
/// default the page drops (<see cref="IsDefault"/>), a few words for the Review row
/// (<see cref="Describe"/>).
/// </summary>
public sealed class QuickReligion
{
    public QuickLevel Faiths { get; set; } = QuickLevel.Normal;
    public QuickLevel Organised { get; set; } = QuickLevel.Normal;
    public QuickLevel Heads { get; set; } = QuickLevel.Normal;
    public QuickLevel Monotheism { get; set; } = QuickLevel.Normal;
    public QuickLevel Sees { get; set; } = QuickLevel.Normal;

    public QuickReligion Clone() => (QuickReligion)MemberwiseClone();

    /// <summary>One step of a row: its button text, its tooltip, and what it reads as in a summary.</summary>
    internal sealed record Step(QuickLevel Level, string Text, string Tip, string? Summary);

    /// <summary>
    /// One row: its name, a line under it, the steps it offers in order, how a step is written onto
    /// the config, and what it needs first (a row that must not be at None).
    /// </summary>
    internal sealed record Row(
        string Key, string Name, string Hint, Step[] Steps,
        Func<QuickReligion, QuickLevel> Get, Action<QuickReligion, QuickLevel> Set,
        Action<MapConfig, QuickLevel> Apply,
        Func<QuickReligion, bool>? Available = null, string? Needs = null);

    private const string Generator = "As the generator decides it.";

    /// <summary>
    /// The rows, in the order the dialog lists them. Values sit either side of MapConfig's defaults
    /// (Normal). Organisation is read against how tribal a faith's land is, which follows the era,
    /// so "Normal" organises more of a late world than of an early one; every step keeps that.
    /// </summary>
    internal static readonly Row[] Rows =
    [
        new("faiths", "Faiths", "How many religions and faiths share the world.",
            [
                new(QuickLevel.Fewer, "Few", "Fewer, bigger religions spread over wide lands.", "few faiths"),
                new(QuickLevel.Normal, "Normal", Generator, null),
                new(QuickLevel.More, "Many", "A patchwork of small religions and faiths.", "many faiths"),
            ],
            r => r.Faiths, (r, v) => r.Faiths = v,
            (cfg, v) => cfg.CountiesPerFaith = v switch
            {
                QuickLevel.Fewer => 40, QuickLevel.More => 15, _ => cfg.CountiesPerFaith,
            }),

        new("organised", "Organised faiths", "Organised faiths have a hierarchy; unreformed ones have to reform first.",
            [
                new(QuickLevel.None, "None", "Every faith starts unreformed: no heads of faith, no sees, no theocracies. Reform is the long game.", "every faith unreformed"),
                new(QuickLevel.Fewer, "Fewer", "Only faiths on mostly settled land are organised.", "fewer organised faiths"),
                new(QuickLevel.Normal, "Normal", Generator + " A faith is unreformed once a third of its land is tribal.", null),
                new(QuickLevel.More, "More", "Faiths stay organised until most of their land is tribal.", "more organised faiths"),
                new(QuickLevel.All, "All", "Every faith starts organised, however tribal its people.", "every faith organised"),
            ],
            r => r.Organised, (r, v) => r.Organised = v,
            (cfg, v) => cfg.UnreformedTribalShare = v switch
            {
                // Organised when the faith's tribal share is below this: 0 is never, just over 1 always.
                QuickLevel.None => 0, QuickLevel.Fewer => 0.15, QuickLevel.More => 0.6, QuickLevel.All => 1.01,
                _ => cfg.UnreformedTribalShare,
            }),

        new("heads", "Heads of faith", "A pope, patriarch or high priest at the head of an organised faith.",
            [
                new(QuickLevel.None, "None", "No faith starts with a head.", "no heads of faith"),
                new(QuickLevel.Fewer, "Fewer", "About a third as many heads.", "fewer heads of faith"),
                new(QuickLevel.Normal, "Normal", Generator + " Monotheist faiths are twice as likely to have one.", null),
                new(QuickLevel.More, "More", "About twice as many: most organised monotheist faiths have one.", "more heads of faith"),
            ],
            r => r.Heads, (r, v) => r.Heads = v,
            (cfg, v) => cfg.HeadOfFaithShare = v switch
            {
                QuickLevel.None => 0, QuickLevel.Fewer => 0.1, QuickLevel.More => 0.6, _ => cfg.HeadOfFaithShare,
            },
            r => r.Organised != QuickLevel.None, "organised faiths"),

        new("monotheism", "Monotheism", "Religions of one god. They gather in the settled heartlands.",
            [
                new(QuickLevel.None, "None", "Every religion worships many gods, or none at all.", "no monotheism"),
                new(QuickLevel.Fewer, "Fewer", "About a third as many monotheist religions.", "less monotheism"),
                new(QuickLevel.Normal, "Normal", Generator + " About a third of religions.", null),
                new(QuickLevel.More, "More", "Twice as many: most settled religions worship one god.", "more monotheism"),
            ],
            r => r.Monotheism, (r, v) => r.Monotheism = v,
            (cfg, v) => cfg.MonotheistShare = v switch
            {
                QuickLevel.None => 0, QuickLevel.Fewer => 0.12, QuickLevel.More => 0.7, _ => cfg.MonotheistShare,
            }),

        new("sees", "Sees", "Archbishops over the heartland of each organised faith with a clergy, as 1.20 gives Christianity.",
            [
                new(QuickLevel.None, "Off", "No sees, archbishops or regional rites, and so no prince-bishops.", "no sees"),
                new(QuickLevel.Normal, "On", Generator, null),
            ],
            r => r.Sees, (r, v) => r.Sees = v,
            (cfg, v) => { if (v == QuickLevel.None) cfg.GeneratedSees = false; },
            r => r.Organised != QuickLevel.None, "organised faiths"),
    ];

    /// <summary>Nothing moved: the generator's own religions.</summary>
    public bool IsDefault => Rows.All(r => r.Get(this) == QuickLevel.Normal);

    /// <summary>Whether a row means anything, given the rows it depends on.</summary>
    internal bool IsAvailable(Row row) => row.Available?.Invoke(this) ?? true;

    /// <summary>
    /// Onto the config's faith settings. Call it on a config just reset to defaults: Normal writes
    /// nothing, and the other steps are read against the defaults.
    /// </summary>
    public void ApplyTo(MapConfig cfg)
    {
        foreach (var row in Rows)
        {
            var level = row.Get(this);
            if (level != QuickLevel.Normal) row.Apply(cfg, level);
        }
    }

    /// <summary>
    /// The choice in a few words, for the Review row, the Cultures &amp; faiths card and the run
    /// log: "many faiths  ·  every faith organised  ·  no heads of faith". A row that cannot apply
    /// (heads with nothing organised) is left out.
    /// </summary>
    public string Describe()
    {
        var parts = Rows
            .Where(r => r.Get(this) != QuickLevel.Normal && IsAvailable(r))
            .Select(r => r.Steps.FirstOrDefault(s => s.Level == r.Get(this))?.Summary)
            .OfType<string>()
            .ToList();
        return parts.Count == 0 ? "the generator's own faiths" : string.Join("  ·  ", parts);
    }
}
