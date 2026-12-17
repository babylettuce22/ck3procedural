using Ck3MapGen.Core;

namespace Ck3MapGen.Emit;

/// <summary>
/// What kind of edit is pending, and so which files an overwrite has to touch.
///
/// A flags enum rather than a single dirty bit because each member owns a different set of files
/// and there is no reason a recolour should rewrite localisation. It also keeps the log honest
/// about what was actually republished, and it is how this grows: a new editable thing is a new
/// member plus a branch in <see cref="WorldOverwrite.Apply"/>.
/// </summary>
[Flags]
public enum WorldAspect
{
    None = 0,

    /// <summary>Title display names — localization/english.</summary>
    TitleNames = 1,

    /// <summary>Title colours — common/landed_titles.</summary>
    TitleColors = 2,

    /// <summary>Culture names, colours, ethos and traditions — common/culture/cultures.</summary>
    Cultures = 4,

    /// <summary>Faith and religion names, colours and tenets — common/religion.</summary>
    Faiths = 8,

    /// <summary>
    /// Rulers' names, sex, birth, profile and purse — history/characters, and the bookmarks that
    /// describe the same characters.
    /// </summary>
    Rulers = 16,

    /// <summary>
    /// What realms and their holders are called — a culture's words per government, a title's own
    /// word — common/flavorization and its localisation.
    /// </summary>
    TitleWords = 32,

    /// <summary>
    /// Which vanilla look a culture's people wear — common/ethnicities, and the cultures file that
    /// names the variants. Humans only; a culture's race is fixed at generation.
    /// </summary>
    Ethnicities = 64,

    /// <summary>
    /// What a realm's rulers are — history/titles, and the province history whose capital holdings
    /// have to seat them.
    /// </summary>
    Governments = 128,

    /// <summary>Dynasty and house display names — their localisation file.</summary>
    Dynasties = 256,

    /// <summary>Dynasty and house arms — common/coat_of_arms.</summary>
    Coats = 512,

    /// <summary>
    /// The generated men-at-arms — their types file and loc — and the innovations that unlock the
    /// elites, whose names and descriptions follow their regiments'.
    /// </summary>
    Regiments = 1024,
}

/// <summary>
/// Pushes edits into a mod that has already been written.
///
/// Nothing here is structural. Every editable thing keeps its <c>Key</c>, which is what the rest of
/// the mod references — landed_titles, province history, holy sites, geographical regions,
/// bookmarks — so the entire cost of an edit is re-emitting the handful of files that carry the
/// values themselves. That is milliseconds against the minutes a write costs.
///
/// Every file is rewritten whole rather than patched. Patching would mean a second, subtly
/// different serialiser to keep in step with the writer; regenerating from the same function the
/// write used cannot drift from it.
///
/// What this deliberately does not fix is prose with a value baked into it. A wonder is called "The
/// Grand Archives of {county}" and an artifact "Crown of {title}", and both were composed as
/// complete strings at generation time — re-emitting their files would faithfully write the old
/// name back out. Correcting those means re-running the generators that composed them, not the
/// writers that emitted them, so they keep the name they were born with. <see cref="Report"/> says
/// so out loud rather than leaving it to be discovered in game.
/// </summary>
public static class WorldOverwrite
{
    /// <summary>The files each aspect owns, for the log.</summary>
    public static IEnumerable<string> FilesFor(WorldAspect aspects)
    {
        if (aspects.HasFlag(WorldAspect.TitleNames))
        {
            yield return "gen_titles_l_english.yml";
            yield return "gen_hegemony_l_english.yml";
            yield return ContentWriter.ReservedTitleLocFile;
        }
        if (aspects.HasFlag(WorldAspect.TitleColors)) yield return "00_landed_titles.txt";

        if (aspects.HasFlag(WorldAspect.Cultures))
        {
            yield return "00_generated_cultures.txt";
            yield return "gen_cultures_l_english.yml";
        }

        if (aspects.HasFlag(WorldAspect.Ethnicities))
        {
            yield return "99_generated_ethnicities.txt";
            yield return "gen_ethnicities_l_english.yml";

            // A retemplate mints new variant keys, and the cultures file is what names them, so it
            // is rewritten even when nothing about the culture itself changed. Named once when a
            // culture edit is pending too.
            if (!aspects.HasFlag(WorldAspect.Cultures)) yield return "00_generated_cultures.txt";
        }

        if (aspects.HasFlag(WorldAspect.Faiths))
        {
            yield return "00_generated_religions.txt";
            yield return "01_generated_holy_sites.txt";
        }

        // Written by a title rename (holy site names read the county's name live) and by any faith
        // edit, so it is named once whichever got there first.
        if (aspects.HasFlag(WorldAspect.TitleNames) || aspects.HasFlag(WorldAspect.Faiths))
            yield return "gen_faiths_l_english.yml";

        if (aspects.HasFlag(WorldAspect.Rulers))
        {
            yield return "00_generated_characters.txt";
            yield return "00_generated_challenge.txt";
            yield return "gen_history_l_english.yml";
        }

        if (aspects.HasFlag(WorldAspect.Governments))
        {
            yield return "00_generated_titles.txt";
            yield return "00_generated_provinces.txt";
        }

        // Named once by whichever got there first: the screen states each character's government
        // beside their name, so both aspects stale it.
        if (aspects.HasFlag(WorldAspect.Rulers) || aspects.HasFlag(WorldAspect.Governments))
            yield return "00_bookmarks.txt";

        if (aspects.HasFlag(WorldAspect.TitleWords))
        {
            yield return "zz_generated_flavorization.txt";
            yield return "gen_title_tiers_l_english.yml";
        }

        if (aspects.HasFlag(WorldAspect.Dynasties)) yield return "gen_dynasties_l_english.yml";
        if (aspects.HasFlag(WorldAspect.Coats)) yield return "00_generated_coas.txt";
        if (aspects.HasFlag(WorldAspect.Regiments))
        {
            yield return "00_generated_maa_types.txt";
            yield return "gen_maa_l_english.yml";
            yield return "00_generated_innovations.txt";
            yield return "gen_innovations_l_english.yml";
        }
    }

    /// <summary>
    /// Re-emits whichever files <paramref name="aspects"/> covers, from the current state of the
    /// objects in <paramref name="result"/> and <paramref name="written"/>.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">
    /// The mod folder has gone away since it was written. Worth failing loudly: the alternative is
    /// silently recreating a directory holding a few orphaned files, which the launcher would list
    /// as a mod and the game would load as an empty one.
    /// </exception>
    /// <param name="gameDir">
    /// The installed game, for the one file an edit can newly require: a realm turned nomadic on a
    /// map that had no hordes when it was written has no <c>zz_generated_nomad_government.txt</c>
    /// beside it, and without that override the engine names the horde after its culture and its
    /// house head instead of after its title — see <see cref="GovernmentWriter"/>. Optional because
    /// nothing else here reads the game, and a missing or wrong path costs only that name.
    /// </param>
    public static void Apply(string modDir, GenerationResult result, WrittenContent written,
        WorldAspect aspects, string? gameDir = null)
    {
        if (aspects == WorldAspect.None) return;

        if (!Directory.Exists(modDir))
            throw new DirectoryNotFoundException(
                $"The mod folder '{modDir}' is no longer there. Write the mod again before editing it.");

        // What this rewrites stays the tool's own in the manifest; see Core.ModManifest.
        using var tracked = Core.ModManifest.Track(modDir);

        if (aspects.HasFlag(WorldAspect.TitleNames))
            ContentWriter.WriteLocalisation(modDir, result.Titles, written.WaterNames,
                result.Provinces, written.BaronyCount, written.LandCount, written.RiverCount);

        if (aspects.HasFlag(WorldAspect.TitleColors))
            // The whole de jure tree, not just the recoloured title: this file carries the
            // hierarchy itself, and there is no meaningful way to rewrite one colour inside it
            // without reproducing the writer.
            ContentWriter.WriteLandedTitles(modDir, result.Titles, written.Faiths,
                written.Wilderness,
                written.Realms is { } crowned ? ContentWriter.HegemonSeat(result.Titles, crowned) : null);

        // Declared() throughout: a vanilla culture or faith on the map is the game's to define, and
        // re-emitting it here would redefine it under our name list. See VanillaIdentities.
        if (aspects.HasFlag(WorldAspect.Cultures))
        {
            CultureWriter.WriteCultures(modDir, written.Cultures.Declared(), written.Ethnicities);
            CultureWriter.WriteLocalisation(modDir, written.Cultures.Declared());
        }

        // The ethnicity file whole, plus the cultures file — a retemplated culture points at
        // variant keys that only exist in the rewritten ethnicity file, so shipping one without the
        // other leaves the culture naming ethnicities CK3 cannot resolve. Only when the culture
        // aspect did not already write it.
        if (aspects.HasFlag(WorldAspect.Ethnicities))
        {
            EthnicityWriter.WriteAll(modDir, written.Ethnicities);

            if (!aspects.HasFlag(WorldAspect.Cultures))
                CultureWriter.WriteCultures(modDir, written.Cultures.Declared(), written.Ethnicities);
        }

        // WriteAll covers the faith localisation as well, so a faith edit subsumes the rewrite a
        // title rename would otherwise need. Only when it did not run does that have to happen
        // separately — holy site names are read live off the county title.
        if (aspects.HasFlag(WorldAspect.Faiths)) ReligionWriter.WriteAll(modDir, written.Faiths.Declared(), result.Config.Seed, result.Config.ReligionTooltips, fromGeneration: false);
        else if (aspects.HasFlag(WorldAspect.TitleNames))
            ReligionWriter.WriteLocalisation(modDir, written.Faiths.Declared(), result.Config.Seed, result.Config.ReligionTooltips);

        // The character file whole — ancestors, rulers, spouses and children — from the same
        // function that wrote it, with the rulers' current values. Everything the block around a
        // ruler references (father, spouse, allies, claims) is keyed by ids that no edit can touch,
        // so the rewritten file still points where it did.
        if (aspects.HasFlag(WorldAspect.Rulers)
            && written.Rulers is { } rulers && written.Prehistory is { } prehistory)
        {
            HistoryWriter.WriteCharacters(modDir, result.Config, written.Cultures, written.Ethnicities,
                prehistory, rulers);
        }

        // The title history, for the government line beside every holder, and the province history,
        // for the capital holdings that have to seat them — each government names exactly one
        // primary_holding and a ruler on anything else cannot hold his own seat. The province file
        // is written from the rows the first write captured rather than rebuilt, so nothing but the
        // holdings this edit moved can differ. See WrittenContent.ProvinceHistory.
        if (aspects.HasFlag(WorldAspect.Governments)
            && written.Realms is { } governed && written.Governments is { } edited)
        {
            // Before the title history, which grants them. Which houses hold a family title is a
            // fact about the government map and nothing else, so a realm moved onto administrative
            // seats families and one moved off unseats them — left alone, this file would go on
            // granting a landless noble_family duchy to a man it now writes as feudal.
            //
            // The other two files a family needs are rewritten whole, so they are touched only when
            // the set actually moved: a government edit that seats nobody leaves them alone, and
            // "only intended outputs changed" still holds.
            if (written.Prehistory is { } seated
                && seated.RebuildNobleFamilies(governed, edited, written.Wilderness))
            {
                ContentWriter.WriteNobleFamilyTitles(modDir, seated);
                HistoryWriter.WriteDynastyLocalisation(modDir, seated, written.Calendar);
                CoatOfArmsWriter.WriteAll(modDir, seated, result.Config.Seed, written.Coats, written.Cultures, written.Faiths);
            }

            HistoryWriter.ReWriteTitleHistory(modDir, result.Config, result.Titles,
                written.Development, governed, edited, written.Faiths, written.Wilderness,
                written.Prehistory);

            ContentWriter.EmitProvinceHistory(modDir, written.ProvinceHistory, written.Holdings,
                written.EraHoldings);

            // Only ever adds: the writer is a no-op when the map has no hordes, so a world that has
            // stopped having one keeps a harmless override rather than losing the file mid-edit.
            if (gameDir is not null && Core.GameLocator.IsGameDir(gameDir))
                GovernmentWriter.WriteNomadNaming(modDir, gameDir, edited.AnyNomad);
        }

        // The bookmark screen describes the same men, down to the age beside the name, the byname
        // after it and the government they rule under, so it is stale the moment either the
        // character file or the title history is not. The cast is replayed rather than reselected —
        // see WrittenContent.Bookmarks for why.
        if ((aspects.HasFlag(WorldAspect.Rulers) || aspects.HasFlag(WorldAspect.Governments))
            && written.Bookmarks is { } cast
            && written.Rulers is { } castRulers
            && written.Realms is { } realms
            && written.Governments is { } governments)
        {
            BookmarkWriter.ReWrite(modDir, result.Config, cast, result.Titles, realms,
                governments, written.Wilderness, castRulers,
                result.Azgaar, written.Calendar, written.Prehistory?.Eras);
        }

        // Both files whole, from the words now on the cultures and titles. The writer is pure —
        // the draw happened in Assign at generation — so this cannot reshuffle anyone's vocabulary.
        if (aspects.HasFlag(WorldAspect.TitleWords))
            TitleTierWriter.WriteAll(modDir, written.Cultures, result.Titles, written.Faiths,
                result.Config.NativeRankTooltips);

        // Both from the prehistory the write built: the names are its localisation file whole, and
        // the arms are rolled again from the same seeds with the edited ones laid over.
        if (written.Prehistory is { } families)
        {
            if (aspects.HasFlag(WorldAspect.Dynasties)) HistoryWriter.WriteDynastyLocalisation(modDir, families, written.Calendar);
            if (aspects.HasFlag(WorldAspect.Coats)) CoatOfArmsWriter.WriteAll(modDir, families, result.Config.Seed, written.Coats, written.Cultures, written.Faiths);
        }

        // The roster whole, as the write made it with the edits laid over; nothing in it is drawn
        // again. The innovations go with it for the elites' names and descriptions.
        if (aspects.HasFlag(WorldAspect.Regiments) && written.Retinues is { } retinues)
        {
            RetinueWriter.WriteAll(modDir, retinues);
            InnovationWriter.WriteAll(modDir, retinues.Innovations);
        }
    }

    /// <summary>What just happened, and the things about it that surprise people.</summary>
    /// <param name="written">
    /// The world as edited, for the one warning that has to be counted rather than stated: a horde
    /// standing outside the Great Steppe. Optional — without it that check is skipped, and nothing
    /// else here reads it.
    /// </param>
    public static void Report(WorldAspect aspects, int edited, string modDir,
        WrittenContent? written = null)
    {
        Console.WriteLine($"Rewrote {string.Join(", ", FilesFor(aspects))} in {modDir}");
        Console.WriteLine($"  {edited} edited {(edited == 1 ? "object" : "objects")} applied");

        if (aspects.HasFlag(WorldAspect.TitleNames))
            Console.WriteLine("  wonder and artifact descriptions keep the name they were generated with");

        if (aspects.HasFlag(WorldAspect.Rulers))
        {
            Console.WriteLine("  artifact and chronicle prose keeps the ruler's generated name; "
                              + "fathers, spouses and children keep their generated dates");
            Console.WriteLine("  the bookmark screen follows the edit, but who is on it does not "
                              + "change — the realm outlines and portraits were drawn for them");
        }

        if (aspects.HasFlag(WorldAspect.Governments))
        {
            Console.WriteLine("  the capital holding of every county in the realm follows the "
                              + "government; a second holding keeps its type, and a barony holding "
                              + "a wonder or a bazaar keeps its holding even under a horde");
            Console.WriteLine("  what the government was at generation still shows in the ground "
                              + "and the men: the rulers' purses, schooling, dread and legitimacy, "
                              + "their culture's men-at-arms, and the farmland cultivation were all "
                              + "decided from it and keep what they were given");

            // Named on its own because it is the one of those a change can make meaningless rather
            // than merely dated: a government that does not declare legitimacy = yes leaves a realm
            // moved onto it carrying an add_legitimacy the engine has no currency for. The ruler
            // window is where that is cleared, and its Legitimacy dropdown takes a blank.
            //
            // Listed from the rule rather than written out. It said "a republic or a theocracy"
            // when those were the only two a realm could be moved onto without legitimacy, and it
            // went on saying it after four more became settable.
            string noLegitimacy = string.Join(", ", MapGen.GovernmentMap.DisplayOrder
                .Where(g => !RulerProfile.HasLegitimacy(g))
                .Select(MapGen.GovernmentMap.DisplayName));
            Console.WriteLine($"  a realm moved onto one of {noLegitimacy} keeps a legitimacy its "
                              + "government cannot hold — blank it on the ruler (Ruler…) if the "
                              + "line bothers you; the engine ignores it either way");

            // The one consequence that is a mechanic rather than a flavour: vanilla's Migrate
            // interaction requires the actor to be a participant of a migration situation, and the
            // Great Steppe was bound to the ground and to the hordes as they stood when the mod was
            // written. Counted rather than stated, because on most edits the number is zero.
            if (written is { Steppe: { } steppe, Governments: { } governments })
            {
                int stranded = steppe.IsEmpty
                    ? governments.NomadCounties.Count()
                    : governments.NomadCounties.Count(c => !steppe.Contains(c));

                if (stranded > 0)
                    Console.WriteLine($"  WARNING {stranded} nomadic {(stranded == 1 ? "county is" : "counties are")} "
                                      + "outside the Great Steppe, which was bound to the ground and "
                                      + "the hordes this mod was written with — a horde outside the "
                                      + "situation can never migrate. Revert the government, or "
                                      + "write the mod again to cut the belt around it.");
            }

            // The other mechanic a government edit can break: a theocrat whose religion has lay
            // clergy. Generation never makes one — Faiths.CreateReligion keeps any religion with a
            // theocracy in it off lay clergy — but the faiths are not redrawn after an edit. On 1.20
            // both theocratic governments refuse a LANDED cleric of a lay-clergy rite
            // (theocratic_lay_clergy_trigger), so the ruler keeps what history hands him and the
            // engine gives his successor its fallback, feudal. Counted per ruler, like the rest.
            if (written is { Realms: { } seated, Governments: { } nowGoverned })
            {
                var theocrats = seated.HolderCounty.Values.Distinct()
                    .Where(seat => nowGoverned.For(seat) == MapGen.GovernmentMap.Theocracy)
                    .ToList();
                int layClergy = theocrats.Count(seat => written.Faiths.For(seat).Religion.LayClergy);

                if (layClergy > 0)
                    Console.WriteLine($"  WARNING {layClergy} {(layClergy == 1 ? "theocrat follows" : "theocrats follow")} "
                                      + "a religion with lay clergy, which CK3 1.20 does not let a landed "
                                      + "cleric rule under — the next holder will be feudal. Pick a "
                                      + "realm of another religion, or write the mod again.");

                // Cosmetic, like the purses above, but worth a line because it contradicts the faith
                // in plain sight: a ruler moved onto a theocracy keeps the sex, consort and children
                // generation gave him as a lord (HistoryWriter.AsClergy, IsCelibateTheocrat). Only
                // the ones the edit made theocrats — Ruler.Government is what he was generated under.
                int moved = theocrats.Count(seat => written.Rulers?.TryGet(seat, out var ruler) == true
                                                    && ruler.Government != MapGen.GovernmentMap.Theocracy);
                if (moved > 0)
                    Console.WriteLine($"  {moved} {(moved == 1 ? "ruler" : "rulers")} moved onto a theocracy "
                                      + "keep the consort, children and sex generation gave them, even "
                                      + "where their clergy may not marry or is of the other sex — the "
                                      + "sex can be changed on the ruler (Ruler…)");
            }
        }

        if (aspects.HasFlag(WorldAspect.TitleWords))
            Console.WriteLine("  a culture's realm words apply to every realm whose top liege is of "
                              + "that culture; a title's own word outranks them");

        if (aspects.HasFlag(WorldAspect.Ethnicities))
        {
            Console.WriteLine("  only the retemplated cultures change — their heritage siblings keep "
                              + "the look they were generated with");
            Console.WriteLine("  characters already in a save keep their rolled appearance; the new "
                              + "look applies to a new game");
        }

        Console.WriteLine("  CK3 caches these — restart the game, not just the mod, to see it");
    }
}
