using Ck3MapGen.Io;

namespace Ck3MapGen.Emit;

/// <summary>
/// Keeps CK3's AI culture divergence off the wilderness and ruins dummies' counties.
///
/// <c>culture_emergence_events.0003</c> runs on the three-yearly culture pulse. It picks a duchy
/// where a culture has two counties next to other cultures, spawns a peasant, hands one of those
/// counties to him as an independent count, and diverges the culture there (0004 then converts the
/// rest of the duchy). Which counties it may take is the file-local scripted trigger
/// <c>valid_county_to_usurp</c>, and all that asks of the holder is to be an AI with no player
/// liege or family. The dummies are exactly that, and the Unsettled culture holds hundreds of
/// counties all of them created "in year 1", so it passes every other test too.
///
/// Seen in a test2 save at 1390: two new cultures, Sagaran (1246) and Pihiti (1249), both with
/// Unsettled as their parent, on counts carved out of the wilds, their people still of the
/// Unsettled faith. The same trigger would also let a real culture's divergence take a county off
/// the ruins dummy. One guard on the holder closes both.
///
/// The trigger is declared inside the event file, so the patch is the whole file at its own path.
/// </summary>
public static class CultureEmergenceWriter
{
    public static void PatchDivergence(string modDir, string gameDir)
    {
        var patch = VanillaPatch.Open(gameDir, "culture divergence",
            "events", "culture_events", "culture_emergence_events.txt");

        if (patch is null) return;

        patch.InsertAfter("valid_county_to_usurp holder", "\n\t\tNOT = { has_trait = wilderness }",
            "scripted_trigger valid_county_to_usurp = {", "holder ?= {");

        patch.Ship(modDir);
    }
}
