using System.Text;
using System.Text.RegularExpressions;
using Ck3MapGen.Io;
using Ck3MapGen.MapGen;

namespace Ck3MapGen.Emit;

/// <summary>
/// Keeps vanilla and DLC script working against a map that shares none of its identifiers.
///
/// The rule learned the hard way: **do not blank vanilla data — re-declare its identifiers.**
/// A missing key is a hard script error, not a warning, because base-game and DLC content
/// hardcodes region and title keys everywhere.
/// </summary>
public static partial class CompatibilityWriter
{
    private static readonly System.Globalization.CultureInfo Invariant =
        System.Globalization.CultureInfo.InvariantCulture;

    /// <summary>
    /// Vanilla's camera extents, and the province map they are authored against. Camera space is
    /// provinces space, so all four scale with <see cref="Config.MapConfig.MapScale"/>.
    ///
    /// Neither panning bound is the map's own size, which is why they are copied rather than
    /// assumed: 9090 is inside a 9216-wide map while 4696 is outside a 4608-tall one. The bound is
    /// on the camera's centre, so the horizontal one stops short of the edge and the vertical one
    /// overshoots to let the view sit past the poles. Scaling vanilla's numbers keeps that
    /// asymmetry instead of inventing a model for it.
    /// </summary>
    private const double VanillaPanningWidth = 9090;
    private const double VanillaPanningHeight = 4696;
    private const int VanillaProvinceHeight = 4608;

    /// <summary>
    /// Vanilla's ZOOM_STEPS ladder, purely so a starting step can be chosen from it. The ladder
    /// itself is left alone — it is shared with five parallel tilt arrays that have to stay the
    /// same length, and camera height is absolute, so the steps mean the same thing on any map.
    /// </summary>
    private static readonly int[] ZoomSteps =
    [
        70, 90, 114, 142, 174, 210, 250, 295, 344, 396, 453, 513, 576, 643, 713, 787, 865, 948,
        1036, 1130, 1233, 1345, 1470, 1609, 1768, 1949, 2159, 2406, 2699, 3050, 3477, 4000, 4649,
        5464, 6500
    ];

    /// <summary>
    /// Vanilla's ZOOM_STEPS_MIN_TILT and ZOOM_STEPS_MAX_TILT — how far the player is allowed to
    /// tilt the camera at each step, in degrees from horizontal, so 90 is straight down and 0 is
    /// looking at the horizon. Both are parallel to <see cref="ZoomSteps"/> and must stay exactly
    /// as long: the engine indexes them by zoom step, and a short array is not a narrower range,
    /// it is whatever is past the end.
    ///
    /// Copied rather than computed because the curves are hand-authored, not a formula — the min
    /// climbs 40 to 55 and then holds, and both drop back at step 34, which is the map-table view
    /// rather than a further-out map view.
    ///
    /// Unlike the panning bounds these are map-size independent. A tilt limit is an angle, and the
    /// angle that looks right at a given camera height does not change because the world under it
    /// got smaller.
    /// </summary>
    private static readonly int[] VanillaMinTilt =
    [
        40, 41, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 52, 53, 54, 54, 54, 55, 55, 55, 55, 55, 55,
        55, 55, 55, 55, 55, 55, 55, 55, 55, 55, 55, 50
    ];

    private static readonly int[] VanillaMaxTilt =
    [
        70, 73, 76, 78, 80, 82, 84, 85, 86, 87, 88, 88, 89, 89, 89, 89, 89, 89, 89, 89, 89, 89, 89,
        89, 89, 89, 89, 89, 89, 89, 89, 89, 89, 89, 89
    ];

    /// <summary>
    /// How far past vanilla each tilt bound is pushed, in degrees, to give the camera more freedom
    /// at both ends than the base game allows.
    ///
    /// Only the bounds move. ZOOM_STEPS_TILT — the angle the camera rests at, and returns to — is
    /// deliberately not written, which leaves vanilla's. That is what makes this change purely
    /// permissive: a widened range still contains vanilla's resting angle at every step, so nothing
    /// looks different until the player actually tilts, and the engine never has to clamp a resting
    /// angle that fell outside its own bounds.
    ///
    /// Was 15 until 2026-10-05. That let the close camera drop to 25 degrees, which read as a
    /// different game from vanilla's 40 and nearly doubled the shadow strip at the map edge; 8
    /// keeps some freedom (32 degrees up close) while staying close to the base game's feel.
    /// </summary>
    private const int TiltWidening = 8;

    /// <summary>
    /// Floor on the oblique end. Below roughly this the camera is flat enough to look past the map
    /// entirely, and on a generated map — which is smaller than vanilla's — that means the far edge
    /// and the surround plane in frame.
    ///
    /// Slack at the current widening: vanilla's tightest min is 40, so 32 is the real floor. It is
    /// here so that raising <see cref="TiltWidening"/> runs into a documented limit rather than
    /// walking the near steps down to zero.
    /// </summary>
    private const int MinTiltFloor = 20;

    /// <summary>
    /// Ceiling on the top-down end, and it is 89 rather than 90 on purpose. At exactly 90 the view
    /// direction is parallel to the world up axis and the camera basis is degenerate — vanilla caps
    /// every step at 89 for the same reason. This bound binds hard: vanilla is already at 89 from
    /// step 12 out, so widening the top end only buys anything at close zoom.
    /// </summary>
    private const int MaxTiltCeiling = 89;

    // The handoff bias moved to MapConfig.FlatMapHandoffBias, which carries the whole argument for
    // it — most of all that ScaleZoomStep is the only place it may be applied, because the map
    // going flat and the map table fading in are a pair that has to move together.

    /// <summary>Vanilla's START_ZOOM_STEP.</summary>
    private const int VanillaStartZoomStep = 33;

    /// <summary>
    /// Vanilla's ZOOM_AUDIO_PARAMETER_SCALE. The audio system is handed camera height times this,
    /// so scaling the ladder without scaling this inversely would tell it the camera is lower than
    /// vanilla ever reports.
    /// </summary>
    private const double VanillaZoomAudioScale = 0.1;

    /// <summary>
    /// The zoom ladder moved onto this map — vanilla's heights times <see cref="MapConfig.MapScale"/>.
    ///
    /// **Why this is here: the indices.** Vanilla ships around twenty-five
    /// <c>*_VISIBLE_ZOOM_STEPS</c> settings — forts, units, combats, holdings, realm capitals — plus
    /// <c>MAX_PAN_TO_ZOOM_STEP</c> and <c>WATER_BORDERS_ZOOM_STEP</c>, all of them *indices* into
    /// this ladder, and none of them overridden here. While the ladder kept vanilla's absolute
    /// heights on a smaller map, every one of those was mis-framed: things appeared and vanished at
    /// the wrong share of the zoom. Moving the heights fixes all of them at once, for free, and is
    /// why <c>NearestZoomStep</c>, <c>ViewScale</c> and the height-rescaling half of
    /// <see cref="ScaleZoomStep"/> could be deleted rather than fixed.
    ///
    /// **What it is not here for.** It was built to fix terrain visibly stopping mid-morph at
    /// maximum zoom on a small map, and it did not. That theory came from real measurements —
    /// on a 4607-wide map the live pipeline reports <c>NormQuadtreeToWorld</c> 8191 and
    /// <c>QuadtreeLeafNodeScale</c> 0.00195, exactly 1/512, so the quadtree leaf is 16 world units
    /// where vanilla's 9215-wide map gets 16384/512 = 32 — and the inference that LOD therefore
    /// ran out of ladder was wrong. Captured in game afterwards: the finest node actually rendered
    /// is <c>NodeScale</c> 256, a 32 world-unit node, which at 2 heightmap px per world unit puts
    /// one vertex on every texel; the engine declines to go finer because there is nothing left to
    /// resolve. And <c>LodLerpFactor</c> read 2526 of 65535 — the morph was 96% settled.
    ///
    /// The artefact turned out to be resolution-dependent and largely CK3's own: it is faintly
    /// present on vanilla's map under the same widened tilt, and absent from this generator's
    /// output at vanilla dimensions. Everything in the renderer that produces it works in absolute
    /// world units — 32-unit nodes, a 0.8-unit normal probe, a 6-unit border ribbon lifted 0.02 —
    /// while a smaller map resamples the same world into fewer pixels, so terrain features shrink
    /// toward those fixed scales. <see cref="MapConfig.ScaleReliefWithMapSize"/> corrects the
    /// vertical half of that and nothing can correct the horizontal half but more pixels.
    ///
    /// All 35 entries, and strictly increasing: the five tilt and stick arrays are indexed in
    /// parallel with it, and two steps landing on the same height after rounding would give the
    /// zoom two rungs it cannot tell apart.
    /// </summary>
    private static int[] ScaledZoomSteps(Config.MapConfig cfg)
    {
        var ladder = new int[ZoomSteps.Length];
        int last = 0;

        for (int i = 0; i < ZoomSteps.Length; i++)
        {
            int height = Math.Max(MinNearZoomHeight, (int)Math.Round(ZoomSteps[i] * cfg.MapScale));
            ladder[i] = last = Math.Max(height, last + 1);
        }

        return ladder;
    }

    /// <summary>
    /// Floor on the near end of the scaled ladder, in world units, so the camera cannot be zoomed
    /// into the ground on a small map.
    ///
    /// <c>NCamera.ZNEAR</c> is 10, and at the most oblique angle this writer allows — step 0's
    /// widened minimum tilt, 32 degrees — a step of S puts the camera S*sin(32) = 0.53*S above the
    /// point it looks at. 40 gives 21.2 world units, clear of the near plane with terrain relief to
    /// spare. Unfloored, a 0.222-scale map would open step 0 at 16 world units, which is 8.5 above
    /// ground: the near plane would start cutting away the hillside in front of the camera.
    ///
    /// It binds only below half scale — at MapScale 0.5 step 0 lands on 35 and is nudged to 40, at
    /// vanilla size it never applies. And it costs nothing this scaling is kept for: the flat-map
    /// handoff, the start view, and the two dozen vanilla <c>*_VISIBLE_ZOOM_STEPS</c> indices that
    /// ride on the ladder all live at the far end, well above the floor.
    ///
    /// The monotonic pass below is what absorbs it. Several near steps can clamp to the same height
    /// and then get pushed apart by one unit each, which is a squashed close end rather than a
    /// broken one — the alternative, clamping the *scale factor*, would drag the far end off
    /// vanilla's framing to protect the near end, and the far end is the half that matters.
    /// </summary>
    private const int MinNearZoomHeight = 40;

    /// <summary>
    /// Vanilla's FLAT_MAP_ZOOM_STEP — the step at which the terrain gives way to the paper map on
    /// the tabletop.
    ///
    /// This has to be overridden for the same reason every other zoom step does: a step is an
    /// absolute camera height, and on a smaller map the whole world is in view far below step 21.
    ///
    /// It is specifically load-bearing for <see cref="MapTableWriter"/>. Vanilla's map-table layers
    /// fade in at exactly 21, so the tabletop appears on the same frame the map goes flat. Scaling
    /// the layer fade — which MapTableWriter does — while leaving this at 21 pulls the two apart and
    /// leaves a window of nine-odd zoom steps where the physical table is drawn under a map that is
    /// still 3D terrain. That is worse than either error alone, so the pair moves together.
    /// </summary>
    private const int VanillaFlatMapZoomStep = 21;

    /// <summary>
    /// Vanilla's SURROUND_MAP_INNER_RECT, in the order the define writes it:
    /// <c>x-start, z-start, x-end, z-end</c>.
    ///
    /// World-space XZ, on vanilla's 9216x4608 map. gfx/FX/surroundmap.shader settles that: the
    /// surround is a flat plane whose vertices arrive as <c>float2 position</c> and are lifted
    /// straight to <c>float3( position.x, FlatMapHeight, position.y )</c>, with the mask sampled at
    /// <c>position / MapSize</c>. The rect is not in the shader's constant buffer, so it is what
    /// builds that mesh on the CPU — and the inner one is the hole in the middle where the map
    /// shows through.
    ///
    /// Left at vanilla's numbers the hole is cut for a world twice ours across: on a 5760x2848 map
    /// the z-end of 3700 is 850 units past the southern edge. The surround plane then overlaps the
    /// map plane — both at FLAT_MAP_HEIGHT — and the overlap has hard, axis-aligned rectangular
    /// edges, which is what the clipped map corners in the flat map view actually are.
    ///
    /// The component semantics are genuinely unclear and are not worth guessing at: 500 and 500 on
    /// x read as insets from either edge, while 1000 and 3700 on z read as absolute coordinates
    /// spanning the middle 59% of the map. It does not matter. Every reading is a length along one
    /// axis of a 9216x4608 world, linear in that dimension with no constant term, so scaling the x
    /// pair by the width ratio and the z pair by the height ratio reproduces vanilla's geometry
    /// proportionally under all of them — and reduces to vanilla's own numbers exactly when the map
    /// is vanilla-sized.
    /// </summary>
    private static readonly double[] VanillaSurroundInnerRect = [500.0, 1000.0, 500.0, 3700.0];

    /// <summary>
    /// Vanilla's government list, plus ours.
    ///
    /// A government type declared in <c>common/governments</c> is NOT registered until its key also
    /// appears in <c>NGovernment.GOVERNMENT_TYPES</c>. Miss it and the game logs a wall of
    /// "Could not find the preregistered modifier type 'x_government_opinion'" — one per contract
    /// modifier — and the government half-exists thereafter. ck3-tiger does not catch this: the
    /// script files are all valid, and the missing piece is an engine registration list.
    ///
    /// Read from the installed game rather than hardcoded. The list is thirty-odd entries that
    /// Paradox adds to every major patch, and a stale copy would silently *remove* whichever
    /// governments were added since — a far worse failure than the one it fixes.
    /// </summary>
    private static string GovernmentTypes(string gameDir, Config.MapConfig cfg)
    {
        string source = Path.Combine(gameDir, "common", "defines", "00_defines.txt");
        if (!cfg.EnableWilderness || !File.Exists(source)) return "";

        string text = File.ReadAllText(source);

        int start = text.IndexOf("GOVERNMENT_TYPES", StringComparison.Ordinal);
        int open = start < 0 ? -1 : text.IndexOf('{', start);
        int end = open < 0 ? -1 : ScriptScan.BlockEnd(text, open);

        List<string> entries = end < 0 ? [] : System.Text.RegularExpressions.Regex
            .Matches(text[(open + 1)..(end - 1)], "\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .ToList();

        if (entries.Count == 0)
        {
            // Said out loud: without this list the wilderness and colony governments are never
            // registered, and the game only half-loads them, with errors pointing elsewhere.
            Console.WriteLine("  defines: WARNING no GOVERNMENT_TYPES list found in 00_defines.txt — "
                + "vanilla has changed shape; wilderness_government and colony_government are not registered");
            return "";
        }

        // Both of ours, and both from BaseFilesToCopy/Wilderness/common/governments — which is why
        // they are gated on EnableWilderness above. colony_government was missing here while its
        // file shipped, so setup.log carried twelve "Could not find the preregistered modifier
        // type 'colony_government_opinion'" errors and the government half-existed.
        entries.Add("wilderness_government");
        entries.Add("colony_government");

        var b = new JominiBuilder();
        b.Blank();
        b.Comment("""
                  Vanilla's list, read from the installed game, plus the governments we add.
                  A government absent from here is never registered, whatever common/governments says.
                  """);

        using (b.Block("NGovernment"))
        using (b.Block("GOVERNMENT_TYPES"))
            foreach (string entry in entries) b.Token($"\"{entry}\"");

        Console.WriteLine($"  defines: GOVERNMENT_TYPES {entries.Count} entries "
                          + $"({entries.Count - 2} vanilla + wilderness + colony)");

        return b.ToString();
    }

    /// <summary>
    /// Overrides NJominiMap so the engine's world size matches the province map we actually
    /// ship. This is not optional and it is easy to miss.
    ///
    /// WORLD_EXTENTS_X/Z are in *provinces-map* space and vanilla's values (9215 / 4607) are
    /// size-minus-one for its 9216x4608 map. Leaving them alone means CK3 addresses a world
    /// several times larger than our provinces.png, so every province centroid, locator,
    /// pathfinding node and terrain lookup lands in the wrong place — with nothing logged,
    /// because none of it is a script error.
    /// </summary>
    public static void WriteDefines(string modDir, string gameDir, Config.MapConfig cfg)
    {
        string dir = Path.Combine(modDir, "common", "defines");
        Directory.CreateDirectory(dir);

        // Sorts last on purpose. Defines are merged across every file in the directory and the
        // last one loaded wins, so a baseline file like ck2rpg's 01_gen_defines.txt would
        // otherwise silently override our world size with the template map's.

        // WORLD_EXTENTS_Y and WATERLEVEL stay at vanilla's values on every map size.
        //
        // A heightmap value has to mean the same height everywhere, so the engine-side pair stays
        // put and the map-size correction is applied to the terrain instead. These were briefly
        // scaled by map size, which was an attempt to cancel out terrain that came out too steep
        // on small maps — two errors pointing opposite ways rather than one fix.
        //
        // The terrain side is MapGen.HeightmapNormalizer.CompressRelief, reached through
        // MapConfig.ScaleReliefWithMapSize. It used to be MapConfig.SlopeScaleFor, which 38b5fe8
        // deleted along with terrain generation — so between then and 2026-08-22 this comment
        // promised a correction that no longer existed, and nothing was scaling the terrain at
        // all. That is worth knowing if the pair here is ever revisited: the argument for keeping
        // them constant only holds while something else is doing the scaling.
        //
        // The ratio is load-bearing either way, though not for the reason this comment gave until
        // 2026-08-23. Vanilla's own note on the define reads `WATERLEVEL = 3 ### 0.06 in 0-1, 19 in
        // 0-255`, and its two halves contradict each other: 3/50 is 0.06, which is 15.3/255, not 19.
        // RenderDoc settled which half is true — the water vertex shader's `_WaterHeight` reads 3.0,
        // so the sea is drawn at MapDataWriter.WaterPlane16 (3932), *below* MapDataWriter.WaterLevel16
        // (4883). 19/255 is a separate convention, for where land begins in the file, and the gap
        // between the two is what vanilla renders as beach.
        //
        // So what this pair fixes is where the sea is drawn against every height in the map. Move one
        // without the other and the waterline slides against terrain both hypsometric curves have
        // already placed.
        const string extentY = "50";
        const string waterLevel = "3";

        ParadoxText.WriteBom(Path.Combine(dir, "zz_generated_defines.txt"),
            $$"""
              # World size must match map_data/provinces.png, not vanilla's map.
              NJominiMap = {
              	WORLD_EXTENTS_X = {{cfg.ProvinceWidth - 1}}
              	WORLD_EXTENTS_Y = {{extentY}}
              	WORLD_EXTENTS_Z = {{cfg.ProvinceHeight - 1}}
              	WATERLEVEL = {{waterLevel}}
              }
              {{EndDate(cfg)}}{{GovernmentTypes(gameDir, cfg)}}
              """);

        Console.WriteLine($"  defines: WORLD_EXTENTS {cfg.ProvinceWidth - 1} x {extentY} x {cfg.ProvinceHeight - 1}, " +
                          $"WATERLEVEL {waterLevel} (vanilla 9215 x 50 x 4607, 3)");

        WriteCameraDefines(modDir, cfg);
    }

    /// <summary>
    /// Overrides the two blocks that place the map and the camera in world space, so both are
    /// bounded by the map we ship rather than by vanilla's.
    ///
    /// NGraphics carries the pair that decide where the flat map begins:
    /// <c>FLAT_MAP_ZOOM_STEP</c>, which has to travel with the map-table layer fades
    /// <see cref="MapTableWriter"/> moves, and <c>SURROUND_MAP_INNER_RECT</c>, the world-space
    /// hole the surround plane leaves for the map to show through.
    ///
    /// Written into <c>common/defines/graphic/</c>, next to vanilla's own 00_graphics.txt, rather
    /// than alongside our NJominiMap override one directory up. Defines merge across the whole
    /// tree and the last file loaded wins, so being in the same directory is what makes "sorts
    /// after 00_graphics.txt" a fact about one directory listing instead of an assumption about
    /// how the loader walks subdirectories.
    ///
    /// START_LOOK_AT is the reason this matters beyond tidiness. Vanilla opens the camera at
    /// { 5000 0 2300 }, which is the middle of a 9216x4608 map and *off* every smaller one — at
    /// the standard 3072x1536 province raster it is past the eastern edge by more than half the
    /// map's width. It is set to the centre here rather than scaled from vanilla's, whose 0.54
    /// along x is Europe rather than anything a generated map has.
    /// </summary>
    private static void WriteCameraDefines(string modDir, Config.MapConfig cfg)
    {
        string dir = Path.Combine(modDir, "common", "defines", "graphic");
        Directory.CreateDirectory(dir);

        // START_LOOK_AT is deliberately not reverted under VanillaCamera — see that setting.
        double panWidth = cfg.VanillaCamera
            ? VanillaPanningWidth
            : Math.Round(cfg.Scaled(VanillaPanningWidth));
        double panHeight = cfg.VanillaCamera
            ? VanillaPanningHeight
            : Math.Round(VanillaPanningHeight * cfg.ProvinceHeight / VanillaProvinceHeight);

        double lookX = cfg.ProvinceWidth / 2.0;
        double lookZ = cfg.ProvinceHeight / 2.0;

        // Vanilla's own indices now, both of them. With the ladder scaled they already mean the
        // same share of the map in view that they mean in vanilla — which is what the old
        // height-rescaling was trying and failing to reproduce.
        int startStep = VanillaStartZoomStep;
        int flatStep = ScaleZoomStep(VanillaFlatMapZoomStep, cfg);

        var ladder = cfg.VanillaCamera ? ZoomSteps : ScaledZoomSteps(cfg);

        string zoomBlock = cfg.VanillaCamera
            ? ""
            : $$"""

                	# The ladder scaled onto this map, because every zoom-step *index* in the game rides on
                	# it — MAX_PAN_TO_ZOOM_STEP, WATER_BORDERS_ZOOM_STEP, the flat-map handoff. Left at
                	# vanilla's absolute heights on a smaller map, all of them frame the wrong share of the
                	# zoom. The near end is floored so the camera cannot end up inside the ground.
                	#
                	# The *_VISIBLE_ZOOM_STEPS ranges, the realm colour fill and the map-object layer fades
                	# are the exception and are rewritten instead: what they gate is fixed-size objects on
                	# fixed-size provinces, which want the camera height held rather than the share of the
                	# map.
                	ZOOM_STEPS = { {{string.Join(" ", ladder)}} }
                	ZOOM_AUDIO_PARAMETER_SCALE = {{(VanillaZoomAudioScale / cfg.MapScale).ToString("F4", Invariant)}}
                """;

        // Two blocks, because the four keys do not live in one. FLAT_MAP_ZOOM_STEP and
        // SURROUND_MAP_INNER_RECT are NGraphics; the panning bounds and the start view are NCamera.
        // Writing either into the other block is silently ignored — it parses, it merges, and it
        // governs nothing.
        double widthRatio = cfg.MapScale;
        double heightRatio = (double)cfg.ProvinceHeight / VanillaProvinceHeight;

        string innerRect = string.Join(" ", VanillaSurroundInnerRect.Select((v, i) =>
            (v * (i % 2 == 0 ? widthRatio : heightRatio)).ToString("F1", Invariant)));

        // Array defines are replaced whole, not merged element by element, so both rows go out at
        // full length even though the max row only changes at its near end.
        string minTilt = string.Join(" ", VanillaMinTilt.Select(v => Math.Max(v - TiltWidening, MinTiltFloor)));
        string maxTilt = string.Join(" ", VanillaMaxTilt.Select(v => Math.Min(v + TiltWidening, MaxTiltCeiling)));

        // Armies, holdings and banners, moved back onto the camera heights vanilla draws them at
        // and then carried out to this map's handoff. Without this the bias buys 3D terrain that
        // nothing stands on. Empty under VanillaCamera.
        string entityBlocks = EntityVisibilityDefines(cfg, flatStep);

        // The realm colour fill, moved out with the tree fades it starts on. NTerrainCulling is its
        // own block; the other keys in it are left to vanilla.
        var (colorStart, colorFull) = RealmColorSteps(cfg, flatStep);
        string realmColorBlock = cfg.VanillaCamera
            ? ""
            : $$"""

                # Realm colours start filling on the step the tree layers finish fading, as in vanilla,
                # both moved to vanilla's camera height and then {{cfg.DetailFadeBias:+0;-0;0}} steps out.
                NTerrainCulling = {
                	REALM_COLOR_MAP_START_ZOOM_STEP = {{colorStart}}
                	REALM_COLOR_MAP_FULLY_ZOOM_STEP = {{colorFull}}
                }
                """;

        ParadoxText.WriteBom(Path.Combine(dir, "zz_generated_graphics.txt"),
            $$"""
              # Map geometry and camera extents must match map_data/provinces.png, not vanilla's map.
              NGraphics = {
              	FLAT_MAP_ZOOM_STEP = {{flatStep}}
              	SURROUND_MAP_INNER_RECT = { {{innerRect}} }
              }

              NCamera = {
              	PANNING_WIDTH = {{panWidth.ToString(Invariant)}}
              	PANNING_HEIGHT = {{panHeight.ToString(Invariant)}}
              	START_LOOK_AT = { {{lookX.ToString("F1", Invariant)}} 0 {{lookZ.ToString("F1", Invariant)}} }
              	START_ZOOM_STEP = {{startStep}}
              {{zoomBlock}}
              	# Tilt bounds widened {{TiltWidening}} degrees past vanilla at both ends. Degrees from
              	# horizontal: 90 is straight down, 0 is the horizon. ZOOM_STEPS_TILT is left at
              	# vanilla's, so the camera still rests where the base game puts it.
              	ZOOM_STEPS_MIN_TILT = { {{minTilt}} }
              	ZOOM_STEPS_MAX_TILT = { {{maxTilt}} }
              }
              {{realmColorBlock}}
              {{entityBlocks}}
              """);

        if (cfg.VanillaCamera)
            Console.WriteLine("  camera: VANILLA CAMERA DIAGNOSTIC — vanilla zoom ladder, panning "
                              + "and flat-map handoff. Tilt stays widened, start view stays on this "
                              + "map's centre. Not a release setting.");

        Console.WriteLine($"  camera: panning {panWidth} x {panHeight}, look at " +
                          $"{lookX:F0},{lookZ:F0}, zoom step {startStep} ({ladder[startStep]}), " +
                          $"flat map at step {flatStep} ({ladder[flatStep]}) " +
                          $"(vanilla 9090 x 4696, 5000,2300, 33, 21)");

        if (!cfg.VanillaCamera)
        {
            int shortfall = DetailShortfallSteps(cfg);
            int worldWidth = cfg.ProvinceWidth - 1;
            Console.WriteLine($"  camera: terrain LOD {LodOctaves(cfg):F2} octaves "
                              + $"({worldWidth} world units / {FinestNodeWorldUnits(cfg):F0}-unit finest node, "
                              + $"vanilla 8.17); handoff bias {cfg.FlatMapHandoffBias:+0;-0;0} "
                              + (cfg.ScaleHandoffToDetail
                                  ? $"{shortfall:+0;-0;0} detail = {HandoffOffset(cfg):+0;-0;0} steps"
                                  : "steps, detail correction OFF")
                              + $", terrain to {ladder[flatStep] * 100.0 / worldWidth:F1}% of world width "
                              + "(vanilla 23.4% at this bias)");

            if (cfg.ScaleHandoffToDetail && shortfall != 0
                && cfg.FlatMapHandoffBias + shortfall < MinFlatMapZoomStep - VanillaFlatMapZoomStep)
                Console.WriteLine($"  camera: detail correction floored at step {MinFlatMapZoomStep} "
                                  + "— this map is small enough that the correction would have removed "
                                  + "3D terrain outright");
        }

        if (!cfg.VanillaCamera)
            Console.WriteLine($"  camera: zoom ladder scaled to {ladder[0]}..{ladder[^1]} world units "
                              + $"(vanilla {ZoomSteps[0]}..{ZoomSteps[^1]}), so every vanilla "
                              + "zoom-step index — pan-to, water borders, flat map — frames the "
                              + $"same share of the map it does there{(ladder[0] == MinNearZoomHeight ? "; near end floored" : "")}");

        if (!cfg.VanillaCamera)
        {
            int unitCull = ShiftEntityStep(VanillaUnitCullStep, cfg, flatStep);
            Console.WriteLine("  entities: zoom indices matched back onto vanilla's camera heights "
                              + $"({EntityHeightMatchSteps(cfg):+0;-0;0} steps at the army cutoff), then "
                              + $"{cfg.FlatMapHandoffBias:+0;-0;0} out to the handoff — army "
                              + $"meshes fade to nothing by step {unitCull} ({ladder[unitCull]} world "
                              + $"units, vanilla 15/787), banners to "
                              + $"{ShiftEntityStep(VanillaUnitIconStep, cfg, flatStep)} (vanilla 16), "
                              + $"holdings to {ShiftEntityStep(VanillaHoldingCullStep, cfg, flatStep)} "
                              + $"(vanilla 8), flat map at {flatStep} (vanilla 21)");

            int treeFade = DetailFadeStep(VanillaRealmColorStartStep, cfg);
            Console.WriteLine($"  detail: trees and map objects fade by step {treeFade} "
                              + $"({ladder[treeFade]} world units, vanilla 9/{ZoomSteps[9]}), "
                              + $"{cfg.DetailFadeBias:+0;-0;0} past vanilla's height; realm colour fills "
                              + $"{colorStart}-{colorFull} (vanilla 9-15)");
        }

        Console.WriteLine($"  surround: inner rect {innerRect} (vanilla 500.0 1000.0 500.0 3700.0)");
        Console.WriteLine($"  camera: tilt widened {TiltWidening} deg, "
                          + $"closest step {Math.Max(VanillaMinTilt[0] - TiltWidening, MinTiltFloor)}"
                          + $"-{Math.Min(VanillaMaxTilt[0] + TiltWidening, MaxTiltCeiling)}, "
                          + $"furthest {Math.Max(VanillaMinTilt[^1] - TiltWidening, MinTiltFloor)}"
                          + $"-{Math.Min(VanillaMaxTilt[^1] + TiltWidening, MaxTiltCeiling)} "
                          + $"(vanilla {VanillaMinTilt[0]}-{VanillaMaxTilt[0]}, "
                          + $"{VanillaMinTilt[^1]}-{VanillaMaxTilt[^1]})");
    }

    /// <summary>
    /// A zoom-ladder index authored against vanilla's map, moved onto this one — which, now that
    /// <see cref="ScaledZoomSteps"/> moves the ladder itself, is just <see cref="HandoffOffset"/>:
    /// the author's <see cref="MapConfig.FlatMapHandoffBias"/> and the detail correction. An index
    /// already means the same share of the map in view here that it means in vanilla, so nothing
    /// about *framing* is left to do; the correction is about how much detail is behind that frame.
    ///
    /// It used to convert the index to a camera height, scale that, and find the nearest step back.
    /// That reproduced vanilla's *framing* while leaving vanilla's absolute heights in place, which
    /// is exactly the mistake this whole area was built on: it is the heights that have to move,
    /// because the terrain LOD reads them against a quadtree that scales with the map.
    ///
    /// Indices outside the ladder come back untouched. That is not defensiveness: vanilla's map
    /// table layers use <c>fade_out=80</c> against a 35-step ladder, which is how the format spells
    /// "never", and biasing it would land it on a real step and start fading the table out.
    /// </summary>
    internal static int ScaleZoomStep(int step, Config.MapConfig cfg)
        => step < 0 || step >= ZoomSteps.Length || cfg.VanillaCamera
            ? step
            : Math.Clamp(step + HandoffOffset(cfg), 0, ZoomSteps.Length - 1);

    /// <summary>
    /// How many zoom steps of the ladder one octave of terrain LOD is worth, read off the ladder
    /// itself rather than hardcoded so it cannot drift from it.
    ///
    /// The ladder is geometric — 70 to 6500 over 34 gaps is 1.142 a step — and the engine's terrain
    /// LOD is geometric in the same variable, since node size tracks camera height at a roughly
    /// constant screen-space error. So the two are commensurable and this is the conversion: 5.20
    /// steps per doubling.
    /// </summary>
    private static readonly double StepsPerOctave =
        (ZoomSteps.Length - 1) * Math.Log(2) / Math.Log((double)ZoomSteps[^1] / ZoomSteps[0]);

    /// <summary>
    /// The world-unit size of the finest terrain node the engine will render.
    ///
    /// A node carries a fixed vertex count and the engine stops refining once that lands one vertex
    /// on each texel, so the node's size in *texels* is fixed and its size in world units is that
    /// divided by the texels a world unit has. Measured in game as <c>NodeScale 256</c> at vanilla's
    /// two heightmap pixels per world unit, which is where the 32 comes from — see
    /// <see cref="ScaledZoomSteps"/>, which records the capture and the wrong theory it replaced.
    ///
    /// It used to be a constant, on the reasoning that heightmap pixels per world unit was invariant
    /// at 2. <see cref="Config.MapConfig.ProvinceDownscale"/> is exactly that quantity and is now a
    /// setting, so the constant became false the moment it moved off 2: fewer texels per world unit
    /// is a coarser floor on terrain, proportionally.
    ///
    /// Vanilla's ratio still gives vanilla's 32. The one thing this does not model is packer tile
    /// size, which also sets texels per node and which the packer picks from heightmap width — so
    /// treat this as the ratio-only correction rather than a full LOD model. It feeds
    /// <see cref="LodOctaves"/>, which is reporting, and <see cref="DetailShortfallSteps"/>, which is
    /// off by default.
    /// </summary>
    private static double FinestNodeWorldUnits(Config.MapConfig cfg)
        => 32.0 * VanillaHeightmapPixelsPerWorldUnit / cfg.EffectiveProvinceDownscale;

    /// <summary>Vanilla's heightmap-to-province ratio: 18432 wide over a 9216-wide province map.</summary>
    private const double VanillaHeightmapPixelsPerWorldUnit = 2.0;

    /// <summary>
    /// Floor on the handoff step, so that a very small <see cref="Config.MapConfig.Width"/> cannot
    /// drive the detail correction far enough to remove 3D terrain from the game outright.
    ///
    /// 15 is vanilla's <c>NTerrainCulling.REALM_COLOR_MAP_FULLY_ZOOM_STEP</c> — the step at which
    /// the realm colour fill finishes covering the map. Terrain still reads through that fill, so
    /// this is not a claim that nothing is lost below 15; it is that 15 is the last step vanilla
    /// itself treats as a change in what the map is for, which makes it a defensible place to stop
    /// rather than an invented one.
    ///
    /// At the default bias it is reached exactly at a 4096 heightmap and binds from 3072 down —
    /// MapScale 0.167 and below, which is a 1536-wide province map. The build log says so when it
    /// binds, because at that point the handoff is no longer the number the correction asked for.
    /// </summary>
    internal const int MinFlatMapZoomStep = 15;

    /// <summary>
    /// The whole offset applied to a vanilla zoom-step index by the handoff pair: the author's
    /// <see cref="Config.MapConfig.FlatMapHandoffBias"/>, plus the detail correction when
    /// <see cref="Config.MapConfig.ScaleHandoffToDetail"/> is on.
    ///
    /// One offset, computed once and added to every index that comes through
    /// <see cref="ScaleZoomStep"/> — which is what keeps FLAT_MAP_ZOOM_STEP and MapTableWriter's
    /// layer fades on the same frame. That is also why the floor is applied to the *offset* and not
    /// to the result: flooring the result would silently push a layer authored at a low step up to
    /// 15 and break the pair it exists to protect. Vanilla only ever authors the map-table layers
    /// at 21, so today the two are the same arithmetic, but the offset form stays correct if that
    /// changes.
    ///
    /// The correction is the octaves of terrain LOD this map does not have, converted to steps.
    /// Octaves available are <c>log2(worldWidth / 32)</c>, so the shortfall against vanilla is
    /// <c>log2(MapScale)</c> — already negative below vanilla size, and clamped to zero at and
    /// above it because extra pixels are not a reason to push terrain further out than the author
    /// asked for. See <see cref="Config.MapConfig.ScaleHandoffToDetail"/> for the derivation.
    /// </summary>
    internal static int HandoffOffset(Config.MapConfig cfg)
    {
        if (cfg.VanillaCamera) return 0;

        int offset = cfg.FlatMapHandoffBias + DetailShortfallSteps(cfg);
        return Math.Max(offset, MinFlatMapZoomStep - VanillaFlatMapZoomStep);
    }

    /// <summary>
    /// The detail correction on its own, in zoom steps and never positive. Separate from
    /// <see cref="HandoffOffset"/> only so the build log can report the two halves apart.
    /// </summary>
    internal static int DetailShortfallSteps(Config.MapConfig cfg)
        => !cfg.ScaleHandoffToDetail || cfg.VanillaCamera
            ? 0
            : (int)Math.Round(StepsPerOctave * Math.Log2(Math.Min(1.0, cfg.MapScale)));

    /// <summary>
    /// Octaves of terrain LOD this map has between one vertex per heightmap texel and the whole
    /// world in a single node. Reporting only — <see cref="DetailShortfallSteps"/> works from the
    /// ratio against vanilla, not from this.
    /// </summary>
    internal static double LodOctaves(Config.MapConfig cfg)
        => Math.Log2((cfg.ProvinceWidth - 1) / FinestNodeWorldUnits(cfg));

    // -------------------------------------------------------------------------------------
    // Map entity visibility
    //
    // Everything below exists because the scaled ladder is right for terrain and wrong for
    // everything standing on it, and those two have to be corrected separately.
    //
    // Terrain is drawn from a quadtree that scales with the map, so a zoom-step *index* is the
    // meaningful unit there and ScaledZoomSteps moves the heights to keep it meaningful. Armies,
    // holdings, forts and banners are not: they are fixed-size objects sitting on provinces that
    // are also a fixed size, because BaronyPixels is set from CountyScale and not from MapScale.
    // A half-width map does not have smaller counties, it has fewer of them.
    //
    // So an army mesh looks right at the camera height vanilla looks at it from, on any map. Once
    // the ladder is pulled in by MapScale, the index that used to mean that height no longer does,
    // and every index-gated entity fires while the camera is still 1/MapScale too close — which is
    // the "armies vanish while I am still zoomed in" complaint. The fix is to move those indices
    // back onto vanilla's heights.
    //
    // This is not the height-to-index conversion that ScaleZoomStep's docstring records as the
    // mistake this area was built on. That one left the ladder at vanilla's heights and moved the
    // handoff, which broke terrain. This leaves the ladder scaled and moves the entities, which is
    // the other half of the same observation.
    //
    // AGOT is the check on all of it. Its province map is 9216 wide — vanilla's own width, only
    // taller — so its world is vanilla-sized in camera units even though its heightmap is half
    // vanilla's resolution. It keeps all 28 visibility ranges, both scale ramps and the handoff at
    // vanilla's values, which is exactly what everything here reduces to at MapScale 1.
    // -------------------------------------------------------------------------------------

    /// <summary>
    /// Vanilla's <c>NUnitGraphics.UNIT_SCALE_PER_ZOOM_STEP</c> and
    /// <c>NTravelRouteGraphics.UNIT_SCALE_PER_ZOOM_STEP</c>, which are the same twenty numbers.
    ///
    /// The army mesh grows as the camera pulls back — 1.0 up to 2.8 at step 11, which is the engine
    /// keeping a unit readable rather than letting it shrink with distance — and then falls to
    /// nothing over four steps. The fall is exactly linear off the peak, which is why
    /// <see cref="StretchedRamp"/> can rebuild the tail from the peak alone and still reproduce
    /// these numbers byte for byte when nothing needs moving.
    ///
    /// Twenty entries against a thirty-five step ladder. The array is re-emitted at full ladder
    /// length rather than trusting whatever the engine does past the end of a short one.
    /// </summary>
    private static readonly double[] VanillaUnitScaleRamp =
    [
        1.0, 1.0, 1.1, 1.2, 1.4, 1.6, 1.8, 2.0, 2.2, 2.4, 2.6, 2.8, 2.1, 1.4, 0.7,
        0.0, 0.0, 0.0, 0.0, 0.0
    ];

    /// <summary>
    /// Vanilla's <c>NHoldingGraphics.PROVINCE_GRAPICS_SCALE_PER_ZOOM_STEP</c> — the same curve for
    /// the 3D holding models, peaking at step 7 and cut to nothing at 8. Vanilla's spelling of
    /// GRAPICS, which has to be reproduced or the key is simply a different key.
    /// </summary>
    private static readonly double[] VanillaHoldingScaleRamp =
    [
        1.0, 1.0, 1.1, 1.2, 1.4, 1.6, 1.8, 2.0, 0.0
    ];

    /// <summary>
    /// The step at which vanilla's army mesh reaches zero scale, and the anchor every other entity
    /// index is moved against. One anchor for the whole table, so the shift is rigid and the
    /// orderings vanilla authored — forts before straits before units — survive it.
    /// </summary>
    private const int VanillaUnitCullStep = 15;

    /// <summary>Where vanilla stops drawing the army banner, and the holding model.</summary>
    private const int VanillaUnitIconStep = 16;
    private const int VanillaHoldingCullStep = 8;

    /// <summary>
    /// Every zoom-step range in vanilla's <c>NMapIcon</c>, verbatim.
    ///
    /// Copied whole rather than filtered down to the units, because they are a set: HOLDING hands
    /// off to HOLDING_SMALL at 4/5 and UNIT to UNIT_NEUTRAL at 8, so moving one bound of a pair and
    /// not the other does not shorten a range, it overlaps two icons or opens a gap where neither
    /// draws. The same trap as the flat map and the map-table fades, and it is avoided the same
    /// way: one offset applied to the whole table.
    ///
    /// COMBAT_PREDICITON is vanilla's typo and is reproduced. A zero lower bound means "from the
    /// closest zoom" rather than a measured step, so it is left alone;
    /// CONTRACT_AND_DOMICILE_FLAT_MAP is keyed to the flat map rather than to the entities, so it
    /// travels with <see cref="ScaleZoomStep"/> instead, and its -1 is the format's "no upper
    /// bound".
    /// </summary>
    private static readonly (string Key, int Min, int Max, bool FlatMapKeyed)[] VanillaMapIconRanges =
    [
        ("FORT_VISIBLE_ZOOM_STEPS", 0, 9, false),
        ("STRAITS_VISIBLE_ZOOM_STEPS", 0, 12, false),
        ("HOLDING_VISIBLE_ZOOM_STEPS", 0, 4, false),
        ("HOLDING_SMALL_VISIBLE_ZOOM_STEPS", 5, 8, false),
        ("REALM_CAPITAL_VISIBLE_ZOOM_STEPS", 0, 21, false),
        ("TITLE_CAPITAL_VISIBLE_ZOOM_STEPS", 0, 16, false),
        ("RULER_OBJECTIVE_ADVICE_ZOOM_STEPS", 0, 16, false),
        ("DYNASTY_HOUSES_VISIBLE_ZOOM_STEPS", 5, 10, false),
        ("RALLY_POINT_VISIBLE_ZOOM_STEPS", 0, 8, false),
        ("UNIT_VISIBLE_ZOOM_STEPS", 0, 16, false),
        ("UNIT_NEUTRAL_VISIBLE_ZOOM_STEPS", 0, 8, false),
        ("COMBAT_VISIBLE_ZOOM_STEPS", 0, 16, false),
        ("COMBAT_NEUTRAL_VISIBLE_ZOOM_STEPS", 0, 8, false),
        ("COMBAT_PREDICITON_VISIBLE_ZOOM_STEPS", 0, 8, false),
        ("COUNCIL_TASK_VISIBLE_ZOOM_STEPS", 0, 8, false),
        ("PROVINCE_VISIBLE_ZOOM_STEPS", 0, 19, false),
        ("COURT_LANGUAGE_VISIBLE_ZOOM_STEPS", 0, 19, false),
        ("MAA_ORIGIN_VISIBLE_ZOOM_STEPS", 0, 19, false),
        ("UNIQUE_BUILDINGS_VISIBLE_ZOOM_STEPS", 0, 19, false),
        ("ACTIVITY_VISIBLE_ZOOM_STEPS", 0, 20, false),
        ("CONTRACT_AND_DOMICILE_FLAT_MAP_VISIBLE_ZOOM_STEPS", 20, -1, true),
        ("ADMIN_PROVINCE_VISIBLE_ZOOM_STEPS", 0, 22, false),
        ("CONFEDERATIONS_VISIBLE_ZOOM_STEPS", 0, 19, false),
        ("RADIANCE_VALUE_VISIBLE_ZOOM_STEPS", 0, 10, false),
        ("GREAT_PROJECTS_VISIBLE_ZOOM_STEPS", 0, 19, false),
        ("GREAT_BUILDINGS_VISIBLE_ZOOM_STEPS", 0, 19, false),
        ("NATURAL_DISASTERS_VISIBLE_ZOOM_STEPS", 0, 19, false),
        ("DETAILED_RAID_VISIBLE_ZOOM_STEPS", 0, 16, false)
    ];

    /// <summary>Vanilla's step for swapping a raid from its simple icon to the detailed one.</summary>
    private const int VanillaDetailedRaidStep = 9;

    /// <summary>
    /// How many rungs a vanilla zoom-step index has to move to land back on the camera height it
    /// means in vanilla, once <see cref="ScaledZoomSteps"/> has pulled the ladder in.
    ///
    /// Read off the scaled ladder by nearest height rather than computed from
    /// <see cref="StepsPerOctave"/>, even though the two agree to a rung on a clean geometric
    /// ladder. The scaled ladder is not quite geometric — <see cref="MinNearZoomHeight"/> floors
    /// the near end and the monotonic pass nudges steps apart behind it — and a lookup is right
    /// against the ladder actually shipped rather than against the idealisation of it.
    ///
    /// The error is measured in log space because the ladder is geometric: being 100 units off at
    /// step 3 and at step 30 are not the same mistake.
    ///
    /// Signed both ways on purpose. Below vanilla size the camera is too close at every index and
    /// this is positive; above it the camera is too far and this is negative, pulling entities in
    /// so they still leave at the size vanilla drops them at. That is not the asymmetry
    /// <see cref="DetailShortfallSteps"/> has, and for a good reason: the detail correction is a
    /// judgement about how much terrain is worth showing, while this is a fact about where a
    /// fixed-size object stops being legible.
    ///
    /// Reported rather than applied. The match is not one number — see <see cref="NearestByHeight"/>
    /// — and this is the value it takes at the anchor, which is what the build log wants.
    /// </summary>
    internal static int EntityHeightMatchSteps(Config.MapConfig cfg)
        => cfg.VanillaCamera
            ? 0
            : NearestByHeight(ScaledZoomSteps(cfg), ZoomSteps[VanillaUnitCullStep]) - VanillaUnitCullStep;

    /// <summary>
    /// The rung of <paramref name="ladder"/> standing closest to a camera height.
    ///
    /// The error is measured in log space because a ladder of camera heights is a ladder of ratios:
    /// being 100 units off at step 3 and at step 30 are not the same mistake.
    ///
    /// This is looked up per index rather than turned into one offset, and that is the whole reason
    /// this exists instead of arithmetic on <see cref="StepsPerOctave"/>. Vanilla's ladder is not
    /// geometric. It climbs about 1.29x a step at the near end and about 1.09x from the teens
    /// outward, so <see cref="StepsPerOctave"/>'s 5.20 is a global average that describes neither
    /// end: a doubling costs nearer eight rungs where the handoff and the unit cutoff live. A rigid
    /// shift built from that average is exact at one anchor and wrong everywhere else — at half
    /// scale it puts step 8 on vanilla's step 0, which is a unit at 1.0 scale where vanilla would
    /// draw it at 1.4. Matching each index on its own height has no anchor to be wrong away from.
    ///
    /// (<see cref="DetailShortfallSteps"/> does use the average, and on the same evidence looks like
    /// it under-corrects by about a third. It is off by default and out of scope here, but it is
    /// the same mistake this method exists to avoid.)
    /// </summary>
    private static int NearestByHeight(int[] ladder, double target)
    {
        int best = 0;
        double bestErr = double.MaxValue;

        for (int i = 0; i < ladder.Length; i++)
        {
            double err = Math.Abs(Math.Log(ladder[i] / target));
            if (err < bestErr) { bestErr = err; best = i; }
        }

        return best;
    }

    /// <summary>
    /// One entity zoom-step index, moved onto this map's ladder: first to the rung standing at the
    /// camera height vanilla means by it, then out again by the author's
    /// <see cref="Config.MapConfig.FlatMapHandoffBias"/>.
    ///
    /// The second half is the part that answers the original complaint. The bias exists to keep 3D
    /// terrain alive past the step vanilla gives up at, and terrain with nothing standing on it is
    /// not what it was asked for — leaving the entities behind opens a band of exactly the bias's
    /// width where the map is detailed and empty. The cost is that armies are drawn from further
    /// off than vanilla ever draws them, which is the same trade the bias already makes for
    /// terrain, taken deliberately rather than by omission.
    ///
    /// <see cref="DetailShortfallSteps"/> is deliberately not added here. It shortens the terrain's
    /// reach on a low-detail map, and entities are not what looks bad on one — but where it fires it
    /// pulls the handoff in, and the clamp below follows it down.
    ///
    /// Two bounds are left alone. A zero lower bound is an anchor rather than a measurement — it
    /// spells "from as close as the camera goes" — and moving it would blind the near end. A
    /// negative one is the format's "no bound at all".
    ///
    /// Anything vanilla drew before its own flat map is held at or under this map's handoff. Past
    /// that point the terrain is gone and the icon is drawing against the paper map, which is a
    /// different piece of art with its own rules — so the one index vanilla puts past 21 keeps its
    /// distance from the handoff instead of being matched by height, which on a small map would
    /// throw it to the end of the ladder and read as "always".
    ///
    /// On a map small enough, several of these saturate at the handoff, and vanilla's staged reveal
    /// — forts going first, then straits, then units — collapses into one step. That is not the
    /// clamp failing. Screen clutter is set by camera height, not by map size, so a small map simply
    /// runs out of world before it runs out of clutter: it is already flat at the height vanilla
    /// would have started thinning icons at, and the flat map is doing the decluttering instead.
    /// </summary>
    private static int ShiftEntityStep(int step, Config.MapConfig cfg, int flatStep)
    {
        if (cfg.VanillaCamera || step <= 0) return step;

        if (step > VanillaFlatMapZoomStep)
            return Math.Clamp(flatStep + step - VanillaFlatMapZoomStep, 0, ZoomSteps.Length - 1);

        int shifted = NearestByHeight(ScaledZoomSteps(cfg), ZoomSteps[step]) + cfg.FlatMapHandoffBias;

        return Math.Clamp(Math.Min(shifted, flatStep), 0, ZoomSteps.Length - 1);
    }

    /// <summary>
    /// Vanilla's <c>NTerrainCulling.REALM_COLOR_MAP_START_ZOOM_STEP</c> and
    /// <c>REALM_COLOR_MAP_FULLY_ZOOM_STEP</c>. The colour overlay starts filling the map at 9 — the
    /// same step the tree layers finish fading — and is solid by 15, six steps before the flat map.
    /// </summary>
    private const int VanillaRealmColorStartStep = 9;
    private const int VanillaRealmColorFullStep = 15;

    /// <summary>
    /// Layers held at vanilla's camera height without <see cref="MapConfig.DetailFadeBias"/>.
    /// grass_layer carries the reeds and the steppe scrub, which are flat ground patches authored to
    /// be seen from close up; <see cref="TreeWriter"/> records what they look like from further off.
    /// </summary>
    private static readonly HashSet<string> CloseUpLayers = ["grass_layer"];

    /// <summary>
    /// One map-object layer fade, moved onto this map's ladder: to the rung at the camera height
    /// vanilla means by it, then out by <see cref="MapConfig.DetailFadeBias"/>, held at or under the
    /// flat-map handoff.
    ///
    /// The same observation as <see cref="ShiftEntityStep"/>, for the half it missed. layers.txt,
    /// game_object_layers.txt and effect_layers.txt fade on ladder *indices*, and once
    /// <see cref="ScaledZoomSteps"/> pulled the ladder in, vanilla's <c>fade_out=9</c> stopped meaning
    /// 396 world units and started meaning 396 * MapScale. Trees are the same trees on every map,
    /// so on a 4096-wide map they vanished at 176 — less than half the height vanilla keeps them to.
    ///
    /// Its own bias rather than <see cref="MapConfig.FlatMapHandoffBias"/>, because what it spends
    /// is instances on screen rather than terrain LOD, and the two want walking back separately.
    ///
    /// Zero and out-of-ladder indices come back untouched, as in <see cref="ScaleZoomStep"/>: a zero
    /// <c>fade_in</c> means "from as close as the camera goes". Never returns 0 for a real fade, so a
    /// large negative bias thins the layer to the nearest rung rather than switching it off.
    /// </summary>
    internal static int DetailFadeStep(int step, Config.MapConfig cfg, string? layer = null)
    {
        if (cfg.VanillaCamera || step <= 0 || step >= ZoomSteps.Length) return step;

        int flatStep = ScaleZoomStep(VanillaFlatMapZoomStep, cfg);
        int bias = layer is not null && CloseUpLayers.Contains(layer) ? 0 : cfg.DetailFadeBias;
        int shifted = NearestByHeight(ScaledZoomSteps(cfg), ZoomSteps[step]) + bias;

        return Math.Clamp(Math.Min(shifted, flatStep), 1, ZoomSteps.Length - 1);
    }

    /// <summary>
    /// The realm colour overlay's two steps, moved with the trees. Vanilla starts filling colour on
    /// the step the tree layers finish fading, so the start rides <see cref="DetailFadeStep"/> and
    /// the fill keeps vanilla's six-step length behind it.
    ///
    /// Both are held under the flat map, with the start at least one step short of the finish:
    /// the engine blends between the two, and equal steps leave it nothing to blend across. On a
    /// map small enough the fill therefore completes on the handoff frame rather than six steps
    /// before it, which is the same saturation <see cref="ShiftEntityStep"/> accepts for icons.
    /// </summary>
    private static (int Start, int Full) RealmColorSteps(Config.MapConfig cfg, int flatStep)
    {
        int start = Math.Min(DetailFadeStep(VanillaRealmColorStartStep, cfg), flatStep - 1);
        int full = Math.Clamp(start + VanillaRealmColorFullStep - VanillaRealmColorStartStep,
            start + 1, flatStep);
        return (start, full);
    }

    /// <summary>
    /// One of vanilla's scale ramps, resampled onto this map's ladder and re-emitted at full length.
    ///
    /// The body of the curve is read back by height, one index at a time: whatever vanilla draws a
    /// unit at from 300 world units up, this map draws it at from 300 world units up too, whichever
    /// rungs those happen to be. No bias in that half — the bias is about terrain, and a unit seen
    /// from a given height should be the size vanilla makes it.
    ///
    /// The tail is the half that moves. It is stretched to reach zero at <paramref name="zeroAt"/>,
    /// which is where the bias has pushed the cutoff, so a unit fades out over more steps rather
    /// than over the same steps later.
    ///
    /// Linear off the peak because vanilla's own tail is: 2.8 at step 11 falling to zero at 15 is
    /// 2.1, 1.4, 0.7 to three digits. At MapScale 1 with no bias every lookup is the identity and
    /// this returns the input array, which is the test worth having — vanilla's map regenerates
    /// vanilla's define.
    ///
    /// The peak is held back far enough to leave vanilla's own taper length in front of the cutoff.
    /// Height matching alone will push it past the cutoff on a small map — the height vanilla peaks
    /// at can sit beyond the rung where this map has already gone flat — and a peak with no room to
    /// fall is a unit at full size in one frame and gone in the next. Keeping the taper costs a
    /// slightly early climb, which is the cheaper of the two.
    /// </summary>
    private static double[] ResampledRamp(double[] vanilla, Config.MapConfig cfg, int zeroAt, int length)
    {
        int peak = Array.IndexOf(vanilla, vanilla.Max());
        double peakValue = vanilla[peak];

        int taper = Array.FindIndex(vanilla, peak, v => v == 0.0) is var z && z >= 0
            ? z - peak
            : vanilla.Length - peak;

        var scaled = ScaledZoomSteps(cfg);
        int peakAt = Math.Clamp(NearestByHeight(scaled, ZoomSteps[peak]), 0, Math.Max(0, zeroAt - taper));
        zeroAt = Math.Clamp(zeroAt, peakAt + 1, length);

        var ramp = new double[length];

        for (int i = 0; i < length; i++)
            ramp[i] = i <= peakAt ? vanilla[Math.Clamp(NearestByHeight(ZoomSteps, scaled[i]), 0, peak)]
                : i < zeroAt ? peakValue * (zeroAt - i) / (zeroAt - peakAt)
                : 0.0;

        return ramp;
    }

    /// <summary>
    /// The four define blocks that decide what is drawn on the map at each rung, rebuilt onto this
    /// map's ladder. Empty under <see cref="Config.MapConfig.VanillaCamera"/>, which leaves the
    /// ladder alone and so has nothing to correct for.
    ///
    /// Four blocks and not one, for the reason the camera writer already records: a define key
    /// written into the wrong block parses, merges and governs nothing.
    /// </summary>
    private static string EntityVisibilityDefines(Config.MapConfig cfg, int flatStep)
    {
        if (cfg.VanillaCamera) return "";

        string Ramp(double[] vanillaRamp, int vanillaZero) => string.Join(" ",
            ResampledRamp(vanillaRamp, cfg, ShiftEntityStep(vanillaZero, cfg, flatStep), ZoomSteps.Length)
                .Select(v => v.ToString("0.###", Invariant)));

        var b = new JominiBuilder();

        b.Comment(
            "Map entities ride the zoom ladder the same way the flat-map handoff does, but they are\n"
            + "fixed-size objects on fixed-size provinces, so what they want held constant is the\n"
            + "camera height they are seen from, not the step index. Every index below is vanilla's,\n"
            + "moved to the rung of this map's ladder standing at the same height — "
            + $"{EntityHeightMatchSteps(cfg):+0;-0;0} steps where the army\ncutoff is, though the ladder is "
            + "not geometric so it is not one offset everywhere — and then\n"
            + $"{cfg.FlatMapHandoffBias:+0;-0;0} further out to follow the terrain to this map's handoff at "
            + $"step {flatStep}.");
        b.Blank();

        using (b.Block("NUnitGraphics"))
            b.Inline("UNIT_SCALE_PER_ZOOM_STEP", Ramp(VanillaUnitScaleRamp, VanillaUnitCullStep));
        b.Blank();

        using (b.Block("NTravelRouteGraphics"))
            b.Inline("UNIT_SCALE_PER_ZOOM_STEP", Ramp(VanillaUnitScaleRamp, VanillaUnitCullStep));
        b.Blank();

        using (b.Block("NHoldingGraphics"))
            b.Inline("PROVINCE_GRAPICS_SCALE_PER_ZOOM_STEP",
                Ramp(VanillaHoldingScaleRamp, VanillaHoldingCullStep));
        b.Blank();

        using (b.Block("NMapIcon"))
        {
            int prevVanillaMax = int.MinValue, prevMax = 0;

            foreach (var (key, min, max, flatMapKeyed) in VanillaMapIconRanges)
            {
                int lo = flatMapKeyed ? ScaleZoomStep(min, cfg) : ShiftEntityStep(min, cfg, flatStep);
                int hi = flatMapKeyed ? max : ShiftEntityStep(max, cfg, flatStep);

                // Where vanilla hands one icon straight to the next — HOLDING stopping at 4 and
                // HOLDING_SMALL starting at 5 — two independent height lookups can round apart and
                // leave a rung with neither icon on it, or with both. Adjacency in the source is the
                // statement being made, so it outranks the second lookup. Read off vanilla's own
                // numbers rather than by key, so a pair added in a later patch is caught too.
                if (!flatMapKeyed && min > 0 && min == prevVanillaMax + 1)
                    lo = Math.Min(prevMax + 1, hi);

                b.Inline(key, lo.ToString(Invariant), hi.ToString(Invariant));
                (prevVanillaMax, prevMax) = (max, hi);
            }

            b.Field("DETAILED_RAID_SIMPLE_TO_DETAILED_ZOOM_STEP",
                ShiftEntityStep(VanillaDetailedRaidStep, cfg, flatStep));
        }

        return "\n" + b;
    }

    /// <summary>
    /// Re-declares every vanilla empire, kingdom, duchy and holy-order title as a landless
    /// titular, so base-game and DLC script that hardcodes those keys still resolves.
    ///
    /// A missing title key is not a warning. It produces `title_links.cpp:214 Failed to fetch a
    /// valid landed title` once per reference (~12,900 of them) and, more dangerously,
    /// `coat_of_arms_dynamic_definitions.cpp:44 Could not find title 'k_england'` — the coat of
    /// arms system then holds a null title while it builds arms for the world.
    ///
    /// Only e_/k_/d_/h_ are emitted. Counties and baronies **cannot** be titular: they must own
    /// land, so the only way to satisfy a hardcoded c_/b_ reference is to name a real generated
    /// title after it, which is a separate piece of work.
    ///
    /// Every landless title needs `capital`, or CK3 logs "has no capital defined. Needed to
    /// ensure proper on-map location".
    /// </summary>
    /// <summary>
    /// The nine seats of All Under Heaven's ministry (common/landed_titles/02_china.txt), the one
    /// family of vanilla e_ keys a generated ruler is MEANT to hold.
    ///
    /// They are landless in vanilla too, granted by <c>got_minister_position_effect</c> to whoever
    /// a Celestial hegemon appoints, and vacated by <c>destroy_if_invalid_heir</c>. The strip guard
    /// would destroy each one the moment it was granted, which is what left Celestial hollow on a
    /// generated map once BaseFilesToCopy/Core/common/scripted_triggers/zz_gen_admin_conversion_triggers.txt
    /// opened the ministry to the generated hegemony. So they are still declared as shims — the
    /// key must resolve, and nobody may create one through the UI — but they are not stamped, and
    /// they carry vanilla's behaviour fields. That is the no-hegemony case; when the map has one,
    /// they are not shims at all but de jure children of the generated h_china, written by
    /// ContentWriter with these same fields.
    /// </summary>
    internal static readonly HashSet<string> MinistryTitles = new(StringComparer.Ordinal)
    {
        "e_minister_chancellor", "e_minister_censor", "e_minister_grand_marshal",
        "e_minister_of_personnel", "e_minister_of_revenue", "e_minister_of_rites",
        "e_minister_of_war", "e_minister_of_justice", "e_minister_of_works",
    };

    /// <param name="declaredElsewhere">Vanilla keys the mod declares for real elsewhere — the heads of
    /// faith a world of vanilla faiths keeps, written by ContentWriter.WriteLandedTitles with a seat
    /// and a holder. A shim for one would declare it twice and the guard would strip it off its
    /// pope.</param>
    public static void WriteVanillaTitulars(string modDir, string gameDir, List<Title> empires,
        IEnumerable<string>? declaredElsewhere = null)
    {
        string source = Path.Combine(gameDir, "common", "landed_titles");
        if (!Directory.Exists(source)) return;

        var counties = Titles.Flatten(empires).Where(t => t.Tier == "c").ToList();
        if (counties.Count == 0) return;

        var generated = Titles.Flatten(empires).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        if (declaredElsewhere is not null) generated.UnionWith(declaredElsewhere);

        // The hegemony stands above the empires, so flattening from them never reaches it. A shim
        // for a key the map really generated would declare the same title twice, and the guard below
        // would then destroy the real one out of a player's domain.
        if (Titles.HegemonyOf(empires) is { } crown)
        {
            generated.Add(crown.Key);

            // With a real h_china on the map, its ministry is written inside it by
            // ContentWriter.WriteLandedTitles — vanilla's own shape, and the one
            // title_on_actions.txt:1955 checks with `de_jure_liege = title:h_china`.
            generated.UnionWith(MinistryTitles);
        }

        // Paradox identifiers are not [a-z_0-9]: title keys carry hyphens and uppercase
        // (e_caspian-pontic_steppe, c_SUM_bangka-belitung, b_al-fayyum). A stricter pattern
        // silently drops keys, and every dropped key stays dangling.
        var keyPattern = new Regex(@"^\s*([ekdh]_[A-Za-z_0-9&-]+)\s*=\s*\{", RegexOptions.Multiline);

        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (string path in Directory.GetFiles(source, "*.txt"))
            foreach (Match m in keyPattern.Matches(File.ReadAllText(path)))
            {
                string key = m.Groups[1].Value;
                if (generated.Contains(key) || !seen.Add(key)) continue;
                keys.Add(key);
            }

        if (keys.Count == 0) return;

        // One county carries every shim rather than 1,459 counties carrying one each. `capital`
        // confers no ownership — it is only where CK3 draws the title and roots its arms — so
        // spreading them did nothing but decorate real counties with foreign titles in tooltips
        // and in the coat of arms system. Concentrating them makes the shims visibly inert.
        string shimCapital = counties[0].Key;

        var jb = new JominiBuilder();
        jb.Comment("""
                   Vanilla e_/k_/d_/h_ keys re-declared as landless titulars.
                   Base-game and DLC content hardcodes these; a missing key is a hard error,
                   and the coat of arms system dereferences the null it gets back.

                   These exist to be *referenced*, never to be held. The creation gates below are
                   the first half of that; common/on_action/00_generated_titular_guard.txt is the
                   half that actually guarantees it.
                   """);
        jb.Blank();

        for (int i = 0; i < keys.Count; i++)
        {
            var (r, g, b) = MapDataWriter.ProvinceColor(i + 1);

            using (jb.Block(keys[i]))
            {
                jb.Field("landless", "yes");
                jb.Field("capital", shimCapital);
                jb.Color("color", r, g, b);

                // A shim owns no de jure territory, which is exactly what makes it cheap to create:
                // the engine's "do you hold enough of the de jure land" test runs against an empty set.
                // These four close every route into a domain that does not go through a scripted
                // effect — the creation UI, partition succession, inherited claims, and the AI's
                // primary-title pick for the frame a shim might exist before the guard strips it.
                jb.Inline("can_create", "always = no");
                jb.Inline("can_create_on_partition", "always = no");
                jb.Field("no_automatic_claims", "yes");
                jb.Inline("ai_primary_priority", "add = -1000");

                // A minister's seat is a shim that IS meant to be held, so it carries vanilla's own
                // behaviour (02_china.txt) on top of the gates above: script grants it past
                // can_create, and destroy_if_invalid_heir is what vacates it on the minister's death.
                if (MinistryTitles.Contains(keys[i]))
                {
                    jb.Field("allow_domicile", "no");
                    jb.Field("destroy_if_invalid_heir", "yes");
                    jb.Field("de_jure_drift_disabled", "yes");
                    jb.Field("can_use_nomadic_naming", "no");
                    jb.Field("can_be_named_after_dynasty", "no");
                    jb.Field("definite_form", "yes");
                    jb.Field("ruler_uses_title_name", "no");
                }

                // Deliberately absent: delete_on_destroy. It defaults to no and has to stay no — the
                // guard destroys these titles, and deleting the object would take the key with it,
                // undoing the ~12,900 references this whole file exists to resolve.
            }
        }

        string dir = Path.Combine(modDir, "common", "landed_titles");
        Directory.CreateDirectory(dir);
        ParadoxText.WriteBom(Path.Combine(dir, "zz_vanilla_titulars.txt"), jb.ToString());

        WriteTitularGuard(modDir, keys.Where(k => !MinistryTitles.Contains(k)).ToList());

        Console.WriteLine($"  titulars: {keys.Count} vanilla e_/k_/d_/h_ keys re-declared as landless");
    }

    /// <summary>
    /// The half of the shim problem the landed_titles file cannot solve: a guarantee that a
    /// re-declared vanilla title never stays in a ruler's domain.
    ///
    /// The creation gates in <see cref="WriteVanillaTitulars"/> only close the routes the engine
    /// owns. Script walks straight past them — `create_title_and_vassal_change` and
    /// `set_title_holder` hand a title over without consulting `can_create` — and vanilla is full
    /// of decisions that do exactly that once a region check passes. Those checks pass for free
    /// against a shim: it has no de jure territory, so `completely_controls = title:d_latium` and
    /// the fourteen siblings that make up restore_roman_empire_decision's entire `is_valid` are
    /// each asking whether a ruler holds every county in an empty set.
    ///
    /// Chasing that through 430 vanilla decisions plus every future DLC one is a losing game, so
    /// the guard keys on the title instead of the grant: every shim is stamped with a variable at
    /// game start, and any gain of a stamped title destroys it. Paths nobody has read yet are
    /// covered by construction.
    ///
    /// `destroy_title` is safe for what the shims exist to do. `delete_on_destroy` defaults to no,
    /// so the title is unlanded while the database object survives — `title:e_byzantium` still
    /// resolves for the ~12,900 hardcoded references and for the coat of arms system.
    /// </summary>
    private static void WriteTitularGuard(string modDir, List<string> keys)
    {
        string dir = Path.Combine(modDir, "common", "on_action");
        Directory.CreateDirectory(dir);

        var b = new JominiBuilder();
        b.Comment("""
                  Vanilla e_/k_/d_/h_ shims may be referenced. They may never be held.
                  See common/landed_titles/zz_vanilla_titulars.txt for what they are and why.
                  """);
        b.Blank();

        // on_title_gain already covers inheritance and usurpation — vanilla's own copy branches on
        // flag:inheritance and flag:usurped inside it — but the two specialised on_actions are
        // hooked as well. The check is one variable read on one title; a missed strip costs more
        // than a redundant one.
        foreach (string hook in new[] { "on_title_gain", "on_title_gain_inheritance", "on_title_gain_usurpation" })
        {
            using (b.Block(hook))
            using (b.Block("on_actions"))
                b.Token("gen_strip_vanilla_titular");

            b.Blank();
        }

        using (b.Block("on_game_start"))
        using (b.Block("on_actions"))
            b.Token("gen_mark_vanilla_titulars");

        b.Blank();

        b.Comment("root = the new holder, scope:title = the title that changed hands.");

        using (b.Block("gen_strip_vanilla_titular"))
        using (b.Block("effect"))
        using (b.Block("if"))
        {
            using (b.Block("limit"))
                b.Inline("scope:title", "has_variable = gen_vanilla_titular");

            b.Field("destroy_title", "scope:title");
        }

        b.Blank();

        // The holder clause is not redundant with the strip hook. Ordering between on_game_start
        // on_actions from different files is not defined, so a shim could in principle be granted
        // before this runs and never be seen by a gain hook again. Checking each title's holder as
        // it is stamped closes that window without iterating a list while mutating it.
        using (b.Block("gen_mark_vanilla_titulars"))
        using (b.Block("effect"))
            foreach (string key in keys)
                b.Inline($"title:{key}", "set_variable = gen_vanilla_titular "
                    + "if = { limit = { exists = holder } holder = { destroy_title = prev } }");

        ParadoxText.WriteBom(Path.Combine(dir, "00_generated_titular_guard.txt"), b.ToString());

        Console.WriteLine($"  titular guard: {keys.Count} shims stamped, stripped on any title gain");
    }

    /// <summary>
    /// The gates a player can see a decision through, in the order they are reported.
    ///
    /// <c>ai_potential</c> is deliberately not one of them: it decides whether the AI bothers
    /// evaluating a decision, and an AI that evaluates one it can never pass costs nothing the
    /// player can see.
    /// </summary>
    private static readonly string[] DecisionGates =
        ["is_shown", "is_valid", "is_valid_showing_failures_only"];

    /// <summary>
    /// The illustration every stub declares.
    ///
    /// ck3-tiger treats <c>picture</c> as required even though nine vanilla decisions ship without
    /// one, and a stub that shows to nobody never draws it, so the generic vanilla illustration is
    /// as good as the right one and costs no artwork.
    /// </summary>
    private const string StubPicture = "gfx/interface/illustrations/decisions/decision_misc.dds";

    /// <summary>A vanilla decision hidden by <see cref="WriteDecisionBlocks"/>, and why.</summary>
    private readonly record struct BlockedDecision(
        string Key, string Origin, string Gate,
        string? Title, string? Desc, string? SelectionTooltip, string? ConfirmText);

    /// <summary>
    /// Hides the vanilla decisions whose gate is <c>completely_controls</c>.
    ///
    /// <see cref="WriteVanillaTitulars"/> re-declares every vanilla e_/k_/d_/h_ key as a landless
    /// shim, which is what keeps ~12,900 hardcoded references from being hard errors. The cost is
    /// that a shim owns no de jure territory, and <c>completely_controls = title:d_sardinia</c>
    /// against an empty set of counties is *vacuously true*. So is every sibling in
    /// secure_mediterranean_decision's is_shown, so the decision offers itself to every landed
    /// character on a map that has no Mediterranean.
    ///
    /// <see cref="WriteTitularGuard"/> does not help here and never could: it guarantees a shim is
    /// never *held*, and completely_controls does not ask who holds the title.
    /// <see cref="WriteGeographicalRegions"/> leaves the same hole one size smaller — a
    /// non-graphical region is re-declared with exactly one county because it needs at least one
    /// member to register at all, so completely_controls_region is true for whoever holds that one.
    ///
    /// The hand-kept blanks in BaseFilesToCopy/Core/common/decisions cover ten files, all of them
    /// top level. A CK3 full-file override only fires at the matching relative path, so they can
    /// never reach common/decisions/dlc_decisions/, where FP1, FP2, FP3, EP3 and TGP keep theirs.
    /// Blanking is too blunt for the mixed files anyway: 80_major_decisions.txt is six
    /// geography-locked decisions and seventeen the generated map wants — found_kingdom,
    /// found_empire, found_duchy, the government conversions.
    ///
    /// So this is a single-object override instead: one file re-declaring just the offending keys
    /// as stubs that show to nobody, leaving every other decision in the same vanilla file alone.
    /// Generated from the installed game folder rather than hand-kept, so a patch that adds,
    /// renames or moves one is picked up on the next run.
    ///
    /// **Where that file goes is the whole trick, and "last asciibetical file wins" is not the
    /// rule.** CK3 walks a database folder level by level: every file in a directory in
    /// asciibetical order, *then* every subdirectory in asciibetical order, recursively. Depth
    /// beats filename, so a top-level `zzz_` file loads before `dlc_decisions/03_fp2_decisions.txt`
    /// and vanilla wins. Measured, not assumed — the first cut of this shipped at the top level and
    /// database_conflicts.log reported vanilla overriding *us* for all fourteen decisions under
    /// dlc_decisions/, secure_mediterranean_decision among them, while the four it beat were the
    /// four whose vanilla file sits at the top level.
    ///
    /// Hence <c>dlc_decisions/zzz_generated/</c>: vanilla's only subdirectory here is
    /// dlc_decisions, its own subdirectories end at `tgp`, and it never nests deeper than two, so
    /// a `zzz_`-named folder at that depth is the last thing the walker reaches. If a future patch
    /// ever adds one that sorts later, database_conflicts.log is what says so — it names the winner
    /// for every contested key, and it is written on every launch.
    ///
    /// Deliberately narrow: completely_controls only. A vanilla <c>title:</c> reference anywhere
    /// in is_shown looks like the same signal and is not — found_university_decision names
    /// twenty-four baronies so that founding at a famous one reads differently, and
    /// recruit_terrain_specialist_decision names two TGP office titles. Both are decisions a
    /// generated map wants. Vacuity is the bug; mentioning a vanilla key is not.
    /// </summary>
    public static void WriteDecisionBlocks(string modDir, string gameDir)
    {
        string source = Path.Combine(gameDir, "common", "decisions");
        if (!Directory.Exists(source)) return;

        var blocked = new List<BlockedDecision>();
        int scanned = 0;

        foreach (string path in Directory.GetFiles(source, "*.txt", SearchOption.AllDirectories))
        {
            string origin = Path.GetRelativePath(source, path).Replace('\\', '/');

            foreach (var (key, body) in ScanDecisions(File.ReadAllText(path)))
            {
                scanned++;

                string? gate = DecisionGates.FirstOrDefault(
                    g => SubBlock(body, g).Contains("completely_controls", StringComparison.Ordinal));

                if (gate is null) continue;

                // Vanilla's own loc keys, carried so the stub keeps them. Without them the
                // defaults apply — <key>, <key>_desc, <key>_tooltip, <key>_confirm — and for the
                // decisions that named their own, those defaults are keys nothing ever wrote.
                blocked.Add(new BlockedDecision(key, origin, gate,
                    LocField(body, "title"),
                    LocField(body, "desc"),
                    LocField(body, "selection_tooltip"),
                    LocField(body, "confirm_text")));
            }
        }

        if (blocked.Count == 0) return;

        var jb = new JominiBuilder();
        jb.Comment($"{blocked.Count} of {scanned} vanilla decisions, re-declared as stubs that show to nobody.");
        jb.Comment("""

                   Each one gates on completely_controls against a title with no de jure counties
                   (common/landed_titles/zz_vanilla_titulars.txt) or a region re-declared with one
                   (map_data/geographical_regions). Both make the check vacuously true, so the
                   decision offers itself on a map that has none of the places it names.

                   This file's PATH is load-bearing, not just its name. CK3 loads every file in a
                   directory asciibetically, then recurses into its subdirectories the same way, so
                   depth beats filename: a top-level zzz_ file loses to dlc_decisions/*. Sitting in
                   the last-sorting folder of the deepest level vanilla uses is what makes this the
                   last definition loaded. database_conflicts.log names the winner for every key.
                   """);
        jb.Blank();

        foreach (var d in blocked)
        {
            jb.Comment($"{d.Origin}: {d.Gate}");

            using (jb.Block(d.Key))
            {
                using (jb.Block("picture"))
                    jb.Quoted("reference", StubPicture);

                jb.Field("title", d.Title);
                jb.Field("desc", d.Desc);
                jb.Field("selection_tooltip", d.SelectionTooltip);
                jb.Field("confirm_text", d.ConfirmText);

                jb.Inline("is_shown", "always = no");
            }

            jb.Blank();
        }

        // The path is the fix, not the filename. See the remarks above before moving this.
        string dir = Path.Combine(modDir, "common", "decisions", "dlc_decisions", "zzz_generated");
        Directory.CreateDirectory(dir);
        ParadoxText.WriteBom(Path.Combine(dir, "zzz_generated_decision_blocks.txt"), jb.ToString());

        Console.WriteLine($"  decision blocks: {blocked.Count} of {scanned} vanilla decisions hidden " +
                          "(completely_controls against a landless shim)");
    }

    /// <summary>
    /// Every top-level <c>key = {</c> block in a decisions file, with its body, comments stripped.
    ///
    /// All 431 vanilla decisions open at column 0 with the brace on the same line, and the only
    /// other thing at column 0 is an <c>@constant</c> definition, so the column test is the whole
    /// parser. The key is not filtered on a <c>_decision</c> suffix: thirty-six vanilla decisions
    /// do not have one — convert_to_confucianism, change_state_faith, legendary_holy_war — and in
    /// a decisions file every top-level object is a decision anyway.
    /// </summary>
    private static IEnumerable<(string Key, string Body)> ScanDecisions(string text)
    {
        var lines = text.Split('\n');

        foreach (var (key, first, last, _) in ScriptScan.TopLevelDeclarations(
                     lines, c => char.IsLetterOrDigit(c) || c is '_' or '-'))
        {
            var body = new StringBuilder();
            for (int j = first; j <= last; j++) body.Append(ScriptScan.StripComment(lines[j])).Append('\n');

            yield return (key, body.ToString());
        }
    }

    /// <summary>
    /// Index of the first character of <paramref name="name"/>'s value, or -1 when the block has
    /// no such field.
    ///
    /// Matched at brace depth 1 only, so a <c>widget</c>'s per-item <c>is_shown</c> can never be
    /// taken for the decision's own, and on a token boundary, so <c>is_valid</c> does not match
    /// the front of <c>is_valid_showing_failures_only</c>.
    ///
    /// Written as a scan rather than an anchored regex because the obvious regex is wrong in a way
    /// that reads as correct: in <c>^\s*is_shown\s*=\s*\{</c> the leading <c>\s*</c> will start the
    /// match on the blank line above, a brace walk from there closes on that empty first line, and
    /// the caller gets an empty block instead of the real one. That is not hypothetical — it is
    /// what made the first pass of this audit report two hits instead of eighty-one.
    /// </summary>
    private static int FieldValueAt(string body, string name)
    {
        int depth = 0;

        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];

            // The body is comment-free already (ScanDecisions strips them); a string still has to
            // be stepped over, or a brace in one shifts the depth for the rest of the decision.
            if (c == '"') { i = ScriptScan.StringEnd(body, i); continue; }
            if (c == '{') { depth++; continue; }
            if (c == '}') { depth--; continue; }

            if (depth != 1 || c != name[0] || i + name.Length > body.Length) continue;
            if (string.CompareOrdinal(body, i, name, 0, name.Length) != 0) continue;
            if (i > 0 && (char.IsLetterOrDigit(body[i - 1]) || body[i - 1] == '_')) continue;

            int at = i + name.Length;
            while (at < body.Length && char.IsWhiteSpace(body[at])) at++;
            if (at >= body.Length || body[at] != '=') continue;

            at++;
            while (at < body.Length && char.IsWhiteSpace(body[at])) at++;
            if (at < body.Length) return at;
        }

        return -1;
    }

    /// <summary>
    /// The text of <paramref name="name"/>'s block, braces included, or empty if it has none.
    /// A scalar field of the same name — <c>is_shown = trigger</c> inside a widget item — is not
    /// a block and reads as absent.
    /// </summary>
    private static string SubBlock(string body, string name)
    {
        int at = FieldValueAt(body, name);
        if (at < 0 || body[at] != '{') return "";

        int end = ScriptScan.BlockEnd(body, at);
        return end < 0 ? body[at..] : body[at..end];
    }

    /// <summary>
    /// The localisation key <paramref name="name"/> resolves to, or null when it has no field.
    ///
    /// A one-line field is the key itself. A block is one of vanilla's fifty dynamic descriptions
    /// — <c>desc = { first_valid = { triggered_desc = { … } desc = &lt;fallback&gt; } }</c> — and
    /// what is taken from that is the last plain <c>desc = &lt;key&gt;</c> inside it, which is the
    /// unconditional branch a first_valid chain ends with.
    ///
    /// Collapsing a dynamic description to its fallback is exactly right for text that never
    /// renders, and it is why the block is read rather than carried: carrying it would drag the
    /// triggers along, and their references to vanilla titles, into a stub whose whole point is to
    /// reference nothing.
    /// </summary>
    private static string? LocField(string body, string name)
    {
        int at = FieldValueAt(body, name);
        if (at < 0) return null;

        if (body[at] == '{')
        {
            var fallbacks = DynamicDescFallback().Matches(SubBlock(body, name));
            return fallbacks.Count == 0 ? null : fallbacks[^1].Groups[1].Value;
        }

        int end = body.IndexOf('\n', at);
        string value = (end < 0 ? body[at..] : body[at..end]).Trim();

        return value.Length == 0 ? null : value;
    }

    /// <summary>
    /// A <c>desc = &lt;key&gt;</c> inside a dynamic description. The lookbehind is what keeps it
    /// off <c>triggered_desc</c>, and the key pattern is what keeps it off <c>desc = {</c>.
    /// </summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![A-Za-z0-9_])desc\s*=\s*([A-Za-z0-9_.]+)")]
    private static partial System.Text.RegularExpressions.Regex DynamicDescFallback();

    /// <summary>A vanilla scripted effect <see cref="WriteHistoricalSetupStubs"/> re-declares empty.</summary>
    /// <param name="Key">Vanilla's key, unchanged, so every caller reaches the stub.</param>
    /// <param name="ProceduralOnly">Left alone on a VanillaWorld map, where the effect can still find
    /// what it needs.</param>
    /// <param name="Why">Written above the stub.</param>
    /// <param name="Body">
    /// The stub's own lines, for an effect vanilla declares with <c>$PARAM$</c>s. A scripted effect
    /// with no <c>$…$</c> in its body refuses arguments ("Scripted effect should have no arguments",
    /// then "PostValidate … returned false"), and the half-built call crashes the game when it runs:
    /// the votive-crown stub, called as <c>{ OWNER = this }</c>, did at game start (2026-09-30). So a
    /// stub must name every parameter its callers pass, in a body that does nothing.
    /// <see cref="WriteHistoricalSetupStubs"/> refuses to ship one that does not.
    /// </param>
    private readonly record struct HistoricalStub(string Key, bool ProceduralOnly, string Why, string[]? Body = null);

    // Declared before HistoricalStubs: static initialisers run in textual order.
    private static readonly string[] ChineseRelics =
    [
        "create_artifact_heirloom_seal_effect",
        "create_artifact_chinese_armillary_sphere_effect",
        "create_artifact_eight_fold_chest_effect",
        "create_artifact_military_classics_effect",
    ];

    /// <summary>
    /// The effects <see cref="WriteHistoricalSetupStubs"/> stubs, and why each one can only fail here.
    /// </summary>
    private static readonly HistoricalStub[] HistoricalStubs =
    [
        new("set_up_historical_monastic_orders_effect", false,
            """
            1.20's game-start monasteries (game_start.txt, behind has_pam_dlc_trigger). Each order is
            seated on a vanilla barony (b_cento, b_farfa, b_cassino... 256 title references), led by
            one of vanilla's abbots (character:benedictine_1... 113 character references) and founded
            by that barony's count. No world has the abbots, so create_holy_order runs with a null
            leader and an unset founder and tests every holy order type's trigger against it: with
            the military setup below, about 6,950 errors at game start on 2026-09-30 — mostly
            "scope:founder trigger [ Failed context switch ]" in common/holy_orders.
            """),
        new("set_up_historical_military_orders_effect", false,
            """
            Its military counterpart, called at every game start whatever the DLC: the Templars at
            b_saida, the Hospitallers at b_hebron, and their leases in Iberia (54 title references),
            under vanilla grandmasters and founders (character:st_amand_1, character:223523).
            """),
        new("spawn_historical_characters_effect", true,
            """
            The yearly pulse's historical figures, each born at a vanilla barony in a vanilla date
            window (216 barony references: b_nagapattinam, b_kanchipuram...). None of those baronies
            exists on a procedural world, so it never spawns anyone and only logs. A VanillaWorld map
            carries vanilla barony keys across its window, where a figure can still be born.
            """),
        new("create_artifact_fp2_votive_crowns_effect", true,
            """
            The Visigothic votive crowns, a Christian holy relic (Fate of Iberia). The game-start
            generator (historical_artifacts.0023) gives five of them to holders of counties in
            world_europe_west_iberia, with no faith test, and CompatibilityWriter re-declares that
            region over generated counties, so generated rulers of generated faiths started with a
            Christian relic they can never use ("Is Holy Relic but not for" their faith). The event's
            other region-seeded relics (Excalibur, Orthodox icons) test for Christianity and never
            fire here. Seen 2026-09-30. Nothing else calls this effect.
            Keeps $OWNER$, which its caller passes (see HistoricalStub.Body).
            """,
            Body: ["$OWNER$ = { save_temporary_scope_as = gen_votive_crown_stub }"]),
        .. ChineseRelics.Select(key => new HistoricalStub(key, true,
            """
            One of China's four imperial treasures: the Heirloom Seal ("created by Qin Shi Huang"),
            the Imperial Armillary Sphere, the Eight-fold Chest (the Buddha's fingerbone) and the
            Wujing Zongyao. The game-start generator (historical_artifacts_events.txt) hands them
            to whoever holds h_china with no culture or faith test, and the generated hegemony is
            keyed h_china, so its holder started with Chinese history in the treasury. The other
            caller, the adventure inspiration, tests world_asia_china. See HegemonyFlavourWriter.
            Keeps $OWNER$, which its callers pass (see HistoricalStub.Body).
            """,
            Body: ["$OWNER$ = { save_temporary_scope_as = gen_chinese_relic_stub }"])),
    ];

    /// <summary>
    /// Re-declares, as empty stubs, the vanilla setup effects that stage real history on real
    /// places — 1.20's historical monastic and military orders, and the historical figures the
    /// yearly pulse spawns.
    ///
    /// A single-object override rather than a blanked file, because neither file is only this.
    /// 00_holy_order_effects.txt holds the twenty-odd effects the rest of the holy order machinery
    /// calls (sending a child to an order, the monastic lifestyle experience), and
    /// 00_historical_characters_scripted_effects.txt holds historical_character_finalization_effect,
    /// which PAM's heresy founders call.
    ///
    /// The stub should also take the vanilla body's references out of error.log, not only its
    /// runtime, because an overridden definition is not parsed. That is measured for decisions —
    /// 2026-09-30's error.log has none of the Earth references inside the ones
    /// <see cref="WriteDecisionBlocks"/> overrides (c_kiev at 00_fp1_major_decisions.txt:323 among
    /// them) while the same keys still fail everywhere else — and assumed for scripted effects,
    /// which go through the same override (database_conflicts.log reports both from
    /// game_database.h). If the b_cento lines outlive this stub, that assumption is what broke.
    ///
    /// The two holy order setups are stubbed on a VanillaWorld map too. Its window can carry
    /// b_cento, but the orders' leaders and founders are vanilla characters no world imports —
    /// <see cref="MapGen.VanillaCharacters"/> brings in the rulers it seats, under gen_char ids, and
    /// their families — so the effect fails the same way there.
    ///
    /// Checked against the installed game, like <see cref="WriteDecisionBlocks"/>: a stub for a key
    /// vanilla no longer defines is not an override but a new unused effect, so a rename in a later
    /// patch is reported rather than shipped.
    /// </summary>
    public static void WriteHistoricalSetupStubs(string modDir, string gameDir, Config.MapConfig cfg)
    {
        string source = Path.Combine(gameDir, "common", "scripted_effects");
        if (!Directory.Exists(source)) return;

        bool procedural = cfg.ContentSource == Config.MapConfig.ContentSourceMode.Procedural;
        var wanted = HistoricalStubs.Where(s => procedural || !s.ProceduralOnly)
                                    .ToDictionary(s => s.Key, StringComparer.Ordinal);

        // Last file wins, as it does for the engine: that is the definition being overridden.
        var origin = new Dictionary<string, string>(StringComparer.Ordinal);
        var parameters = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string path in Directory.GetFiles(source, "*.txt"))
        {
            string[] fileLines = File.ReadAllLines(path);
            foreach (var (key, first, last, _) in ScriptScan.TopLevelDeclarations(
                         fileLines, c => char.IsLetterOrDigit(c) || c is '_'))
            {
                if (!wanted.ContainsKey(key)) continue;
                origin[key] = Path.GetFileName(path);
                parameters[key] = System.Text.RegularExpressions.Regex
                    .Matches(string.Join('\n', fileLines[first..(last + 1)]), @"\$([A-Za-z_0-9]+)\$")
                    .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            }
        }

        // A stub that drops a parameter vanilla's definition takes would crash the game at the call
        // (see HistoricalStub.Body): report it and leave vanilla's effect in place instead.
        foreach (var stub in wanted.Values.ToList())
        {
            if (!parameters.TryGetValue(stub.Key, out var needed) || needed.Count == 0) continue;
            string body = string.Join('\n', stub.Body ?? []);
            var dropped = needed.Where(p => !body.Contains($"${p}$", StringComparison.Ordinal)).ToList();
            if (dropped.Count == 0) continue;

            Console.WriteLine($"  historical setup: WARNING {stub.Key} takes ${string.Join("$, $", dropped)}$ "
                              + "and its stub does not; left unstubbed rather than crash the call");
            wanted.Remove(stub.Key);
        }

        foreach (string missing in wanted.Keys.Where(k => !origin.ContainsKey(k)))
            Console.WriteLine($"  historical setup: WARNING vanilla no longer defines {missing} — "
                              + "renamed or moved in a patch; whatever replaced it is running unstubbed");

        var stubs = wanted.Values.Where(s => origin.ContainsKey(s.Key)).ToList();
        if (stubs.Count == 0) return;

        var b = new JominiBuilder();
        b.Comment("""
                  Vanilla setup effects that stage real history on real places, re-declared empty.
                  Each needs vanilla titles or characters this world does not have, so on it the
                  vanilla body can only log. Written by CompatibilityWriter.WriteHistoricalSetupStubs.

                  common/scripted_effects has no subfolders, so this zz_ file loads after every
                  vanilla one and its definitions win (database_conflicts.log names the winner).
                  """);
        b.Blank();

        foreach (var stub in stubs)
        {
            b.Comment($"{origin[stub.Key]}\n{stub.Why}");
            using (b.Block(stub.Key))
                foreach (string line in stub.Body ?? [])
                    b.Token(line);
            b.Blank();
        }

        string dir = Path.Combine(modDir, "common", "scripted_effects");
        Directory.CreateDirectory(dir);
        ParadoxText.WriteBom(Path.Combine(dir, "zz_gen_historical_setup_stubs.txt"), b.ToString());

        Console.WriteLine($"  historical setup: {stubs.Count} vanilla effects stubbed "
                          + $"({string.Join(", ", stubs.Select(s => s.Key))})");
    }

    /// <summary>
    /// The holy order type files <see cref="WriteHolyOrderTypeBlanks"/> blanks on a procedural
    /// world. 00_generic_holy_orders.txt is deliberately not one of them.
    /// </summary>
    private static readonly string[] FaithHolyOrderTypeFiles =
        ["00_christian_holy_orders.txt", "00_muslim_holy_orders.txt"];

    /// <summary>
    /// Blanks 1.20's named holy order types — the Benedictines, the Templars, the ghazis — on a
    /// procedural world, which can never pick one. The runtime half of their errors went with
    /// <see cref="WriteHistoricalSetupStubs"/>; this is the load-time half.
    ///
    /// <c>create_holy_order</c> draws a type from common/holy_orders by trigger and weight. Every
    /// type in these two files gates its trigger on a vanilla religion, faith or rite
    /// (<c>is_western_christian_faith</c>, <c>religion:islam_religion</c>), and a procedural
    /// world's faiths all belong to generated religions, so none is ever eligible. What they do
    /// cost is 168 "Failed to fetch a valid landed title" lines on every launch (2026-09-30), for
    /// the counties their weights and triggers name (c_modena, c_sevilla, c_sankt_gallen).
    ///
    /// Blanking is safe here, against this class's rule, because nothing names a holy order type:
    /// the engine picks among them, vanilla script only ever asks for
    /// <c>random_holy_order_type = military</c> or <c>monastic</c>, and 00_generic_holy_orders.txt —
    /// the types a generated faith actually gets, and the empty-trigger fallbacks the engine wants
    /// (_holy_orders.info) — is left alone. common/holy_orders has no subfolders, so a file of the
    /// same name replaces vanilla's outright.
    ///
    /// A VanillaWorld map keeps them: its Christian and Muslim faiths are vanilla's own.
    /// </summary>
    public static void WriteHolyOrderTypeBlanks(string modDir, string gameDir, Config.MapConfig cfg)
    {
        if (cfg.ContentSource != Config.MapConfig.ContentSourceMode.Procedural) return;

        string source = Path.Combine(gameDir, "common", "holy_orders");
        if (!Directory.Exists(source)) return;

        string destination = Path.Combine(modDir, "common", "holy_orders");

        int blanked = 0;
        foreach (string file in FaithHolyOrderTypeFiles)
        {
            if (!File.Exists(Path.Combine(source, file))) continue;

            Directory.CreateDirectory(destination);
            ParadoxText.WriteBom(Path.Combine(destination, file), "\n");
            blanked++;
        }

        if (blanked > 0)
            Console.WriteLine($"  holy order types: {blanked} faith-specific files blanked "
                              + "(no procedural faith can found those orders)");
    }

    /// <summary>
    /// Rebinds vanilla's 322 holy sites onto generated counties.
    ///
    /// Every faith names its holy sites, so a holy site whose county does not exist leaves the
    /// faith holding an object with no county — "No county found for holy site 'jerusalem'",
    /// once per site. Blanking the file is not an option either: faiths would then reference
    /// holy sites that do not exist at all, and the character modifiers declared here are
    /// referenced by name elsewhere.
    ///
    /// The rewrite is deliberately line-based so every modifier, parameter and flag survives
    /// untouched — only the `county` target changes, and `barony` lines are dropped because our
    /// barony keys never match vanilla's.
    /// </summary>
    public static void WriteHolySites(string modDir, string gameDir, List<Title> empires, FaithMap? faiths = null)
    {
        string source = Path.Combine(gameDir, "common", "religion", "holy_site_types");
        string destination = Path.Combine(modDir, "common", "religion", "holy_site_types");
        if (!Directory.Exists(source)) return;
        Directory.CreateDirectory(destination);

        var counties = Titles.Flatten(empires).Where(t => t.Tier == "c").ToList();
        if (counties.Count == 0) return;

        // Collect all counties already chosen as holy sites for generated faiths.
        // If none exist, fallback to the first few counties instead of spreading across all of them.
        var targetCounties = faiths?.Faiths
            .SelectMany(f => f.HolySites.Select(hs => hs.County))
            .Distinct()
            .ToList();

        if (targetCounties is null || targetCounties.Count == 0)
        {
            targetCounties = counties.Take(Math.Min(5, counties.Count)).ToList();
        }

        // Sites a vanilla faith placed on this map carry vanilla's own key, and go exactly where
        // VanillaIdentities put them — one county per key however many faiths name it. Generated
        // sites are keyed gen_hs_*, which no vanilla file declares, so on a procedural world this
        // is empty and every site takes the round-robin below as before.
        var placed = new Dictionary<string, Title>(StringComparer.Ordinal);
        foreach (var faith in faiths?.Faiths.Where(f => f.Inherited) ?? [])
            foreach (var (key, county) in faith.HolySites) placed.TryAdd(key, county);

        int rebound = 0, sites = 0, kept = 0;
        string? site = null;

        foreach (string path in Directory.GetFiles(source, "*.txt"))
        {
            var output = new StringBuilder();

            foreach (string line in File.ReadAllLines(path))
            {
                string code = ScriptScan.StripComment(line);

                // Drop barony targets outright; ours never share vanilla's keys.
                if (Regex.IsMatch(code, @"^\s*barony\s*=")) continue;

                var match = Regex.Match(code, @"^(\s*)county\s*=\s*[A-Za-z_0-9&-]+");
                if (match.Success)
                {
                    if (site is not null && placed.TryGetValue(site, out var home))
                    {
                        output.Append($"{match.Groups[1].Value}county = {home.Key}\n");
                        kept++;
                        continue;
                    }

                    // Target only the designated holy site counties
                    output.Append($"{match.Groups[1].Value}county = {targetCounties[rebound++ % targetCounties.Count].Key}\n");
                    continue;
                }

                var opener = Regex.Match(code, @"^([A-Za-z_0-9&-]+)\s*=\s*\{");
                if (opener.Success)
                {
                    sites++;
                    site = opener.Groups[1].Value;
                }
                output.Append(line).Append('\n');
            }

            ParadoxText.WriteBom(Path.Combine(destination, Path.GetFileName(path)), output.ToString());
        }

        Console.WriteLine($"  holy sites: {sites} re-declared, {rebound} rebound onto {targetCounties.Count} holy site counties"
                          + (kept > 0 ? $", {kept} placed where their vanilla faith keeps them" : ""));

        // Every copy above still ships; one with nothing rebound is vanilla's, pointing its sites
        // at counties this map does not have.
        if (sites > 0 && rebound + kept == 0)
            Console.WriteLine("  holy sites: WARNING no `county =` line was rebound — vanilla's holy_sites "
                + "files have changed shape and their sites point at vanilla counties");
    }

    /// <summary>
    /// The era's full name — "the Cladian Era", not "CE" — or empty when the export left it blank.
    /// <see cref="BookmarkWriter"/> puts this on the bookmark tab, where there is room for it and
    /// where the export naming its own age beats anything this generator would invent.
    /// </summary>
    public static string EraFullName(MapGen.AzgaarImport? azgaar)
        => azgaar?.EraName.Trim() ?? "";

    /// <summary>
    /// Puts the world's own calendar on the game clock: its era after every year, and its month
    /// names (<see cref="MapGen.WorldCalendar"/>).
    ///
    /// The year itself needs no arithmetic — <see cref="MapGen.AzgaarImport"/> already moved the
    /// bookmark onto the export's calendar, so the engine is counting the right number and only
    /// calls it the wrong thing. All that is left is the suffix: vanilla renders " AD" and this
    /// world wants " BE".
    ///
    /// AGOT needs a great deal more than this, and the difference is worth knowing. Its dates are
    /// offset by a constant (bookmarks at 8082-8282 for years 82-282 After the Conquest) across five
    /// stacked eras, so each of its date strings is a nest of <c>Select_int32</c> subtracting a
    /// different base per era, repeated once per context because the year is reached through a
    /// different datafunction in each. Adopting the year outright costs none of that.
    ///
    /// Written into <c>localization/replace/</c>, which loads after the ordinary pass — these three
    /// are vanilla keys and have to win. The folder replaces *same-named* vanilla files, so a name
    /// of our own shadows nothing; it only buys the later slot.
    ///
    /// The months are the engine's own keys, <c>CW_DATE_January</c> and <c>CW_DATE_Jan</c>, which
    /// live in <c>clausewitz/localization/</c> rather than the game's. There is no short key for
    /// May — vanilla's "May" is already three letters, so the engine reads the long key for both
    /// and so does ours: May's short date shows its full name. Weekdays are left alone; CK3 never
    /// renders one.
    /// </summary>
    public static void WriteCalendarLocalisation(string modDir, MapGen.WorldCalendar? calendar)
    {
        if (calendar is null) return;

        var text = new StringBuilder("l_english:\n");

        // Literal rather than through vanilla's $ERA$ token. That token resolves to
        // GAME_DATE_STRING_ERA_CE or _BCE depending on sign, and only two of the three date strings
        // reference it at all -- the plain one carries no era and the short one asks for the BCE
        // form. Writing the suffix in directly makes all three agree without depending on which
        // token the engine happens to supply where.
        string era = Io.ParadoxText.Loc(calendar.EraShort);
        if (era.Length > 0)
            text.Append($"""
                 GAME_DATE_STRING:0 "$DAY$ $MONTH$, $YEAR$ {era}"
                 GAME_DATE_STRING_SHORT:0 "$DAY$ $MONTH_SHORT$ $YEAR$ {era}"
                 GAME_DATE_STRING_LONG:0 "$DAY|O$ of $MONTH$, $YEAR$ {era}"

                """);

        if (calendar.Months is { } months && calendar.MonthsShort is { } shorts)
        {
            for (int m = 0; m < 12; m++)
                text.Append($" CW_DATE_{MonthKeys[m]}:0 \"{Io.ParadoxText.Loc(months[m])}\"\n");
            for (int m = 0; m < 12; m++)
                if (MonthShortKeys[m] != MonthKeys[m])
                    text.Append($" CW_DATE_{MonthShortKeys[m]}:0 \"{Io.ParadoxText.Loc(shorts[m])}\"\n");

            // The hud date button's tooltip gains a line naming the current month's real-world
            // counterpart ("Melifrim is January"). Vanilla's text is kept whole and the line slotted
            // in before the pause hint; one key per month, picked by GetMonthOfYear (1-based, as the
            // day of month is). The real names are literals -- CW_DATE_January is ours now.
            var pick = new StringBuilder();
            for (int m = 0; m < 12; m++)
            {
                pick.Append($"[AddLocalizationIf(EqualTo_int32(GetCurrentDate.GetMonthOfYear, '(int32){m + 1}'), 'GEN_MONTH_COUNTERPART_{m + 1}')]");
                text.Append($" GEN_MONTH_COUNTERPART_{m + 1}:0 \"\\n#weak {Io.ParadoxText.Loc(months[m])} is {MonthKeys[m]}#!\"\n");
            }
            text.Append(" CURRENT_DATE_TOOLTIP:2 \"[JoinText( '\\n', GetCurrentDateStringWithSyncInfo, GetPausedByEventReason )]"
                        + pick + " [AddLocalizationIf(Not(Or(IsPausedByEvent, IsPausedBySuccession)), 'CLICK_TOGGLE_PAUSE')]\"\n");
        }

        string dir = Path.Combine(modDir, "localization", "replace", "english");
        Directory.CreateDirectory(dir);
        ParadoxText.WriteBom(Path.Combine(dir, "zz_gen_calendar_l_english.yml"), text.ToString());

        if (era.Length > 0)
            Console.WriteLine($"  calendar: dates suffixed \"{calendar.EraShort}\""
                              + (calendar.EraName.Length > 0 ? $" ({calendar.EraName})" : ""));
        if (calendar.Months is { } named)
            Console.WriteLine($"  calendar: months {string.Join(", ", named)}");
    }

    /// <summary>The engine's month keys, January first; see <see cref="WriteCalendarLocalisation"/>.</summary>
    private static readonly string[] MonthKeys =
        ["January", "February", "March", "April", "May", "June",
         "July", "August", "September", "October", "November", "December"];

    /// <summary>Short forms, January first. May has none of its own.</summary>
    private static readonly string[] MonthShortKeys =
        ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    /// <summary>
    /// Pushes the end of the world out when the world's calendar would otherwise run into it.
    ///
    /// Vanilla's <c>END_DATE</c> is a hard 1453.1.1, and a world that calls the present year 1448
    /// would get five years of game. The years are the world's own and are not going to be argued
    /// with, so the wall moves instead — AGOT does the same thing for the same reason, taking it to
    /// 9999.1.1 to fit a calendar that counts from Aegon's Conquest.
    ///
    /// Emitted only when it is actually needed. A default run starts in 900 and has five centuries
    /// in hand; overriding the define there would be a silent change to how long every ordinary
    /// generated world lasts, which is not this feature's business.
    /// </summary>
    private static string EndDate(Config.MapConfig cfg)
    {
        const int vanillaEnd = 1453;

        // Enough room that the extension is worth making at all — a world that ends in a century is
        // short, but it is recognisably a game, and the define is vanilla's own balance decision.
        const int wanted = 400;

        int end = cfg.StartYear + wanted;
        if (end <= vanillaEnd) return "";

        Console.WriteLine($"  defines: END_DATE {end}.1.1 (vanilla 1453.1.1, world starts {cfg.StartYear})");

        return $$"""
                 # A world whose calendar starts near or past vanilla's end date needs the wall moved.
                 NGame = {
                 	END_DATE = "{{end}}.1.1"
                 }

                 """;
    }

    /// <summary>
    /// Moves the culture eras onto the world's own calendar.
    ///
    /// <c>common/culture/eras</c> is the only place in the game where advancement is gated on a
    /// year: an innovation belongs to an era by key and carries no date of its own, so these four
    /// <c>year</c> thresholds decide, alone, which era the game thinks a culture is in. On a world
    /// whose calendar has been slid off vanilla's they have to slide with it, or
    /// <see cref="CultureWriter"/> seeds a people with early-medieval innovations and the game —
    /// still reading vanilla's <c>year = 900</c> against a bookmark in 433 — calls them tribal and
    /// refuses the buildings those innovations unlock.
    ///
    /// AGOT does exactly this and is the reason to trust it: its bookmarks sit at 8082–8282 and it
    /// ships this file with 900/1050/1200 moved to 4300/7898/8260, the vanilla values left beside
    /// them as comments.
    ///
    /// Writes nothing at all when the offset is zero, which is every run that has not set
    /// <see cref="MapConfig.EraAnchorYear"/> — vanilla's own file is then already correct, and
    /// shadowing it with an identical copy would only be one more file to keep in step with a patch.
    /// </summary>
    public static void WriteCultureEras(string modDir, string gameDir, Config.MapConfig cfg)
    {
        if (cfg.EraOffset == 0) return;

        string source = Path.Combine(gameDir, "common", "culture", "eras");
        if (!Directory.Exists(source)) return;

        string destination = Path.Combine(modDir, "common", "culture", "eras");
        Directory.CreateDirectory(destination);

        int moved = 0;

        foreach (string path in Directory.GetFiles(source, "*.txt"))
        {
            var lines = File.ReadAllText(path).Split('\n');

            for (int i = 0; i < lines.Length; i++)
            {
                // Depth one only. An era's `year` is its own top-level field; matching the bare
                // word anywhere would also catch any nested trigger that happens to mention one.
                var match = YearField().Match(lines[i]);
                if (!match.Success) continue;

                int vanilla = int.Parse(match.Groups[2].Value);

                // Zero is not a date, it is "from the beginning" — the tribal era's way of saying
                // there is nothing before it. Sliding it forward with the rest opens a gap where
                // the world has no era at all, which a positive offset makes visible immediately:
                // shift by +548 and every culture is era-less until the year 548.
                if (vanilla == 0) continue;

                int shifted = Math.Max(1, vanilla + cfg.EraOffset);

                lines[i] = $"{match.Groups[1].Value}year = {shifted}\t# was {vanilla}";
                moved++;
            }

            ParadoxText.WriteBom(Path.Combine(destination, Path.GetFileName(path)),
                string.Join('\n', lines));
        }

        Console.WriteLine($"  culture eras: {moved} thresholds moved by {cfg.EraOffset:+#;-#;0} years " +
                          $"(world year {cfg.StartYear}, as advanced as {cfg.EraYear})");

        if (moved == 0)
            Console.WriteLine("  culture eras: WARNING no era `year =` field matched — vanilla's era files "
                + "have changed shape, and the eras stay on vanilla's calendar");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^([ \t]+)year\s*=\s*(-?\d+)\s*$")]
    private static partial System.Text.RegularExpressions.Regex YearField();

    /// <summary>
    /// Moves the Black Death's date gate onto the world's own calendar, by the same offset as the
    /// culture eras (<see cref="WriteCultureEras"/>), so it arrives when the world is as advanced as
    /// vanilla's 1346 rather than whenever the calendar happens to read 1346.
    ///
    /// Under the default <c>bd_occurrence_historical</c> rule, <c>bubonic_plague</c>'s apocalyptic
    /// tier may break out only once <c>current_date &gt;= 1346.1.1</c>, in <c>world_central_asia</c>,
    /// which <see cref="WriteGeographicalRegions"/> re-declares against one generated county. So a
    /// world whose History was applied to 2245 is past the gate on day one: measured on one such
    /// run, it broke out 22 years in, covered the whole map for 45 years (its
    /// <c>max_provinces</c> is 12000+), floored every county's development with
    /// <c>apply_infection_development_loss</c>, and caused every one of the 55 ruined counties.
    ///
    /// Every <c>current_date</c> comparison in <c>common/epidemics</c> is shifted, not just the
    /// 1346 pair, because each one is a date on vanilla's calendar. Writes nothing when the offset
    /// is zero, for the same reason the eras don't.
    /// </summary>
    public static void WriteEpidemicDates(string modDir, string gameDir, Config.MapConfig cfg)
    {
        if (cfg.EraOffset == 0) return;

        string source = Path.Combine(gameDir, "common", "epidemics");
        if (!Directory.Exists(source)) return;

        string destination = Path.Combine(modDir, "common", "epidemics");

        int moved = 0;
        var shiftedTo = new SortedSet<int>();

        foreach (string path in Directory.GetFiles(source, "*.txt"))
        {
            string text = File.ReadAllText(path);
            int before = moved;

            text = DateGate().Replace(text, match =>
            {
                int vanilla = int.Parse(match.Groups[3].Value);
                int shifted = Math.Max(1, vanilla + cfg.EraOffset);
                shiftedTo.Add(shifted);
                moved++;
                return $"{match.Groups[1].Value}{match.Groups[2].Value}{shifted}{match.Groups[4].Value}";
            });

            // Only files that carried a gate are shadowed; the rest stay vanilla's own.
            if (moved == before) continue;

            Directory.CreateDirectory(destination);
            ParadoxText.WriteBom(Path.Combine(destination, Path.GetFileName(path)), text);
        }

        if (moved == 0)
        {
            Console.WriteLine("  epidemic dates: WARNING no `current_date` gate matched in common/epidemics — "
                + "the Black Death stays on vanilla's calendar");
            return;
        }

        Console.WriteLine($"  epidemic dates: {moved} gate(s) moved by {cfg.EraOffset:+#;-#;0} years; "
                          + $"the Black Death may break out from {string.Join(", ", shiftedTo)} "
                          + $"(world starts {cfg.StartYear})");
    }

    // `current_date >= 1346.1.1` → groups: prefix, operator + spacing, year, rest of the date.
    [System.Text.RegularExpressions.GeneratedRegex(@"(current_date\s*)([<>]=?\s*)(\d+)(\.\d+\.\d+)")]
    private static partial System.Text.RegularExpressions.Regex DateGate();

    /// <summary>
    /// Re-declares every vanilla geographical region against generated titles.
    ///
    /// Blanking these files does not work: CK3 then reports "no visual geographical region" once
    /// per province (observed as exactly one error per land province) and every script_value
    /// that scopes into a region fails with "Invalid geographical region". An *empty* region
    /// block is no better — it parses but never registers in CGeographicalRegionDatabase, which
    /// breaks the geographical_region trigger and the region-derived modifiers, surfacing as a
    /// baffling "Unexpected token" error in an unrelated file. Every region needs a member.
    ///
    /// The *graphical* regions additionally decide what holdings look like: the engine's asset
    /// selection ranks graphical_regions above graphical_cultures, and vanilla's background wall
    /// buildings (99_background_graphics_buildings.txt) filter on region alone at the base tiers.
    /// So each generated province is assigned the graphical region its county culture's
    /// building_gfx belongs to — the round-robin split this replaced dealt provinces to the seven
    /// regions by index, which dressed neighbouring baronies of one culture in walls from three
    /// continents.
    ///
    /// <para><b>The natural-disaster keys are not placeholders.</b> All Under Heaven spawns its
    /// floods and earthquakes from the keys in 10_natural_disaster_regions.txt — every year
    /// natural_disaster.9901/9902 pick one — so where those keys land decides who the Dynastic
    /// Cycle punishes. They get terrain, extent and a ration of crown ground rather than the
    /// one-arbitrary-county placeholder every other region takes; see
    /// <see cref="PlaceDisasterRegions"/>. Without terrain data they fall back to the placeholder
    /// and the console says so, because that fallback drives the Cycle.</para>
    /// </summary>
    public static void WriteGeographicalRegions(string modDir, string gameDir, List<Title> empires,
        CultureMap cultures, Dictionary<string, List<Title>>? regionMembers = null,
        MapGen.WildernessMap? wilderness = null,
        Dictionary<Title, HashSet<Title>>? countyAdjacency = null,
        MapGen.TerrainClass[]? provinceTerrain = null,
        HashSet<Title>? hegemonRealm = null,
        HashSet<Title>? riverside = null,
        Dictionary<string, List<int>>? regionProvinces = null)
    {
        string source = Path.Combine(gameDir, "map_data", "geographical_regions");
        string destination = Path.Combine(modDir, "map_data", "geographical_regions");
        if (!Directory.Exists(source)) return;
        Directory.CreateDirectory(destination);

        var all = Titles.Flatten(empires).ToList();
        var counties = all.Where(t => t.Tier == "c").ToList();
        var provinceIds = all.Where(t => t.Tier == "b" && t.ProvinceId > 0)
                             .Select(t => t.ProvinceId).ToList();
        if (counties.Count == 0 || provinceIds.Count == 0) return;

        // Pass 1: read every region key and the properties that must survive re-declaration.
        var files = new Dictionary<string, List<Region>>();
        var graphical = new List<Region>();

        foreach (string path in Directory.GetFiles(source, "*.txt"))
        {
            var regions = ScanRegions(File.ReadAllText(path));
            files[Path.GetFileName(path)] = regions;
            // Detect by the flag, not the key name: `graphical = yes` is what makes a region
            // visual, and it is the property CK3 actually looks for.
            graphical.AddRange(regions.Where(r => r.Graphical));
        }

        // Every province must belong to exactly one graphical region or CK3 complains about it
        // individually. Assignment follows each county's culture so the style the engine resolves
        // at region level is the same one the culture's own building_gfx declares.
        var graphicalProvinces = new Dictionary<string, List<int>>();
        if (graphical.Count > 0)
        {
            var known = graphical.Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
            string fallback = known.Contains("graphical_western")
                ? "graphical_western" : graphical[0].Key;
            foreach (var region in graphical) graphicalProvinces[region.Key] = [];

            int unmapped = 0;
            foreach (var county in counties)
            {
                // BuildingGfx is the culture file's whole value — a brace-list fallback chain
                // like "{ caucasian_building_gfx byzantine_building_gfx }" with the culture's own
                // style first — so walk its tokens in order and take the first that maps. A chain
                // of unknowns (a hand-edited culture, or a future DLC's) lands on the fallback.
                string? key = Regex.Matches(cultures.For(county).BuildingGfx, @"\w+")
                    .Select(m => GraphicalRegionByGfx.GetValueOrDefault(m.Value))
                    .FirstOrDefault(k => k is not null && known.Contains(k));
                if (key is null)
                {
                    key = fallback;
                    unmapped++;
                }
                foreach (var barony in county.Children)
                    if (barony.Tier == "b" && barony.ProvinceId > 0)
                        graphicalProvinces[key].Add(barony.ProvinceId);
            }
            if (unmapped > 0)
                Console.WriteLine($"  geographical regions: {unmapped} counties' building_gfx " +
                                  $"had no graphical region mapping, sent to {fallback}");

            // A region no culture mapped to must still register — script references every key —
            // so an empty one drops to the same one-county fallback the non-graphical regions use.
            foreach (string empty in graphicalProvinces.Where(kv => kv.Value.Count == 0)
                                                       .Select(kv => kv.Key).ToList())
                graphicalProvinces.Remove(empty);
        }

        int written = 0;
        foreach (var (fileName, regions) in files)
        {
            var b = new JominiBuilder();
            b.Comment("""
                      Vanilla region keys re-declared against generated titles.
                      Keys are preserved because base-game and DLC script hardcodes them.
                      """);
            b.Blank();

            int counter = 0;

            // The natural-disaster regions are placed by terrain, with extent, off the wilderness
            // and mostly off the crown — see PlaceDisasterRegions.
            bool disasterFile = fileName == "10_natural_disaster_regions.txt";
            var disasterAreas = new Dictionary<string, List<Title>>(StringComparer.Ordinal);
            int disasterInside = 0;
            if (disasterFile && provinceTerrain is not null)
                disasterAreas = PlaceDisasterRegions(
                    [.. regions.Where(r => IsDisasterKey(r.Key)).Select(r => r.Key)],
                    counties, provinceTerrain, wilderness, countyAdjacency, hegemonRealm,
                    riverside, out disasterInside);

            foreach (var region in regions)
            {
                string key = region.Key;

                using (b.Block(key))
                {
                    if (region.GenerateModifiers) b.Field("generate_modifiers", "yes");

                    // Without these two a graphical region is not a visual region, and every land
                    // province ends up unassigned.
                    if (region.Graphical) b.Field("graphical", "yes");
                    if (region.Color is not null) b.Inline("color", region.Color);

                    // The Silk Road route regions are ordered lists along the road, and the
                    // flag is what makes the engine keep that order.
                    if (region.RememberOrder) b.Field("should_remember_counties_order", "yes");

                    if (regionMembers is not null
                        && regionMembers.TryGetValue(key, out var members) && members.Count > 0)
                    {
                        // A key some generator stage has given a real meaning on this map — the
                        // steppe sub-regions, whose lists the situation is bound to — is written
                        // with its counties rather than a placeholder.
                        using (b.Block("counties"))
                            for (int i = 0; i < members.Count; i += 10)
                                b.Token(string.Join(' ', members.Skip(i).Take(10).Select(c => c.Key)));
                    }
                    else if (regionProvinces is not null
                             && regionProvinces.TryGetValue(key, out var listed) && listed.Count > 0)
                    {
                        // A province-list region with a meaning on this map: the entrepôt
                        // provinces, one barony of each entrepôt county (see MapGen.Entrepots).
                        using (b.Block("provinces"))
                            for (int i = 0; i < listed.Count; i += 20)
                                b.Token(string.Concat(listed.Skip(i).Take(20).Select(p => $"{p} ")));
                    }
                    else if (graphicalProvinces.TryGetValue(key, out var provinces))
                    {
                        // Twenty ids to a line. These lists run to thousands of entries and one id
                        // per line would make the file unreadable and enormous.
                        using (b.Block("provinces"))
                            for (int i = 0; i < provinces.Count; i += 20)
                                b.Token(string.Concat(provinces.Skip(i).Take(20).Select(p => $"{p} ")));
                    }
                    else if (disasterAreas.TryGetValue(key, out var area) && area.Count > 0)
                    {
                        // A disaster region with real extent: a flood covers all of it, an
                        // earthquake takes one county of it plus that county's neighbours.
                        using (b.Block("counties"))
                            for (int i = 0; i < area.Count; i += 10)
                                b.Token(string.Join(' ', area.Skip(i).Take(10).Select(c => c.Key)));
                    }
                    else
                    {
                        // One real member is the minimum for the region to register at all.
                        b.Inline("counties", counties[counter++ % counties.Count].Key);
                    }
                }

                b.Blank();
                written++;
            }

            ParadoxText.WriteBom(Path.Combine(destination, fileName), b.ToString());

            if (disasterFile)
            {
                int disasterKeys = regions.Count(r => IsDisasterKey(r.Key));
                if (disasterAreas.Count > 0)
                {
                    int disasterCounties = disasterAreas.Values.Sum(a => a.Count);
                    Console.WriteLine($"  natural disasters: {disasterAreas.Count} of {disasterKeys} regions " +
                                      $"over {disasterCounties} counties " +
                                      $"(mean {(double)disasterCounties / disasterAreas.Count:F1}), " +
                                      $"{disasterInside} reaching the hegemon's realm");
                }
                else
                {
                    Console.WriteLine($"  natural disasters: WARNING {disasterKeys} regions fell back to one " +
                                      "arbitrary county each; they can stack on the crown and drive the Dynastic Cycle");
                }
            }
        }

        // Every barony must have landed in some graphical region: one the engine misses is one
        // "no visual geographical region" error per province, so a shortfall is worth shouting.
        int assigned = graphicalProvinces.Values.Sum(p => p.Count);
        if (graphical.Count > 0 && assigned != provinceIds.Count)
            Console.WriteLine($"  geographical regions: WARNING {provinceIds.Count - assigned} " +
                              $"of {provinceIds.Count} provinces in no graphical region");

        string spread = string.Join(", ", graphicalProvinces.OrderByDescending(kv => kv.Value.Count)
            .Select(kv => $"{kv.Key.Replace("graphical_", "")} {kv.Value.Count}"));
        Console.WriteLine($"  re-declared {written} geographical regions " +
                          $"({graphical.Count} graphical: {spread})");
    }

    /// <summary>A key All Under Heaven spawns floods or earthquakes from.</summary>
    private static bool IsDisasterKey(string key)
        => IsFloodKey(key) || key.EndsWith("_earthquake_region", StringComparison.Ordinal);

    /// <summary>A flood key. The rest of <see cref="IsDisasterKey"/> is earthquakes.</summary>
    private static bool IsFloodKey(string key)
        => key.EndsWith("_river_region", StringComparison.Ordinal) || key == "global_flood_region";

    /// <summary>
    /// Places All Under Heaven's natural-disaster regions on ground that suits them, with real
    /// extent, never on wilderness, and mostly clear of the crown.
    ///
    /// <para><b>Ground.</b> Flood keys want a bank of a traced major river first
    /// (<c>MapGen.MajorRivers.RiversideCounties</c>) and floodplain or wetland second, because a
    /// river through dry country still floods and a generated map may have no floodplains at all;
    /// they fall back to plains and farmlands. Earthquake keys have no such tell and go on height:
    /// mountains, then hills. Each region is then grown over its neighbours to about four counties
    /// — a flood following its river — so a disaster is a regional event, which is what vanilla's
    /// river basins and fault zones are: a flood covers its whole region, an earthquake takes one
    /// county of it plus that county's neighbours.</para>
    ///
    /// <para><b>Never the wilderness.</b> An earlier pass put every region there to keep disasters
    /// away from realms. That was wrong twice: it deleted the mechanic, and the wilderness dummy
    /// passes the situation's own `is_character_valid` (`is_landed` + `is_independent_ruler`), so
    /// it became the sole participant of every disaster on the map and spawned contracts in
    /// counties nobody holds — the county-targeting hole that has caught this mod repeatedly.</para>
    ///
    /// <para><b>Why the crown is rationed rather than spared.</b> Of the 42 regions on Earth about
    /// six lie in China, so the Son of Heaven is exposed to roughly a fifth of the world's
    /// disasters — and the Dynastic Cycle's constants are tuned to that. `catalyst_hegemon_natural_disaster`
    /// is +50 toward the next era for every year of every disaster he is in, and its only designed
    /// counterweight, `catalyst_hegemon_handled_calamity`, is declared in vanilla and fired by
    /// nothing, so the ledger is one-sided by construction. A generated hegemon answers for a much
    /// larger share of its map than China is of Earth, so placing purely by terrain would put him
    /// in most disasters at once: measured at 40 % exposure, disasters alone contributed 2,500 of
    /// the 3,910 points a 34-year reign had accumulated, and instability needs only 2,000 more to
    /// reach chaos. So one region in five is allowed onto crown ground and the rest are grown
    /// strictly off it — the same rescale-Earth's-proportion-to-this-map argument
    /// <c>Emit/Gameplay/DynasticCycleWriter.cs</c> makes for the land thresholds.</para>
    ///
    /// <para>Only independent rulers pass the participant check, so a county held by any vassal
    /// still makes the top liege the participant: the set that must be rationed is the hegemon's
    /// whole realm, which is what <c>Realms.HegemonRealmCounties</c> returns.</para>
    /// </summary>
    private static Dictionary<string, List<Title>> PlaceDisasterRegions(
        List<string> keys, List<Title> counties, MapGen.TerrainClass[] provinceTerrain,
        MapGen.WildernessMap? wilderness, Dictionary<Title, HashSet<Title>>? adjacency,
        HashSet<Title>? hegemonRealm, HashSet<Title>? riverside, out int insideHegemon)
    {
        insideHegemon = 0;
        var areas = new Dictionary<string, List<Title>>(StringComparer.Ordinal);
        if (keys.Count == 0) return areas;

        const int CrownEvery = 5, TargetSize = 4;

        MapGen.TerrainClass Terrain(Title county)
        {
            var tally = new Dictionary<MapGen.TerrainClass, int>();
            foreach (var barony in county.Children)
            {
                int id = barony.ProvinceId;
                if (id < 1 || id >= provinceTerrain.Length) continue;
                tally[provinceTerrain[id]] = tally.GetValueOrDefault(provinceTerrain[id]) + 1;
            }
            return tally.Count == 0
                ? MapGen.TerrainClass.Plains
                : tally.OrderByDescending(kv => kv.Value).ThenBy(kv => (int)kv.Key).First().Key;
        }

        static bool Wet(MapGen.TerrainClass t)
            => t is MapGen.TerrainClass.Floodplains or MapGen.TerrainClass.Wetlands;
        static bool WetEnough(MapGen.TerrainClass t)
            => Wet(t) || t is MapGen.TerrainClass.Plains or MapGen.TerrainClass.Farmlands;
        static bool High(MapGen.TerrainClass t)
            => t is MapGen.TerrainClass.Mountains or MapGen.TerrainClass.DesertMountains;
        static bool HighEnough(MapGen.TerrainClass t) => High(t) || t is MapGen.TerrainClass.Hills;

        bool Settled(Title c) => wilderness is null || !wilderness.Contains(c);
        bool Crown(Title c) => hegemonRealm is not null && hegemonRealm.Contains(c);
        bool River(Title c) => riverside is not null && riverside.Contains(c);

        var terrain = new Dictionary<Title, MapGen.TerrainClass>();
        foreach (var c in counties)
            if (Settled(c)) terrain[c] = Terrain(c);

        // Four ordered candidate lists, best ground first, split by whether the county answers to
        // the crown. A flood wants a riverbank before it wants soft ground: a major river through
        // dry country still floods — the Nile is the whole argument — and a generated map may have
        // no floodplains at all, which is exactly when terrain stops proxying for "river basin".
        // Earthquakes have no such tell and go on height alone. OrderBy is stable and the county
        // list is deterministic, so two runs of one seed place disasters identically.
        var pools = new Dictionary<(bool Flood, bool OnCrown), List<Title>>();
        foreach (bool flood in (bool[])[true, false])
        {
            foreach (bool onCrown in (bool[])[true, false])
            {
                Func<MapGen.TerrainClass, bool> best = flood ? Wet : High;
                Func<MapGen.TerrainClass, bool> rest = flood ? WetEnough : HighEnough;
                int Rank(Title c)
                {
                    if (!terrain.TryGetValue(c, out var t)) return int.MaxValue;
                    if (!flood) return best(t) ? 0 : rest(t) ? 1 : int.MaxValue;
                    if (River(c)) return best(t) ? 0 : 1;
                    return best(t) ? 2 : rest(t) ? 3 : int.MaxValue;
                }
                pools[(flood, onCrown)] =
                [
                    .. counties.Where(c => Crown(c) == onCrown && Rank(c) != int.MaxValue).OrderBy(Rank),
                ];
            }
        }

        // How many regions each pool owes, so seeds can be strided evenly across it rather than
        // bunched at the head of the county list.
        var owed = new Dictionary<(bool, bool), int>();
        for (int i = 0; i < keys.Count; i++)
        {
            var slot = (IsFloodKey(keys[i]), hegemonRealm is not null && i % CrownEvery == CrownEvery - 1);
            owed[slot] = owed.GetValueOrDefault(slot) + 1;
        }
        var cursor = new Dictionary<(bool, bool), int>();

        var used = new HashSet<Title>();
        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            bool flood = IsFloodKey(key);
            bool onCrown = hegemonRealm is not null && i % CrownEvery == CrownEvery - 1;
            var pool = pools[(flood, onCrown)];
            if (pool.Count == 0) continue;

            int step = Math.Max(1, pool.Count / Math.Max(1, owed[(flood, onCrown)]));
            int at = cursor.GetValueOrDefault((flood, onCrown));
            Title? seed = null;
            for (int probe = 0; probe < pool.Count; probe++)
            {
                var candidate = pool[(at + probe) % pool.Count];
                if (used.Add(candidate)) { seed = candidate; at = (at + probe + step) % pool.Count; break; }
            }
            cursor[(flood, onCrown)] = at;
            if (seed is null) continue;

            // Grow over neighbours that share the disaster's kind of ground and the seed's side of
            // the crown border, so a region rationed off the crown cannot reach it by spreading.
            Func<MapGen.TerrainClass, bool> fits = flood ? WetEnough : HighEnough;
            var area = new List<Title> { seed };
            if (adjacency is not null)
            {
                var frontier = new Queue<Title>();
                frontier.Enqueue(seed);
                while (area.Count < TargetSize && frontier.Count > 0)
                {
                    if (!adjacency.TryGetValue(frontier.Dequeue(), out var around)) continue;
                    // A flood follows its river before it spreads sideways, and takes riverbank of
                    // any terrain; an earthquake only knows about height.
                    var order = flood
                        ? around.OrderByDescending(River).ThenBy(c => c.Key, StringComparer.Ordinal)
                        : around.OrderBy(c => c.Key, StringComparer.Ordinal);
                    foreach (var candidate in order)
                    {
                        if (area.Count >= TargetSize) break;
                        if (!Settled(candidate) || Crown(candidate) != onCrown) continue;
                        if (!terrain.TryGetValue(candidate, out var t)) continue;
                        if (!fits(t) && !(flood && River(candidate))) continue;
                        if (!used.Add(candidate)) continue;
                        area.Add(candidate);
                        frontier.Enqueue(candidate);
                    }
                }
            }
            areas[key] = area;
            if (onCrown) insideHegemon++;
        }
        return areas;
    }

    /// <summary>
    /// The graphical region whose architecture family each vanilla building_gfx belongs to,
    /// taken from where vanilla's own region lists put that style's homeland — which settles the
    /// non-obvious ones: Tibet and all of southeast Asia sit under graphical_india, Iberia under
    /// graphical_mediterranean, the Emishi's Hokkaido under graphical_east_asia. All 20 values in
    /// vanilla's culture files as of 1.18 are here; a value that is not (or whose region the
    /// scanned files no longer declare) falls back to graphical_western at the call site.
    /// </summary>
    private static readonly Dictionary<string, string> GraphicalRegionByGfx =
        new(StringComparer.Ordinal)
        {
            ["western_building_gfx"] = "graphical_western",
            ["norse_building_gfx"] = "graphical_western",
            ["east_slavic_building_gfx"] = "graphical_western",
            ["mediterranean_building_gfx"] = "graphical_mediterranean",
            ["byzantine_building_gfx"] = "graphical_mediterranean",
            ["caucasian_building_gfx"] = "graphical_mediterranean",
            ["iberian_building_gfx"] = "graphical_mediterranean",
            ["mena_building_gfx"] = "graphical_mena",
            ["arabic_group_building_gfx"] = "graphical_mena",
            ["berber_group_building_gfx"] = "graphical_mena",
            ["african_building_gfx"] = "graphical_mena",
            ["iranian_building_gfx"] = "graphical_mena",
            ["indian_building_gfx"] = "graphical_india",
            ["tibetan_building_gfx"] = "graphical_india",
            ["southeast_asian_building_gfx"] = "graphical_india",
            ["steppe_building_gfx"] = "graphical_steppe",
            ["chinese_building_gfx"] = "graphical_east_asia",
            ["japanese_building_gfx"] = "graphical_east_asia",
            ["emishi_building_gfx"] = "graphical_east_asia",
            ["amuric_building_gfx"] = "graphical_siberia",
        };

    /// <summary>
    /// Finds top-level `key = {` blocks and reports whether each declares generate_modifiers.
    ///
    /// That flag must be preserved exactly: it is what creates the
    /// &lt;region&gt;_prosperity_growth[_factor] modifiers (development_growth before CK3 1.21) that
    /// common/modifier_definition_formats/00_region_definitions.txt declares. Dropping it makes
    /// those modifier types unknown, which then breaks 00_traits.txt, common/modifiers/* and
    /// holy_site_types with errors pointing at completely unrelated files.
    ///
    /// Paradox identifiers are not [a-z_0-9] — region keys contain ampersands
    /// (ghw_region_finland_&amp;_estonia), so a stricter pattern silently drops keys and every
    /// dropped key becomes a dangling reference.
    /// </summary>
    private static List<Region> ScanRegions(string text)
    {
        var result = new List<Region>();
        var lines = text.Split('\n');

        foreach (var (key, first, last, _) in ScriptScan.TopLevelDeclarations(
                     lines, c => char.IsLetterOrDigit(c) || c is '_' or '-' or '&'))
        {
            // Walk the block to its closing brace, noting the flags we must preserve.
            bool generateModifiers = false;
            bool graphical = false;
            bool rememberOrder = false;
            string? color = null;
            for (int j = first; j <= last; j++)
            {
                string body = ScriptScan.StripComment(lines[j]);

                if (body.Contains("generate_modifiers")) generateModifiers = true;
                if (body.Contains("graphical") && body.Contains("yes")) graphical = true;
                if (body.Contains("should_remember_counties_order")) rememberOrder = true;

                int colorAt = body.IndexOf("color", StringComparison.Ordinal);
                if (colorAt >= 0)
                {
                    int open = body.IndexOf('{', colorAt);
                    int close = open >= 0 ? body.IndexOf('}', open) : -1;
                    if (close > open) color = body[(open + 1)..close].Trim();
                }
            }

            result.Add(new Region(key, generateModifiers, graphical, color, rememberOrder));
        }

        return result;
    }

    /// <summary>
    /// A vanilla region key and the properties that must survive re-declaration.
    ///
    /// <paramref name="Graphical"/> is the one that bites: a region is only a *visual* region if
    /// it carries `graphical = yes`. Re-declaring the seven graphical_* keys with province lists
    /// but without the flag leaves CK3 with no visual regions at all, and it then logs
    /// "Province N has no visual geographical region assigned" once for every land province.
    /// </summary>
    private readonly record struct Region(
        string Key, bool GenerateModifiers, bool Graphical, string? Color, bool RememberOrder);
}
