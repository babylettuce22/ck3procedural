using System.Text.RegularExpressions;
using Ck3MapGen.Core;

namespace Ck3MapGen.Tools;

/// <summary>
/// Exercises the structural edits (<see cref="WorldSurgery"/>) on a throwaway copy of a real
/// written world: things added, linked and removed, the undo chain across them, what the world
/// check and the save check make of the result, and a save and reopen at the end. With
/// <c>--keep &lt;folder&gt;</c> the edited copy's script files are left there, to load in the game.
/// </summary>
internal static class WorldSurgeryChecks
{
    public static int Run(string source, string? keep)
    {
        string root = Path.Combine(Path.GetTempPath(), "Ck3MapGen-world-surgery-" + Guid.NewGuid().ToString("N"));
        string mod = Path.Combine(root, "world");
        try
        {
            // Everything the editor reads, and not the map's images.
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, file);
                string top = relative.Split(Path.DirectorySeparatorChar)[0];
                bool wanted = top is "common" or "history" or "localization" or "events"
                              || top == "map_data" && (Path.GetExtension(file) is ".csv" or ".map" or ".txt" || Path.GetFileName(file) == "provinces.png")
                              || !relative.Contains(Path.DirectorySeparatorChar) && Path.GetExtension(file) is ".mod" or ".txt" or ".json";
                if (!wanted) continue;
                string to = Path.Combine(mod, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }

            var opened = LoadedWorld.Open(mod);
            var problemsAtOpen = WorldChecks.Run(opened);
            int Serious(LoadedWorld w) => WorldChecks.New(problemsAtOpen, WorldChecks.Run(w)).Count(p => p.Serious);
            string Problems(LoadedWorld w) => string.Concat(WorldChecks.New(problemsAtOpen, WorldChecks.Run(w)).Where(p => p.Serious).Take(5).Select(p => "\n    " + p));

            // --- The realm brush: counties given to a ruler, on the world as opened -------------------
            {
                static int Tier(string key) => key[0] switch { 'h' => 5, 'e' => 4, 'k' => 3, 'd' => 2, 'c' => 1, _ => 0 };
                var tame = opened.Holders.Where(h => opened.Characters.ContainsKey(h.Value) && h.Value != WorldSurgery.WildernessHolder && h.Value != WorldSurgery.RuinsHolder
                                                    && opened.Governments.GetValueOrDefault(h.Key) != LoadedWorld.WildernessGovernment && !opened.IsLandless(h.Key))
                    .GroupBy(h => h.Value).ToDictionary(g => g.Key, g => g.Select(h => h.Key).ToList());
                string PrimaryOf(string who) => tame[who].OrderByDescending(Tier).First();
                string? LiegeOf(string who) => opened.Lieges.GetValueOrDefault(PrimaryOf(who));
                var counted = tame.Where(r => r.Value.Any(t => t[0] == 'c')).Select(r => r.Key).ToList();
                var tops = counted.Where(r => LiegeOf(r) is null).OrderByDescending(r => Tier(PrimaryOf(r))).ToList();

                // A vassal's county in another realm, given to an independent ruler.
                if (tops.Count >= 1 && counted.FirstOrDefault(r => LiegeOf(r) is { } l && opened.Holders.GetValueOrDefault(l) != tops[0] && tame[r].Count(t => t[0] == 'c') >= 2) is { } vassal)
                {
                    string given = tame[vassal].First(t => t[0] == 'c');
                    var brush = new WorldSurgery(opened);
                    Check(brush.Grant([given], tops[0]) == 1 && brush.Stranded.Count == 0, "The realm brush gives a vassal's county to another realm's ruler");
                    var taken = brush.Apply("Realm brush");
                    Check(taken.Holders[given] == tops[0] && taken.Lieges.GetValueOrDefault(given) is null && Serious(taken) == 0,
                        $"It is held directly, under no liege, and the world check is quiet" + Problems(taken));
                }

                // A count whose liege's whole demesne is painted to them takes the liege's titles too, and answers to no one they now hold.
                var subject = counted.Where(r => LiegeOf(r) is { } l && opened.Holders.GetValueOrDefault(l) is { } above && tame.ContainsKey(above)
                                                 && tame[above].Count(t => t[0] == 'c') is > 0 and <= 6)
                    .OrderBy(r => Tier(PrimaryOf(r))).FirstOrDefault();
                if (subject is not null)
                {
                    string liege = opened.Holders[LiegeOf(subject)!];
                    var demesne = tame[liege].Where(t => t[0] == 'c').ToList();
                    var brush = new WorldSurgery(opened);
                    brush.Grant(demesne, subject);
                    Check(brush.Stranded.Contains(liege), $"Painting away all {demesne.Count} of a liege's counties strands them with their higher titles");
                    brush.HandOver(liege, subject);
                    var crowned = brush.Apply("Realm brush: conquest");
                    var heldNow = crowned.Holders.Where(h => h.Value == subject).Select(h => h.Key).ToList();
                    string top = heldNow.OrderByDescending(Tier).First();
                    Check(tame[liege].All(t => crowned.Holders.GetValueOrDefault(t) == subject) && crowned.Holders.Where(h => h.Value == liege).All(h => crowned.IsLandless(h.Key))
                          && (crowned.Lieges.GetValueOrDefault(top) is not { } over || crowned.Holders.GetValueOrDefault(over) != subject && Tier(over) > Tier(top))
                          && Serious(crowned) == 0,
                        $"Handed over, the count holds all {tame[liege].Count} of their liege's titles, is nobody's vassal of their own, and the world check is quiet" + Problems(crowned));
                }
                else Console.WriteLine("  (no count under a small enough liege for the conquest case)");
            }

            // One of the world's own cultures; vanilla's, read under the mod, are not the subject here.
            string culture = opened.Entries.First(e => e.Kind == "Culture"
                && e.File.Replace('\\', '/').EndsWith(WorldSurgery.CulturesFile, StringComparison.OrdinalIgnoreCase)).Key;
            string faith = opened.Entries.First(e => e.Kind == "Faith"
                && e.File.Replace('\\', '/').EndsWith(WorldSurgery.FaithsFile, StringComparison.OrdinalIgnoreCase)).Key;
            string duchy = opened.Titles.Keys.First(k => k[0] == 'd' && opened.Holders.ContainsKey(k));
            string wasHolder = opened.Holders[duchy];
            string county = opened.Titles.Keys.First(k => k[0] == 'c');
            // Two counties to give away, from someone who keeps a third: a ruler needs land.
            var spare = opened.Holders.Where(h => h.Key[0] == 'c' && opened.IsLand(h.Key)).GroupBy(h => h.Value).First(g => g.Count() >= 3).Select(h => h.Key).ToList();

            // --- A dynasty, two people, and a title to hold ---------------------------------------
            var s = new WorldSurgery(opened);
            string house = s.AddDynasty("Testwright", culture);
            string lord = s.AddCharacter(new("Aldous", false, culture, faith, "860.2.3") { House = house });
            string lady = s.AddCharacter(new("Berga", true, culture, faith, "862.5.9"));
            Reject(() => s.SetHolder(duchy, lord), "A duchy cannot go to someone with no county");
            s.SetHolder(spare[0], lord);
            s.SetHolder(duchy, lord);
            var world = s.Apply("Add a dynasty and its lord");
            Check(world.Characters.ContainsKey(lord) && world.Characters[lord].Name == "Aldous" && world.Houses.ContainsKey(house)
                  && world.Characters[lord].Value("dynasty_house") == house, "A new dynasty, house and characters are in the reopened world");
            Check(world.Localized(world.Houses[house].Key.Replace("house_", "dynn_")) == "Testwright" && world.Houses[house].Name == "Testwright", "The new dynasty has its name");
            Check(world.Holders[duchy] == lord, "The duchy has its new holder at the start date");
            Check(!opened.Characters.ContainsKey(lord) && opened.Holders[duchy] == wasHolder && !opened.ChangedFiles.Any(), "The world it was made from is untouched");
            Check(world.Earlier == opened && opened.Later == world && world.History[0] == "Add a dynasty and its lord", "The two worlds are linked for undo");
            Check(world.ChangedFiles.Any() && !Directory.EnumerateFiles(mod, "*.tmp", SearchOption.AllDirectories).Any()
                  && !File.ReadAllText(Path.Combine(mod, WorldSurgery.CharactersFile)).Contains(lord), "Nothing is written until a save");
            Check(Serious(world) == 0, "The world check is quiet about the additions" + Problems(world));
            Check(world.SaveCheck().Safe, "Adding people and a dynasty is safe for saved campaigns");

            // --- Family ---------------------------------------------------------------------------
            s = new WorldSurgery(world);
            string child = s.AddCharacter(new("Cyne", false, culture, faith, "885.1.1") { House = house, Father = lord, Mother = lady });
            s.Marry(lord, lady, "880.6.1");
            s.SetTrait(lord, "brave", true);
            s.SetTrait(lord, "just", true);
            s.SetLifeDate(lady, death: true, "899.3.3");
            s.SetLifeDate(lord, death: false, "859.12.30");
            world = s.Apply("Family");
            Check(world.SpousesOf(lord).SequenceEqual([lady]) && world.SpousesOf(lady).SequenceEqual([lord])
                  && world.MarriagesOf(lady)[0].Date == "880.6.1", "A marriage reads back from both sides");
            Check(world.ChildrenOf(lord).Select(c => c.Key).SequenceEqual([child]) && world.ChildrenOf(lady).Count == 1
                  && world.Characters[child].Value("father") == lord && world.Characters[child].Value("mother") == lady, "A child knows both parents");
            var traits = world.Characters[lord].Fields.Where(f => f.Name.StartsWith("trait")).Select(f => f.Read()).ToList();
            Check(traits.SequenceEqual(["brave", "just"]), "Traits are added in order: " + string.Join(" ", traits));
            Check(world.Characters[lady].Value("Death date") == "899.3.3" && world.Characters[lord].Value("Birth date") == "859.12.30", "Birth and death dates move");

            s = new WorldSurgery(world);
            s.SetTrait(lord, "brave", false);
            s.SetLifeDate(lady, death: true, null);
            s.Unmarry(lady, lord);
            s.SetCharacterLine(child, "mother", null);
            var undone = s.Apply("Take family back");
            Check(undone.SpousesOf(lord).Count == 0 && undone.Characters[lady].Value("Death date") == "" && undone.Characters[child].Value("mother") == ""
                  && undone.Characters[lord].Fields.Count(f => f.Name.StartsWith("trait")) == 1, "Each family edit can be taken back");
            Reject(() => new WorldSurgery(world).SetCharacterLine(lord, "father", child), "A descendant cannot be made a parent");
            Reject(() => new WorldSurgery(world).SetCharacterLine(child, "mother", lord), "A mother has to be a woman");
            Reject(() => new WorldSurgery(world).Marry(lord, lady, "881.1.1"), "A couple cannot marry twice");
            Reject(() => new WorldSurgery(world).SetLifeDate(lord, false, "the ides of March"), "A date has to be a date");

            // --- Holders and lieges ---------------------------------------------------------------
            string liegeBefore = world.Lieges.GetValueOrDefault(duchy) ?? "";
            string other = world.Titles.Keys.First(k => k[0] is 'k' or 'e' && k != liegeBefore && world.Holders.ContainsKey(k));
            s = new WorldSurgery(world);
            s.SetLiege(duchy, other);
            var moved = s.Apply("New liege");
            Check(moved.Lieges[duchy] == other, $"A title's liege changes ({liegeBefore} to {other})");
            s = new WorldSurgery(moved);
            s.SetLiege(duchy, null);
            s.SetHolder(county, null);
            var freed = s.Apply("Independent");
            Check(!freed.Lieges.ContainsKey(duchy) && !freed.Holders.ContainsKey(county), "A title can be made independent, or left with no holder");
            Reject(() => new WorldSurgery(moved).SetLiege(other, duchy), "A circle of lieges is refused");
            Reject(() => new WorldSurgery(world).SetHolder(duchy, "gen_char_nobody"), "A holder has to exist");
            Reject(() => new WorldSurgery(world).AddCharacter(new("Early", false, culture, faith, "850.1.1") { Father = lord }), "A child cannot be older than their father");
            Reject(() => new WorldSurgery(world).AddCharacter(new("Soon", false, culture, faith, "865.1.1") { Father = lord }), "A father cannot be a small child");
            Reject(() => new WorldSurgery(world).SetCharacterLine(lady, "father", child), "A parent born after their child is refused");

            // --- Titles ---------------------------------------------------------------------------
            // One from the map's own titles file. By file and not by an e_gen_ key: a world of
            // vanilla titles has none of those.
            string empire = world.Titles.Values.First(t => t.Key[0] == 'e' && !world.IsLandless(t.Key)
                && t.File.Replace('\\', '/').EndsWith("00_landed_titles.txt", StringComparison.OrdinalIgnoreCase)).Key;
            s = new WorldSurgery(world);
            string kingdom = s.AddTitle('k', "Ünder Test", empire, county, (10, 200, 30));
            s.SetHolder(spare[1], child);
            s.SetHolder(kingdom, child);
            world = s.Apply("Add a kingdom");
            Check(kingdom == "k_ed_under_test" && world.Titles[kingdom].Parent?.Key == empire && world.Titles[kingdom].Name == "Ünder Test"
                  && world.Titles[kingdom].Value("color") == "10 200 30" && world.Titles[kingdom].Value("capital") == county
                  && world.Holders[kingdom] == child, "A new kingdom sits under its empire with a name, colour, capital and holder: "
                  + $"{kingdom} under {world.Titles[kingdom].Parent?.Key}, {world.Titles[kingdom].Name}, {world.Titles[kingdom].Value("color")}, {world.Titles[kingdom].Value("capital")}, {world.Holders.GetValueOrDefault(kingdom)}");
            Check(Serious(world) == 0, "The world check is quiet about the new kingdom" + Problems(world));
            Check(world.SaveCheck().Safe, "A new title is safe for saved campaigns");
            Reject(() => new WorldSurgery(world).DeleteTitle(empire), "A title with others under it cannot be removed");
            Reject(() => new WorldSurgery(world).DeleteTitle(county), "A county cannot be removed");
            Reject(() => new WorldSurgery(world).AddTitle('d', "Up", county, county, (1, 2, 3)), "A de jure liege has to outrank the title");
            Reject(() => new WorldSurgery(world).DeleteCharacter(child), "A title holder cannot be removed");

            s = new WorldSurgery(world);
            s.DeleteTitle(kingdom);
            var without = s.Apply("Remove the kingdom");
            Check(!without.Titles.ContainsKey(kingdom) && !without.Holders.ContainsKey(kingdom) && !without.LocKeys.Contains(kingdom)
                  && Serious(without) == 0, "The kingdom goes with its history and name" + Problems(without));
            Check(without.SaveCheck().Safe, "Removing a title nobody has saved is safe");

            // --- Cultures and faiths --------------------------------------------------------------
            s = new WorldSurgery(world);
            string newCulture = s.DuplicateCulture(culture, "Testish");
            string newFaith = s.DuplicateFaith(faith, "Testism");
            world = s.Apply("Copy a culture and a faith");
            // The world's own culture file: vanilla's culture files, read under the mod, load after it.
            var cultures = world.Entries.Where(e => e.Kind == "Culture"
                && e.File.Replace('\\', '/').EndsWith(WorldSurgery.CulturesFile, StringComparison.OrdinalIgnoreCase)).ToList();
            Check(cultures[^1].Key == newCulture && cultures[^1].Name == "Testish" && cultures[^1].Value("ethos") == cultures.First(c => c.Key == culture).Value("ethos"),
                "A copied culture is last in the file, with its own name");
            Check(world.Entries.Any(e => e.Kind == "Faith" && e.Key == newFaith && e.Name == "Testism"), "A copied faith has its own name");
            Check(world.Text(WorldSurgery.RitesFile) is not { } rites || rites.Contains($"faith = {newFaith}"), "The copied faith has a main rite of its own");
            var verdict = world.SaveCheck();
            Check(verdict.Safe, "A culture added last and a new faith are safe for saved campaigns" + string.Concat(verdict.Lines().Select(l => "\n    " + l)));
            Check(Serious(world) == 0, "The world check is quiet about the copies" + Problems(world));

            // A character and a county can take them, through the ordinary fields.
            world.Characters[lord].Field("culture")!.Write!(newCulture);
            world.Characters[lord].Field("religion")!.Write!(newFaith);
            world.Checkpoint();
            Check(world.Characters[lord].Value("culture") == newCulture && world.CanUndo, "The copies can be chosen like any other");

            string middle = cultures[cultures.Count / 2].Key;
            s = new WorldSurgery(world);
            s.DeleteCulture(middle, newCulture);
            var fewer = s.Apply("Remove a culture");
            Check(!fewer.Entries.Any(e => e.Kind == "Culture" && e.Key == middle)
                  && !fewer.Provinces.Values.Any(p => p.Value("culture") == middle) && !fewer.Characters.Values.Any(c => c.Value("culture") == middle)
                  && !fewer.Dynasties.Values.Any(d => d.Value("culture") == middle), "A removed culture's counties, people and dynasties go to its replacement");
            Check(!fewer.SaveCheck().Safe, "Removing a culture from the middle is caught by the save check");
            Check(s.Notes.Any(n => n.Contains("still named")), "Files the editor does not rewrite are listed: " + s.Notes.Last()[..Math.Min(140, s.Notes.Last().Length)]);
            Reject(() => new WorldSurgery(world).DeleteCulture(middle, middle), "A culture cannot replace itself");

            string otherFaith = world.Entries.First(e => e.Kind == "Faith" && e.Key != faith && e.Key != newFaith
                && e.File.Replace('\\', '/').EndsWith(WorldSurgery.FaithsFile, StringComparison.OrdinalIgnoreCase)).Key;
            // A faith the world inherits from the game is shown, not removed.
            string vanillaFaith = world.Entries.First(e => e.Kind == "Faith"
                && !e.File.Replace('\\', '/').EndsWith(WorldSurgery.FaithsFile, StringComparison.OrdinalIgnoreCase)
                && !e.File.Replace('\\', '/').Contains("/religion_types/00_generated", StringComparison.OrdinalIgnoreCase)).Key;
            Reject(() => new WorldSurgery(world).DeleteFaith(vanillaFaith, newFaith), "A faith inherited from the game cannot be removed");
            s = new WorldSurgery(world);
            s.DeleteFaith(otherFaith, newFaith);
            var fewerFaiths = s.Apply("Remove a faith");
            Check(!fewerFaiths.Entries.Any(e => e.Kind == "Faith" && e.Key == otherFaith)
                  && !fewerFaiths.Provinces.Values.Any(p => p.Value("religion") == otherFaith) && !fewerFaiths.Characters.Values.Any(c => c.Value("religion") == otherFaith),
                "A removed faith's counties and people go to its replacement");

            // --- Removing people ------------------------------------------------------------------
            s = new WorldSurgery(world);
            s.SetHolder(kingdom, null);
            s.SetHolder(spare[1], null);
            var vacant = s.Apply("Vacate");
            s = new WorldSurgery(vacant);
            s.DeleteCharacter(child);
            var childless = s.Apply("Remove the child");
            Check(!childless.Characters.ContainsKey(child) && childless.ChildrenOf(lord).Count == 0, "A character with no title can be removed");
            s = new WorldSurgery(childless);
            s.DeleteCharacter(lady);
            var widowed = s.Apply("Remove the wife");
            Check(widowed.SpousesOf(lord).Count == 0 && Serious(widowed) == 0, "Removing a spouse removes the marriage" + Problems(widowed));
            s = new WorldSurgery(world);
            s.DeleteHouse(house);
            var lowborn = s.Apply("Remove the house");
            Check(!lowborn.Houses.ContainsKey(house) && lowborn.Characters[lord].Value("dynasty_house") == "" && !lowborn.LocKeys.Contains(house.Replace("house_", "dynn_"))
                  && Serious(lowborn) == 0, "Removing a house leaves its members lowborn" + Problems(lowborn));

            // --- Traits ------------------------------------------------------------------------------
            if (world.Layers.HasGame)
                Check(world.Traits.Count > 100 && world.Traits.Any(t => t.Key == "brave" && t.Category == "personality")
                      && world.Traits.Any(t => t.Key == "education_martial_3") && world.TraitName("brave") == "Brave",
                    $"The trait list is the game's ({world.Traits.Count} traits, brave is \"{world.TraitName("brave")}\")");

            // --- Wilderness --------------------------------------------------------------------------
            if (WorldSurgery.HasWilderness(world))
            {
                // A county whose ruler keeps others, and a ruler whose only county it is.
                var rulers = world.Holders.Where(h => h.Key[0] == 'c' && world.IsLand(h.Key) && world.Governments.GetValueOrDefault(h.Key) != LoadedWorld.WildernessGovernment
                                                      && world.Characters.ContainsKey(h.Value)).GroupBy(h => h.Value).ToList();
                var many = rulers.First(g => g.Count() >= 3);
                string tame = many.First().Key, owner = many.Key;
                var capital = world.Titles.Values.First(t => t.Parent?.Key == tame && t.Key.StartsWith("b_") && t.ProvinceId > 0);
                var rest = world.Titles.Values.Where(t => t.Parent?.Key == tame && t.Key.StartsWith("b_") && t.ProvinceId > 0).Skip(1).ToList();

                s = new WorldSurgery(world);
                Check(s.MakeWild([tame]) == 1, "Wilderness is painted over a county");
                var wild = s.Apply("Wilderness");
                Check(wild.Holders[tame] == WorldSurgery.WildernessHolder && wild.Governments[tame] == LoadedWorld.WildernessGovernment
                      && !wild.Lieges.ContainsKey(tame), "A wild county is held by the wilderness, on its government, under no liege");
                Check(wild.Provinces[capital.ProvinceId].Value("holding") == "wilderness_holding"
                      && rest.All(b => wild.Provinces[b.ProvinceId].Value("holding") == "none")
                      && wild.Provinces[capital.ProvinceId].Value("culture") == WorldSurgery.UnsettledCulture
                      && wild.Provinces[capital.ProvinceId].Value("religion") == WorldSurgery.UnsettledFaith,
                    "Its capital is a wilderness holding, its other baronies empty, its people Unsettled");
                Check(Serious(wild) == 0 && wild.SaveCheck().Safe, "The world check and the save check are quiet about it" + Problems(wild));

                s = new WorldSurgery(wild);
                s.SetHolder(tame, owner);
                var settled = s.Apply("Settle");
                string government = world.Governments[tame];
                Check(settled.Holders[tame] == owner && settled.Governments[tame] == government
                      && settled.Provinces[capital.ProvinceId].Value("holding") != "wilderness_holding"
                      && settled.Provinces[capital.ProvinceId].Value("culture") == world.Characters[owner].Value("culture")
                      && Serious(settled) == 0,
                    $"Granted back, it is settled: {government}, a {settled.Provinces[capital.ProvinceId].Value("holding")}, its ruler's people" + Problems(settled));

                if (rulers.FirstOrDefault(g => g.Count() == 1 && world.Holders.Any(h => h.Value == g.Key && h.Key[0] is 'd' or 'k' or 'e')) is { } lone)
                {
                    s = new WorldSurgery(world);
                    s.MakeWild([lone.First().Key]);
                    Check(s.Notes.Any(n => n.Contains("no county")), "A ruler left with no county is named: " + s.Notes.FirstOrDefault(n => n.Contains("no county")));
                }

                // A sized town made wild: no settlement size or districts left to draw buildings from.
                // Its holder keeps other land, or the world check rightly names them.
                string provincesText = world.Text(WorldSurgery.ProvincesFile) ?? "";
                var sized = Regex.Matches(provincesText, @"(?ms)^(\d+) = \{(?:(?!^\d+ = \{).)*?province_size").Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
                if (world.Titles.Values.FirstOrDefault(t => t.Key.StartsWith("b_") && sized.Contains(t.ProvinceId) && t.Parent is { } c
                        && world.Governments.GetValueOrDefault(c.Key) != LoadedWorld.WildernessGovernment
                        && world.Holders.GetValueOrDefault(c.Key) is { } lord2 && world.Holders.Count(h => h.Value == lord2 && world.IsLand(h.Key)) >= 2) is { Parent: { } town } sizedBarony)
                {
                    s = new WorldSurgery(world);
                    s.MakeWild([town.Key]);
                    var cleared = s.Apply("Wild town");
                    string block = Regex.Match(cleared.Text(WorldSurgery.ProvincesFile)!, $@"(?ms)^{sizedBarony.ProvinceId} = \{{.*?^\}}").Value;
                    // A special building's own district is the one that may stay.
                    string? slot = Regex.Match(block, @"special_district_slot\s*=\s*(\S+)") is { Success: true } m ? m.Groups[1].Value : null;
                    var kept = Regex.Matches(block, @"type\s*=\s*(\S+)").Select(t => t.Groups[1].Value).ToList();
                    Check(block.Length > 0 && !block.Contains("province_size") && kept.All(t => t == slot) && block.Contains("wilderness_holding")
                          && Serious(cleared) == 0,
                        $"A town made wild loses its settlement size and districts (province {sizedBarony.ProvinceId}, {kept.Count} special kept)"
                        + Problems(cleared) + (kept.All(t => t == slot) ? "" : "\n" + block));
                }
                else Console.WriteLine("  (no sized settlement in this world to clear)");

                // A ruler whose only land it was, and their family: offered to leave with it.
                var alone = rulers.Where(g => g.Count() == 1 && !world.Holders.Any(h => h.Value == g.Key && !world.IsLand(h.Key))
                                              && !world.IsBookmarked(g.Key))
                    .Select(g => (Ruler: g.Key, County: g.First().Key)).FirstOrDefault(r => world.SpousesOf(r.Ruler).Count + world.ChildrenOf(r.Ruler).Count > 0);
                if (alone.Ruler is not null)
                {
                    s = new WorldSurgery(world);
                    s.MakeWild([alone.County]);
                    var household = s.Household(alone.Ruler);
                    Check(s.Stranded.Contains(alone.Ruler) && household.Contains(alone.Ruler) && household.Count > 1,
                        $"A ruler left with nothing is stranded, with a household of {household.Count}");
                    var (removed, died) = s.RemovePeople(household);
                    var emptied = s.Apply("Wild, emptied");
                    int start = LoadedWorld.DateNumber(emptied.StartDate);
                    Check(household.All(id => !emptied.Characters.TryGetValue(id, out var c)
                                              || LoadedWorld.DateNumber(c.Value("Death date")) is > 0 and var d && d <= start)
                          && Serious(emptied) == 0,
                        $"Nobody of the household is left living at the start ({removed} removed, {died} dead the day before)" + Problems(emptied));
                }
            }

            // --- Undo across a restructure, then save and reopen -----------------------------------
            Check(world.Earlier is { } before && before.Later == world && !before.Entries.Any(e => e.Key == newCulture), "Undo across a restructure is the world before it");
            int files = world.Save(Path.Combine(root, "backups"));
            Check(files >= 6 && !world.ChangedFiles.Any() && world.Earlier is null, $"A save writes the changed files ({files}) and ends the undo chain");
            Check(File.Exists(Path.Combine(mod, "history", "cultures", newCulture + ".txt")), "The new culture's history file is written");
            var reopened = LoadedWorld.Open(mod);
            Check(reopened.Characters.ContainsKey(lord) && reopened.Characters[lord].Value("culture") == newCulture && reopened.Holders[kingdom] == child
                  && reopened.SpousesOf(lord).SequenceEqual([lady]) && reopened.Entries.Count == world.Entries.Count, "Reopened from disk, the world is the one that was saved");
            Check(reopened.Save() == 0 && WorldChecks.New(problemsAtOpen, WorldChecks.Run(reopened)).Count(p => p.Serious) == 0, "The saved world is sound and saves as a no-op");

            if (keep is not null)
            {
                foreach (string file in Directory.EnumerateFiles(mod, "*", SearchOption.AllDirectories))
                {
                    string to = Path.Combine(keep, Path.GetRelativePath(mod, file));
                    if (File.Exists(to) && File.ReadAllBytes(to).AsSpan().SequenceEqual(File.ReadAllBytes(file))) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(file, to, true);
                    Console.WriteLine("  kept " + Path.GetRelativePath(mod, file));
                }
                Console.WriteLine($"  lord {lord}, lady {lady}, child {child}, house {house}, kingdom {kingdom}, culture {newCulture}, faith {newFaith}, duchy {duchy}");
            }
            Console.WriteLine("World surgery checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL " + ex);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void Check(bool condition, string label) { if (!condition) throw new Exception(label); Console.WriteLine("PASS " + label); }
    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (ArgumentException ex) { Console.WriteLine($"PASS {label} ({ex.Message})"); return; }
        throw new Exception(label + " did not reject");
    }
}
