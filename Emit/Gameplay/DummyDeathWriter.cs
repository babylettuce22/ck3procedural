using Ck3MapGen.Io;

namespace Ck3MapGen.Emit;

/// <summary>
/// Keeps vanilla's scripted deaths off the wilderness and ruins dummies.
///
/// The script effect <c>death = { ... }</c> ignores immortality: the <c>immortal = yes</c> on the
/// <c>wilderness</c> trait only stops the engine's own deaths. When a dummy is killed its title is
/// destroyed and its whole domain goes to successors the engine makes up, so every wild county on
/// the map becomes one or two giant realms at a stroke, and no save recovers from it.
///
/// Vanilla's other kills pick a person (a courtier, a knight, a scheme target). Two pick whoever a
/// place belongs to or whoever stands on it, and one is a decision the dummy takes about itself.
/// Those are the ones guarded here. Stress is stopped by the trait, and a death by any route not
/// known yet is caught by 00_dummy_succession_on_actions.txt in the Wilderness set.
/// </summary>
public static class DummyDeathWriter
{
    private const string NotDummy = "NOT = { has_trait = wilderness }";

    public static void WriteAll(string modDir, string gameDir)
    {
        PatchAdventurerEarthquake(modDir, gameDir);
        PatchNaturalDisasters(modDir, gameDir);
        PatchSuicideDecision(modDir, gameDir);
        PatchExclaveIndependence(modDir, gameDir);
    }

    /// <summary>
    /// The adventurer travel event "Worn Down" (<c>ep3_laamp_flavour_ewan.4041</c>). Its earthquake
    /// roll gives the holder of the county the camp is crossing a 20% chance to die, and in wild
    /// country that holder is the dummy. Reported from play (GitHub issue 12): the wilderness died
    /// in 1092 and its counties went to two rulers holding 161 and 143 of them.
    ///
    /// The guard sits beside vanilla's own "not a player" test, so a wild county also skips the
    /// prosperity and control damage, which mean nothing there.
    /// </summary>
    private static void PatchAdventurerEarthquake(string modDir, string gameDir)
    {
        var patch = VanillaPatch.Open(gameDir, "adventurer earthquake",
            "events", "dlc", "ep3", "ep3_laamp_flavour_ewan_events.txt");

        if (patch is null) return;

        patch.InsertAfter("ewan.4041 county holder", $"\n\t\t\t\t\t\t\t{NotDummy}",
            "\nep3_laamp_flavour_ewan.4041 = {",
            "value = flag:earthquake",
            "location.county.holder = {",
            "limit = {");

        patch.Ship(modDir);
    }

    /// <summary>
    /// All Under Heaven's earthquakes and floods, which roll for everyone standing in the affected
    /// counties. The disaster regions are never placed on wilderness, but an earthquake also takes
    /// every county next to its epicentre, and the dummy stands in its capital like any ruler.
    /// </summary>
    private static void PatchNaturalDisasters(string modDir, string gameDir)
    {
        var patch = VanillaPatch.Open(gameDir, "natural disasters",
            "common", "scripted_effects", "10_dlc_tgp_natural_disaster_scripted_effects.txt");

        if (patch is null) return;

        patch.InsertAfter("disaster victims", $" limit = {{ {NotDummy} }}",
            "\nnatural_disaster_death_damage_roll_effect = {",
            "every_character_in_location = {");

        patch.Ship(modDir);
    }

    /// <summary>
    /// The suicide decision. Vanilla shows it to anyone with the <c>incapable</c> trait, which both
    /// dummies are given at game start to hide them from everything that asks <c>is_available</c>,
    /// and the AI takes it 25% of the times it looks (55% once <c>health.7100</c> has made the dummy
    /// depressed). A 1.19 save has the wilderness dead in 969 the way this kills.
    /// </summary>
    private static void PatchSuicideDecision(string modDir, string gameDir)
    {
        var patch = VanillaPatch.Open(gameDir, "suicide decision",
            "common", "decisions", "90_minor_decisions.txt");

        if (patch is null) return;

        patch.InsertAfter("commit_suicide is_shown", $"\n\t\t{NotDummy}",
            "\ncommit_suicide_decision = {",
            "\n\tis_shown = {");

        patch.Ship(modDir);
    }

    /// <summary>
    /// Not a death, but it spoils one. The exclave independence game rule frees every county not
    /// connected to the capital when a ruler dies, and runs before the mod's own on_death. Ruins are
    /// scattered by nature, so a dying dummy lost counties to real rulers before its replacement
    /// could take them (seen in game 2026-12-15). Vanilla also runs it when a war ends.
    /// </summary>
    private static void PatchExclaveIndependence(string modDir, string gameDir)
    {
        var patch = VanillaPatch.Open(gameDir, "exclave independence",
            "common", "scripted_triggers", "00_game_rule_triggers.txt");

        if (patch is null) return;

        patch.InsertAfter("exclave_independence_trigger", $"\n\t{NotDummy}",
            "\nexclave_independence_trigger = {");

        patch.Ship(modDir);
    }
}
