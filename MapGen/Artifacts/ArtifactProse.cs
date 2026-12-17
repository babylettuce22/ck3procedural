using Ck3MapGen.Core;

namespace Ck3MapGen.MapGen;

/// <summary>
/// The descriptions of generated artifacts.
///
/// Written to vanilla's register, which describes the object before it says anything about it:
/// what it is made of, how it is put together, what the decoration is. Vanilla's own sword is "A
/// [metal] sword of [quality] craftsmanship" followed by a line about its decoration, and its
/// historical pieces add a hedged origin ("It is said to have been excavated in…"). The earlier
/// text here went straight to the claim instead — "radiates an ethereal glow", "hums with the
/// memory of a thousand battlefields" — and every ordinary sword in a world shared one sentence.
///
/// Materials step up with rarity, so a common blade is iron with a leather grip and a famed one
/// has gold on the hilt; the panel's tier and the prose agree. Nothing here says where the object
/// is now or who holds it: artifacts change hands, and loc is written once.
///
/// Each description is built from a sentence shape, the materials that fill it, and a closing
/// detail, all drawn separately, so a world of two hundred artifacts rarely repeats a sentence.
/// Every bank is free to grow: a pick is one draw however long the list.
///
/// Every draw comes from the caller's prose stream, never the artifact's own, so rewording these
/// banks cannot move a name, a stat or a history.
/// </summary>
internal static class ArtifactProse
{
    private enum Grade { Plain, Fine, Rich }

    private static Grade GradeOf(ArtifactRarity rarity) => rarity switch
    {
        ArtifactRarity.Common => Grade.Plain,
        ArtifactRarity.Masterwork => Grade.Fine,
        _ => Grade.Rich,
    };

    private static string Pick(Rng rng, Grade g, string[] plain, string[] fine, string[] rich)
        => rng.Pick(g switch { Grade.Plain => plain, Grade.Fine => fine, _ => rich });

    /// <summary>"an iron", "a steel": the article for a material word.</summary>
    private static string An(string word) => ("aeiou".Contains(char.ToLowerInvariant(word[0])) ? "an " : "a ") + word;

    /// <summary><see cref="An"/> at the start of a sentence.</summary>
    private static string AnCap(string word) => char.ToUpperInvariant(An(word)[0]) + An(word)[1..];

    private static string Join(params string[] sentences)
        => string.Join(" ", sentences.Where(s => !string.IsNullOrWhiteSpace(s)));

    // ---------------------------------------------------------------------------------------
    // Weapons
    // ---------------------------------------------------------------------------------------

    public static string Weapon(string kind, ArtifactRarity rarity, string culture, Rng rng)
    {
        var g = GradeOf(rarity);

        // Single words or plain adjective-noun pairs only: these sit in front of "head" as well
        // as after "of", so "steel folded many times" would read as "a steel folded many times head".
        string metal = Pick(rng, g,
            ["iron", "plain steel", "dark iron", "gray iron", "rough-forged iron"],
            ["good steel", "pattern-welded steel", "bright steel", "hardened steel", "blued steel"],
            ["pattern-welded steel", "watered steel", "polished steel", "mirror-bright steel", "fine crucible steel"]);

        // Each follows "with".
        string hilt = Pick(rng, g,
            ["a leather-wrapped grip", "a simple crossguard", "a wooden grip bound with cord",
             "a grip of plain horn", "a pommel of plain bronze"],
            ["a grip wound with silver wire", "a brass guard and pommel", "a pommel inlaid with copper",
             "a horn grip mounted in silver", "an enameled pommel"],
            ["a gilded guard and pommel", "a grip wound with gold wire", "garnets set into the pommel",
             "a grip of carved ivory", "a guard inlaid with gold", "a pommel set with a single large stone"]);

        // Each follows "on", and every one says "haft" so Shaft() can turn it into a spear's.
        string haft = Pick(rng, g,
            ["an ash haft", "an oak haft bound with iron", "a haft of smoke-darkened wood",
             "a haft of seasoned elm", "a yew haft"],
            ["an ash haft capped in brass", "a haft wrapped in dyed leather", "a haft banded with copper",
             "a haft of polished yew", "a haft bound with brass wire"],
            ["a haft banded with silver", "a haft inlaid with bone and silver", "a gilded socket on a haft of dark wood",
             "a haft sheathed in silver", "a haft wound with gold wire", "a dark haft set with silver studs"]);

        string body = kind switch
        {
            "sword" => rng.Pick(new[]
            {
                $"A sword of {metal} with {hilt}",
                $"{AnCap(metal)} sword, straight and double-edged, with {hilt}",
                $"A broad-bladed sword of {metal}, with {hilt}",
                $"A cutting sword of {metal} with {hilt}",
            }),
            "dagger" => rng.Pick(new[]
            {
                $"A long dagger of {metal} with {hilt}",
                $"{AnCap(metal)} dagger, narrow and sharply pointed, with {hilt}",
                $"A heavy fighting knife of {metal}, with {hilt}",
            }),
            "axe" => rng.Pick(new[]
            {
                $"A broad axe with {An(metal)} head on {haft}",
                $"A bearded axe, its {metal} head set on {haft}",
                $"A long-handled war axe with {An(metal)} head on {haft}",
            }),
            "mace" => rng.Pick(new[]
            {
                $"A flanged mace with {An(metal)} head on {haft}",
                $"A war mace, its {metal} head cast with six flanges, on {haft}",
                $"A heavy mace with a ridged {metal} head on {haft}",
            }),
            "spear" => rng.Pick(new[]
            {
                $"A spear with a long {metal} head on {Shaft(haft)}",
                $"A spear with a leaf-shaped {metal} head on {Shaft(haft)}",
                $"A war spear, its {metal} head socketed onto {Shaft(haft)}",
            }),
            _ => $"A weapon of {metal}",
        };

        string style = rng.Pick(new[]
        {
            $"{body}, made in the {culture} style.",
            $"{body}, of {culture} make.",
            $"{body}. The work is {culture}.",
            $"{body}. It is {culture} work.",
            $"{body}, forged by {culture} smiths.",
            $"{body}, in the {culture} fashion.",
        });

        string mark = kind is "sword" or "dagger" ? "guard" : "socket";

        string[] wear = kind switch
        {
            "mace" =>
            [
                "The flanges are dented from use.",
                $"Its maker's mark is cut into the {mark}.",
                "It is heavier than it looks.",
                "The grip has been rewrapped more than once.",
                "One flange is newer than the others, replaced after a hard blow.",
                "The head is plain, but the fittings on the haft are carefully made.",
                "A leather loop at the base lets it hang from a saddle.",
            ],
            "axe" =>
            [
                "The edge has been ground back so often that it is narrower than when it was made.",
                $"Its maker's mark is stamped just below the {mark}.",
                "Old nicks along the edge have been left unpolished.",
                "The head has been fitted to a new haft at least once.",
                "The haft is dark with the oil of many hands.",
                "It is balanced for throwing as well as cutting.",
                "The back of the head is worn flat from use as a hammer.",
            ],
            "spear" =>
            [
                $"Its maker's mark is stamped just below the {mark}.",
                "Old nicks along the edge have been left unpolished.",
                "The shaft has been replaced. The head is much older.",
                "A pair of lugs below the head stops it going in too deep.",
                "The point has been resharpened so often that the head is shorter than it was made.",
                "A strip of dyed cloth is tied below the head.",
            ],
            _ =>
            [
                "The edge has been ground back so often that it is narrower than when it was made.",
                $"Its maker's mark is stamped just below the {mark}.",
                "Old nicks along the edge have been left unpolished.",
                "The scabbard is newer than the blade.",
                "The blade has a slight bend that no smith has managed to take out.",
                "The grip has been rewrapped so often that it is thicker than the maker intended.",
                "A short line of letters runs along the blade, too worn to read.",
                "It is well balanced, and light enough to wear all day.",
                "Its scabbard is plain leather, much repaired.",
            ],
        };

        return Join(style, rng.Pick(wear));
    }

    /// <summary>A spear has a shaft; the hafts above were written for axes and maces.</summary>
    private static string Shaft(string haft) => haft.Replace("haft", "shaft");

    public static string WeaponLegend(string kind, string culture, string place, Rng rng)
    {
        string mark = kind is "sword" or "dagger" ? "guard" : "socket";

        return rng.Pick(new[]
        {
            $"The {culture} say it was broken once and reforged, and the join can still be seen near the {mark}.",
            $"Its smith left only a mark on the {mark}, and the {culture} tell several stories about who that was.",
            $"It is said to have been carried at the founding of {place}.",
            "Several songs name it, though they disagree about who first carried it.",
            $"The {culture} say it has been carried into more battles than any other weapon of their people.",
            "It is said to have been lost in a river once, and found again a generation later.",
            $"Its first owner is said to have refused a fortune for it, and the {culture} still tell the story.",
            "Its owners have a custom of drawing it once at every accession, and at no other ceremony.",
            $"The {culture} credit it with a famous killing, though which one depends on who is telling it.",
            $"It is said to have been taken from the grave of a forgotten lord of {place}, already old.",
        });
    }

    // ---------------------------------------------------------------------------------------
    // Armor
    // ---------------------------------------------------------------------------------------

    public static string Armor(string type, ArtifactRarity rarity, string culture, string place, Rng rng)
    {
        var g = GradeOf(rarity);

        string metal = Pick(rng, g,
            ["iron", "dark iron", "rough iron"],
            ["steel", "blackened steel", "bright steel"],
            ["polished steel", "gilded steel", "blued steel"]);

        // Each follows a comma at the end of the body sentence.
        string trim = Pick(rng, g,
            ["edged in plain leather", "lined with quilted linen", "laced with rawhide", "trimmed with felt"],
            ["edged with brass", "lined with dyed wool", "trimmed with red leather", "lined with padded linen dyed blue"],
            ["edged with silver", "lined with silk", "trimmed with fur and gold thread",
             "lined with dyed silk and edged with gilt brass"]);

        string body = type switch
        {
            "armor_mail" => rng.Pick(new[]
            {
                $"A knee-length shirt of riveted {metal} mail, {trim}.",
                $"A hauberk of fine {metal} rings, long in the sleeve, {trim}.",
            }),
            "armor_scale" => rng.Pick(new[]
            {
                $"A coat of small {metal} scales laced to a leather backing, {trim}.",
                $"A shirt of overlapping {metal} scales, each shaped like a leaf, {trim}.",
            }),
            "armor_lamellar" => rng.Pick(new[]
            {
                $"A coat of {metal} plates laced together in rows, {trim}.",
                $"A lamellar coat of small {metal} plates bound with cord, {trim}.",
            }),
            "armor_laminar" => rng.Pick(new[]
            {
                $"A cuirass of overlapping {metal} bands, {trim}.",
                $"Armor of {metal} hoops laced across the chest and shoulders, {trim}.",
            }),
            "armor_brigandine" => rng.Pick(new[]
            {
                $"A cloth-covered coat with {metal} plates riveted through the fabric, {trim}.",
                $"A brigandine of {metal} plates riveted beneath a cloth cover, {trim}.",
            }),
            _ => rng.Pick(new[]
            {
                $"A harness of shaped {metal} plates covering the body and arms, {trim}.",
                $"A suit of {metal} plate, closely fitted at the joints, {trim}.",
            }),
        };

        return Join(body, rng.Pick(new[]
        {
            $"The colors of {place} are painted across the breast.",
            $"It is cut in the {culture} manner.",
            "Some pieces have been replaced, and the repairs do not quite match.",
            "It was fitted for its first owner and has been let out since.",
            "A small charm is tied inside the collar.",
            "The straps and buckles are newer than the rest.",
            "It is heavier than most, and its owners have tended to be large.",
            "The maker's mark is stamped inside the collar.",
            "One side shows an old repair where a blow went through.",
            "It comes with a padded undercoat, sweat-stained and much mended.",
        }));
    }

    public static string ArmorLegend(string culture, Rng rng) => rng.Pick(new[]
    {
        "It is dented over the heart from a blow its first owner is said to have survived.",
        $"The {culture} say its first owner wore it through a whole war without a wound.",
        "The leather has been replaced many times. The metal is original.",
        "A broken arrowhead is still lodged in one of the pieces, left there on purpose.",
        "It is said to have been made in a single winter by a smith who made nothing else.",
        "Its owners have a custom of wearing it once a year, whether or not there is a war.",
        $"The {culture} say a coward cannot fasten its buckles, which has caused some embarrassment.",
    });

    // ---------------------------------------------------------------------------------------
    // Crown and scepter
    // ---------------------------------------------------------------------------------------

    // No entry may start with a vowel sound unless every template that uses it calls An().
    private static string RegalMetal(Rng rng, Grade g) => Pick(rng, g,
        ["gilded bronze", "silver", "gilt copper"],
        ["silver-gilt", "silver", "parcel-gilt silver"],
        ["gold", "red gold", "pale gold", "gold and silver"]);

    public static string Crown(ArtifactRarity rarity, string culture, string place, Rng rng)
    {
        var g = GradeOf(rarity);
        string metal = RegalMetal(rng, g);

        string stones = Pick(rng, g,
            ["river pearls", "polished agates", "colored glass", "polished jet", "rock crystal"],
            ["garnets", "pearls", "enamel plaques", "amethysts", "moonstones", "carnelians"],
            ["sapphires", "rubies and pearls", "emeralds", "large uncut garnets", "rubies",
             "blue enamel and pearls", "a single great sapphire"]);

        string form = rng.Pick(new[]
        {
            "circlet", "crown of hinged plates", "crown with raised points", "plain band",
            "crown of four arches", "wreath of beaten leaves", "crown of linked plaques", "tall cap-crown",
        });

        string body = rng.Pick(new[]
        {
            $"A {form} of {metal} set with {stones}, in the {culture} style.",
            $"A {form} of {metal}, set with {stones}. The work is {culture}.",
            $"A {form} of {metal} and {stones}, made by {culture} goldsmiths.",
        });

        return Join(body, rng.Pick(new[]
        {
            $"It is the crown of {place}, worn at coronations and on high feast days.",
            $"It was made for the rulers of {place}, and is kept locked away between coronations.",
            "The band has been widened at least once to fit a new head.",
            "It is lined with velvet, which is replaced each reign.",
            "One of its stones is a replacement, and a poor match.",
            "It is lighter than it looks and sits low on the brow.",
            "It travels in a locked chest of its own, with a guard.",
            "Its maker's mark is punched inside the band.",
        }));
    }

    public static string CrownLegend(string place, Rng rng) => rng.Pick(new[]
    {
        "Its largest stone is said to have been a gift from a foreign ruler, though accounts differ on which.",
        $"Rulers of {place} have been crowned with it for as long as there are records.",
        "It is heavier than it looks, and few who wear it keep it on for long.",
        $"By long custom, no coronation in {place} counts without it.",
        "It is said to have been lost in a war and bought back for the price of a city.",
        "A stone is missing from its front. Every account of how it was lost names a different villain.",
        "It has been remade more than once, but the innermost band is said to be the original.",
    });

    public static string Scepter(ArtifactRarity rarity, string culture, string place, Rng rng)
    {
        var g = GradeOf(rarity);
        string metal = RegalMetal(rng, g);

        string head = rng.Pick(new[]
        {
            "an orb", "a cast beast", "a polished crystal", "an open hand", "a small figure of a seated ruler",
            "a gilded eagle", "a cluster of pearls", "a carved hand holding a ring", "an enameled disc",
            "a small crowned head",
        });

        string body = rng.Pick(new[]
        {
            $"A scepter of {metal}, topped with {head}. The work is {culture}.",
            $"A short rod of {metal} ending in {head}, made in the {culture} style.",
            $"{AnCap(metal)} scepter about the length of a forearm, topped with {head}, of {culture} make.",
        });

        return Join(body, rng.Pick(new[]
        {
            $"It is carried before the ruler of {place} at judgments and on feast days.",
            $"It stands for lordship over {place}, and is handed to each new ruler at their accession.",
            "The shaft is worn smooth where it is held.",
            "It is heavier at the head than the hand expects.",
            "Its shaft is wound with a strip of colored leather, renewed each reign.",
            "It is kept beside the throne when not in use.",
            "Ambassadors are received with it laid across the ruler's knees.",
        }));
    }

    public static string ScepterLegend(string place, Rng rng) => rng.Pick(new[]
    {
        "It is said that a judgment given with it in hand cannot be appealed.",
        "The oath spoken over it at each accession is in an older form of the language than anyone now speaks.",
        "It has been dropped at a coronation only once, and that reign is still remembered as a bad one.",
        "Its head is said to have come from an older scepter, now lost.",
        "It is said that a ruler who loses it loses the realm soon after.",
        $"Petitioners in {place} once swore their oaths on it, and some still ask to.",
    });

    // ---------------------------------------------------------------------------------------
    // Books and scrolls
    // ---------------------------------------------------------------------------------------

    /// <param name="contents">What it holds, as a noun phrase: "the readings for each holy day".</param>
    public static string Book(bool scroll, string contents, ArtifactRarity rarity, Rng rng)
    {
        var g = GradeOf(rarity);

        if (scroll)
        {
            string case_ = Pick(rng, g,
                ["leather", "wooden", "plain wooden", "rawhide"],
                ["brass", "painted wooden", "copper"],
                ["silver", "gilded", "ivory"]);

            string opening = rng.Pick(new[]
            {
                $"A long scroll in {An(case_)} case, containing {contents}.",
                $"A tightly rolled scroll kept in {An(case_)} case. It holds {contents}.",
                $"A scroll on wooden rollers, stored in {An(case_)} case, containing {contents}.",
            });

            return Join(opening, rng.Pick(new[]
            {
                "The outer turns are worn soft with handling.",
                "It is written in a small, careful hand.",
                "The opening lines are painted in red and blue.",
                "It has been repaired along one edge with a strip of newer parchment.",
                "It is long enough that reading it through takes most of a day.",
                "A seal hangs from the outer end.",
                "The ink has faded to brown in places.",
                "Its margins carry small drawings, some of them unflattering.",
                "The last section is in a different, later hand.",
            }));
        }

        string binding = Pick(rng, g,
            ["plain calfskin", "wooden boards", "limp parchment covers", "undyed sheepskin",
             "boards with a leather spine"],
            ["tooled leather", "red-dyed leather", "boards covered in fine leather",
             "green leather with brass corners", "leather stamped with a pattern of knots"],
            ["silver-clasped boards", "gilt leather set with stones", "carved ivory covers",
             "boards plated with silver", "purple leather with gold clasps", "jeweled covers"]);

        string body = rng.Pick(new[]
        {
            $"A book bound in {binding}, containing {contents}.",
            $"A thick volume in {binding}, holding {contents}.",
            $"A small book bound in {binding}. It contains {contents}.",
        });

        return Join(body, rng.Pick(new[]
        {
            "The margins are crowded with notes from earlier readers.",
            "Several pages have been worn thin by handling.",
            "The capitals are painted in red and blue.",
            "It is written in a small, careful hand.",
            "A few leaves are missing, and someone has copied them back in a different hand.",
            "The ink has faded to brown in places.",
            "Its pages are vellum, thin and evenly cut.",
            "Small drawings fill the spaces between sections.",
            "A ribbon marks a page near the middle, worn through at the fold.",
            "Its last pages are blank, left for whoever continues it.",
            "Someone has added an index at the back in a later hand.",
        }));
    }

    public static string ScriptureLegend(string creed, Rng rng) => rng.Pick(new[]
    {
        $"It is said to be the first copy of these writings, and the {creed} clergy correct their own copies against it.",
        $"Several of its readings appear in no other copy, and {creed} scholars still argue over them.",
        "Pilgrims ask to touch the cover, and the clasps have been replaced more than once.",
        "It is said to have survived a fire that destroyed the library it was kept in.",
        $"The {creed} clergy read from it only on the holiest days of the year.",
        "A copyist's note at the end asks forgiveness for any errors. There are said to be none.",
        $"The {creed} faithful say it was written in a single sitting, without a pause or a correction.",
    });

    public static string ScholarLegend(Rng rng) => rng.Pick(new[]
    {
        "Other copies exist, but scholars prefer this one, which carries corrections in the author's own hand.",
        "Parts of it are copied from older books that are now lost.",
        "Several rulers have had it copied, and every copy has come out shorter than the original.",
        "Its author is said to have worked on it for forty years and died before the last chapter.",
        "Some of its tables are still used by surveyors and tax collectors.",
        "It was once banned for a generation, which is why so many copies were made then.",
        "Its authorship is uncertain. At least three scholars claimed it.",
    });

    // ---------------------------------------------------------------------------------------
    // Court pieces
    // ---------------------------------------------------------------------------------------

    /// <summary>A court relic, described to match the model on its pedestal.</summary>
    public static string Relic(string visual, ArtifactRarity rarity, string creed, string place, Rng rng)
    {
        string metal = Pick(rng, GradeOf(rarity), ["bronze", "copper"], ["silver", "silver-gilt"], ["gold", "red gold"]);

        string[] bodies = visual switch
        {
            "reliquary" =>
            [
                $"A small {metal} reliquary with a crystal window, holding a fragment of bone that the {creed} faithful venerate.",
                $"A {metal} casket shaped like a small shrine, said to hold a tooth of a {creed} holy figure.",
            ],
            "cross" =>
            [
                $"A standing holy symbol of the {creed} faith, made of {metal} and carried in procession on holy days.",
                $"A tall {metal} standard bearing the symbol of the {creed} faith, its staff worn by many processions.",
            ],
            "urn" =>
            [
                $"A sealed {metal} urn said to hold the ashes of a {creed} holy figure.",
                $"A clay urn banded in {metal}, said to contain earth from the grave of a {creed} holy figure.",
            ],
            "scroll" =>
            [
                $"An old scroll in a {metal} case, said to be in the hand of an early {creed} teacher.",
                $"A fragile scroll kept rolled in {metal}, said to record the sayings of a {creed} holy figure.",
            ],
            "human_skull" =>
            [
                $"The skull of a {creed} holy figure, kept on a {metal} stand. Pilgrims touch it when they pray for healing.",
                $"A skull bound in {metal} and crowned with a small circlet, venerated by the {creed} faithful as that of a martyr.",
            ],
            "rock" =>
            [
                $"A stone taken from a {creed} holy place, worn smooth where the faithful have touched it.",
                $"A rough piece of stone in a {metal} frame. The {creed} faithful say a holy figure once rested against it.",
            ],
            "riches" =>
            [
                $"A heap of votive offerings left by the {creed} faithful: rings, coins and small figures in {metal}.",
                $"A pile of {metal} offerings, coins and rings and small figures, given by {creed} pilgrims over many years.",
            ],
            "diamond" =>
            [
                $"A large clear stone that the {creed} faithful say fell from the sky.",
                $"A great uncut gem in a {metal} setting, which the {creed} faithful say was found in the ashes of a holy figure's pyre.",
            ],
            _ => [$"A relic of the {creed} faith, kept in {metal}."],
        };

        return Join(rng.Pick(bodies), rng.Pick(new[]
        {
            "It is shown to petitioners and pilgrims on feast days.",
            $"It came out of {place}, and pilgrims still ask to see it.",
            "Oaths are sworn with a hand laid on it.",
            "A lamp is kept burning before it.",
            "The faithful leave small offerings in front of it.",
            "It is carried out once a year to bless the fields.",
            "Clergy guard it in turns, day and night.",
            "Its case is newer than the relic itself.",
            "Small copies of it are sold to pilgrims.",
        }));
    }

    public static string RelicLegend(string creed, Rng rng) => rng.Pick(new[]
    {
        $"The {creed} clergy keep a written list of the miracles attributed to it.",
        $"It is said to have healed the sick, and the {creed} clergy have recorded each case.",
        "Its authenticity has been questioned more than once, and each time the questioner came to regret it.",
        $"Pilgrims of the {creed} faith travel great distances to see it.",
        "It is said to have been stolen once, and returned by the thief within a month.",
        $"The {creed} clergy say it cannot be destroyed. So far, no one has tested this.",
    });

    public static string Throne(ArtifactRarity rarity, string place, Rng rng)
    {
        string body = Pick(rng, GradeOf(rarity),
            ["A high-backed chair of oak, its arms carved with simple knotwork.",
             "A heavy chair of dark wood on a low dais.",
             "A broad wooden bench with a high back and a cushion, raised on two steps.",
             "A plain chair of pine, painted red, with a footstool."],
            ["A carved walnut throne inlaid with bone.",
             "A high seat of painted wood, with beasts carved on the arms.",
             "A throne of carved oak, its back worked with hunting scenes.",
             "A chair of dark wood with bronze fittings and a high carved back."],
            ["A gilded throne under a cloth canopy, its arms ending in carved beasts.",
             "A throne of carved wood covered in beaten gold.",
             "A throne inlaid with ivory and mother-of-pearl, under a canopy of dyed silk.",
             "A great chair with gilded lions for arms, set on a dais of three steps."]);

        return Join(body, rng.Pick(new[]
        {
            $"The rulers of {place} sit in it to hear petitions and give judgment.",
            "The cushions are new. The frame is not.",
            "It is uncomfortable, and was not built to be otherwise.",
            "A footstool of the same make stands before it.",
            "Its canopy has been replaced several times. The seat has not.",
            "Only the ruler sits in it. Everyone else in the hall stands.",
            "The steps of the dais are worn in the middle.",
        }));
    }

    public static string ThroneLegend(string place, Rng rng) => rng.Pick(new[]
    {
        $"A claimant to {place} is not thought to rule until they have sat in it.",
        "Its arms are worn pale where generations of hands have rested.",
        $"It was carved for the first ruler of {place}, and the carvings show that reign.",
        "It is said to have been made from the timbers of an older hall.",
        "One arm is scarred where a ruler was attacked in it, and survived.",
        "Its legs were reinforced with iron after it gave way under a heavy ruler.",
    });
}
