using Ck3MapGen.Io;

namespace Ck3MapGen.Emit;

/// <summary>
/// Keeps vanilla's location-based kills off the wilderness and ruins dummies.
///
/// The script effect <c>death = { ... }</c> ignores immortality: the <c>immortal = yes</c> on the
/// <c>wilderness</c> trait only stops the engine's own deaths. When a dummy is killed its title is
/// destroyed and its whole domain goes to successors the engine makes up, so every wild county on
/// the map becomes one or two giant realms at a stroke, and no save recovers from it.
///
/// Vanilla's other kills pick a person (a courtier, a knight, a scheme target). Two pick whoever a
/// place belongs to or whoever stands on it, and those are the ones guarded here.
/// </summary>
public static class DummyDeathWriter
{
    private const string NotDummy = "NOT = { has_trait = wilderness }";

    public static void WriteAll(string modDir, string gameDir)
    {
        PatchAdventurerEarthquake(modDir, gameDir);
        PatchNaturalDisasters(modDir, gameDir);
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
}
