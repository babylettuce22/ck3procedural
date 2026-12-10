using Ck3MapGen.Core;

namespace Ck3MapGen.Tools;

/// <summary>
/// <c>--verify-save-surface [mod]</c>: the save check's rules (<see cref="SaveSurface"/>) on a
/// small written fixture, each one a case measured against the real game. With a mod folder, also
/// reads that world and checks it against itself and against a copy with one culture put first.
/// </summary>
internal static class SaveSurfaceChecks
{
    private const string Titles = """
        # a comment with a brace { that is not script
        e_one = {
            color = { 1 2 3 }
            k_one = {
                d_one = {
                    capital = c_a
                    c_a = { b_a1 = { province = 1 } b_a2 = { province = 2 } }
                    c_b = { b_b1 = { province = 3 } }
                }
                d_two = { c_c = { color = hsv { 0.1 0.2 0.3 } b_c1 = { province = 4 } } }
            }
        }
        d_landless = { landless = yes can_create = { always = no } }
        """;

    private const string Cultures = "gen_culture_0 = { color = { 1 1 1 } name_list = \"x { y\" }\ngen_culture_1 = { }\ngen_culture_2 = { }\n";

    public static int Run(string? modDir)
    {
        string root = Path.Combine(Path.GetTempPath(), "Ck3MapGen-saves-" + Guid.NewGuid().ToString("N"));
        try
        {
            string mod = Path.Combine(root, "mod");
            Put(mod, "common/landed_titles/00_landed_titles.txt", Titles);
            Put(mod, "common/culture/cultures/00_generated_cultures.txt", Cultures);
            Put(mod, "common/struggle/struggles/01_gen_struggles.txt", "gen_struggle_0 = { }\ngen_struggle_1 = { }\n");
            Put(mod, "common/traits/00_traits.txt", "wilderness = { }\ncolony_founder = { }\n");
            Put(mod, "common/modifiers/00_gen_modifiers.txt", "gen_a = { }\ngen_b = { }\n");
            Put(mod, "common/scripted_effects/00_effects.txt", "gen_effect = { }\n");
            Put(mod, "history/provinces/00.txt", "1 = { culture = gen_culture_0 }\n");

            var was = SaveSurface.Read(mod);
            Check(was.Titles.Count == 12, $"Every title at every depth is read ({was.Titles.Count} of 12)");
            Check(was.Titles["b_b1"] == 3 && was.Titles["c_a"] == SaveSurface.NoProvince && was.Titles["d_landless"] == SaveSurface.NoProvince,
                "A barony carries its province; other titles carry none");
            Check(was.Cultures.SequenceEqual(["00_generated_cultures.txt|gen_culture_0", "00_generated_cultures.txt|gen_culture_1", "00_generated_cultures.txt|gen_culture_2"]),
                "Cultures are read in file order, a brace inside a quoted string notwithstanding");
            Check(was.Struggles.SetEquals(["gen_struggle_0", "gen_struggle_1"]), "Struggles are read");
            Check(was.Others.ContainsKey("traits") && was.Others.ContainsKey("modifiers") && !was.Others.ContainsKey("scripted_effects"),
                "Folders a save names are kept; script looked up as it runs is not");

            SaveVerdict With(string relative, string text) => was.Against(SaveSurface.Read(mod, new Dictionary<string, string> { [relative] = text }));

            var same = was.Against(SaveSurface.Read(mod));
            Check(same.Safe && same.Losses.Count == 0 && same.Lines().Single().Contains("still fit"), "A world against itself is safe");

            Check(With("history/provinces/00.txt", "1 = { culture = gen_culture_2 }\n") is { Safe: true, Losses.Count: 0 },
                "History is no part of it: a save holds its own");

            const string cultureFile = "common/culture/cultures/00_generated_cultures.txt";
            Check(With(cultureFile, Cultures + "gen_culture_3 = { }\n") is { Safe: true, Losses.Count: 0 }, "A culture appended last is safe");
            var first = With(cultureFile, "gen_new = { }\n" + Cultures);
            Check(!first.Safe && first.Breaking.Single().Contains("added ahead") && first.Breaking.Single().Contains("expects gen_culture_0 it would find gen_new"),
                "A culture added ahead of the others breaks saves, and says where");
            var removed = With(cultureFile, Cultures.Replace("gen_culture_1 = { }\n", ""));
            Check(!removed.Safe && removed.Breaking.Single().Contains("1 culture removed") && removed.Breaking.Single().Contains("2 of 3"),
                "A culture removed breaks saves from its place on");
            Check(!With(cultureFile, "gen_culture_1 = { }\ngen_culture_0 = { }\ngen_culture_2 = { }\n").Safe, "Cultures in another order break saves");
            Check(!was.Against(SaveSurface.Read(mod, new Dictionary<string, string>
                { [cultureFile] = "", ["common/culture/cultures/zz_cultures.txt"] = Cultures })).Safe,
                "Cultures moved to another file break saves: the file's name is its place among the game's own");
            Check(With("common/culture/cultures/zz_more.txt", "gen_late = { }\n") is { Safe: true }, "A new culture file sorting after is safe");
            Check(!With("common/culture/cultures/00_aaa.txt", "gen_early = { }\n").Safe, "A new culture file sorting before is not");

            const string titleFile = "common/landed_titles/00_landed_titles.txt";
            string movedCounty = Titles.Replace("                    c_b = { b_b1 = { province = 3 } }\n", "")
                .Replace("d_two = { ", "d_two = { c_b = { b_b1 = { province = 3 } } ");
            Check(movedCounty != Titles && With(titleFile, movedCounty) is { Safe: true, Losses.Count: 0 },
                "A de jure move is safe: titles are matched by key, wherever they sit");
            Check(With(titleFile, "d_new = { landless = yes }\n" + Titles) is { Safe: true }, "A title added ahead of the others is safe");
            var renamed = With(titleFile, Titles.Replace("c_b", "c_renamed"));
            Check(!renamed.Safe && renamed.Breaking.Single().Contains("1 title would be gone") && renamed.Breaking.Single().Contains("c_b"),
                "A county under another key breaks saves");
            var swapped = With(titleFile, Titles.Replace("province = 2", "province = 9").Replace("province = 3", "province = 2").Replace("province = 9", "province = 3"));
            Check(!swapped.Safe && swapped.Breaking.Single().Contains("2 baronies") && swapped.Breaking.Single().Contains("b_a2, b_b1"),
                "Baronies trading provinces break saves");

            var struggle = With("common/struggle/struggles/01_gen_struggles.txt", "gen_struggle_1 = { }\n");
            Check(!struggle.Safe && struggle.Breaking.Single().Contains("gen_struggle_0"), "A struggle removed breaks saves");

            var trait = With("common/traits/00_traits.txt", "wilderness = { }\n");
            Check(trait.Safe && trait.Losses.Single() == "traits: colony_founder", "A trait removed is a loss, not a break");
            Check(trait.Lines().First().Contains("still load") && trait.Lines().Last().Contains("dropped from saves: traits: colony_founder"),
                "A loss is told as one");
            Check(With("common/scripted_effects/00_effects.txt", "") is { Safe: true, Losses.Count: 0 }, "A scripted effect removed is nothing to a save");
            Check(With("common/traits/zz_more.txt", "new_trait = { }\n") is { Safe: true, Losses.Count: 0 }, "Anything added is safe");

            var both = was.Against(SaveSurface.Read(mod, new Dictionary<string, string>
                { [cultureFile] = "gen_new = { }\n" + Cultures, [titleFile] = Titles.Replace("c_b", "c_renamed") }));
            Check(both.Breaking.Count == 2 && both.Lines().First().Contains("NOT SAFE") && both.Lines().Count() == 3,
                "Every break is listed, under a first line that says so");
            Check(new SaveBreakingException(both).Message.Contains("Nothing was changed") && new SaveBreakingException(both).Verdict == both,
                "The refusal carries the verdict");

            if (modDir is not null)
            {
                var world = SaveSurface.Read(modDir);
                Console.WriteLine($"     {modDir}: {world.Cultures.Count} cultures, {world.Titles.Count:N0} titles "
                                  + $"({world.Titles.Count(t => t.Value != SaveSurface.NoProvince):N0} baronies), {world.Struggles.Count} struggles, "
                                  + $"{world.Others.Sum(o => o.Value.Count):N0} other keys in {world.Others.Count} folders");
                Check(world.Cultures.Count > 0 && world.Titles.Count > 100, "A real world is read");
                Check(world.Titles.Values.Where(p => p != SaveSurface.NoProvince).Distinct().Count() == world.Titles.Count(t => t.Value != SaveSurface.NoProvince),
                    "No two of its baronies share a province");
                Check(world.Against(SaveSurface.Read(modDir)) is { Safe: true, Losses.Count: 0 }, "A real world against itself is safe");

                string file = Directory.GetFiles(Path.Combine(modDir, "common", "culture", "cultures"), "*.txt").Order().First();
                string relative = Path.GetRelativePath(modDir, file);
                var shifted = world.Against(SaveSurface.Read(modDir, new Dictionary<string, string> { [relative] = "sc_new_culture = { }\n" + File.ReadAllText(file) }));
                Check(!shifted.Safe, "A real world with one culture put first is not");
                Console.WriteLine("     " + shifted.Breaking[0]);
            }

            Console.WriteLine("Save surface checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.Message);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static void Put(string mod, string relative, string text)
    {
        string path = Path.Combine(mod, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }
}
