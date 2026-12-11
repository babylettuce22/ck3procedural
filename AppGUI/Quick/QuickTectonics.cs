using NoiseTool.Pipeline;
using NoiseTool.Stages;

namespace Ck3MapGen.AppGUI;

/// <summary>Where the first continents start, before the plates move them.</summary>
public enum QuickTectonicStart { Free, OneMass, TwoMasses, Scattered }

/// <summary>How the world meets the edge of the map.</summary>
public enum QuickMapEdges { SeaAllRound, SeaEastWest, LandMayTouch }

/// <summary>How many hotspot volcano chains.</summary>
public enum QuickVolcanoes { None, Few, Some, Many }

/// <summary>
/// The Tectonic map type's settings, in the plain terms the Tectonic window shows: each dial is
/// 0-100 (or a few named steps) and <see cref="Configure"/> turns them into the raw parameters of
/// the preset's <see cref="TectonicWorldStage"/> and <see cref="Ck3FitStage"/>. The defaults land
/// exactly on the shipped preset's own values, so an untouched window changes nothing.
///
/// Two kinds of setting, and the window treats them differently:
/// the world's story (<see cref="SameStory"/>) decides the plate simulation, which takes a couple
/// of seconds and is run on request; the land is how the finished run is dressed, cheap enough to
/// show as a dial moves.
/// </summary>
public sealed class QuickTectonics
{
    public const string MapTypeKey = "tectonic";

    // --- The world's story: these re-run the plates --------------------------------------------
    /// <summary>How many plates the world starts with, 4-24.</summary>
    public int Plates { get; set; } = 10;
    /// <summary>The map's land share, in percent (15-75).</summary>
    public int Land { get; set; } = 42;
    /// <summary>World age: young (0) to ancient (100).</summary>
    public int Age { get; set; } = 50;
    /// <summary>Plate speed: calm (0) to violent (100).</summary>
    public int Restlessness { get; set; } = 50;
    /// <summary>Continents: gathered into one (0) to scattered (100).</summary>
    public int Scatter { get; set; } = 30;
    public QuickTectonicStart Start { get; set; } = QuickTectonicStart.Free;

    /// <summary>
    /// The step the plates were stopped at in the Tectonic window, or null to stop where
    /// <see cref="Age"/> says. A run stopped at a step and one made straight to it are the same
    /// world, so this is all a regenerate needs to build what was watched.
    /// </summary>
    public int? StoppedAt { get; set; }

    /// <summary>
    /// A start arranged by hand in the Tectonic window (<see cref="NoiseTool.Core.Tectonics.PlateStart.Encode"/>),
    /// or null to scatter the plates from the seed. With one, the plate count is the layout's.
    /// </summary>
    public string? Layout { get; set; }

    /// <summary>The step a run stops at by itself for an age (young 250 to ancient 690).</summary>
    public static int StepsForAge(int age) => (int)Math.Round(250 + 440 * F(age));

    /// <summary>The step the world is taken from.</summary>
    public int Steps => StoppedAt ?? StepsForAge(Age);

    /// <summary>The simulation's plate speed multiplier for <see cref="Restlessness"/>.</summary>
    public float Speed => 0.55f + 0.9f * F(Restlessness);

    // --- The land: dressing, live ----------------------------------------------------------------
    /// <summary>Mountain height: low (0) to towering (100).</summary>
    public int Height { get; set; } = 50;
    /// <summary>Mountain width: narrow (0) to broad (100).</summary>
    public int Width { get; set; } = 50;
    /// <summary>Ranges: worn (0) to jagged (100).</summary>
    public int Jagged { get; set; } = 50;
    /// <summary>Coastline: smooth (0) to ragged (100).</summary>
    public int Coast { get; set; } = 50;
    public QuickVolcanoes Volcanoes { get; set; } = QuickVolcanoes.Few;
    public QuickMapEdges Edges { get; set; } = QuickMapEdges.SeaAllRound;

    public QuickTectonics Clone() => (QuickTectonics)MemberwiseClone();

    /// <summary>Whether two settings run the same simulation (only the land differs).</summary>
    public bool SameStory(QuickTectonics other) => SameRun(other) && Steps == other.Steps;

    /// <summary>Whether two settings start the same run: the same history, perhaps stopped at different steps.</summary>
    public bool SameRun(QuickTectonics other) =>
        Plates == other.Plates && Land == other.Land && Restlessness == other.Restlessness
        && Scatter == other.Scatter && Start == other.Start && Layout == other.Layout;

    /// <summary>These land settings with <paramref name="story"/>'s story settings.</summary>
    public QuickTectonics WithStoryOf(QuickTectonics story)
    {
        var copy = Clone();
        copy.Plates = story.Plates; copy.Land = story.Land; copy.Age = story.Age; copy.StoppedAt = story.StoppedAt;
        copy.Layout = story.Layout;
        copy.Restlessness = story.Restlessness; copy.Scatter = story.Scatter; copy.Start = story.Start;
        return copy;
    }

    /// <summary>
    /// Writes these settings (null: the defaults) onto a pipeline's Tectonic World and Fit to CK3
    /// stages. Does nothing to a pipeline without them, so it is safe to call for every map type.
    /// <paramref name="relief"/> is the Quick page's own relief choice, which scales the mountains.
    /// </summary>
    public static void Configure(HeightPipeline pipeline, QuickTectonics? settings, QuickRelief relief)
    {
        var world = pipeline.Stages.OfType<TectonicWorldStage>().FirstOrDefault();
        if (world is null) return;
        var t = settings ?? new QuickTectonics();
        t.ApplyTo(world.Params, relief);
        world.StartLayout = t.Layout;
        if (pipeline.Stages.OfType<Ck3FitStage>().FirstOrDefault() is { } fit)
            fit.Params.Set("lift", t.Lift(relief));
    }

    /// <summary>The relief choice as a factor on mountain height.</summary>
    private static float ReliefScale(QuickRelief relief) => relief switch
    {
        QuickRelief.Lowlands => 0.8f,
        QuickRelief.Highlands => 1.2f,
        _ => 1f,
    };

    private static float F(int v) => Math.Clamp(v, 0, 100) / 100f;

    public void ApplyTo(ParamSet p, QuickRelief relief = QuickRelief.Standard)
    {
        float scale = ReliefScale(relief);
        float scatter = F(Scatter);

        p.Set("plates", Math.Clamp(Plates, 2, 40));
        p.Set("landShare", Math.Clamp(Land, 5, 90) / 100f);
        p.Set("continents", Math.Clamp(Land / 100f * 1.43f, 0.1f, 0.9f));
        p.Set("steps", Math.Clamp(Steps, 0, 6000));
        p.Set("speed", Speed);
        p.Set("rifts", (int)Math.Round(0.8f + 4f * scatter));

        float freq = 1.5f + 2.4f * scatter;
        p.Set("layout", Start switch
        {
            QuickTectonicStart.OneMass => 1,
            QuickTectonicStart.TwoMasses => 2,
            _ => 0,
        });
        if (Start == QuickTectonicStart.Scattered) freq *= 1.8f;
        p.Set("cratonFrequency", freq);

        p.Set("massif", (0.14f + 0.4f * F(Height)) * scale);
        p.Set("amplitude", (0.35f + 0.5f * F(Height)) * scale);
        p.Set("beltCells", (int)Math.Round(2 + 4 * F(Width)));
        p.Set("mountainStart", 0.72f - 0.24f * F(Width));
        p.Set("sharpness", 1.2f + 1.5f * F(Jagged));
        p.Set("coastNoise", 0.03f + 0.12f * F(Coast));
        p.Set("hotspots", Volcanoes switch
        {
            QuickVolcanoes.None => 0,
            QuickVolcanoes.Few => 3,
            QuickVolcanoes.Some => 5,
            _ => 8,
        });
        p.Set("edges", Edges switch
        {
            QuickMapEdges.LandMayTouch => 0,
            QuickMapEdges.SeaEastWest => 2,
            _ => 1,
        });
    }

    /// <summary>The Fit to CK3 stage's lift: mountain height and the relief choice, gently.</summary>
    public float Lift(QuickRelief relief) =>
        Math.Clamp((0.85f + 0.3f * F(Height)) * (1f + (ReliefScale(relief) - 1f) * 0.5f), 0.5f, 1.5f);

    /// <summary>One line for the run log.</summary>
    public string Summary() =>
        $"tectonic: {Plates} plates, {Land}% land, {(StoppedAt is { } at ? $"stopped at step {at}" : $"age {Age} ({Steps} steps)")}, " +
        $"restless {Restlessness}, scatter {Scatter}, start {Start}{(Layout is null ? "" : ", plates arranged by hand")}; " +
        $"mountains height {Height} width {Width} jagged {Jagged}, coast {Coast}, volcanoes {Volcanoes}, edges {Edges}";
}
