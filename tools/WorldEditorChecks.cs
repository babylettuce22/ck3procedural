using System.Security.Cryptography;
using System.Text;
using Ck3MapGen.Core;
using Ck3MapGen.Io;

namespace Ck3MapGen.Tools;

/// <summary>Exercises real file edits in a disposable fixture. An optional existing mod is opened
/// read-only and no-op saved, checking bytes and timestamps of every loaded file.</summary>
internal static class WorldEditorChecks
{
    public static int Run(string? existing)
    {
        string root = Path.Combine(Path.GetTempPath(), "Ck3MapGen-world-editor-" + Guid.NewGuid().ToString("N"));
        string mod = Path.Combine(root, "fixture");
        // The fixture is a stand-alone mod, not a generated world over the game: read it alone.
        // The real mod given as `existing` is read the normal way, over the game.
        LoadedWorld.ReadGameLayer = false;
        CrashLog.Silent = true;
        try
        {
            void Write(string file, string text, bool bom = true)
            {
                string path = Path.Combine(mod, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text, new UTF8Encoding(bom));
            }
            Write("descriptor.mod", "name=\"Fixture\"\r\n", false);
            Write("common/landed_titles/00_landed_titles.txt", "# Preserve this comment\r\nk_test = { color = { 100 120 140 }\r\n\tcapital = c_test\r\n\tc_test = { color = { 150 160 170 } b_test = { province = 1 color = { 1 2 3 } } } }\r\nk_other = { color = { 1 1 1 } }\r\n");
            Write("common/culture/cultures/00_generated_cultures.txt", "gen_culture_0 = { color = { 10 20 30 } name_list = name_list_gen_culture_0 ethos = ethos_bellicose traditions = { tradition_welcoming # keep me\r\n tradition_forest_folk } unknown_future_field = yes }\r\ngen_culture_1 = { color = { 40 50 60 } ethos = ethos_communal }\r\n");
            Write("history/titles/00_generated_titles.txt", "k_test = {\r\n\t900.1.1 = {\r\n\t\tholder = gen_char_0\r\n\t\tgovernment = feudal_government\r\n\t}\r\n}\r\nc_test = {\r\n\t900.1.1 = {\r\n\t\tholder = gen_char_0\r\n\t\tgovernment = feudal_government\r\n\t\tchange_prosperity_level = 3\r\n\t}\r\n}\r\n");
            Write("common/dynasties/00_generated_dynasties.txt", "gen_dynasty_0 = {\r\n\tname = \"dynn_gen_0\"\r\n\tculture = \"gen_culture_0\"\r\n}\r\n");
            Write("common/dynasty_houses/00_generated_houses.txt", "house_gen_0 = {\r\n\tname = \"dynn_gen_0\"\r\n\tdynasty = gen_dynasty_0\r\n}\r\n");
            Write("common/religion/holy_site_types/01_generated_holy_sites.txt", "gen_hs_c_test = {\r\n\tcounty = c_test\r\n\tcharacter_modifier = { monthly_piety_gain_mult = 0.1 }\r\n}\r\n");
            Write("common/coat_of_arms/coat_of_arms/00_generated_coas.txt", "gen_dynasty_0 = {\r\n\tpattern = \"pattern_solid.dds\"\r\n\tcolor1 = \"red\"\r\n\tcolor2 = \"blue\"\r\n\tcolored_emblem = {\r\n\t\ttexture = \"ce_fleur.dds\"\r\n\t\tcolor1 = \"white\"\r\n\t\tinstance = { position = { 0.5 0.5 } scale = { 0.75 0.75 } }\r\n\t}\r\n}\r\nhouse_gen_0 = {\r\n\tpattern = \"pattern_solid.dds\"\r\n\tcolor1 = \"red\"\r\n\tcolor2 = \"blue\"\r\n\tcolored_emblem = {\r\n\t\ttexture = \"ce_fleur.dds\"\r\n\t\tcolor1 = \"white\"\r\n\t\tinstance = { position = { 0.5 0.5 } scale = { 0.75 0.75 } }\r\n\t}\r\n}\r\n");
            Write("common/culture/name_lists/00_generated_name_lists.txt", "name_list_gen_culture_0 = {\r\n\tmale_names = { cul_a cul_b }\r\n\tfemale_names = { cul_c }\r\n}\r\n");
            Write("map_data/default.map", "definitions = \"definition.csv\"\r\nprovinces = \"provinces.png\"\r\n", false);
            Write("common/religion/religion_types/00_generated_religions.txt", "gen_religion_0 = { doctrine = doctrine_monogamy faiths = { gen_faith_0 = { color = { 0.5 0.2 0.8 } doctrine = tenet_pacifism holy_site = gen_hs_c_test } } }\r\n");
            Write("history/characters/00_generated_characters.txt", "gen_char_0 = { name=\"Álvar\" dynasty_house=house_gen_0 martial=8 culture=gen_culture_0 religion=gen_faith_0 trait=brave 860.1.1={birth=yes} 900.1.1={effect={add_gold=50 add_prestige=75 add_diplomacy_lifestyle_perk_points=2 dynasty={add_dynasty_prestige=10}}} }\r\n");
            Write("history/provinces/00_generated_provinces.txt", "1 = { culture = gen_culture_0 religion = gen_faith_0 holding = castle_holding special_district_slot = wonder_slot_01_district }\r\n", false);
            Write("common/bookmarks/bookmarks/00_bookmarks.txt", "bm_generated = { start_date = 900.1.1 character = { name = \"bm_char_test\" history_id = gen_char_0 culture = gen_culture_0 religion = gen_faith_0 birth = 860.1.1 } }\r\n");
            Write("localization/english/gen_test_l_english.yml", "l_english:\r\n k_test:0 \"Old Kingdom\" # retain comment\r\n c_test:0 \"Old County\"\r\n b_test:0 \"Old Castle\"\r\n gen_culture_0:0 \"Old Culture\"\r\n gen_religion_0:0 \"Old Religion\"\r\n gen_faith_0:0 \"Old Faith\"\r\n bm_char_test:0 \"Álvar $nick_the_brave$\"\r\n dynn_gen_0:0 \"Old House\"\r\n cul_a:0 \"Aldo\"\r\n cul_b:0 \"Bram\"\r\n cul_c:0 \"Cara\"\r\n");
            Write("localization/english/gen_title_tiers_l_english.yml", "l_english:\r\n gen_flav_gen_culture_0_0_kingdom:0 \"Tsardom\"\r\n gen_flav_gen_culture_0_0_kingdom_male:0 \"Tsar\"\r\n gen_flav_gen_culture_0_0_kingdom_female:0 \"Tsaritsa\"\r\n gen_flav_gen_culture_0_1_kingdom:0 \"Khanate\"\r\n gen_flav_gen_culture_0_1_kingdom_male:0 \"Khan\"\r\n gen_flav_gen_culture_0_1_kingdom_female:0 \"Khatun\"\r\n gen_flav_k_other_kingdom:0 \"League\"\r\n gen_flav_k_other_kingdom_male:0 \"Doge\"\r\n");
            Write("common/flavorization/zz_generated_flavorization.txt", "gen_flav_gen_culture_0_0_kingdom = {\r\n\ttype = title\r\n\ttier = kingdom\r\n\tgovernments = { feudal_government clan_government }\r\n}\r\ngen_flav_gen_culture_0_1_kingdom = {\r\n\ttype = title\r\n\ttier = kingdom\r\n\tgovernments = { tribal_government }\r\n}\r\n");
            Write("map_data/definition.csv", "0;0;0;0;x;x\n1;10;20;30;test;x\n", false);
            PngWriter.WriteRgb8(Path.Combine(mod, "map_data", "provinces.png"), 2, 1, [10, 20, 30, 10, 20, 30]);
            Write("unrelated.bin", "Never change this file", false);

            DeJureMoves(mod, Path.Combine(root, "moves"));
            VanillaTitleNames(mod, Path.Combine(root, "vanilla-titles"));
            Regiments(mod, Path.Combine(root, "regiments"));

            var original = Snapshot(mod);
            var world = LoadedWorld.Open(mod);
            Check(world.Save() == 0, "No-op save writes nothing");
            Same(original, Snapshot(mod), "No-op byte/timestamp preservation");
            Check(world.Baronies[1].Parent?.Key == "c_test", "Title hierarchy and province identity");

            // The cross-file check: quiet on the world as opened, and it sees a reference broken
            // behind the editor's back (the fields themselves refuse most bad values).
            var opened = WorldChecks.Run(world);
            Check(opened.Count(p => p.Serious) == 0, "World check is quiet on a sound world" + string.Concat(opened.Select(p => "\n    " + p)));
            world.Holders["c_test"] = "gen_char_missing";
            var broken = WorldChecks.New(opened, WorldChecks.Run(world));
            // Taking c_test from gen_char_0 also leaves them holding a kingdom with no county, which
            // the "ruler needs land" check rightly reports as well; only the missing holder is asked here.
            Check(broken.Any(p => p.Serious && p.Key == "c_test" && p.ToString().Contains("gen_char_missing")),
                "World check reports a holder who does not exist" + string.Concat(broken.Select(p => "\n    " + p)));
            world.Holders["c_test"] = "gen_char_0";
            Check(WorldChecks.New(opened, WorldChecks.Run(world)).Count == 0, "World check reports only what is new");
            var raster = AppGUI.WorldRaster.Read(world);
            Check(raster.Width == 2 && raster.Ids.All(id => id == 1), "Exact province RGB lookup");

            // The presentation layer over the same files: shells, the realm graph from the title
            // history, and the generator-shaped picks and renders the main window drives.
            var view = new AppGUI.LoadedWorldView(world);
            var kingdom = view.Titles["k_test"];
            var county = view.Titles["c_test"];
            Check(view.Realm is not null && view.Realm.SeatOf(kingdom) == county && view.Realm.Primary(county) == kingdom, "Realm graph from title history");
            Check(view.Realm!.LiegeSeat(county) is null && view.Realm.RealmSize(county) == 1, "Independent realm of one county");
            Check(view.HolderOf(kingdom)?.Key == "gen_char_0" && view.PrimaryOf(world.Characters["gen_char_0"]) == kingdom, "Holder and primary title resolve both ways");
            Check(view.BaronyAt(new Point(0, 0)) == view.Titles["b_test"] && view.BaronyAt(new Point(5, 0)) is null, "Map pick resolves the barony");
            Check(view.Probe("Realms", new Point(1, 0)).Contains("Álvar"), "Readout names the holder");
            Check(view.GovernmentOf(county) == "feudal_government" && !view.IsWild(county), "Government read from history");
            Check(view.Probe("Government", new Point(1, 0)).EndsWith("· Feudal"), "Government readout names the government");

            // The two lists over the same fourteen governments: the cascade's order, which decides
            // them, and the display order the dropdown and the map legend both read. Nothing keeps
            // them in step but this.
            Check(MapGen.GovernmentMap.DisplayOrder.Order().SequenceEqual(MapGen.GovernmentMap.Assignable.Order()),
                  "Display order holds every assignable government, once");
            Check(MapGen.GovernmentMap.Assignable.All(g => Emit.TitleTierWriter.Governments.Contains(Emit.TitleTierWriter.Token(g))),
                  "Every assignable government can be given realm words");
            Check(MapGen.GovernmentMap.DisplayName(MapGen.GovernmentMap.JapanAdministrative) == "Courtly"
                  && MapGen.GovernmentMap.DisplayName(MapGen.GovernmentMap.JapanFeudal) == "Martial"
                  && MapGen.GovernmentMap.DisplayName(MapGen.GovernmentMap.Mandala) == "Sacral"
                  && MapGen.GovernmentMap.DisplayName(MapGen.GovernmentMap.Wanua) == "Maritime"
                  && MapGen.GovernmentMap.DisplayName(MapGen.GovernmentMap.SteppeAdmin) == "Steppe admin",
                  "Government display names");

            // Every capital holding the generator can seat a ruler in has to be a holding this
            // editor will accept back, or opening a generated mod and round-tripping that barony
            // fails on the value the file already held.
            Check(MapGen.GovernmentMap.Assignable.All(g => LoadedWorld.Holdings.Contains(MapGen.GovernmentMap.CapitalHolding(g))),
                  "Editor accepts every government's capital holding");
            using (var bitmap = view.Render("Realms")) Check(bitmap.Width == 2 && bitmap.Height == 1, "Realms render at raster size");
            using (var bitmap = view.RenderRealmsFocused(county)) Check(bitmap.Width == 2, "Focused realm render");

            var title = world.Titles["k_test"];
            string openedColour = title.Value("color");
            Set(title, "Name", "New Kingdom");
            Set(title, "color", "110 120 130");
            view.RefreshShells();
            Check(kingdom.Name == "New Kingdom" && kingdom.Color == (110, 120, 130), "Shells follow edits");

            // A recoloured primary title repaints its realm; put back, the realm takes the palette's hue again.
            static bool Paints(AppGUI.LoadedWorldView v, byte r, byte g, byte b)
            {
                var image = v.RenderImage("Realms");
                for (int i = 0; i + 2 < image.Rgb.Length; i += 3)
                    if (image.Rgb[i] == r && image.Rgb[i + 1] == g && image.Rgb[i + 2] == b) return true;
                return false;
            }
            Check(Paints(view, 110, 120, 130), "Realms view follows a recoloured primary title");
            Set(title, "color", openedColour);
            view.RefreshShells();
            Check(!Paints(view, 110, 120, 130), "Realms view drops a colour put back");
            Set(title, "color", "110 120 130");
            view.RefreshShells();
            var ruler = world.Entries.Single(e => e.Kind == "Character");
            Set(ruler, "Name", "Élodie");
            Set(ruler, "martial", "12");
            var titleFields = new AppGUI.TitleInspector.LoadedFields(title, view, view.Realm);
            Check(titleFields.HeldBy == "Élodie — Kingdom New Kingdom" && titleFields.AnswersTo == "(independent)" && titleFields.Culture == "gen_culture_0", "Title inspector fields");
            Check(titleFields.RendersAs == "Tsardom of New Kingdom — Tsar" && titleFields.Form == "—", "Realm words resolve through the top liege's culture and government");
            var cultureEntry = world.Entries.Single(e => e.Kind == "Culture" && e.Key == "gen_culture_0");
            Check(cultureEntry.Value("Kingdom word") == "Tsardom" && cultureEntry.Value("King") == "Tsar" && cultureEntry.Value("Kingdom word (variant 2)") == "Khanate", "Culture realm words bound per variant");
            Check(cultureEntry.Field("Kingdom word (variant 2)")!.Description.Contains("tribal"), "Variant description names its governments");
            Set(cultureEntry, "King", "Tsar of Tsars");
            Check(titleFields.RendersAs == "Tsardom of New Kingdom — Tsar of Tsars", "Renders as follows an edited culture word");
            var otherFields = new AppGUI.TitleInspector.LoadedFields(world.Titles["k_other"], view, view.Realm);
            Check(otherFields.Form == "League" && otherFields.RendersAs == "League of k_other — Doge", "Per-title override outranks the culture");
            otherFields.Form = "Republic";
            Check(world.Localized("gen_flav_k_other_kingdom") == "Republic", "Title realm word writes its loc line");
            Reject(() => titleFields.Form = "Sultanate", "Reject a title word with no line to write");
            titleFields.Culture = "gen_culture_1";
            Check(world.Provinces[1].Value("culture") == "gen_culture_1" && view.CultureOf(county)?.Key == "gen_culture_1", "County culture writes the province");

            // The brush: the same edit, reached from a pixel of the map.
            Check(AppGUI.LoadedWorldView.PaintField("Cultures") == "culture" && AppGUI.LoadedWorldView.PaintField("Counties") is null
                  && AppGUI.LoadedWorldView.PaintField("Realms") == AppGUI.LoadedWorldView.HolderField
                  && view.PaintChoices("culture").Select(c => c.Key).Order().SequenceEqual(["gen_culture_0", "gen_culture_1"]),
                "The Cultures view paints with the mod's cultures");
            Check(view.CountyAt(new Point(0, 0)) == county && view.CountyAt(new Point(5, 0)) is null, "A map pixel resolves to its county");
            Check(view.Paint(county, "culture", "gen_culture_0") && world.Provinces[1].Value("culture") == "gen_culture_0"
                  && !view.Paint(county, "culture", "gen_culture_0"), "Painting a county sets its provinces once");
            Reject(() => view.Paint(county, "culture", "gen_culture_missing"), "The brush refuses a culture that does not exist");
            Check(view.Paint(county, "culture", "gen_culture_1"), "Painting back restores the edit under test");

            // Holdings are painted barony by barony, and an emptied capital is caught before a save.
            var castle = view.Titles["b_test"];
            Check(AppGUI.LoadedWorldView.PaintField("Holdings") == "holding" && view.Available("Holdings")
                  && view.PaintTarget("holding", new Point(0, 0)) == castle && view.PaintTarget("culture", new Point(0, 0)) == county
                  && view.PaintChoices("holding").Any(c => c is { Key: "city_holding", Label: "City" }),
                "The Holdings view paints by barony");
            Check(view.HoldingOf(castle) == "castle_holding" && view.Probe("Holdings", new Point(0, 0)).EndsWith("· castle"), "Holdings readout names the holding");
            using (var holdings = view.Render("Holdings"))
                Check(holdings.GetPixel(0, 0).ToArgb() == Color.FromArgb(176, 74, 62).ToArgb(), "Holdings view paints a castle in its colour");
            Check(view.Paint(castle, "holding", "none")
                  && WorldChecks.New(opened, WorldChecks.Run(world)).Any(p => p.Serious && p.Key == "c_test" && p.Message.Contains("no holding")),
                "Emptying a held county's capital is a problem the world check reports");
            Check(view.Paint(castle, "holding", "castle_holding") && !world.Provinces[1].Fields.Any(f => f.Name == "holding" && f.Read() != "castle_holding"),
                "Painting the castle back restores the fixture");
            var rulerFields = new AppGUI.RulerInspector.LoadedFields(ruler, view, view.Realm);
            Check(rulerFields.PrimaryTitle == "Kingdom New Kingdom" && rulerFields.Martial == 12 && rulerFields.Age == "40", "Ruler inspector fields");
            rulerFields.Traits = ["craven"];
            Reject(() => rulerFields.Traits = ["craven", "brave"], "Reject a trait count the file cannot hold");

            // Standing: leaves inside the dated effect block, and dynasty prestige a block deeper.
            Check(rulerFields.Gold == 50 && rulerFields.Prestige == 75 && rulerFields.DiplomacyPerks == 2 && rulerFields.Renown == 10, "Standing read from the effect block");
            rulerFields.Gold = 99; rulerFields.Prestige = 80; rulerFields.DiplomacyPerks = 3; rulerFields.Renown = 11;
            Reject(() => rulerFields.MartialPerks = 1, "Reject a standing line the file does not carry");
            Reject(() => rulerFields.Gold = -5, "Reject a negative purse");

            // Family names are one loc line shared by the dynasty and its main house; arms are leaves in the coat file.
            Check(rulerFields.HouseName == "Old House" && rulerFields.DynastyName == "Old House", "House and dynasty names bound");
            rulerFields.HouseName = "New House";
            Check(rulerFields.DynastyName == "New House", "Dynasty shares the house's line");
            Check(rulerFields.Pattern == "pattern_solid.dds" && rulerFields.EmblemColor == "white", "Arms read from the coat file");
            rulerFields.FieldColor1 = "green";
            Reject(() => rulerFields.Pattern = "not_a_texture", "Reject a pattern that is not a texture");
            Check(world.Coats["house_gen_0"].Value("color1") == "green" && world.Coats["gen_dynasty_0"].Value("color1") == "red", "Arms edit lands on the house alone");

            // Development and capital on titles, special buildings on a barony's province.
            var countyFields = new AppGUI.TitleInspector.LoadedFields(world.Titles["c_test"], view, view.Realm);
            Check(countyFields.Development == 3 && view.DevelopmentOf(county) == 3, "Development read from the title history");
            countyFields.Development = 7;
            Check(world.Titles["c_test"].Value("Development") == "7", "Development writes its history line");
            Reject(() => countyFields.Development = 200, "Reject development out of range");
            Check(titleFields.Capital == "c_test", "Capital read from landed_titles");
            Reject(() => titleFields.Capital = "c_missing", "Reject a capital outside the title");
            var baronyFields = new AppGUI.TitleInspector.LoadedFields(world.Titles["b_test"], view, view.Realm);
            Check(baronyFields.SpecialSlot == "wonder_slot_01_district", "Special district slot read from the province");
            baronyFields.SpecialSlot = "wonder_slot_02_district";
            Reject(() => baronyFields.SpecialBuilding = "some_building", "Reject a building line the province does not carry");

            // De jure liege in the inspector (this fixture's county sits straight under a kingdom, so the
            // move itself is checked on the de jure fixture below): read, a no-op, and fixed for a barony.
            string countyLiege = world.Titles["c_test"].Parent!.Key;
            Check(countyFields.Liege == countyLiege && countyFields.Choices(nameof(countyFields.Liege)).All(o => o.Key.StartsWith("d_")),
                "Title inspector shows a county's de jure liege and offers only duchies");
            countyFields.Liege = countyLiege;
            Check(!world.IsMoved(world.Titles["c_test"]), "Choosing the same liege moves nothing");
            Reject(() => baronyFields.Liege = "c_test", "Reject moving a barony from the inspector");

            // Holy sites: the faith lists them, the site definition names the county.
            var faithEntry = world.Entries.Single(e => e.Kind == "Faith");
            Check(view.HolySitesOf(faithEntry).Count == 1 && faithEntry.Field("holy_site")!.Options!().Any(o => o.Key == "gen_hs_c_test"), "Holy sites resolve and offer a dropdown");
            Reject(() => Set(world.HolySites["gen_hs_c_test"], "county", "c_missing"), "Reject a holy site county not in the world");
            Check(world.Provinces[1].Field("holding")!.Options!().Any(o => o.Key == "castle_holding") && world.Titles["k_test"].Field("capital")!.Options!().Single().Key == "c_test", "Reference fields offer this world's keys");
            using (var bitmap = view.Render("Dynasties")) Check(bitmap.Width == 2, "Dynasties render");
            using (var bitmap = view.Render("Development")) Check(bitmap.Width == 2, "Development render");
            Check(view.Probe("Dynasties", new Point(0, 0)).Contains("New House") && view.Probe("Development", new Point(0, 0)).EndsWith("development 7"), "Dynasty and development readouts");
            Reject(() => Set(title, "Name", "bad\"name"), "Reject script injection");
            Reject(() => Set(ruler, "culture", "missing_culture"), "Reject dangling culture");
            Reject(() => Set(ruler, "martial", "-1"), "Reject invalid skill");
            // What a regenerate can carry: the edits above, translated into the overlay's shapes.
            var carry = view.Carry.Collect();
            var carriedTitle = carry.Overlay.Titles["k_test"];
            Check(carriedTitle.Name == "New Kingdom" && carriedTitle.Color is [110, 120, 130],"Carry records a renamed title");
            Check(carry.Overlay.Titles["c_test"].Development == 7, "Carry records development");
            Check(carry.Overlay.Titles["k_other"].Words?.Form == "Republic", "Carry records a title's own realm word");
            var carriedCulture = carry.Overlay.Cultures["gen_culture_0"];
            Check(carriedCulture.Generated == "Old Culture" && carriedCulture.RealmWords is { } carriedWords
                && carriedWords["feudal"].King == "Tsar of Tsars" && carriedWords["clan"] == carriedWords["feudal"]
                && carriedWords["tribal"].Kingdom == "Khanate" && carriedWords["tribal"].Emperor == "Emperor",
                "Carry rebuilds culture realm words per government");
            var carriedRuler = carry.Overlay.Rulers["gen_char_0"];
            Check(carriedRuler.Generated == "Álvar" && carriedRuler.Name == "Élodie" && carriedRuler.Skills?["martial"] == 12
                && carriedRuler.Gold == 99 && carriedRuler.Prestige == 80 && carriedRuler.Renown == 11
                && carriedRuler.TraitsAdded is ["craven"] && carriedRuler.TraitsRemoved is ["brave"],
                "Carry records a ruler's name, skill, purse and trait change");
            Check(carry.Overlay.Houses["house_gen_0"] is { Generated: "Old House", Name: "New House" }, "Carry records a renamed house under its generated name");
            Check(carry.Overlay.CoatParts["house_gen_0"].Color1 == "green" && !carry.Overlay.CoatParts.ContainsKey("gen_dynasty_0"), "Carry records the arms that changed");
            Check(carry.Overlay.Provinces[1] is { Barony: "b_test", Culture: "gen_culture_1", SpecialSlot: null, Faith: null, Holding: null }, "Carry records a province's culture under its barony");
            Check(carry.Left.ContainsKey("province special_district_slot") && carry.Left.ContainsKey("character perk points (diplomacy)"), "Carry names what a regenerate will not bring back");
            Check(AppGUI.EditOverlay.Parse(carry.Overlay.ToJson()) is { } reread && reread.Count == carry.Overlay.Count
                && reread.Rulers["gen_char_0"].TraitsAdded is ["craven"], "Carried overlay survives its JSON");
            Check(view.Carry.Record() is null && !File.Exists(Path.Combine(mod, AppGUI.EditOverlay.FileName)), "A folder with no generation record gets no overlay");
            Console.WriteLine("  carry: " + carry.Summary);

            Check(world.Save(Path.Combine(root, "backups")) == 7, "Only seven expected files changed");
            var saved = Snapshot(mod);
            Check(saved.Count == original.Count, "No new files in mod");
            var changed = saved.Where(p => p.Value.Hash != original[p.Key].Hash).Select(p => p.Key).ToHashSet();
            Check(changed.SetEquals(new[] { "common/landed_titles/00_landed_titles.txt", "history/characters/00_generated_characters.txt", "history/provinces/00_generated_provinces.txt", "history/titles/00_generated_titles.txt", "common/coat_of_arms/coat_of_arms/00_generated_coas.txt", "localization/english/gen_test_l_english.yml", "localization/english/gen_title_tiers_l_english.yml" }), "Only intended outputs changed");
            Check(File.ReadAllText(Path.Combine(mod, "history/characters/00_generated_characters.txt")) == "gen_char_0 = { name=\"Élodie\" dynasty_house=house_gen_0 martial=12 culture=gen_culture_0 religion=gen_faith_0 trait=craven 860.1.1={birth=yes} 900.1.1={effect={add_gold=99 add_prestige=80 add_diplomacy_lifestyle_perk_points=3 dynasty={add_dynasty_prestige=11}}} }\r\n", "Edited leaf preserves all surrounding bytes");
            Check(File.ReadAllText(Path.Combine(mod, "common/coat_of_arms/coat_of_arms/00_generated_coas.txt")).Contains("\tcolor1 = \"green\"\r\n\tcolor2 = \"blue\""), "Quoted leaf is written back quoted");
            view.RecolorChildren(kingdom);
            Check(world.Titles["c_test"].Value("color") != "150 160 170" && world.Titles["b_test"].Value("color") != "1 2 3", "Recolour children writes descendants");
            world.Revert();
            view.RefreshShells();
            Check(world.Titles["c_test"].Value("color") == "150 160 170" && county.Color == (150, 160, 170) && !world.ChangedFiles.Any(), "Revert restores recoloured descendants");
            Check(world.Localized("bm_char_test") == "Élodie $nick_the_brave$", "Bookmark name follows character");
            foreach (var name in changed)
                Check(Hash(Path.Combine(world.LastBackup!, name)) == original[name].Hash, "Backup is exact: " + name);
            Check(world.Save() == 0, "Second save is a no-op");
            Check(view.CanReroll(ruler), "Reroll offered from the mod's name list");
            view.RerollName(ruler);
            Check(ruler.Name is "Aldo" or "Bram", "Reroll draws a localized male name");
            Set(title, "Name", "Discard me");
            world.Revert();
            Check(title.Name == "New Kingdom" && !world.ChangedFiles.Any(), "Revert returns to last save");
            var reopened = LoadedWorld.Open(mod);
            Check(reopened.Titles["k_test"].Name == "New Kingdom" && reopened.Save() == 0, "Saved world reopens without regeneration");
            Same(saved, Snapshot(mod), "Reopen preserves bytes and timestamps");

            // Conflict detection includes loaded dependencies, before any changed file is replaced.
            Set(title, "Name", "Conflict edit");
            string culture = Path.Combine(mod, "common/culture/cultures/00_generated_cultures.txt");
            File.AppendAllText(culture, "# external edit\n");
            var conflict = Snapshot(mod);
            Reject(() => world.Save(Path.Combine(root, "backups")), "Reject external changes");
            Same(conflict, Snapshot(mod), "Conflict leaves every file untouched");

            // Let preflight reads succeed but deny replacement of the later localization file.
            world = LoadedWorld.Open(mod);
            Set(world.Titles["k_test"], "Name", "Must roll back");
            Set(world.Titles["k_test"], "color", "5 6 7");
            string titlePath = Path.Combine(mod, "common/landed_titles/00_landed_titles.txt");
            var beforeFailure = Snapshot(mod);
            using (var locked = new FileStream(titlePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Reject(() => world.Save(Path.Combine(root, "backups")), "Save failure reported");
            var afterFailure = Snapshot(mod);
            Check(beforeFailure.All(p => afterFailure[p.Key].Hash == p.Value.Hash), "Partial save rolls back original bytes");
            Check(world.ChangedFiles.Count() == 2, "Failed save retains pending edits");

            if (existing is not null)
            {
                LoadedWorld.ReadGameLayer = true;
                var actual = LoadedWorld.Open(existing);
                // Inherited files are read from the game and must stay as they are, and nothing may
                // be copied into the mod by a save with no edits.
                var before = actual.Files.ToDictionary(f => f.SourcePath, f => (Hash(f.SourcePath), File.GetLastWriteTimeUtc(f.SourcePath)));
                Check(actual.Save() == 0, "Existing world no-op save");
                Check(before.All(p => p.Value == (Hash(p.Key), File.GetLastWriteTimeUtc(p.Key))), "Existing world byte/timestamp preservation");
                Check(actual.Files.Where(f => f.Inherited).All(f => !File.Exists(f.Path)), "No-op save copies no inherited file into the mod");
                Console.WriteLine($"Existing world: {actual.Entries.Count:N0} entries, {actual.Titles.Count:N0} titles, {actual.Files.Count} files "
                    + $"({actual.Files.Count(f => f.Inherited)} inherited, read from {string.Join(" + ", actual.Layers.Layers)}).");
                Console.WriteLine($"  {actual.Characters.Count:N0} characters, {actual.Provinces.Count:N0} province histories, "
                    + $"{actual.Entries.Count(e => e.Kind == "Culture"):N0} cultures, {actual.Entries.Count(e => e.Kind == "Faith"):N0} faiths, "
                    + $"{actual.Holders.Count:N0} held titles; start {actual.StartDate} of {string.Join(", ", actual.StartDates)}.");
                // The regiments, against the game's own roster as the window reads it on open.
                if (MapGen.VanillaVocabulary.Current is null && GameLocator.FindGameDir() is { } gameDir && GameLocator.IsGameDir(gameDir))
                    MapGen.VanillaVocabulary.Read(gameDir);
                var own = actual.Regiments.Values.Where(r => LoadedWorld.IsGeneratedRegiment(r.Key)).ToList();
                if (own.Count > 0)
                {
                    Check(own.All(r => actual.RegimentCultures(r.Key).Count > 0), "Every generated regiment is some culture's");
                    Check(own.All(r => r.Field("Illustration") is not null ^ r.Field("Icon") is not null), "Every generated regiment has one picture");
                    if (MapGen.VanillaVocabulary.Current is not null)
                    {
                        Check(own.All(r => actual.Standing(r) is not null), "Every generated regiment measures against a vanilla type");
                        Check(own.All(r => (r.Field("Illustration") ?? r.Field("Icon"))!.Options!() is { Count: > 0 } choices
                                           && choices.Any(c => c.Key == (r.Value("Illustration") + r.Value("Icon")).Trim())),
                            "Every generated regiment's picture dropdown offers choices, its own among them");
                    }
                    var standings = own.Select(r => actual.Standing(r)).OfType<LoadedWorld.RegimentStanding>().ToList();
                    Console.WriteLine($"  {own.Count} generated regiments ({own.Count(r => actual.IsEliteRegiment(r.Key))} elite); "
                        + (standings.Count > 0 ? $"strength {standings.Min(s => s.Ratio):P0}–{standings.Max(s => s.Ratio):P0} of their vanilla averages" : "no vanilla roster read"));
                }
                var actualView = new AppGUI.LoadedWorldView(actual);
                Check(actualView.Realm is not null, "Existing world has a realm graph");
                var counties = MapGen.Titles.Flatten(actualView.Roots).Where(t => t.Tier == "c").ToList();
                int held = counties.Count(c => actualView.Realm!.SeatOf(c) is { } seat && actual.Holders.ContainsKey(actualView.Realm.Primary(seat).Key));
                Console.WriteLine($"  {counties.Count:N0} counties, {held:N0} with a holder in the title history, "
                    + $"{counties.Count(actualView.IsWild):N0} wilderness, {counties.Select(c => actualView.Realm!.PathFromTop(actualView.Realm.SeatOfCounty(c))[0]).Distinct().Count():N0} independent realms.");
                Console.WriteLine($"  {actual.Dynasties.Count:N0} dynasties, {actual.Houses.Count:N0} houses, {actual.Coats.Count:N0} coats of arms, "
                    + $"{actual.HolySites.Count:N0} holy sites; {actual.Characters.Values.Count(actualView.CanReroll):N0} characters can reroll a name.");
                foreach (string mode in new[] { "Counties", "Realms", "Dynasties", "Development", "Cultures", "Faiths", "Government" })
                    using (var bitmap = actualView.Render(mode))
                    {
                        Check(bitmap.Width > 0, "Existing world renders " + mode);
                        bitmap.Save(Path.Combine(root, mode.ToLowerInvariant() + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                var largest = counties.Select(c => actualView.Realm!.PathFromTop(actualView.Realm.SeatOfCounty(c))[0]).Distinct()
                    .OrderByDescending(actualView.Realm!.RealmSize).First();
                using (var bitmap = actualView.RenderRealmsFocused(largest))
                    bitmap.Save(Path.Combine(root, "realms-focused.png"), System.Drawing.Imaging.ImageFormat.Png);
                Console.WriteLine($"  Renders written beside the fixture; focused realm: {actualView.Realm.Primary(largest).Name}, {actualView.Realm.RealmSize(largest)} counties.");

                // The 3D view of an opened mod: its own heightmap.png, wearing its CK3 ground.
                if (File.Exists(Path.Combine(existing, "map_data", "heightmap.png")))
                {
                    var (field, packed) = actualView.ReadHeightfields();
                    Check(field.Cols > 0 && packed.Cols == field.Cols, "Existing world heightmap reads for 3D");
                    var ground = actualView.RenderImage("CK3 ground");
                    Check(ground.Width > 0, "Existing world renders CK3 ground");
                    AppGUI.PreviewRenderer.ToBitmap(ground).Save(Path.Combine(root, "ck3-ground.png"), System.Drawing.Imaging.ImageFormat.Png);
                    var frame = AppGUI.HeightfieldRenderer.Render(packed, AppGUI.HeightfieldView.Default, 1600, 900, drape: ground);
                    AppGUI.PreviewRenderer.ToBitmap(frame).Save(Path.Combine(root, "ground-3d.png"), System.Drawing.Imaging.ImageFormat.Png);
                    Console.WriteLine($"  3D: {field.Cols}×{field.Rows} field, {100 * field.LandShare:F1}% land; ground {ground.Width}×{ground.Height}.");
                }

                // The main window redirects Console.Out into its log box; keep ours.
                var stdout = Console.Out;
                using var form = new AppGUI.MainForm(new GenerationOptions()) { OpensToStartPage = false };
                form.AdoptLoadedWorld(actualView);
                form.RenderLoadedPreview(Path.Combine(root, "editor-preview.png"));
                form.RenderLoadedStates(root);
                var passed = new List<string>();
                form.RenderLoadedPeople(root, (ok, label) => { if (!ok) throw new Exception(label); passed.Add(label); });
                using (var picker = new AppGUI.WorldPickerDialog(AppGUI.WorldPickerDialog.Scan(Path.GetDirectoryName(Path.GetFullPath(existing))!), null) { Opacity = 0, ShowInTaskbar = false })
                {
                    picker.Show();
                    Application.DoEvents();
                    using var shot = new Bitmap(picker.Width, picker.Height);
                    picker.DrawToBitmap(shot, new Rectangle(0, 0, picker.Width, picker.Height));
                    shot.Save(Path.Combine(root, "world-picker.png"), System.Drawing.Imaging.ImageFormat.Png);
                    picker.Hide();
                }
                // The done screen of a Quick or Azgaar run, whose way into the editor is a button.
                using (var host = new Form { ClientSize = new Size(AppGUI.Dpi.S(1060), AppGUI.Dpi.S(800)), Opacity = 0, ShowInTaskbar = false })
                {
                    var run = new AppGUI.RunScreen("check") { Visible = true };
                    bool asked = false;
                    run.EditRequested += () => asked = true;
                    host.Controls.Add(run);
                    host.Show();
                    void Shoot(string name)
                    {
                        Application.DoEvents();
                        using var shot = new Bitmap(host.ClientSize.Width, host.ClientSize.Height);
                        run.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
                        shot.Save(Path.Combine(root, name), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    run.ShowRunning("Making your world", "", null, "", "");
                    run.ShowDone("Check world", Path.GetFullPath(existing), TimeSpan.FromSeconds(90));
                    Shoot("done-screen.png");
                    run.ShowRunning("Making your world", "", null, "", "");
                    run.OfferHistory(1066);
                    run.ShowDone("Check world", Path.GetFullPath(existing), TimeSpan.FromSeconds(90));
                    Shoot("done-screen-history.png");
                    var edit = run.Controls.Find("checkEdit", true).OfType<Button>().FirstOrDefault();
                    edit?.PerformClick();
                    if (!asked) throw new Exception("The done screen's Edit this world button does nothing");
                    passed.Add("The done screen's Edit this world button asks for the editor");
                    host.Hide();
                }
                // The start page, where the editor's card is.
                using (var launcher = new AppGUI.MainForm(new GenerationOptions()))
                    launcher.RenderLoadedPreview(Path.Combine(root, "start-page.png"));
                Console.SetOut(stdout);
                foreach (string label in passed) Console.WriteLine("PASS " + label);
                Console.WriteLine("Editor preview: " + Path.Combine(root, "editor-preview.png"));
            }
            Console.WriteLine("World editor checks passed. Fixture: " + root);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); Console.Error.WriteLine("Fixture retained: " + root); return 1; }
    }

    private static void Set(WorldEntry entry, string key, string value) => entry.Fields.Single(f => f.Name == key).Write!(value);

    /// <summary>
    /// Renaming a title of a world made with vanilla titles, whose name is in the game's files and
    /// not the mod's: on a copy of the fixture with a k_france, read over the installed game.
    /// </summary>
    private static void VanillaTitleNames(string fixture, string mod)
    {
        if (GameLocator.FindGameDir() is null) { Console.WriteLine("SKIP vanilla title names: no game install"); return; }
        foreach (string file in Directory.GetFiles(fixture, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(mod, Path.GetRelativePath(fixture, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        File.WriteAllText(Path.Combine(mod, "descriptor.mod"), "name=\"Fixture\"\r\nreplace_path=\"common/landed_titles\"\r\n");
        string titles = Path.Combine(mod, "common", "landed_titles", "00_landed_titles.txt");
        const string cultural = "cultural_names = { name_list_german = cn_frankreich }";
        File.AppendAllText(titles, "k_france = {\r\n\tcolor = { 20 50 210 }\r\n\tcapital = c_test\r\n\t" + cultural + "\r\n}\r\n");
        string names = Path.Combine(mod, "localization", "replace", "english", Emit.ContentWriter.ReservedTitleLocFile);
        string backups = mod + "-backups";

        LoadedWorld Reopen() => LoadedWorld.Open(mod, withGame: true);
        var world = Reopen();
        WorldEntry France() => world.Titles["k_france"];
        string vanilla = France().Name, vanillaAdjective = France().Value("Adjective");
        Check(vanilla == "France" && vanillaAdjective == "French", $"A vanilla title shows the game's name (\"{vanilla}\", \"{vanillaAdjective}\")");
        Check(world.Save(backups) == 0 && !File.Exists(names), "Opening it writes nothing");

        Set(France(), "Name", "Élysia");
        Check(France().Name == "Élysia" && France().Value("Adjective") == "Élysia" && world.Localized("k_france") == "Élysia", "A vanilla title takes a new name, and its adjective follows");
        world.Checkpoint();
        world.Undo();
        Check(France().Name == vanilla && France().Value("Adjective") == vanillaAdjective && !world.ChangedFiles.Any(), "Undo gives the game's name back");
        world.Redo();
        Set(France(), "Name", vanilla);
        Check(!world.ChangedFiles.Any(), "Typing the game's name back leaves nothing to save");
        Set(France(), "Name", "Élysia");

        // A restructure opens the world again over text not saved yet, the new file included.
        world = world.Restructure("Test", new Dictionary<string, string>());
        Check(France().Name == "Élysia" && France().Value("Adjective") == "Élysia", "The new name comes through a restructure");
        Check(world.Save(backups) == 2, "Saving writes the names file and landed_titles");
        byte[] written = File.ReadAllBytes(names);
        Check(written.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) && Encoding.UTF8.GetString(written).TrimStart('﻿') == "l_english:\n k_france:0 \"Élysia\"\n k_france_adj:0 \"Élysia\"\n", "The names file is localisation the game reads");
        Check(!File.ReadAllText(titles).Contains("cultural_names") && File.ReadAllText(titles).Contains("k_france"), "A renamed title drops its cultural names");

        world = Reopen();
        Check(France().Name == "Élysia", "The new name is there on reopening");
        Set(France(), "Name", "Arcadia");
        Check(France().Value("Adjective") == "Arcadia", "A second rename takes the adjective along");
        Set(France(), "Adjective", "Arcadian");
        Set(France(), "Name", "Arcady");
        Check(France().Value("Adjective") == "Arcadian", "An adjective of its own is kept");
        Check(world.Save(backups) == 1 && Reopen().Titles["k_france"].Name == "Arcady", "The second rename saves");

        // Saving twice in one sitting, the file being new the first time.
        File.Delete(names);
        world = Reopen();
        Set(France(), "Name", "First");
        world.Save(backups);
        Set(France(), "Name", "Second");
        world.Save(backups);
        Check(Reopen().Titles["k_france"].Name == "Second", "A rename after a save is saved too");
    }

    /// <summary>
    /// De jure moves, on a copy of the fixture given a deeper title tree: a county to another
    /// duchy, a duchy (with a county moved into it) to another kingdom, values edited inside a
    /// moved block, and every way back — reset, revert, and a second save.
    /// </summary>
    /// <summary>
    /// Generated men-at-arms, as RetinueWriter and InnovationWriter write them: a heritage
    /// regiment found by its pillar, an elite found through its innovation's potential, edits to
    /// name, flavour, a stat and a cost landing in the files (the elite's innovation following its
    /// name), values the fields refuse, and the edits recorded for a regenerate.
    /// </summary>
    private static void Regiments(string fixture, string mod)
    {
        foreach (string file in Directory.GetFiles(fixture, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(mod, Path.GetRelativePath(fixture, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        void Write(string file, string text) => File.WriteAllText(Path.Combine(mod, file), text, new UTF8Encoding(true));
        string cultures = Path.Combine(mod, "common", "culture", "cultures", "00_generated_cultures.txt");
        File.WriteAllText(cultures, File.ReadAllText(cultures).Replace("gen_culture_0 = { color", "gen_culture_0 = { heritage = heritage_gen_0 color")
            .Replace("gen_culture_1 = { color", "gen_culture_1 = { heritage = heritage_gen_0 color"), new UTF8Encoding(true));
        Directory.CreateDirectory(Path.Combine(mod, "common", "men_at_arms_types"));
        Directory.CreateDirectory(Path.Combine(mod, "common", "culture", "innovations"));
        Write("common/men_at_arms_types/00_generated_maa_types.txt",
            "# Sofra — Skirmishers (heritage)\r\ngen_maa_h0 = {\r\n\ttype = skirmishers\r\n\r\n\tdamage = 14\r\n\ttoughness = 10\r\n\tpursuit = 10\r\n\tscreen = 20\r\n\r\n"
            + "\tterrain_bonus = {\r\n\t\tforest = { damage = 6 }\r\n\t}\r\n\r\n\tcan_recruit = {\r\n\t\tculture = {\r\n\t\t\thas_cultural_pillar = heritage_gen_0\r\n\t\t}\r\n\t}\r\n\r\n"
            + "\tbuy_cost = { gold = 35 }\r\n\tlow_maintenance_cost = { gold = 0.3 }\r\n\thigh_maintenance_cost = { gold = 1.2 }\r\n\tprovision_cost = 9\r\n\r\n\tstack = 100\r\n\tai_quality = { value = 20 }\r\n"
            + "\tillustration = {\r\n\t\treference = skirmishers\r\n\t}\r\n}\r\n\r\n"
            + "# Rihol — Lancers, Old Culture (elite)\r\ngen_maa_c0 = {\r\n\ttype = heavy_cavalry\r\n\r\n\tdamage = 118\r\n\ttoughness = 47\r\n\tpursuit = 18\r\n\tscreen = 5\r\n\r\n"
            + "\tbuy_cost = { gold = 90 }\r\n\tlow_maintenance_cost = { gold = 1.48 }\r\n\thigh_maintenance_cost = { gold = 3.7 }\r\n\tprovision_cost = 21\r\n\r\n\tstack = 50\r\n\tai_quality = { value = 100 }\r\n\ticon = heavy_cavalry\r\n}\r\n");
        Write("common/culture/innovations/00_generated_innovations.txt",
            "innovation_gen_maa_c0 = {\r\n\tculture_era = culture_era_high_medieval\r\n\tgroup = culture_group_military\r\n\r\n\tpotential = {\r\n\t\tOR = {\r\n\t\t\tthis = culture:gen_culture_0\r\n"
            + "\t\t\tany_parent_culture_or_above = { this = culture:gen_culture_0 }\r\n\t\t}\r\n\t}\r\n\r\n\tunlock_maa = gen_maa_c0\r\n}\r\n");
        Write("localization/english/gen_maa_l_english.yml",
            "l_english:\r\n gen_maa_h0:0 \"Sofra\"\r\n gen_maa_h0_flavor:0 \"#F They know the deep forest as their own.#!\"\r\n gen_maa_c0:0 \"Rihol\"\r\n gen_maa_c0_flavor:0 \"#F Armoured horse.#!\"\r\n");
        Write("localization/english/gen_innovations_l_english.yml",
            "l_english:\r\n innovation_gen_maa_c0:0 \"Rihol\"\r\n innovation_gen_maa_c0_desc:0 \"#F Armoured horse.#!\"\r\n heritage_gen_0_name:0 \"Yugi\"\r\n");
        // A vanilla-shaped template, priced through the file's own @values and gated its own way.
        Write("common/men_at_arms_types/00_maa_types.txt",
            "@test_cost = 150\r\n\r\npikemen_test = {\r\n\ttype = pikemen\r\n\tdamage = 20\r\n\ttoughness = 18\r\n\tpursuit = 0\r\n\tscreen = 0\r\n"
            + "\tcan_recruit = {\r\n\t\thas_innovation = innovation_something\r\n\t}\r\n\tmax_regiments = 1\r\n\tbuy_cost = { gold = @test_cost }\r\n\tstack = 100\r\n}\r\n");
        Directory.CreateDirectory(Path.Combine(mod, "common", "on_action"));
        Write("common/on_action/00_gen_starting_retinues.txt",
            "on_game_start = {\r\n\ton_actions = {\r\n\t\tgen_grant_starting_retinues\r\n\t}\r\n}\r\n\r\ngen_grant_starting_retinues = {\r\n\teffect = {\r\n"
            + "\t\tcharacter:gen_char_0 = {\r\n\t\t\tcreate_maa_regiment = {\r\n\t\t\t\ttype = gen_maa_c0\r\n\t\t\t\tcheck_can_recruit = no\r\n\t\t\t\tsize = 1\r\n\t\t\t}\r\n\t\t}\r\n\t}\r\n}\r\n");
        Directory.CreateDirectory(Path.Combine(mod, "history", "cultures"));
        Write("history/cultures/gen_culture_0.txt", "900.1.1 = {\r\n\tdiscover_innovation = innovation_gen_maa_c0\r\n\tdiscover_innovation = innovation_barracks\r\n}\r\n");

        var world = LoadedWorld.Open(mod);
        var carry = new AppGUI.LoadedEditCarry(world);
        Check(world.Regiments.Count == 3 && world.Regiments.Values.All(r => r.Kind == "Regiment"), "Regiments are read as their own kind");
        var levy = world.Regiments["gen_maa_h0"];
        var elite = world.Regiments["gen_maa_c0"];
        Check(!world.IsEliteRegiment(levy.Key) && world.IsEliteRegiment(elite.Key), "Heritage and elite told apart by their gates");
        Check(world.RegimentCultures(levy.Key).Order().SequenceEqual(["gen_culture_0", "gen_culture_1"]), "A heritage regiment is every culture of its heritage's");
        Check(world.RegimentCultures(elite.Key).SequenceEqual(["gen_culture_0"]), "An elite is its innovation's culture's");
        Check(world.RegimentsOf("gen_culture_0").Select(r => r.Key).SequenceEqual(["gen_maa_c0", "gen_maa_h0"]), "A culture's regiments, elite first");
        Check(levy.Value("Recruited by").Contains("Yugi") && elite.Value("Recruited by").Contains("Rihol"), "Recruited-by names the heritage or the innovation");
        Check(levy.Name == "Sofra" && levy.Value("Flavour") == "They know the deep forest as their own.", "Name, and flavour without its markup");
        Check(levy.Value("Damage") == "14" && levy.Value("Buy cost") == "35" && levy.Value("Upkeep at peace") == "0.3", "Stats and costs read");
        Check(levy.Field("Illustration") is not null && levy.Field("Icon") is null && elite.Field("Icon") is not null && elite.Field("Illustration") is null,
            "Illustration or icon, whichever the regiment has");
        Check(levy.Field("Illustration")!.Options is not null && elite.Field("Icon")!.Options is not null
              && levy.Field("Stack")!.Options!().Select(o => o.Key).SequenceEqual(["100", "50"]),
            "Picture and stack are dropdowns");
        Check(levy.Field("Type")!.Write is null && levy.Field("Terrain")!.Read().Contains("forest"), "Type and terrain are shown, not edited");

        Reject(() => Set(levy, "Damage", "-3"), "A negative stat is refused");
        Reject(() => Set(levy, "Upkeep at peace", "0,4"), "A decimal comma is refused");
        Reject(() => Set(levy, "Buy cost", "35.5"), "A fractional buy cost is refused");
        Reject(() => Set(levy, "Illustration", "bad name!"), "A picture name with punctuation is refused");
        Reject(() => Set(levy, "Flavour", "Two\nlines"), "A line break in the flavour is refused");

        Set(levy, "Damage", "18");
        Set(levy, "Upkeep at peace", "0.45");
        Set(levy, "Flavour", "They know every road.");
        Set(elite, "Name", "Iron Rihol");
        Check(world.Save() > 0, "Regiment edits save");
        string types = File.ReadAllText(Path.Combine(mod, "common", "men_at_arms_types", "00_generated_maa_types.txt"));
        string loc = File.ReadAllText(Path.Combine(mod, "localization", "english", "gen_maa_l_english.yml"));
        string innovations = File.ReadAllText(Path.Combine(mod, "localization", "english", "gen_innovations_l_english.yml"));
        Check(types.Contains("\tdamage = 18\r\n") && types.Contains("low_maintenance_cost = { gold = 0.45 }") && types.Contains("# Sofra — Skirmishers (heritage)"),
            "Stat and cost written in place, comments kept");
        Check(loc.Contains("gen_maa_h0_flavor:0 \"#F They know every road.#!\"") && loc.Contains("gen_maa_c0:0 \"Iron Rihol\""), "Flavour keeps its markup; name written");
        Check(innovations.Contains("innovation_gen_maa_c0:0 \"Iron Rihol\"") && innovations.Contains("innovation_gen_maa_c0_desc:0 \"#F Armoured horse.#!\""),
            "The elite's innovation follows its name, and keeps its description");

        var overlay = carry.Collect().Overlay;
        Check(overlay.Regiments.TryGetValue("gen_maa_h0", out var levyEdit) && levyEdit.Generated == "Sofra" && levyEdit.Damage == 18
              && levyEdit.LowMaintenance == 0.45 && levyEdit.Flavor == "They know every road." && levyEdit.Name is null && levyEdit.Toughness is null,
            "Heritage edits recorded for a regenerate, touched fields only");
        Check(overlay.Regiments.TryGetValue("gen_maa_c0", out var eliteEdit) && eliteEdit.Generated == "Rihol" && eliteEdit.Name == "Iron Rihol",
            "Elite rename recorded under its generated name");

        // The three tables: one there to rewrite, two to add (each at its own point), and back out.
        world = LoadedWorld.Open(mod);
        carry = new AppGUI.LoadedEditCarry(world);
        levy = world.Regiments["gen_maa_h0"];
        Check(levy.Value("Terrain") == "forest = { damage = 6 }" && levy.Value("Winter") == "" && levy.Value("Counters") == ""
              && levy.Field("Winter")!.Write is not null && levy.Field("Counters")!.Table == RegimentTables.Counters,
            "Tables read on one line, and a missing one can be added");
        Reject(() => Set(levy, "Terrain", "forest = { speed = 3 }"), "A table refuses a stat CK3 lacks");
        Reject(() => Set(levy, "Terrain", "forest = 5"), "A terrain row has to be a block");
        Reject(() => Set(levy, "Winter", "cold_winter = { damage = -5 }"), "A winter is normal or harsh");
        Reject(() => Set(levy, "Counters", "archers = 0"), "A counter needs a weight");
        Reject(() => Set(levy, "Counters", "archers = \"1\""), "A table refuses quotes");
        Set(levy, "Terrain", "forest = { damage = 8 } hills = { toughness = 3 pursuit = 0 }");
        Set(levy, "Winter", "harsh_winter = { damage = -10 toughness = -4 }");
        Set(levy, "Counters", "archers = 1.5");
        Check(levy.Value("Terrain") == "forest = { damage = 8 } hills = { toughness = 3 }", "A zero change is dropped from its row");
        Check(world.Save() > 0, "Table edits save");
        types = File.ReadAllText(Path.Combine(mod, "common", "men_at_arms_types", "00_generated_maa_types.txt"));
        Check(types.Contains("\tterrain_bonus = {\n\t\tforest = { damage = 8 }\n\t\thills = { toughness = 3 }\n\t}")
              && types.IndexOf("winter_bonus", StringComparison.Ordinal) is > 0 and var winterAt && winterAt < types.IndexOf("\tbuy_cost = { gold = 35 }", StringComparison.Ordinal)
              && types.IndexOf("\tcounters = {\n\t\tarchers = 1.5\n\t}", StringComparison.Ordinal) > types.IndexOf("reference = skirmishers", StringComparison.Ordinal),
            "Tables written in the writer's layout and order");
        overlay = carry.Collect().Overlay;
        Check(overlay.Regiments["gen_maa_h0"].TerrainBonus is { Count: 2 } terrain && terrain["hills"]["toughness"] == 3
              && overlay.Regiments["gen_maa_h0"].WinterBonus?["harsh_winter"]["damage"] == -10 && overlay.Regiments["gen_maa_h0"].Counters?["archers"] == 1.5,
            "Tables recorded whole for a regenerate");
        var reopened = LoadedWorld.Open(mod);
        Check(reopened.Regiments["gen_maa_h0"].Value("Winter") == "harsh_winter = { damage = -10 toughness = -4 }"
              && reopened.Regiments["gen_maa_h0"].Value("Counters") == "archers = 1.5", "Added tables read back");
        Set(reopened.Regiments["gen_maa_h0"], "Counters", "");
        Check(reopened.Save() > 0 && !File.ReadAllText(Path.Combine(mod, "common", "men_at_arms_types", "00_generated_maa_types.txt")).Contains("counters"),
            "An emptied table goes from the file");

        // Made: a heritage copy, and one culture's own (an innovation it knows from the start).
        world = LoadedWorld.Open(mod);
        var surgery = new WorldSurgery(world);
        string mine = surgery.DuplicateRegiment("gen_maa_h0", "Iron Spears", WorldSurgery.ByCulture("gen_culture_1"));
        string shared = surgery.DuplicateRegiment("pikemen_test", "Hedge", WorldSurgery.ByHeritage("heritage_gen_0"));
        var made = surgery.Apply("Add regiments");
        Check(mine == "gen_maa_ed_1" && shared == "gen_maa_ed_2" && LoadedWorld.IsMadeRegiment(mine), "Made regiments get keys of their own");
        Check(made.Regiments[mine].Name == "Iron Spears" && made.Regiments[mine].Value("Terrain").Contains("hills")
              && made.Regiments[mine].Value("Flavour") == "They know every road.", "A copy keeps the source's tables and flavour");
        Check(made.IsEliteRegiment(mine) && made.RegimentCultures(mine).SequenceEqual(["gen_culture_1"]), "One culture's regiment is that culture's elite");
        Check(!made.IsEliteRegiment(shared) && made.RegimentCultures(shared).Order().SequenceEqual(["gen_culture_0", "gen_culture_1"]),
            "A heritage copy is every culture of the heritage's");
        string madeTypes = made.Text("common/men_at_arms_types/00_generated_maa_types.txt")!;
        string madeShared = madeTypes[madeTypes.IndexOf(shared + " = {", StringComparison.Ordinal)..];
        Check(madeShared.Contains("gold = 150") && !madeShared.Contains("max_regiments") && !madeShared.Contains("has_innovation")
              && madeShared.Contains("has_cultural_pillar = heritage_gen_0"), "A copy resolves @values and takes the new gate only");
        Check(made.Text("history/cultures/gen_culture_1.txt") is { } known && known.Contains("discover_innovation = innovation_" + mine)
              && made.Text("common/culture/innovations/00_generated_innovations.txt")!.Contains("unlock_maa = " + mine)
              && made.Localized("innovation_" + mine) == "Iron Spears", "The elite's innovation is written, named and known");
        Check(WorldChecks.Run(made).Count(p => p.Serious && p.Kind == "Regiment") == 0, "Made regiments pass the world check");

        // Removed: the generated elite, its innovation, its loc, and the ruler's starting regiment.
        var removal = new WorldSurgery(made);
        removal.DeleteRegiment("gen_maa_c0");
        Reject(() => new WorldSurgery(made).DeleteRegiment("pikemen_test"), "The game's own regiments cannot be removed");
        var after = removal.Apply("Remove a regiment");
        Check(!after.Regiments.ContainsKey("gen_maa_c0") && after.Regiments.ContainsKey(mine), "Removed regiment is gone, others stay");
        Check(!after.Text("common/culture/innovations/00_generated_innovations.txt")!.Contains("innovation_gen_maa_c0")
              && !after.Text("history/cultures/gen_culture_0.txt")!.Contains("innovation_gen_maa_c0")
              && after.Text("history/cultures/gen_culture_0.txt")!.Contains("innovation_barracks")
              && !after.LocKeys.Contains("innovation_gen_maa_c0") && !after.LocKeys.Contains("gen_maa_c0_flavor"),
            "Its innovation, the culture's knowledge of it, and its names go with it");
        Check(!after.Text("common/on_action/00_gen_starting_retinues.txt")!.Contains("gen_maa_c0")
              && !after.Text("common/on_action/00_gen_starting_retinues.txt")!.Contains("character:gen_char_0")
              && removal.Notes.Any(n => n.Contains("1 ruler")), "A starting regiment of that type is taken from the ruler");
        Check(after.Save() > 0 && LoadedWorld.Open(mod).Regiments.Count == 4, "Made and removed regiments save and read back");
    }

    private static void DeJureMoves(string fixture, string mod)
    {
        foreach (string file in Directory.GetFiles(fixture, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(mod, Path.GetRelativePath(fixture, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        string titles = Path.Combine(mod, "common", "landed_titles", "00_landed_titles.txt");
        const string tree =
            "e_a = {\r\n"
            + "\tk_test = {\r\n\t\tcolor = { 100 120 140 }\r\n\t\tcapital = c_test\r\n"
            + "\t\td_one = {\r\n"
            + "\t\t\tc_test = {\r\n\t\t\t\tb_test = {\r\n\t\t\t\t\tprovince = 1\r\n\t\t\t\t}\r\n\t\t\t}\r\n"
            + "\t\t\t# the second county\r\n"
            + "\t\t\tc_two = {\r\n\t\t\t\tcolor = { 9 9 9 }\r\n\t\t\t\tb_two = {\r\n\t\t\t\t\tprovince = 2\r\n\t\t\t\t}\r\n\t\t\t}\r\n"
            + "\t\t}\r\n"
            + "\t\td_two = {\r\n"
            + "\t\t\tc_three = {\r\n\t\t\t\tb_three = {\r\n\t\t\t\t\tprovince = 3\r\n\t\t\t\t}\r\n\t\t\t}\r\n"
            + "\t\t}\r\n"
            + "\t}\r\n"
            + "\tk_other = {\r\n\t\tcolor = { 1 1 1 }\r\n\t}\r\n"
            + "}\r\n";
        File.WriteAllText(titles, tree, new UTF8Encoding(true));

        var world = LoadedWorld.Open(mod);
        var two = world.Titles["c_two"];
        var liege = two.Field(LoadedWorld.DeJureLiege)!;
        Check(liege.Read() == "d_one" && liege.Options!().Select(o => o.Key).Order().SequenceEqual(["d_one", "d_two"]),
            "A county's de jure liege is a field offering the duchies");
        Reject(() => liege.Write!("k_other"), "A county cannot go straight under a kingdom");
        Check(world.Titles["c_test"].Field(LoadedWorld.DeJureLiege) is not null && world.Titles["e_a"].Field(LoadedWorld.DeJureLiege) is null,
            "Counties can be moved, empires cannot");

        // The inspector's row drives the same move, and puts it back.
        {
            var moveView = new AppGUI.LoadedWorldView(world);
            var row = new AppGUI.TitleInspector.LoadedFields(two, moveView, moveView.Realm);
            Check(row.Choices(nameof(row.Liege)).Select(o => o.Key).Order().SequenceEqual(["d_one", "d_two"]),
                "The inspector's De jure liege row offers the duchies");
            row.Liege = "d_two";
            Check(two.Parent!.Key == "d_two" && row.Liege == "d_two", "The inspector's De jure liege row moves the county");
            row.Liege = "d_one";
            Check(two.Parent!.Key == "d_one" && !world.ChangedFiles.Any(), "Moving it back from the inspector leaves nothing to save");
        }

        liege.Write!("d_two");
        Check(two.Parent!.Key == "d_two" && world.IsMoved(two) && world.ChangedFiles.Count() == 1, "Moving a county changes one file");
        liege.Reset!();
        Check(two.Parent!.Key == "d_one" && !world.ChangedFiles.Any(), "Resetting the move leaves nothing to save");

        liege.Write!("d_two");
        world.Revert();
        Check(two.Parent!.Key == "d_one" && !world.ChangedFiles.Any(), "Reverting the world undoes the move");

        // The county into d_two, d_two into the other kingdom, and a value inside the moved county.
        liege.Write!("d_two");
        world.Titles["d_two"].Field(LoadedWorld.DeJureLiege)!.Write!("k_other");
        two.Field("color")!.Write!("7 8 9");
        Check(world.Save(Path.Combine(Path.GetDirectoryName(mod)!, "move-backups")) == 1, "A nested move saves one file");

        string saved = File.ReadAllText(titles);
        Check(saved.Contains("# the second county") && saved.Contains("{ 7 8 9 }") && saved.Length == tree.Length,
            "The moved block keeps its comment and takes its edited value");
        var again = LoadedWorld.Open(mod);
        Check(again.Baronies[2].Parent!.Key == "c_two" && again.Titles["c_two"].Parent!.Key == "d_two"
              && again.Titles["d_two"].Parent!.Key == "k_other" && again.Titles["c_three"].Parent!.Key == "d_two"
              && again.Titles["c_test"].Parent!.Key == "d_one" && again.Titles.Count == world.Titles.Count,
            "Reopened, every title is where it was put");
        Check(WorldChecks.Run(again).All(p => !p.Serious), "The moved world passes the world check");

        // And on from the saved state, in the session that made it: back home is still a clean move.
        liege.Reset!();
        Check(two.Parent!.Key == "d_two" && !world.ChangedFiles.Any(), "After a save, reset means the saved liege");
        liege.Write!("d_one");
        world.Titles["d_two"].Field(LoadedWorld.DeJureLiege)!.Write!("k_test");
        two.Field("color")!.Write!("9 9 9");
        Check(world.Save(Path.Combine(Path.GetDirectoryName(mod)!, "move-backups")) == 1
              &&Encoding.UTF8.GetString(File.ReadAllBytes(titles)).TrimStart('﻿') == tree,
            "Moving everything back restores the file byte for byte");

        // Which version a world is at, for the offer to update it on opening.
        string aged = Path.Combine(Path.GetDirectoryName(mod)!, "aged");
        Directory.CreateDirectory(aged);
        string record = Path.Combine(aged, RunLog.FileName);
        string current = RunLog.ToolVersion().Split('+')[0];
        File.WriteAllText(record, "Tool version:  0.0.1+abc\r\nSeed: 1\r\n\r\nlog\r\n");
        Check(RunLog.FilesVersion(aged) == "0.0.1" && RunLog.IsOlder(RunLog.FilesVersion(aged)), "A world from an earlier version reads as older");
        RunLog.Append(aged, RunLog.StaticRefreshHeading, "Files: 1 updated");
        Check(RunLog.RecordedVersion(aged) == "0.0.1" && RunLog.FilesVersion(aged) == current && !RunLog.IsOlder(RunLog.FilesVersion(aged)),
            "Once its files are refreshed it is current, though still written by the old version");
        Check(!RunLog.IsOlder(current) && !RunLog.IsOlder(null) && !RunLog.IsOlder("999.0.0"), "This version, no version and a newer one are not older");

        // Which version of CK3 a world's patched windows came from, for the warning when the game has moved on.
        string install = Path.Combine(Path.GetDirectoryName(mod)!, "install"), game = Path.Combine(install, "game");
        Directory.CreateDirectory(Path.Combine(install, "launcher"));
        Directory.CreateDirectory(game);
        void Installed(string json) => File.WriteAllText(Path.Combine(install, "launcher", "launcher-settings.json"), json);
        Check(GameLocator.GameVersion(game) is null, "A game with no launcher settings has no known version");
        Installed("not json");
        Check(GameLocator.GameVersion(game) is null, "Nor does one whose settings cannot be read");
        Installed("{ \"version\": \"1.21.2 (Florin)\", \"rawVersion\": \"1.21.2\" }");
        Check(GameLocator.GameVersion(game) == "1.21.2" && GameLocator.GameVersion(game + "\\") == "1.21.2", "The installed version is read");
        Check(RunLog.RecordedGameVersion(aged) is null && RunLog.GameMismatch(aged, game) is null, "A record that does not name the game's version raises nothing");
        File.WriteAllText(record, "Tool version:  0.0.1+abc\r\nGame version:  1.21.1.1\r\n\r\n==== Generation log ====\r\nGame version:  9.9\r\n");
        Check(RunLog.GameMismatch(aged, game) == ("1.21.1.1", "1.21.2"), "A world made from another version of the game is flagged");
        RunLog.Append(aged, RunLog.StaticRefreshHeading, "GUI patches: skipped");
        Check(RunLog.GameMismatch(aged, game) is not null, "A refresh that skipped the windows leaves it flagged");
        RunLog.Append(aged, RunLog.GuiRewriteHeading, RunLog.GameVersionLine(game));
        Check(RunLog.RecordedGameVersion(aged) == "1.21.2" && RunLog.GameMismatch(aged, game) is null, "Rewriting the windows clears it");

        // Undo and redo: steps end where the caller says, and cover values and moves alike.
        var undo = LoadedWorld.Open(mod);
        var county = undo.Titles["c_two"];
        Check(undo.History.Count == 1 && !undo.CanUndo && !undo.CanRedo && !undo.Checkpoint(), "A world just opened has nothing to undo");
        county.Field("color")!.Write!("1 2 3");
        Check(undo.Checkpoint() && undo.History[1].Contains("→") && undo.CanUndo, "An edit becomes a described step");
        county.Field(LoadedWorld.DeJureLiege)!.Write!("d_two");
        undo.Titles["k_other"].Field("color")!.Write!("4 5 6");
        Check(undo.Checkpoint("Two things at once") && undo.History.Count == 3, "Several writes make one step");
        Check(undo.Undo() && county.Parent!.Key == "d_one" && county.Value("color") == "1 2 3"
              && undo.Titles["k_other"].Value("color") != "4 5 6", "Undo takes back the whole step, the move with it");
        Check(undo.Undo() && !undo.ChangedFiles.Any() && !undo.CanUndo && !undo.Undo(), "Undone to the start, nothing is left to save");
        Check(undo.Redo() && undo.Redo() && county.Parent!.Key == "d_two" && undo.Titles["k_other"].Value("color") == "4 5 6" && !undo.CanRedo,
            "Redo brings both steps back");
        Check(undo.GoTo(1) && county.Parent!.Key == "d_one" && undo.HistoryAt == 1 && undo.CanRedo, "Any step can be gone to directly");
        county.Field("color")!.Write!("7 7 7");
        Check(undo.Checkpoint() && undo.History.Count == 3 && !undo.CanRedo, "A new edit after an undo drops what was undone");
        county.Field("color")!.Write!("8 8 8");
        Check(undo.Undo() && county.Value("color") == "7 7 7" && undo.CanRedo && undo.Redo() && county.Value("color") == "8 8 8",
            "Undo of an edit nobody checkpointed still lands on the step before it");
        Check(undo.Save(Path.Combine(Path.GetDirectoryName(mod)!, "move-backups")) == 1 && undo.SavedAt == undo.HistoryAt, "A save marks its step");
        Check(undo.Undo() && undo.ChangedFiles.Any() && undo.SavedAt == undo.HistoryAt + 1, "Undo after a save is a change to save again");
        Check(undo.Redo() && !undo.ChangedFiles.Any(), "Redo back to the saved step leaves nothing to save");
    }

    private static void Check(bool condition, string label) { if (!condition) throw new Exception(label); Console.WriteLine("PASS " + label); }
    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (Exception ex) when (ex is ArgumentException or IOException) { Console.WriteLine("PASS " + label); return; }
        throw new Exception(label + " did not reject");
    }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static Dictionary<string, (string Hash, DateTime Time)> Snapshot(string path)
        => Directory.GetFiles(path, "*", SearchOption.AllDirectories).ToDictionary(p => Path.GetRelativePath(path, p).Replace('\\', '/'), p => (Hash(p), File.GetLastWriteTimeUtc(p)));
    private static void Same(Dictionary<string, (string Hash, DateTime Time)> a, Dictionary<string, (string Hash, DateTime Time)> b, string label)
        => Check(a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var v) && p.Value == v), label);
}
