using Ck3MapGen.GameGui;

namespace Ck3MapGen.Emit;

/// <summary>
/// Patches vanilla's county, character, title, council and bookmark windows.
///
/// Patching only. The windows this project writes from nothing live one per file in
/// <c>Emit/GuiWindows/</c> — see <see cref="ArtifactIndex"/> and <see cref="WonderIndex"/> — because
/// authoring grew past patching and keeps growing, while the set of vanilla files worth patching
/// does not.
///
/// ---- House rule: every GUI addition names its related base files ----
///
/// Each method below, and each file under <c>Emit/GuiWindows/</c>, carries a <c>Related base
/// files:</c> block listing the <c>BaseFilesToCopy</c> entries it depends on, and a <c>Related
/// generated files</c> block for anything another writer emits for it. Add one to anything new.
///
/// It is worth the lines because a <c>.gui</c> and the script behind it fail as a PAIR and fail
/// silently: a widget naming a scripted_gui that does not exist logs nothing and evaluates false, so
/// a rename on either side yields a window that never opens rather than an error. Nothing in the
/// build connects the two halves, and neither does ck3-tiger — the comment is the only link there
/// is.
///
/// The blocks also record what a change costs to test. Only the <c>.gui</c> half answers to the
/// console's <c>reload gui</c>; script and localisation are read at game start and need a restart.
/// And <c>--gui-only</c> runs just this writer plus <see cref="FrontendWriter"/>, so it rewrites the
/// <c>.gui</c> files alone — it will not re-copy a base file, and it will not emit a window whose
/// writer needs generator data at all.
///
/// Every edit here is a claim about a widget — "the container called holder_info", "the state that
/// fades the selected bookmark's name" — made against a parsed tree rather than against the file's
/// bytes. What that buys is not tidiness: an anchor that no longer resolves is reported *by name*
/// and the file refuses to ship, where a substring anchor that had drifted onto the wrong match
/// would have patched the wrong widget and said nothing at all. See <see cref="GuiDocument"/> for
/// the policy and <see cref="GuiBuilder"/> for how the spliced widgets are built.
///
/// Each method below opens one vanilla file, patches it, and ships it. A file may be opened once
/// and patched by any number of callers before shipping, which is worth stating because the writer
/// this replaces could not: it read vanilla and wrote the mod once per *target*, so two features
/// touching one file could not both be expressed. The second feature to want window_character.gui
/// had to be folded into the first by a special case, and it is that limit — not the feature — that
/// has gone.
/// </summary>
public static class GuiWriter
{
    /// <param name="societies">Whether either society file set is shipping. Gates the HUD tab, and
    /// nothing else here — a tab pointing at a panel whose scripted_guis were not copied would be
    /// a button that silently does nothing. See <see cref="PatchHud"/>.</param>
    /// <param name="chronicle">Whether the chronicle ships. Gates the Chronicle tab and window,
    /// and the Realm Lore button and panel in the title window — every surface that reads the
    /// chronicle's loc, which is not written when it is off. See <see cref="Config.MapConfig.EnableChronicle"/>.</param>
    public static void WriteAll(string modDir, string gameDir, bool societies = false,
        bool wilderness = false, bool chronicle = true)
    {
        // Every patch that asks a Wilderness scripted_gui is gated on the file set shipping — see
        // PatchCouncilWindow for what one naming an absent scripted_gui looks like in game.
        if (wilderness) PatchCountyView(modDir, gameDir);
        if (wilderness) PatchCharacterWindow(modDir, gameDir);
        PatchTitleWindow(modDir, gameDir, chronicle, wilderness);
        if (wilderness) PatchCouncilWindow(modDir, gameDir);
        PatchBookmarkTab(modDir, gameDir);
        PatchArtifactDetailsWindow(modDir, gameDir);
        PatchInventoryWindow(modDir, gameDir);
        PatchSilkRoadWindow(modDir, gameDir);
        PatchDynastyHouseWindow(modDir, gameDir);

        if (wilderness) PatchSituationWindow(modDir, gameDir);
        PatchHud(modDir, gameDir, societies, chronicle, wilderness);
        ImpassableMapMode.Write(modDir, gameDir);
        // The windows this project authors itself live in Emit/GuiWindows. Called from here so a
        // --gui-only run still emits them; the ones that need generator data are called from
        // ContentWriter instead, because this method has none.

        ArtifactIndex.Write(modDir);
        SettingsPanel.Write(modDir);
        if (chronicle) ChronicleWindow.Write(modDir, gameDir);
    }

    // ===========================================================================================
    // The HUD tab column
    // ===========================================================================================

    /// <summary>
    /// Adds our tabs to the column of buttons down the right of the HUD, under Intrigue: the
    /// chronicle when it ships (on by default), and the society beneath it when either society set
    /// ships. With neither, the two files that follow hud.gui are not patched; hud.gui itself
    /// always is, for the debug panel's launcher (see <see cref="DebugPanel.AddLauncher"/>).
    ///
    /// <code>
    /// Related base files:
    ///   Societies/common/scripted_guis/00_restor_panel_guis.txt   society_panel_toggle, _window
    ///   Societies/gui/gen_society_panel.gui                        the society panel
    ///   Societies/gfx/interface/skinned/hud_maintab/maintab_gen_society.dds  its icon
    ///   Societies/localization/english/society_l_english.yml       SOCIETY_TAB_BUTTON
    ///
    /// Related generated files, written elsewhere:
    ///   Emit/GuiWindows/ChronicleWindow.cs       the chronicle panel and its icon
    ///   Emit/History/ChronicleRuntimeWriter.cs   GEN_CHRONICLE_TAB_BUTTON
    /// </code>
    ///
    /// ---- Two of ours, and they have to know about each other ----
    ///
    /// The engine makes its own views mutually exclusive and knows nothing about ours, so each of
    /// our tabs closes the other panel on the way in — <c>Execute</c> on a panel's close
    /// scripted_gui is a no-op when it is not open — and every <c>IsRightWindowOpen</c> in the HUD
    /// is widened with an <c>Or</c> over both. The society half of that only exists when the
    /// society ships; a tab pointing at a panel whose scripted_guis were not copied would be a
    /// button that silently does nothing.
    ///
    /// ---- The tab cannot be a game view, and does not need to be ----
    ///
    /// Vanilla's tabs are <c>onclick = "[ToggleGameViewData('intrigue_window', GetPlayer.GetID)]"</c>
    /// with <c>down = "[IsGameViewOpen('intrigue_window')]"</c>. Those view names — 43 of them
    /// across every vanilla <c>.gui</c> — are registered in the engine. No file under
    /// <c>common/</c> defines them, and each arrives with its own C++ data context
    /// (<c>CharacterWindow</c>, <c>ActivityPlanner</c>, <c>TitleViewWindow</c>), so a mod cannot
    /// add one. A tab naming an unknown view resolves to nothing and logs nothing.
    ///
    /// So this drives a scripted_gui instead, which costs the two things a registered view would
    /// have given for free: the panel does not close when another view opens, and the engine does
    /// not remember its position. Everything else survives — the button is the same
    /// <c>widget_hud_main_tab</c> in the same column, its lit state is honest because
    /// <c>society_panel_toggle</c> and the panel's own X button write the same variable, and
    /// Escape closes it because <c>close_window</c> is an ordinary widget attribute rather than a
    /// privilege of engine views.
    ///
    /// ---- Why this is gated and the rest of the set is not ----
    ///
    /// Everything else about societies is hand-kept in <c>BaseFilesToCopy/Societies</c> and copied
    /// verbatim. This is the one piece that cannot be, because it edits a vanilla file. The
    /// consequence is worth knowing, and it got sharper when the fallback decision was deleted: a
    /// <c>--static-only --societies</c> run ships the panel but NOT this tab, because that mode
    /// never reaches this writer — and the panel now has no other door. Use <c>--gui-only</c> or a
    /// full run alongside it.
    /// </summary>
    private static void PatchHud(string modDir, string gameDir, bool societies, bool chronicle,
        bool wilderness)
    {
        // Always opened now: the debug panel's launcher rides in hud.gui on every map. The outliner
        // and notification feed are still only touched when a tab of ours needs them widened.
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "hud.gui");
        if (doc is null) return;

        // One open, one Ship, however many patches. hud.gui is the one vanilla file two unrelated
        // features both want, and opening it twice would silently mean the second writer shipping
        // over the first — both read from gameDir, so the loser's edits simply are not in the file.
        if (wilderness) AddColonyCounter(doc);
        DebugPanel.AddLauncher(modDir, doc);

        // The rest is the tab column, which the wilderness has no part in.
        if (societies || chronicle)
            AddPanelTabs(modDir, gameDir, doc, societies, chronicle);

        doc.Ship(modDir);
    }

    /// <summary>
    /// The tab column half of <see cref="PatchHud"/>: our tabs, the widened
    /// <c>IsRightWindowOpen</c> checks, and the two sibling HUD files that ask the same question.
    /// Patches <paramref name="doc"/> in place and leaves the shipping to its caller.
    /// </summary>
    private static void AddPanelTabs(string modDir, string gameDir, GuiDocument doc,
        bool societies, bool chronicle)
    {
        var player = GuiScope.Root("GetPlayer");
        var societyToggle = new ScriptedGui("society_panel_toggle", player);
        var societyOpen = new ScriptedGui("society_panel_window", player);

        // Under Intrigue, which is where a player looks for anything conspiratorial, and above
        // Factions. Anchored on the tab rather than on the vbox that holds it: the vbox is one of
        // several unnamed ones in this file and an anchor that cannot name itself is an anchor
        // that can drift onto the wrong match.
        //
        // Society first and then the chronicle, both after Intrigue, which puts the chronicle
        // directly under Intrigue and the society under that.
        // The society tab still asks a scripted_gui rooted on GetPlayer, which logs an error on
        // every frame without a player (see ChronicleWindow.IsOpen). It is gated behind the
        // prototype flag and has never shipped, so it is left as it is rather than half-fixed;
        // when the society graduates, its open state wants the same treatment.
        if (societies)
            doc.Widget("intrigue tab", "tab_intrigue").InsertAfter(MainTab(
                "tab_gen_society", "gfx/interface/skinned/hud_maintab/maintab_gen_society.dds",
                "SOCIETY_TAB_BUTTON", societyToggle.Execute(), societyOpen.IsShown(),
                // Members only, asked of the same scripted_gui that does the toggling — so a
                // non-member gets no tab rather than a tab onto an empty panel.
                visible: societyToggle.IsShown(), alsoClose: chronicle ? [ChronicleWindow.Close] : []));

        // The chronicle gets a group of its own at the very bottom of the column, below the
        // situations tab. Vanilla's column is unnamed vboxes — realm / court / decisions — parted
        // by a 15-high spacer carrying the small spike ornament, so "its own category" is one
        // more of each after the last group. The last group is found by what it holds, since the
        // vboxes have no names to anchor on, and the spacer is a clone of vanilla's own so the
        // ornament and its visibility gate stay whatever Paradox says they are.
        if (chronicle)
        {
            var lastGroup = doc.Find("last tab group",
                n => n.Key == "vbox" && n.Children.Any(c => c.Name == "tab_situation"));
            var spacer = doc.Find("tab group spacer",
                n => n.Key == "widget"
                  && n.Children.Any(c => c.Key == "icon"
                      && c.Field("texture")?.Contains("hud_spike_big") == true));

            var chronicleTab = MainTab(
                "tab_gen_chronicle", ChronicleWindow.IconPath, "GEN_CHRONICLE_TAB_BUTTON",
                ChronicleWindow.ToggleOpen, ChronicleWindow.IsOpen,
                visible: null, alsoClose: societies ? [societyOpen.Execute()] : []);

            // Two inserts after the same anchor, so the second lands between: group, spacer, ours.
            // No fallback placement: a missed anchor is reported by name and the file refuses to
            // ship, which is the house policy for every patch here.
            lastGroup.InsertAfter(GuiBuilder.VBox().Add(chronicleTab));
            if (spacer.Found) lastGroup.InsertAfter(spacer.Node!.Clone());
        }

        // At least one of the two is on — the early return above saw to that.
        var ours = (societies, chronicle) switch
        {
            (true, true) => GuiExpr.Or(ChronicleWindow.IsOpen, societyOpen.IsShown()),
            (true, false) => societyOpen.IsShown(),
            _ => ChronicleWindow.IsOpen,
        };

        // Everything vanilla hides for its own right-hand windows, hidden for ours too.
        Console.WriteLine("  gui: hud.gui — widened "
            + WidenRightWindowChecks(doc, ours) + " IsRightWindowOpen check(s)");

        PatchRightSidebarBackdrop(modDir, gameDir, ours);

        // The other two files that ask the same question. hud_notification_templates.gui is what
        // pushes the bottom-right message feed out of the way — a 630-wide `push_left` spacer
        // that appears when a right window is open, a `push_up` one that disappears, and the
        // feed's max_height halving — and hud_outliner.gui hides the outliner. Neither knew our
        // panels were windows, so both sat exactly where they were while the panel drew over
        // them (seen on screen, 2026-09-09). Same rewrite, same reason as hud.gui: every check in
        // the file, not the four somebody has noticed so far.
        foreach (string file in new[] { "hud_notification_templates.gui", "hud_outliner.gui" })
        {
            var other = GuiDocument.Open(gameDir, "gui", "gui", file);
            if (other is null) continue;

            Console.WriteLine($"  gui: {file} — widened "
                + WidenRightWindowChecks(other, ours) + " IsRightWindowOpen check(s)");

            other.Ship(modDir);
        }
    }

    // ===========================================================================================
    // The colony counter in the top-right resource bar
    // ===========================================================================================

    /// <summary>
    /// Puts <c>colonies / limit</c> in the top-right resource bar, beside the domain-limit number.
    ///
    /// <code>
    /// Related base files:
    ///   Wilderness/common/scripted_guis/00_wilderness_scripted_gui.txt   colony_limit_hud
    ///   Wilderness/common/game_concepts/00_wilderness_concepts.txt       gen_colony_limit
    ///   Wilderness/localization/english/wilderness_colonization_l_english.yml
    ///       game_concept_gen_colony_limit_count — the digits themselves
    ///   Wilderness/common/script_values/00_colonization_values.txt
    ///       wilderness_settlement_count, wilderness_settlement_limit
    ///   gfx/interface/icons/casus_bellis/county_expansion.dds (vanilla)  the icon
    /// </code>
    ///
    /// ---- Why this is a lodger in the domain cap and not a segment of its own ----
    ///
    /// The bar is an hbox of fixed-size <c>widget</c>s, each drawing one slice of a three-part
    /// skinned texture — <c>resource_panel_start</c>, then <c>_piece</c> per resource, then
    /// <c>_end</c> for the domain cap. A new resource looks like it should be a new
    /// <c>_piece</c>, and that is the tempting mistake: every segment is unconditional in vanilla,
    /// because an hbox gives an invisible child its space anyway, so a conditional segment either
    /// leaves a hole in the bar or widens the whole thing permanently for a mechanic most rulers
    /// never touch.
    ///
    /// So this goes inside the existing end cap, in the gap vanilla's centred domain number leaves
    /// — 112px holding about 65px of content. AGOT reached the same conclusion
    /// (<c>agot_hud_settlement_limit</c> inside <c>agot_hud_domain_limit</c>) and it is the
    /// strongest evidence the fit is real rather than arithmetic: that mod has shipped the same
    /// two numbers in the same cap for years.
    ///
    /// ---- Where AGOT's version and this one part company ----
    ///
    /// AGOT comments out vanilla's entire domain vbox and re-declares it, their own settlement
    /// number folded in. That works and costs them the domain widget: any change Paradox makes to
    /// it — a different tooltip, a new warning state — stops reaching them, silently, because
    /// their copy is what renders.
    ///
    /// This inserts one sibling before the domain hbox instead and touches nothing else, so the
    /// domain half stays whatever vanilla says it is. The anchor is the hbox holding
    /// <c>icon_domain.dds</c>, which occurs exactly once in the file; landing before it and after
    /// the leading <c>expand</c> centres the pair together, which is the same result AGOT gets by
    /// rebuilding the row.
    ///
    /// ---- The one vanilla field this does change, and why it has to ----
    ///
    /// <c>ignoreinvisible = yes</c> on the row. A box container reserves space for an invisible
    /// child unless told not to — hud.gui says so 27 times — so without it a ruler with no
    /// colonies would still have the domain number shoved off-centre by a widget they cannot see.
    /// The row's vanilla children are two <c>expand</c>s and the domain hbox, none of which is
    /// ever invisible, so the field changes nothing about vanilla's own layout.
    /// </summary>
    private static void AddColonyCounter(GuiDocument doc)
    {
        // The cap sits inside `hbox name = "military"`, whose datacontext is [GetPlayer]. That is
        // what puts `Character` in scope — for the scripted_gui below and, just as importantly,
        // for the `Character.MakeScope.ScriptValue` reads inside the loc key the text resolves to.
        var counter = new ScriptedGui("colony_limit_hud", GuiScope.Root("Character"));

        // Two nodes, one step apart, and the difference matters: `ignoreinvisible` belongs on the
        // ROW — the container that decides whether an invisible child costs space — while the
        // insertion goes before the domain hbox INSIDE it. Setting the field on the domain box
        // instead is a no-op that looks identical in the diff, because that box has no invisible
        // children of its own to ignore.
        //
        // `icon_domain.dds` occurs exactly once in hud.gui, so the row that holds the box that
        // holds it is unique too, and Unique will say so by name if that ever stops being true.
        var row = doc.Unique("domain limit row",
            n => n.IsBlock && n.Key == "hbox" && n.Children.Any(IsDomainBox));

        row.Set("ignoreinvisible", "yes");

        // ---- Two boxes, because the engine's `And` does not short-circuit ----
        //
        // A scripted_gui rooted on a character that does not exist logs "Scoped object of type
        // 'character' is not valid" every frame rather than merely evaluating false, and the HUD
        // is drawn with no player: observer mode, and between a death and the next heir. This was
        // once one box whose `visible` read `And( Not( IsObserver ), IsShown )` — which looks
        // guarded and is not, since both arguments are evaluated regardless. It logged 25,228
        // errors in one five-minute session (2026-09-26), two a frame, is_shown and is_valid.
        //
        // What does stop the question being asked is a HIDDEN PARENT: nothing under an invisible
        // widget is evaluated. So the guard is the outer box and uses no script at all —
        // `GetPlayer.IsValid`, the same gate vanilla's own hud.gui puts over its player-only
        // widgets, with AGOT's Not(IsObserver) kept beside it — and the scripted_gui lives only
        // on the inner box and its background. `ignoreinvisible` on the outer box lets it
        // collapse to nothing when a ruler has no colonies, the same job the row's does for it.
        doc.At("domain limit number", row.Node?.Children.First(IsDomainBox))
            .InsertBefore(GuiBuilder.HBox("gen_colony_limit")
            .Visible(GuiExpr.And(GuiExpr.Not(GuiExpr.Raw("IsObserver")), GuiExpr.Raw("GetPlayer.IsValid")))
            .IgnoreInvisible()
            .Add(GuiBuilder.HBox()
            .Visible(counter.IsShown())
            // ---- The fit, as arithmetic, because it is tight and nothing here can measure it ----
            //
            // The cap is 112 wide. Vanilla's domain box spends 5 + 25 (icon) + 5 (spacing) + about
            // 30 ("4/12" at fontsize 15, ~7.5px a glyph) + 5 = ~70 of it. That leaves ~42, and a
            // copy of vanilla's own spacing would want ~62 — over by twenty.
            //
            // So this is deliberately narrower than its neighbour: a 20px icon, 2px side margins
            // and 3px spacing put it at ~48, for a pair of ~118. That is AGOT's geometry rather
            // than vanilla's, and the reason to trust it is that AGOT ships the same two numbers
            // in the same 112px cap and has for years — so a handful of pixels past the nominal
            // width is evidently absorbed by the end cap's own transparent shoulder rather than
            // clipped.
            //
            // "Evidently" is doing work in that sentence: this is the one part of the feature an
            // offline check cannot settle, and the numbers are here so that a look in game has
            // something to disagree with. If the pair reads cramped or the domain digits lose
            // their last character, the icon and these two margins are the knobs.
            .Margin(2, 5)
            .Spacing(3)
            // Over the cap. Status_Bad is the template vanilla uses two widgets along for exactly
            // this — domain size over domain limit — so the two warnings match without a colour
            // being chosen here. Nothing is hidden or disabled by it: the bar reports, the Settle
            // button is what refuses, and can_hold_another_colony_trigger is the single rule both
            // of them read.
            .Add(GuiBuilder.Background()
                .Visible(counter.IsValid())
                .Using("Status_Bad")
                .MarginBottom(-3))
            // The purple claim flag The Wilds' frontiers already wear (FrontierWriter), so the
            // counter reads as the same mechanic. Full-colour art: every holding_types_tab icon,
            // settlement_holding.dds included, is black on alpha and drew as a black blot here.
            .Add(GuiBuilder.Icon()
                .Texture("gfx/interface/icons/casus_bellis/county_expansion.dds")
                .Size(20, 20))
            // A game concept alias, not a datafunction — `[treasury_i]` in this same file is the
            // vanilla precedent for the spelling, and a `.gui` `text` resolves both. The digits
            // live in the .yml, which is what gets the concept's tooltip for free: nothing else
            // can explain a bare "3/4" in the top bar, and the domain number beside it has
            // `Character.GetDomainLimitTooltip` for exactly the same reason. See the header of
            // 00_wilderness_concepts.txt.
            //
            // Shaped after the domain number beside it: same align, same margin, same max_width.
            .Add(GuiBuilder.TextSingle("value")
                .Text("[gen_colony_limit_count]")
                .Align("nobaseline")
                .MarginBottom(1)
                .MaxWidth(110)))
            .Node);
    }

    /// <summary>Vanilla's domain-size-over-domain-limit box, found by the icon it draws.</summary>
    private static bool IsDomainBox(GuiNode node)
        => node.IsBlock && node.Key == "hbox"
           && node.Children.Any(c => c.IsBlock && c.Key == "icon"
               && c.Field("texture")?.Contains("icon_domain.dds") == true);

    /// <summary>
    /// Lets vanilla's right-hand backdrop appear for the society panel as well as for its own
    /// windows — the dark strip that runs the full height of the screen under the tab column.
    ///
    /// <code>
    /// Related base files:
    ///   Societies/common/scripted_guis/00_society_panel_guis.txt   society_panel_window
    ///   Societies/gui/gen_society_panel.gui                        the panel it backs
    /// </code>
    ///
    /// The panel showed bare map down its right-hand edge where every other right-side window has
    /// a shoulder, and the reason is structural rather than a matter of pixels. Vanilla's main-tab
    /// windows do not draw that strip themselves; <c>sidebar_background_right</c> in
    /// <c>hud_sidebars.gui</c> does, as a 60-wide, full-height widget of stacked
    /// <c>Background_Area_Dark</c> and <c>Mask_Rough_Edges</c> backgrounds. It is gated on
    ///
    /// <code>
    ///   visible = "[And( IsRightWindowOpen, Not( IsGameViewOpen('struggle') ) )]"
    /// </code>
    ///
    /// and <c>IsRightWindowOpen</c> is true only for a registered game view, so it never appeared
    /// for us.
    ///
    /// Widening that condition beats reimplementing it. The alternative was copying sixty lines of
    /// layered masks and pattern textures into our own file, where they would drift from vanilla's
    /// on the next art pass; this way the strip stays whatever Paradox says it is and the edit is
    /// one term. The <c>struggle</c> exclusion is preserved untouched — that window supplies its
    /// own and would double up.
    ///
    /// ---- This was written once, reverted, and restored, which is worth recording ----
    ///
    /// The first attempt looked like it did nothing, and it was withdrawn as a wrong guess. It was
    /// not wrong; it was early. At that point the panel had no layer declared anywhere and was
    /// drawing ABOVE the HUD, so the strip rendered correctly and was then covered by the very
    /// window it was meant to sit beside. Only once <c>layer = windows_layer</c> moved onto the
    /// panel's host — putting it under the HUD, where vanilla's windows live — could the strip be
    /// seen at all. A patch that is invisible because of draw order looks exactly like a patch that
    /// does not work.
    /// </summary>
    /// <summary>
    /// Rewrites every <c>IsRightWindowOpen</c> in a document to
    /// <c>Or( IsRightWindowOpen, &lt;the society panel is open&gt; )</c>, and returns how many it
    /// changed.
    ///
    /// This is the general form of a problem that kept arriving one widget at a time — the tab
    /// column's own background plates showing through the panel, the outliner sitting on top of
    /// it, the map-mode row drawing over the shoulder. Each looked like its own bug and each had
    /// the same cause: vanilla hides that widget when a right-hand window opens, asks
    /// <c>IsRightWindowOpen</c> to find out, and that datafunction is true only for a registered
    /// game view. Our panel is not one and never can be, so every one of those widgets stayed up.
    ///
    /// Patching them individually was the wrong shape of fix — three anonymous <c>background</c>
    /// blocks inside <c>main_tabs</c> have no names to anchor on, and the list was never going to
    /// be complete, because the next one only shows up when somebody notices it in a screenshot.
    /// Rewriting the question instead covers all of them at once, including the ones nobody has
    /// looked at yet, and keeps saying whatever Paradox's own condition says around it.
    ///
    /// Safe against the obvious objection: the substituted expression contains no
    /// <c>IsRightWindowOpen</c> of its own, so this cannot nest into itself. And it deliberately
    /// rewrites POSITIVE uses too — <c>hud_notification_templates.gui</c> shrinks a panel's
    /// max_height when a right window is open, which our panel should also do.
    /// </summary>
    private static int WidenRightWindowChecks(GuiDocument doc, GuiExpr oursOpen)
    {
        string ours = oursOpen.Inner;
        int changed = 0;

        foreach (var node in doc.Nodes())
        {
            if (node.IsBlock || node.Value is null) continue;
            if (!node.Value.Contains("IsRightWindowOpen")) continue;

            node.SetValue(node.Value.Replace(
                "IsRightWindowOpen", $"Or( IsRightWindowOpen, {ours} )"));

            changed++;
        }

        return changed;
    }

    private static void PatchRightSidebarBackdrop(string modDir, string gameDir, GuiExpr oursOpen)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "hud_sidebars.gui");
        if (doc is null) return;

        doc.Widget("right sidebar backdrop", "sidebar_background_right")
            .Set("visible", GuiExpr.Raw(
                "And( Or( IsRightWindowOpen, " + oursOpen.Inner + " ), "
                + "Not( IsGameViewOpen('struggle') ) )"));

        // NO layer override. Two were tried — `windows_layer`, then `top` — because HUD pieces
        // were drawing in front of the strip, and both were treating a symptom.
        //
        // The strip was fighting the panel's own `using = Window_Background`, which drew a second
        // frame on a higher layer over the top of this one. With the panel a transparent shell, as
        // vanilla's main-tab windows are, this widget is the only frame there is and vanilla's own
        // `bottom_bottom` is the correct layer for it — the same layer it uses for intrigue and
        // council, which do not have this problem.

        doc.Ship(modDir);
    }

    /// <summary>
    /// One tab, built as vanilla builds its own: a <c>widget_hud_main_tab</c> whose entire content
    /// is a <c>blockoverride</c> of the <c>maintab_button</c> block the template declares.
    ///
    /// The <c>visible</c> sits on the widget and the rest inside the override, matching
    /// <c>tab_council</c> and <c>tab_factions</c> — those put their own visibility on the outside
    /// too, because the template's block is the button and the widget is whether there is a button.
    /// </summary>
    private static GuiNode MainTab(string name, string icon, string tooltip,
        GuiExpr toggle, GuiExpr open, GuiExpr? visible, GuiExpr[] alsoClose)
    {
        var button = GuiBuilder.BlockOverride("maintab_button")
            .Quoted("texture", icon);

        // Close whatever else is occupying the right-hand slot, then open ours.
        //
        // The engine makes its own views mutually exclusive, and our panel is not one of them —
        // it cannot be, because the 43 view names are registered in C++ and nothing under common/
        // adds to them. Left alone, clicking the society tab while Decisions is up leaves both on
        // screen overlapping, which is the one way this reads as bolted on rather than built in.
        //
        // `CloseGameView( 'name' )` is the way back. It is an ordinary datafunction vanilla calls
        // in a dozen places, it takes a view name, and closing a view that is not open is a no-op
        // — so this is a list of "not this one too", not a state machine.
        //
        // A widget may carry several `onclick` lines and all of them fire, which is what makes
        // this possible at all: the tab does not have to choose between closing and opening.
        //
        // The list is exactly the views the tab column itself opens, read out of hud.gui rather
        // than guessed, plus the ones reachable from the same column further down. Views that
        // live elsewhere on screen are deliberately absent: closing the outliner or a tooltip
        // because somebody looked at the society would be worse than the overlap.
        foreach (string view in RightHandViews)
            button.OnClick($"[CloseGameView( '{view}' )]");

        // And our own other panels, which CloseGameView cannot reach. Each entry is that panel's
        // close action, a no-op when it is not open, so this is the same "not this one too" as
        // the list above.
        foreach (var other in alsoClose)
            button.OnClick(other);

        button
            .OnClick(toggle)
            .Tooltip(tooltip)
            // Lit while the panel is up. Reads the panel's own open state rather than a state of
            // its own, so the X button and Escape both leave it correct.
            .Quoted("down", open.ToString());

        var tab = GuiBuilder.Of("widget_hud_main_tab").Name(name);
        if (visible is not null) tab.Visible(visible);

        return tab.Gap().Add(button);
    }

    /// <summary>
    /// The game views that share the right-hand slot with the society panel.
    ///
    /// Taken from the <c>ToggleGameView</c> and <c>ToggleGameViewData</c> calls in vanilla's own
    /// <c>hud.gui</c>, which is the only honest source for "what the tab column opens" — the set
    /// is not documented anywhere and guessing it would mean either missing one, and leaving a
    /// window overlapping ours, or naming a view that does not exist.
    ///
    /// The last four were added on 2026-09-30 after checking each window's own anchor, not just
    /// that hud.gui opens it: the ledger (1.19; top|right, 745 wide, 89% tall, missed when this
    /// list was first read), and from 1.20 the College of Cardinals (top|right, main-tab size),
    /// Personal Beliefs (a 1110-wide window centred over the right-hand slot) and the decision
    /// detail pop-out (top|right beside Decisions, which may outlive Decisions being closed).
    /// Views 1.20's HUD opens that draw elsewhere stay off: faith and culture_window (the new
    /// Alt+T/Alt+R buttons) are left-sidebar windows, and the holy war, lineage and focus
    /// windows are centred popups.
    /// </summary>
    private static readonly string[] RightHandViews =
    [
        "my_realm", "military", "council_window", "court_window", "intrigue_window",
        "factions_window", "decisions", "activity_list_window", "situations",
        "government_administration", "manage_tax_slots", "domicile", "struggle", "diarchy",
        "legends", "epidemics", "task_contract", "house_aspiration_window",
        "ledger", "cardinals_window", "personal_beliefs_window", "decision_detail",
    ];

    // ===========================================================================================
    // The county window
    // ===========================================================================================

    /// <summary>
    /// Empties the county window for unclaimed land, and gives it the frontier actions.
    ///
    /// Two kinds of edit, and the difference between them is worth keeping visible. A widget that
    /// already carries a <c>visible</c> gets the wilderness condition folded into it with
    /// <c>And</c>, leaving vanilla in charge of every other reason it might hide. A widget with
    /// none gets one written for it, which makes this project responsible for that widget's whole
    /// visibility from then on. The first is cheap; the second is a commitment.
    ///
    /// <code>
    /// Related base files:
    ///   Wilderness/common/scripted_guis/00_wilderness_scripted_gui.txt      every gate below
    ///   Wilderness/common/character_interactions/00_colonization_interactions.txt  the promotions
    ///   Wilderness/common/activities/activity_types/00_oversee_colony_activity.txt oversee opens it
    ///   Wilderness/localization/english/wilderness_colonization_l_english.yml      the button text
    /// </code>
    /// </summary>
    private static void PatchCountyView(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "window_county_view.gui");
        if (doc is null) return;

        var scope = GuiScope.Root("HoldingView.GetProvince");
        var wilderness = new ScriptedGui("wilderness_county", scope);

        // A county that has been settled but has no holding yet. The move-capital button and the
        // build-holding prompt are wrong there for a different reason than in raw wilderness, so
        // they hang off their own question.
        var unfinished = new ScriptedGui("wilderness_unfinished_county", scope);

        doc.Widget("holder", "holder_info")
           .AndVisible(wilderness.IsHidden());
        doc.Widget("move-capital button", "set_realm_capital_button")
           .AndVisible(unfinished.IsHidden());
        doc.Widget("holding taxes", "tutorial_highlight_holding_view_taxes_box")
           .AndVisible(wilderness.IsHidden());
        doc.Widget("holding loot", "tutorial_highlight_holding_view_loot_box")
           .AndVisible(wilderness.IsHidden());

        doc.NameField("stats", "county_stats").InsertVisible(wilderness.IsHidden());
        doc.NameField("modifiers", "county_modifiers_grid").InsertVisible(wilderness.IsHidden());
        doc.NameField("build-holding prompt", "construct_holding").InsertVisible(unfinished.IsHidden());

        // CK3 1.21 districts. Every province gets a resource district slot and a row of regular
        // district slots, but wilderness_holding and settlement_holding list no `districts` and the
        // wilderness dummy cannot build at all, so those slots are permanently empty — "Empty
        // District Slot" on every unsettled county. Both holdings carry the `gen_no_districts`
        // parameter (common/holdings/00_wilderness_holdings.txt); asking the holding type rather
        // than a scripted_gui keeps this one engine read with no scope to get wrong. The holding
        // district itself — where the obstacles stand — is a separate widget and stays.
        var hasDistricts = GuiExpr.Not(GuiExpr.Raw("HoldingView.GetHolding.GetType.HasParameter( 'gen_no_districts' )"));
        doc.Widget("resource district slot", "resource_district").AndVisible(hasDistricts);
        doc.NameField("regular district slots", "regular_districts_tutorial_uses_this").InsertVisible(hasDistricts);

        doc.NameField("settle button", "county_info").InsertBefore(FrontierActions(wilderness));

        doc.Ship(modDir);
    }

    /// <summary>
    /// The column of frontier actions: settle, oversee, go home, and the three promotions.
    ///
    /// Every button asks the same question it acts on, so a button is on screen exactly when
    /// pressing it would do something. That is worth stating because the failure is silent: a
    /// scripted_gui asked in a scope it does not expect evaluates false rather than erroring, so a
    /// button whose <c>visible</c> and <c>onclick</c> disagree simply goes quiet. Wiring all four
    /// properties from one object is what makes them unable to disagree.
    /// </summary>
    private static GuiNode FrontierActions(ScriptedGui wilderness)
    {
        // Not the same scope the window's own widgets use: the wilderness scripted_guis want the
        // player as root with the province beside it, which is the shape their effects expect.
        var scope = GuiScope.Root("GetPlayer").With("wilderness", "HoldingView.GetProvince");

        var player = GuiExpr.Raw("GetPlayer.IsValid");
        var settle = new ScriptedGui("wilderness_settle", scope);
        var oversee = new ScriptedGui("wilderness_oversee", scope);
        var returnHome = new ScriptedGui("wilderness_return_home", scope);

        return GuiBuilder.VBox("wilderness_buttons")
            .ExpandingH()
            .Margin(5, 10)
            .Spacing(4)
            .Gap().Visible(player)
            .Gap().Add(
                // The only one that also asks whether this is wilderness at all. The others sit
                // behind scripted_guis that already imply it.
                Action("wilderness_settle_button", "WILDERNESS_SETTLE_BUTTON")
                    .Gap().Visible(GuiExpr.And(player, wilderness.IsShown(), settle.IsShown()))
                    .Usable(settle, player)
                    .Tip(settle)
                    .Runs(settle),

                Action("wilderness_oversee_button", "WILDERNESS_OVERSEE_BUTTON")
                    .Gap().Shown(oversee, player)
                    .Usable(oversee, player)
                    .Tip(oversee)
                    // Opens the activity window rather than executing the scripted_gui it asks
                    // about: the scripted_gui is the gate, the activity is the thing.
                    .OnClick(GuiExpr.Raw(
                        "ToggleGameViewData( 'activity_list_detail_host_window', "
                        + "GetActivityType( 'activity_oversee_colony' ).Self )")),

                Action("wilderness_return_home_button", "WILDERNESS_RETURN_HOME_BUTTON")
                    .Gap().Bind(returnHome, player),

                Promotion("wilderness_promote_button",
                    "WILDERNESS_PROMOTE_BUTTON", "promote_colony_interaction"),
                Promotion("wilderness_promote_city_button",
                    "WILDERNESS_PROMOTE_CITY_BUTTON", "promote_colony_to_city_interaction"),
                Promotion("wilderness_promote_temple_button",
                    "WILDERNESS_PROMOTE_TEMPLE_BUTTON", "promote_colony_to_temple_interaction"));

    }

    private static GuiBuilder Action(string name, string text)
        => GuiBuilder.ButtonStandard(name).Gapped().Size(280, 40).Text(text);

    /// <summary>
    /// A promotion button, which goes through a player interaction rather than a scripted_gui.
    ///
    /// The county title has to be in the datacontext, because all four of the interaction functions
    /// aim at <c>Title.Self</c>. Without it every one of them quietly answers no and the button
    /// never appears — the same silent failure as a mismatched scope, from the other direction.
    /// </summary>
    private static GuiBuilder Promotion(string name, string text, string interaction)
        => Action(name, text)
            .DataContext("[HoldingView.GetCountyTitle]")
            .Gap().Bind(new TitleInteraction(interaction));

    // ===========================================================================================
    // The character window
    // ===========================================================================================

    /// <summary>
    /// Empties the character window for the wilderness dummy and puts a closable placeholder over it.
    ///
    /// <code>
    /// Related base files:
    ///   Wilderness/common/scripted_guis/00_wilderness_scripted_gui.txt   wilderness_holder
    ///   Wilderness/localization/english/wilderness_colonist_l_english.yml the placeholder's text
    ///   Wilderness/gfx/portraits/portrait_modifiers/                     the no_portrait morph
    /// </code>
    ///
    /// That last one is why there is no portrait edit here: the dummy renders as nothing at the
    /// MODEL level, which costs no override of vanilla's 3,300-line portraits.gui.
    /// </summary>
    private static void PatchCharacterWindow(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "window_character.gui");
        if (doc is null) return;

        var wilderness = new ScriptedGui("wilderness_holder",
            GuiScope.Root("CharacterWindow.GetCharacter"));

        doc.NameField("window body", "main_content").InsertVisible(wilderness.IsHidden());

        // The placeholder goes in at the window root, above vanilla's first `using`. Root level is
        // the shape the title lore panel and the colony widget also use: a standalone `window` is
        // only instantiated if the engine knows about it, and there is no way to register a new
        // game view from script.
        doc.Leaf("placeholder", "using", "Window_Size_Sidebar")
           .InsertBefore(Placeholder("WILDERNESS_HOLDER_WINDOW", wilderness,
               "[CharacterWindow.Close]"));

        doc.Ship(modDir);
    }

    /// <summary>
    /// What the wilderness dummy's window shows instead of a character: one line of text, and a way
    /// out.
    ///
    /// The close button takes every close call the window has, because a window closed halfway
    /// leaves its sub-panels floating over the map.
    /// </summary>
    private static GuiNode Placeholder(string text, ScriptedGui shown, params string[] onclick)
        => GuiBuilder.Widget("wilderness_placeholder")
            .Visible(shown.IsShown())
            .Size("100%", "100%")
            .Gap().Add(
                GuiBuilder.ButtonClose()
                    .ParentAnchor("top|right")
                    .Position(-18, 18)
                    .Size(30, 30)
                    .Shortcut("close_window")
                    .Add(onclick.Select(call => GuiNode.Leaf("onclick", GuiNode.Quote(call)))),

                GuiBuilder.TextMulti("wilderness_placeholder_text").Gapped()
                    .ParentAnchor("center")
                    .AutoResize()
                    .MaxWidth(320)
                    .Align("center")
                    .Text(text));

    // ===========================================================================================
    // The artifact details window
    // ===========================================================================================

    /// <summary>
    /// Adds a "show this artifact on my portrait" toggle to vanilla's artifact details window.
    ///
    /// The button is spliced in beside vanilla's own <c>reforge</c>, which puts it inside an
    /// <c>hbox</c> already gated on <c>[Artifact.GetOwner.IsLocalPlayer]</c> — so it inherits the
    /// right visibility without this project taking responsibility for it.
    ///
    /// A <c>.gui</c> cannot write a variable, so the click lands in a scripted_gui
    /// (<c>gen_artifact_portrait_toggle</c>) and the *state* is read back from a second one
    /// (<c>gen_artifact_portrait_hidden</c>) whose only job is to answer the question. Both take
    /// <c>Artifact.MakeScope</c>, which was confirmed against a <c>dump_data_types</c> dump rather
    /// than assumed — there is no vanilla gui file that scopes a scripted_gui to an artifact, and a
    /// wrong datafunction name fails silently past ck3-tiger.
    ///
    /// Offered on every artifact, not just weapons. The variable it sets is read only by the weapon
    /// idle items in <c>zz_procedural_weapon_idle.txt</c>, so on a crown or a book the toggle is
    /// simply inert — which is cheaper and less surprising than a button that appears and vanishes
    /// depending on what the artifact happens to be.
    /// </summary>
    private static void PatchArtifactDetailsWindow(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "window_artifact_details.gui");
        if (doc is null) return;

        var scope = GuiScope.Root("Artifact");
        var toggle = new ScriptedGui("gen_artifact_portrait_toggle", scope);
        var hidden = new ScriptedGui("gen_artifact_portrait_hidden", scope);

        doc.Widget("reforge button", "reforge").InsertAfter(PortraitToggle(toggle, hidden));

        doc.Ship(modDir);
    }

    /// <summary>
    /// The toggle itself: one round button carrying two mutually exclusive icons.
    ///
    /// Two icons rather than one that changes texture, because a <c>.gui</c> picks between widgets
    /// with <c>visible</c> far more readably than it picks between textures, and the pair reads as
    /// what it is — the crossed-out icon is exactly the state the query scripted_gui reports.
    /// </summary>
    private static GuiNode PortraitToggle(ScriptedGui toggle, ScriptedGui hidden)
        => GuiBuilder.Of("button_round", "gen_artifact_portrait_toggle")
            .Size(30, 30)
            .OnClick(toggle.Execute())
            .Tooltip(GuiExpr.Raw("[SelectLocalization( " + hidden.IsShown().ToString().Trim('[', ']')
                + ", 'GEN_ARTIFACT_PORTRAIT_HIDDEN_DESC', 'GEN_ARTIFACT_PORTRAIT_SHOWN_DESC' )]"))
            .Add(
                GuiBuilder.Of("button_icon_highlight", "gen_artifact_portrait_on")
                    .Visible(hidden.IsHidden())
                    .ParentAnchor("center")
                    .Size(20, 20)
                    .Texture("gfx/interface/icons/flat_icons/knight.dds"),

                GuiBuilder.Of("button_icon_highlight", "gen_artifact_portrait_off")
                    .Visible(hidden.IsShown())
                    .ParentAnchor("center")
                    .Size(20, 20)
                    .Texture("gfx/interface/icons/flat_icons/hide_ui.dds"));

    // ===========================================================================================
    // The inventory window
    // ===========================================================================================

    /// <summary>
    /// Hangs a portrait panel off the left edge of the inventory window, showing the whole character
    /// rather than the bust every other portrait in the game shows.
    ///
    /// The inventory is the one window whose entire subject is what a character is wearing, and
    /// vanilla answers it with a static silhouette — <c>character_paperdoll.dds</c> — ringed by slot
    /// icons. Nothing on that panel is the character. A crown they have equipped is being drawn on
    /// their head by the portrait system already, and is shown here as a picture of a crown.
    ///
    /// A first attempt put the render behind the slots, in place of the silhouette. It worked, and
    /// it was wrong: those slots are anchored to sit over a diagram, so the crown slot lands on the
    /// character's face and the armor slot on their chest. The character is the subject and wants a
    /// frame of their own — so vanilla's column is left exactly as Paradox wrote it, and the
    /// portrait becomes a panel beside the window.
    ///
    /// ---- Why an icon and not a portrait widget ----
    ///
    /// Not <c>portrait_body_large</c>, which is what a panel like this would normally reach for.
    /// That type renders through <c>camera_body</c> and masks itself with
    /// <c>portrait_mask_body.dds</c>, and between them the character fades out around the hips — a
    /// bust, which is the one thing this panel must not be.
    ///
    /// Vanilla does have a full-body shot, in the ruler designer's <c>full_body</c> view, and it is
    /// not a portrait widget at all: a plain <c>icon</c> carrying a portrait texture rendered through
    /// <c>camera_ruler_designer</c>, with no mask over it. That camera is <c>camera_body</c> pulled
    /// back from a radius of 335 to 390 and aimed lower, at -32 rather than -22. What follows is
    /// that recipe.
    ///
    /// The camera is ours rather than vanilla's, though, and only because vanilla has none that
    /// fits: of every front-on camera it ships, exactly four sit between radius 300 and 420, and
    /// none of them is both closer than the ruler designer's and aimed low enough to keep a pair of
    /// feet in frame. So <c>gen_camera_inventory_body</c> is <c>camera_ruler_designer</c> with two
    /// numbers moved — radius 390 to 355 for the zoom, and <c>look_at</c> -32 to -38 so the zoom
    /// crops headroom instead of ankles. Both are documented where they live, which is the one file
    /// this feature needs beyond the <c>.gui</c>.
    ///
    /// The icon's 260x440 is not a guess either. It is the ruler designer's 650x1100 to three
    /// decimal places, and the ratio is the framing: the texture is rendered at whatever
    /// <c>PdxGetWidgetScreenSize</c> reports, so the camera fits the body to the shape it is handed
    /// and a wider box crops the legs off again.
    ///
    /// The animation asked for is <c>idle</c>, which is the key
    /// <c>zz_procedural_weapon_idle.txt</c> replaces — so an equipped weapon is in the character's
    /// hand here for the same reason it is in their hand on the map.
    ///
    /// ---- Escaping the window ----
    ///
    /// A child draws outside its window only when the child asks and the window allows, so
    /// <c>allow_outside</c> is set in both places. That is <c>window_domicile.gui</c>'s pattern for
    /// the bookmark tabs down its left edge; the inventory window has simply never had a reason to
    /// permit it before.
    ///
    /// <code>
    /// Related base files:
    ///   Core/gfx/portraits/cameras/zz_gen_portrait_cameras.txt   gen_camera_inventory_body,
    ///                                                             gen_camera_inventory_body_wide
    ///   Core/common/scripted_guis/00_gen_inventory_pose_guis.txt  gen_inventory_wide_pose
    ///   Core/gfx/portraits/portrait_animations/zz_procedural_weapon_idle.txt
    ///                                                             pmg_hold_spear_idle, whose
    ///                                                             trigger the query above copies
    ///
    /// No scripted_gui, no variable and no localisation: the panel's one string is the
    /// character's own name, read live.
    ///
    /// Related generated files, written elsewhere:
    ///   Core/gfx/portraits/portrait_animations/zz_procedural_weapon_idle.txt   the weapon in hand
    /// </code>
    ///
    /// The geometry below is pure <c>.gui</c> and so answers to the console's <c>reload gui</c>,
    /// tunable against a running game. The camera does not: it is read at game start, so a change
    /// to the zoom costs a full run and a restart where a change to the frame costs neither.
    /// </summary>
    /// <summary>
    /// Hides the Silk Road window's link to the Dynastic Cycle when that situation does not exist.
    ///
    /// Vanilla's window carries a button bound to <c>GetSituation('dynastic_cycle')</c>, All
    /// Under Heaven's China situation, which its history starts on every vanilla map and which a
    /// generated map does not have. Bound to nothing, the button drew with an empty name and an
    /// empty icon path, and clicking it asked the engine to open a window with no name — an
    /// access violation, reproduced 2026-09-02. The vanilla block has no <c>visible</c> of its
    /// own, so one is inserted rather than narrowed.
    /// </summary>
    private static void PatchSilkRoadWindow(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "window_silk_road.gui");
        if (doc is null) return;

        doc.Unique("silk road window dynastic cycle link",
                n => !n.IsBlock && n.Key == "datacontext"
                     && n.Value is not null && n.Value.Contains("GetSituation('dynastic_cycle')"))
            .InsertVisible(GuiExpr.Raw("Situation.IsValid"));

        doc.Ship(modDir);
    }

    /// <summary>
    /// Hides the shared situation window's "Ends:" line for the Wilds situation, puts the current
    /// era's art behind the selected frontier, and switches the map to the situation map mode
    /// while The Wilds is open.
    ///
    /// <code>
    /// Related base files:
    ///   Emit/Situations/FrontierWriter.cs   writes common/situation/situations/gen_the_wilds.txt
    /// </code>
    ///
    /// The line is <c>SITUATION_CURRENT_PHASE_ENDS</c>, drawn with no <c>visible</c> of its own,
    /// and it reads <c>SituationPhase.GetEndDate</c>. A phase with no <c>max_duration</c> has no
    /// end date, and the engine renders the empty one as <em>1st of January, 2 BC</em> — observed
    /// in game, logged nowhere.
    ///
    /// Every vanilla situation drawn by this window gives all of its phases a duration, so vanilla
    /// never sees it. The Wilds deliberately gives none: a frontier's era turns on catalyst points,
    /// the way the Dynastic Cycle's does, and a wall-clock timer on top of that would move an era
    /// for no reason a player could see. The Dynastic Cycle gets away with duration-less phases
    /// because it ships its own window; ours uses the shared one, so the line is hidden here.
    ///
    /// Narrowed to our own situation by comparing the type, so every other situation drawn by this
    /// window — natural disasters above all — keeps its end date. Gated on the wilderness set
    /// shipping at all, because <c>GetSituationType('the_wilds')</c> names a database key that
    /// only exists when it does.
    /// </summary>
    private static void PatchSituationWindow(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "window_situation.gui");
        if (doc is null) return;

        // `Situation` is in the datacontext throughout: the window's root sets it from
        // SituationWindow.GetSituation, and the blocks between only add contexts of their own.
        var isOurs = GuiExpr.Raw(
            $"ObjectsEqual( Situation.GetType.Self, GetSituationType('{FrontierWriter.TypeKey}').Self )");

        doc.Unique("situation window phase end date",
                n => !n.IsBlock && n.Key == "text"
                     && n.Value is not null && n.Value.Contains("SITUATION_CURRENT_PHASE_ENDS"))
            // GuiExpr.Not, NOT string interpolation. `GuiExpr.ToString()` wraps its body in the
            // square brackets a .gui datafunction needs, so interpolating one into a raw string
            // nests them — `[Not( [ObjectsEqual( … )] )]` — and the whole `visible` stops parsing.
            // The combinators compose on `.Inner`, which is the unwrapped body, and are the only
            // safe way to build one expression out of another.
            .InsertVisible(GuiExpr.Not(isOurs));

        // ---- The era's art behind the selected frontier's panel ----
        //
        // The generic situation window draws NO illustration anywhere. `Situation.GetIllustration`
        // is read once, in window_situation_list.gui, for the tab list; a phase's illustration is
        // read only by the two DLC windows and by a block in window_county_view.gui hardcoded to
        // `the_great_steppe` and gated on County.UsesCountyFertility, which no frontier county
        // has. So the four phase illustrations the situation ships were, until this, drawn nowhere
        // at all — the window was text and 40px icons and nothing else.
        //
        // This puts the CURRENT phase's art behind the panel that already shows the player's
        // participant group and its effects, so selecting a frontier in the left-hand list changes
        // the picture, and a frontier whose era turns looks different the next time it is opened.
        // Copied in shape from window_county_view.gui's steppe block — centercrop, rough edges, a
        // horizontal fade so the art dies out under the text rather than boxing it.
        //
        // The anchor is the vbox carrying `min_height = 75`, which is unique in the file, and it
        // sits inside `current_sub_region` — whose two datacontext lines put SituationSubRegion
        // and then SituationPhase in scope, which is what makes the bare
        // `SituationPhase.GetType.GetIllustration` resolve. That exact spelling has precedent in
        // window_tgp_dynastic_cycle.gui; per the datafunction traps note, a NAME that does not
        // exist fails silently and past tiger, so none here is invented.
        //
        // Appended rather than inserted first, and gated hard. `background` blocks stack in
        // declaration order, so landing after vanilla's `using = Background_Area` puts the art over
        // the flat panel and still under the text. The `visible` is not decoration: this file is
        // shared by every situation on the generic window — the five nomad extras and the natural
        // disasters — and an ungated illustration would repaint all of them.
        //
        // alpha 0.45 rather than the county view's 0.6: that panel is a header with room to
        // breathe and this one is 75px with effect lines over it. It is one number if it reads too
        // strong in game.
        doc.Unique("situation window selected sub-region panel",
                n => n.IsBlock && n.Key == "vbox"
                     && n.Children.Any(c => !c.IsBlock && c.Key == "min_height" && c.Value == "75"))
            .Append(GuiBuilder.Of("background")
                .Visible(isOurs)
                .Texture("[SituationPhase.GetType.GetIllustration]")
                .FitType("centercrop")
                .Alpha("0.45")
                .Using("Mask_Rough_Edges")
                .ModifyTexture("gfx/interface/component_masks/mask_fade_horizontal.dds", "alphamultiply")
                .Node);

        // ---- The frontiers on the map while the window is open ----
        //
        // `map_mode = sub_regions` in the situation type only says how the `situation` map mode
        // colours this situation; nothing turns that map mode on. The generic window never does.
        // Vanilla reaches it only from the Great Steppe's own window, which carries a mini map-mode
        // bar with a `GetMapMode( 'situation' )` button, and the Silk Road and Dynastic Cycle
        // windows switch on their `_show` / `_hide` states. Opening The Wilds therefore changed
        // nothing on the map (seen in game 2026-09-30).
        //
        // This does both: the same bar the steppe window has (situation + realms), and a switch
        // when the window opens.
        //
        // The switch sits on the WINDOW's `_show`, where the Dynastic Cycle and Silk Road put
        // theirs. The first try put it on the bar's own `_show` (the bar is `visible`-gated, the
        // way the chariot race widget gets a `_show`), and in game the map still opened on Realms
        // (2026-09-30). A child's state fires when the Situation datacontext arrives, which is
        // before the engine's own view-open map-mode reset, and the window's fires after it.
        // The root states are shared by every situation on this window (the nomad extras, the
        // natural disasters), so the key is chosen with Select_CString, which vanilla uses for the
        // same job in its character window. Every other situation "switches" to the mode already
        // up, which does nothing. The bar's `_hide` still resets to Realms when the player moves
        // from The Wilds to another situation without closing the window.
        var root = doc.Widget("situation window root", "window_situation");

        GuiNode? RootState(string name) => root.Node?.Children.FirstOrDefault(c =>
            c.IsBlock && c.Key == "state"
            && c.Children.Any(k => !k.IsBlock && k.Key == "name" && k.Value == name));

        GuiNode SwitchTo(string ours) => GuiNode.Leaf("on_start", GuiExpr.Raw(
            $"SetMapMode( Select_CString( {isOurs.Inner}, '{ours}', GetCurrentMapMode.GetKey ) )").Quoted);

        doc.At("situation window show state", RootState("_show")).Append(SwitchTo("situation"));
        doc.At("situation window hide state", RootState("_hide")).Append(SwitchTo("realms"));

        root.Append(GuiBuilder.Of("mini_map_mode", "gen_wilds_mini_map_mode")
                .Visible(isOurs)
                .ParentAnchor("bottom|left")
                .Field("widgetanchor", "bottom|right")
                .Position(-250, -25)
                .Add(GuiBuilder.State("_show").Quoted("on_start", "[SetMapMode( 'situation' )]"))
                .Add(GuiBuilder.State("_hide").Quoted("on_start", "[SetMapMode( 'realms' )]"))
                .Add(GuiBuilder.BlockOverride("widget_size").Size(280, 60))
                .Add(GuiBuilder.BlockOverride("map_mode_buttons")
                    .Add(MapModeButton("situation"))
                    .Add(MapModeButton("realms")))
                .Node);

        // ---- A legend for the map mode's colours ----
        //
        // The situation map mode colours a county by its holder's participant group, and nothing
        // on screen says which colour is which. Vanilla has no legend widget to borrow: struggles
        // bake involvement colours into their panel art, and no datafunction reads a group's
        // map_color back. So the swatches come from FrontierWriter.GroupColors, the same table
        // the situation's map_color fields are filled from. The names are the groups' own loc
        // keys. It sits straight above the mini map-mode bar (60 tall at -25) with the bar's
        // backdrop, and shows only while the situation map mode is up.
        //
        // A `widget` at a stated size with rows placed by position, not a vbox. The first build
        // was a vbox with no size; it took the window's full height and spread the three rows
        // down the screen with its backdrop behind them (seen in game 2026-09-30). That is
        // trap 1 in the GUI sizing notes.
        // 180 wide: "Marcher Lords", the longest name, is ~115 px after the 40 px swatch column.
        // UI scaling scales the whole panel, text included, so the fit holds at any scale; a
        // translation with a longer name would clip.
        const int rowPitch = 24, padY = 10, width = 180;
        var colors = FrontierWriter.GroupColors;
        var legend = GuiBuilder.Widget("gen_wilds_map_legend")
            .Visible(GuiExpr.And(isOurs, GuiExpr.Raw("IsMapMode( 'situation' )")))
            .ParentAnchor("bottom|left")
            .Field("widgetanchor", "bottom|right")
            .Position(-250, -90)
            .Size(width, 2 * padY + colors.Length * rowPitch)
            .AllowOutside()
            .Add(GuiBuilder.Background()
                .Using("Background_Area_Dark")
                .Inline("margin", "10", "0")
                .Color("0.15", "0.15", "0.15", "0.75"));

        for (int i = 0; i < colors.Length; i++)
        {
            var (group, r, g, b) = colors[i];
            legend.Add(GuiBuilder.Icon()
                .Size(16, 16)
                .Position(14, padY + i * rowPitch + 4)
                .Texture("gfx/interface/colors/white.dds")
                .Color(Channel(r), Channel(g), Channel(b), "1"));
            legend.Add(GuiBuilder.TextSingle()
                .Position(40, padY + i * rowPitch)
                .Size(width - 50, rowPitch)
                .Align("left|vcenter")
                .Text($"{FrontierWriter.TypeKey}_participant_group_{group}"));
        }

        root.Append(legend.Node);

        doc.Ship(modDir);
    }

    /// <summary>A 0-255 colour channel as the 0-1 float a .gui <c>color</c> takes.</summary>
    private static string Channel(byte value)
        => (value / 255.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>One round map-mode button, as vanilla's mini map-mode bars write it.</summary>
    private static GuiBuilder MapModeButton(string mapMode)
        => GuiBuilder.Of("icon_button_mapmode")
            .Add(GuiBuilder.BlockOverride("mm_datacontext")
                .DataContext($"[GetMapMode( '{mapMode}' )]"));

    private static void PatchInventoryWindow(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "window_inventory.gui");
        if (doc is null) return;

        doc.Unique("inventory window layer",
                n => !n.IsBlock && n.Key == "layer" && n.Value == "middle")
            .InsertAfter(GuiNode.Leaf("allow_outside", "yes"));

        doc.Widget("inventory window", "inventory_view").Append(BodyPanel());

        doc.Ship(modDir);
    }

    /// <summary>
    /// The panel itself: a framed box to the left of the window, the character's name over a
    /// full-body render of them.
    ///
    /// The offset is not the gap. <c>Window_Background</c> carries <c>margin = { -23 -17 }</c>, so
    /// the inventory window paints its frame inset from the bounds this is positioned against and
    /// roughly 27 pixels of the measured distance are the window's own padding rather than space
    /// between the two. 288 against a 300-wide panel therefore overlaps the window slightly on
    /// paper and still reads as a small gap on screen. Anything that looks like arithmetic here is
    /// really a reading off a screenshot.
    ///
    /// The height is the icon plus the name plus the margins, added up rather than measured, so it
    /// is the first number to distrust if the frame sits loose around what is inside it.
    /// </summary>
    private static GuiNode BodyPanel()
        => GuiBuilder.Widget("gen_inventory_body_panel")
            .Gapped()
            .DataContext("[InventoryView.GetCharacter]")
            .ParentAnchor("vcenter|left")
            .Position(-288, 0)
            .Size(300, 500)
            .AllowOutside()
            .Using("Window_Background_Subwindow")

            .Gap().Add(GuiBuilder.VBox()
                .Margin(12, 12)
                .Spacing(6)

                .Add(GuiBuilder.Of("text_label_center")
                        .ExpandingH()
                        .MaxWidth(260)
                        .Text(GuiExpr.Raw("Character.GetNameNoTooltip")),

                    GuiBuilder.Icon("gen_inventory_body_render")
                        .Gapped()
                        .Size(260, 440)
                        .Texture("[Character.GetPortrait( 'environment_body', "
                            + BodyCamera() + ", 'idle', "
                            + "PdxGetWidgetScreenSize( PdxGuiWidget.Self ) )]")));

    /// <summary>
    /// Which camera the panel renders through, decided per character at draw time.
    ///
    /// Every weapon the mod forges is held on a one-handed idle except the spear, which
    /// <c>zz_procedural_weapon_idle.txt</c> puts on <c>throneRoom_twoHandedPassive1_entry</c>. That
    /// pose plants the shaft out to the side, and an arm's length of it falls outside a frame that
    /// fits a sword comfortably. Widening the frame for everyone would shrink every other character
    /// to buy room only one pose uses, so the frame is chosen instead of compromised.
    ///
    /// <c>Select_CString</c> is what makes that expressible: it returns one of two strings and is
    /// nested inside <c>GetPortrait</c>'s camera argument, which is the same shape vanilla uses in
    /// <c>hud.gui</c> to pick an interaction key inside <c>SendPlayerInteraction</c>.
    ///
    /// The condition is a scripted_gui rather than a datafunction chain because the question is
    /// "would the spear item win the animation weight", and the only honest way to ask that is to
    /// repeat its trigger. That copy is the fragile part of this feature and is called out at both
    /// ends — see the header of <c>00_gen_inventory_pose_guis.txt</c>.
    /// </summary>
    private static string BodyCamera()
    {
        var wide = new ScriptedGui("gen_inventory_wide_pose",
            GuiScope.Root("InventoryView.GetCharacter"));

        return "Select_CString( " + wide.IsShown().ToString().Trim('[', ']')
            + ", 'gen_camera_inventory_body_wide', 'gen_camera_inventory_body' )";
    }

    // ===========================================================================================
    // The dynasty house list
    // ===========================================================================================

    /// <summary>
    /// Hides extinct houses from the dynasty view's list of houses.
    ///
    /// ---- A house is never deleted ----
    ///
    /// CK3 ships <c>create_dynasty</c> and <c>create_cadet_branch</c> and no counterpart to either.
    /// There is no <c>destroy_house</c> effect, no <c>on_house_extinct</c> on_action, and nothing
    /// under <c>common/on_action/</c> that sweeps for empty ones — the only <c>every_dynasty_house</c>
    /// loop vanilla runs is house-relation bookkeeping in <c>yearly_on_actions.txt</c>, which
    /// iterates the dead along with the living. The word "extinct" appears in no <c>.gui</c> file
    /// and in no house localisation key, because the state has no name: a house is a permanent
    /// record from the moment it is founded, and the list says as much. Its only gate on a row is
    /// <c>visible = "[DynastyHouse.HasBeenFounded]"</c>, so a house with nobody left in it renders
    /// as an ordinary row reading "Living Members: 0" under the name of a long-dead head.
    ///
    /// Vanilla can afford that because it mints houses slowly. Its one throttled tap,
    /// <c>create_cadet_branch_decision</c>, checks every six years and wants a duke with three
    /// living children who is not near his house head's succession. This generator's worlds run
    /// centuries past that assumption, and administrative realms open a second tap that is not
    /// throttled at all — <c>create_noble_family_effect</c> ends in a bare <c>create_cadet_branch</c>
    /// fired from <c>title_on_actions.txt</c>. A long game leaves one dynasty carrying dozens of
    /// rows, nearly all of them empty.
    ///
    /// ---- Why narrowing the row and not merging the houses ----
    ///
    /// The obvious alternative is to fold dying branches back into the main line with
    /// <c>set_house</c>. It would not help here, and would read as a regression: a merged house
    /// keeps its row and simply drops from "Living Members: 1" to 0. The number of rows is
    /// unchanged and the number of empty ones has gone up. Merging is worth doing for the clutter
    /// that lives on characters rather than in this list — house arms on portraits, house heads,
    /// unity blocs, <c>house_based_map_names</c> — and is a separate edit that this one does not
    /// wait on.
    ///
    /// ---- The condition ----
    ///
    /// <c>GetNumberOfMembers</c> counts the living only, which is not a guess about the name:
    /// vanilla spells it out in the very row being patched, as
    /// <c>HOUSE_LIST_MEMBERS:0 "Living Members: [DynastyHouse.GetNumberOfMembers]"</c>.
    /// <c>GreaterThan_int32</c> is vanilla's own comparator, used against data model sizes
    /// throughout <c>window_ledger.gui</c>.
    ///
    /// Narrowed rather than replaced, per <see cref="GuiRef.AndVisible"/> — an unfounded house has
    /// no living members either, so the new clause would subsume <c>HasBeenFounded</c>, but leaving
    /// vanilla's reason in place keeps this file responsible for one clause instead of all of them.
    /// An invisible widget is dropped from vbox layout, so the surviving rows close up rather than
    /// leaving gaps.
    ///
    /// The anchor is the row's own <c>visible</c> rather than the widget type, because the type is
    /// a bare <c>button_standard_hover</c> with no name and the file uses it elsewhere. Asserted
    /// unique: a second row hiding on <c>HasBeenFounded</c> means vanilla grew one, and patching
    /// whichever came first would be a coin toss.
    ///
    /// The ledger keeps a second house list, at <c>window_ledger.gui</c>'s
    /// <c>Dynasty.GetDynastyHouses</c>. It is left alone — vanilla already concedes the problem
    /// there by fading empty houses to <c>alpha 0.1</c>, and a ledger is the one screen where
    /// somebody may genuinely want to count the dead.
    ///
    /// ---- The checkbox ----
    ///
    /// Hiding them outright would be a lie about the dynasty, so the filter is a toggle rather than
    /// a verdict, sitting beside the sort dropdown that already governs this list. It is pure
    /// presentation state and so lives in the UI variable store rather than in script — no
    /// scripted_gui, no character flag, nothing saved. It resets to off when the game restarts,
    /// which is the behaviour wanted: the list is quiet by default and the dead are one click away.
    ///
    /// The widget is <c>button_checkbox_label</c> driven exactly as
    /// <c>window_ruler_designer.gui</c>'s "auto hide" toggle drives it — <c>onclick</c> toggling
    /// the variable on the outer <c>button_group</c>, <c>checked</c> reading it back inside the
    /// <c>checkbox</c> blockoverride. That pairing is the whole mechanism, and it is worth naming
    /// its failure mode: the two halves must quote the same variable, and a typo in either simply
    /// yields a checkbox that never lights up or never filters, with nothing logged.
    ///
    /// Shown rows that are extinct are dimmed rather than drawn as equals, which is the same
    /// concession the ledger makes for the same data. <c>Select_float</c> reads the same comparison
    /// the <c>visible</c> does — not vanilla's <c>NotZero</c>, which the ledger uses here but which
    /// does not appear in the binary's datafunction names at all, so it is presumably an alias and
    /// not something to bet a silent failure on.
    ///
    /// <code>
    /// Related base files:
    ///   Core/localization/english/gen_dynasty_house_l_english.yml   GEN_HOUSE_LIST_SHOW_EXTINCT,
    ///                                                                 …_TT
    ///   Core/common/scripted_guis/00_gen_dynasty_house_guis.txt      gen_dynasty_has_extinct_house
    /// </code>
    ///
    /// The checkbox only appears while the viewed dynasty has an extinct house (that scripted_gui):
    /// until then there is nothing for it to reveal.
    /// </summary>
    private static void PatchDynastyHouseWindow(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "window_dynasty_house.gui");
        if (doc is null) return;

        // Asked three times between them — by the row's `visible`, by its `alpha`, and by the
        // checkbox's `checked` — which is the reason both are built once here.
        var living = GuiExpr.Raw("GreaterThan_int32( DynastyHouse.GetNumberOfMembers, '(int32)0' )");
        var showExtinct = GuiExpr.VariableExists(ShowExtinctHouses);

        doc.Unique("dynasty house list row",
                n => n.IsBlock
                    && n.Key == "button_standard_hover"
                    && n.Field("visible") == "\"[DynastyHouse.HasBeenFounded]\"")
            .AndVisible(GuiExpr.Or(living, showExtinct))
            .Set("alpha", GuiExpr.Raw(
                $"Select_float( {living.Inner}, '(float)1.0', '(float)0.4' )"));

        // The dropdown is anchored by the sort it drives rather than by its own type, because the
        // file writes the type on a line of its own — `dropdown_menu_standard =` with the brace
        // beneath it — and a substring anchor would have to know that. The parsed head does not.
        doc.Unique("house sort dropdown",
                n => n.IsBlock
                    && n.Key == "dropdown_menu_standard"
                    && n.Descendants().Any(d => !d.IsBlock
                        && d.Key == "onselectionchanged"
                        && d.Value == "\"[DynastyHouseView.SortHouses]\""))
            .InsertAfter(ShowExtinctToggle(showExtinct));

        doc.Ship(modDir);
    }

    /// <summary>The UI variable the checkbox writes and the row's <c>visible</c> reads.</summary>
    private const string ShowExtinctHouses = "gen_show_extinct_houses";

    /// <summary>Whether the viewed dynasty has an extinct house at all — a toggle for showing the
    /// dead is noise on a dynasty that has none, which early in a game is every dynasty.</summary>
    private static readonly ScriptedGui HasExtinctHouse = new("gen_dynasty_has_extinct_house",
        GuiScope.Root("GetPlayer").With("house", "DynastyHouseView.GetDynastyHouse"));

    // No parentanchor: the checkbox sits in the sort dropdown's hbox, and a widget in a layout
    // cannot be positioned ("Widget cannot have a position in a layout", logged every load); the
    // hbox centres it vertically on its own.
    private static GuiNode ShowExtinctToggle(GuiExpr showExtinct)
        => GuiBuilder.Of("button_checkbox_label", "gen_show_extinct_houses")
            .Visible(HasExtinctHouse.IsShown())
            .OnClick(GuiExpr.VariableToggle(ShowExtinctHouses))
            .Tooltip("GEN_HOUSE_LIST_SHOW_EXTINCT_TT")
            .Add(
                GuiBuilder.BlockOverride("text")
                    .Text("GEN_HOUSE_LIST_SHOW_EXTINCT")
                    .MaxWidth(150),

                GuiBuilder.BlockOverride("checkbox")
                    // The label takes the click for the whole group; a checkbox that took its own
                    // would toggle twice for one press.
                    .AlwaysTransparent()
                    .Quoted("checked", showExtinct.ToString()));

    // ===========================================================================================
    // The title window
    // ===========================================================================================

    /// <summary>
    /// The wilderness placeholder, and the realm-lore panel.
    ///
    /// The lore text comes from <see cref="ChronicleWriter"/>, which writes one
    /// <c>gen_lore_&lt;title key&gt;</c> per title into its own localisation file. Nothing else is
    /// in that path: no scripted_gui, no variable, no on_action. The button asks whether that key
    /// resolves to anything and hides itself when it does not, which is what gives baronies and
    /// wilderness no button rather than an empty panel, and what lets the whole feature vanish
    /// cleanly under <c>--no-history</c>.
    ///
    /// Under the static text sit the entries the game writes during play — see
    /// <see cref="ChronicleRuntimeWriter"/>. Those come through <c>Title.Custom('gen_chr_line_N')</c>,
    /// one call per slot, which returns the slot's sentence or the empty string, so every row and
    /// the button's second gate are the same <c>StringIsEmpty</c> test as the static half. The
    /// panel still reads no variable directly.
    ///
    /// <code>
    /// Related base files:
    ///   Wilderness/common/scripted_guis/00_wilderness_scripted_gui.txt   wilderness_title
    ///
    /// Related generated files, written elsewhere:
    ///   Emit/History/ChronicleWriter.cs          the `gen_lore_&lt;title key&gt;` loc the panel reads
    ///   Emit/History/ChronicleRuntimeWriter.cs   gen_chr_line_N, and GEN_CHRONICLE_SINCE
    /// </code>
    /// </summary>
    private static void PatchTitleWindow(string modDir, string gameDir, bool chronicle,
        bool wilderness)
    {
        if (!chronicle && !wilderness) return;

        var doc = GuiDocument.Open(gameDir, "gui", "gui", "window_title.gui");
        if (doc is null) return;

        // Only asked when the Wilderness file set ships — see PatchCouncilWindow for what a guard
        // naming an absent scripted_gui did to the council window.
        var unclaimed = wilderness
            ? new ScriptedGui("wilderness_title", GuiScope.Root("TitleViewWindow.GetTitle"))
            : null;

        var inserts = new List<GuiNode>();
        if (unclaimed is not null)
        {
            doc.NameField("window body", "title_view_main_tab").InsertVisible(unclaimed.IsHidden());

            var placeholder = Placeholder("WILDERNESS_TITLE_WINDOW", unclaimed,
                "[TitleViewWindow.Close]",
                "[TitleViewWindow.CloseHistory]",
                "[TitleViewWindow.CloseClaimants]");

            // Its own backdrop. Until 1.20 the window itself drew the sidebar background; 1.20 made
            // the window `alwaystransparent = yes`, moved `using = Window_Background_Sidebar` into
            // title_view_main_tab -- the vbox this very placeholder hides -- and gave that vbox an
            // explicit `alwaystransparent = no`. The placeholder takes both, or its text would float
            // over the bare map and let clicks through to it.
            placeholder.Children.First(c => c.Key == "size")
                .InsertAfter(GuiNode.Leaf("using", "Window_Background_Sidebar"));
            placeholder.Children.First(c => c.Key == "size")
                .InsertAfter(GuiNode.Leaf("alwaystransparent", "no"));
            inserts.Add(placeholder);

            // A clerical region's "independent rulers with capitals in region" grid lists the
            // wilderness and ruins dummies too: a see founded in play (create_clerical_region) is
            // filled from its seat's whole de jure kingdom, wild counties included, and a dummy's
            // capital is one of them. Hidden by government, the flag every dummy carries (Seen 2026-09-30).
            var grid = doc.Unique("rulers in region grid", n => n.IsBlock && n.Key == "fixedgridbox"
                && n.Children.Any(c => !c.IsBlock && c.Key == "datamodel"
                    && (c.Value ?? "").Contains("GetRealmsInRegion", StringComparison.Ordinal)));
            // The item's one child is the cell: the bare portrait up to 1.20.0, and from 1.20.1 a
            // `widget` holding a rank banner, the portrait and a rite icon. Hidden whole, or a dummy
            // would leave its banner and rite icon behind.
            var cell = grid.Node?.Children.FirstOrDefault(c => c.IsBlock && c.Key == "item")
                ?.Children.FirstOrDefault(c => c.IsBlock && (c.Key == "portrait_head_small"
                    || c.Key == "widget" && c.Children.Any(d => d.IsBlock && d.Key == "portrait_head_small")));
            doc.At("rulers in region portrait", cell)
               .Append(GuiNode.Leaf("visible",
                   GuiExpr.Not(GuiExpr.Raw("Character.GetGovernment.IsType('wilderness_government')")).Quoted));
        }
        if (chronicle) inserts.Add(TitleLorePanel(unclaimed));

        // Both go in at the window root, ahead of vanilla's first `state`. They must not land
        // inside a layout: the lore panel places itself with `position`, which a vbox refuses
        // ("Widget cannot have a position in a layout"), and the placeholder has to sit outside
        // title_view_main_tab to survive that vbox being hidden. The anchor used to be the window's
        // `using = Window_Background_Sidebar`, which was a root child up to 1.19 and in 1.20 moved
        // down into title_view_main_tab -- taking both inserts into the layout with it.
        doc.Block("window root", "state")
           .InsertBefore([.. inserts]);

        // Everything below is the lore panel's. With the chronicle off there is no gen_lore_ loc
        // and no gen_chr_line_N custom loc for it to read, so none of it is written — the window
        // keeps the wilderness placeholder above and is otherwise vanilla's.
        if (chronicle)
        {
            // One line into vanilla's `_show` state, so the panel starts closed every time the
            // window opens. GetVariableSystem is global to the UI and outlives both the panel and
            // the window, so without this the panel would follow you from title to title once
            // opened. Vanilla clears `display_allegiance` in the same block for the same reason.
            doc.Inline("lore reset", "position", "0", "0")
               .InsertBefore(GuiNode.Leaf("on_start", GuiExpr.VariableClear("gen_title_lore").Quoted));

            doc.Block("lore button", "button_sidepanel_right").InsertBefore(TitleLoreButton());
        }

        doc.Ship(modDir);
    }

    /// <summary>
    /// The button, spliced in above vanilla's "view_claimants" as a third entry in the vertical
    /// flowcontainer that already holds it and "title history".
    ///
    /// No wilderness check of its own. It lives inside <c>title_view_main_tab</c>, which the insert
    /// above stamps a <c>visible</c> onto, so unclaimed land hides it without this having to ask.
    ///
    /// GetVariableSystem rather than a scripted_gui: the panel is pure UI state with nothing to tell
    /// the game, and vanilla toggles its own expandables exactly this way — see
    /// tournament_progress_to_victory_widget.gui.
    /// </summary>
    private static GuiNode TitleLoreButton()
        => GuiBuilder.Of("button_sidepanel_right", "gen_title_lore_button")
            .ParentAnchor("right")
            // Either half of the book is enough for a button: a title with no prehistory can
            // still have had something happen to it since.
            .Gap().Visible(GuiExpr.Or(
                HasStaticLore,
                GuiExpr.Not(GuiExpr.StringIsEmpty(RuntimeLine(0)))))
            .OnClick(GuiExpr.VariableToggle("gen_title_lore"))
            .Tooltip("GEN_TITLE_LORE_TOOLTIP")
            .Gap().Add(GuiBuilder.BlockOverride("button_text")
                .Text("GEN_TITLE_LORE")
                .MaxWidth(110));

    /// <summary>The localisation key ChronicleWriter files this title's lore under.</summary>
    private static GuiExpr LoreKey
        => GuiExpr.Concatenate(GuiExpr.Literal("gen_lore_"), GuiExpr.Raw("Title.GetKey"));

    /// <summary>
    /// Whether this title has generated lore. Not only "non-empty": a missing key localises to the
    /// key itself, so a title made in play (1.20's create_clerical_region names its see
    /// <c>x_script_674</c>; created kingdoms and empires likewise) showed "gen_lore_x_script_674" as
    /// its lore. Seen 2026-09-30 on a runtime see.
    /// </summary>
    private static GuiExpr HasStaticLore
        => GuiExpr.And(
            GuiExpr.Not(GuiExpr.StringIsEmpty(GuiExpr.Localize(LoreKey))),
            GuiExpr.Not(GuiExpr.StringEquals(GuiExpr.Localize(LoreKey), LoreKey)));

    /// <summary>One runtime slot's sentence, or the empty string. Needs <c>Title</c> in context.</summary>
    private static GuiExpr RuntimeLine(int slot)
        => GuiExpr.Raw($"Title.Custom('{ChronicleRuntimeWriter.TitleLine(slot)}')");

    /// <summary>
    /// The panel's text: the static prehistory, then the runtime entries beneath a small heading.
    ///
    /// Oldest first — slot <see cref="ChronicleRuntimeWriter.TitleSlots"/>-1 down to 0 — so the
    /// list continues the paragraphs above it chronologically. The world window reads the same
    /// slots the other way, because it is consulted as a feed rather than read as a history.
    /// </summary>
    private static GuiBuilder LoreBook()
    {
        var staticLore = GuiExpr.Localize(LoreKey);
        var newest = RuntimeLine(0);

        var box = GuiBuilder.VBox()
            .ExpandingH()
            .IgnoreInvisible()
            .Spacing(8)
            .Gap().Add(
                GuiBuilder.TextMulti()
                    .ExpandingH()
                    .AutoResize()
                    .MaxWidth(370)
                    .Visible(HasStaticLore)
                    .Text(staticLore),
                GuiBuilder.TextSingle()
                    .ExpandingH()
                    .Format("#weak")
                    .Visible(GuiExpr.And(
                        HasStaticLore,
                        GuiExpr.Not(GuiExpr.StringIsEmpty(newest))))
                    .Text("GEN_CHRONICLE_SINCE"));

        for (int slot = ChronicleRuntimeWriter.TitleSlots - 1; slot >= 0; slot--)
        {
            var line = RuntimeLine(slot);
            var year = GuiExpr.Raw($"Title.Custom('{ChronicleRuntimeWriter.TitleYear(slot)}')");
            box.Add(GuiBuilder.TextSingle()
                .ExpandingH()
                .Format("#high")
                .Visible(GuiExpr.Not(GuiExpr.StringIsEmpty(year)))
                .Text(year));
            box.Add(GuiBuilder.TextMulti()
                // Match the world chronicle: hover/click belongs to each native name link.
                .AlwaysTransparent(false)
                .ExpandingH()
                .AutoResize()
                .MaxWidth(370)
                .Visible(GuiExpr.Not(GuiExpr.StringIsEmpty(line)))
                .Text(line));
        }

        return box;
    }

    /// <summary>
    /// The panel the button opens.
    ///
    /// A widget at the window's root rather than a <c>window</c> of its own: a standalone window is
    /// only instantiated if the engine knows about it, and there is no way to register a new game
    /// view from script. A root-level child with <c>allow_outside</c> is the same picture — it is
    /// what vanilla's own pop-outs look like, and what the colony widget in BaseFilesToCopy does.
    ///
    /// Root level costs it the <c>Title</c> datacontext, which is set further down on the main vbox,
    /// so it sets its own. x = 630 is where vanilla's own pop-outs (title history, claimants) open,
    /// from title_view_window_side_pop_out. Up to 1.19 the window was 650 wide, those pop-outs
    /// overlapped it by twenty pixels, and this panel sat at 660 to clear it, being a sibling drawn
    /// underneath rather than a window on its own layer; 1.20 narrowed the window to 628, so 630
    /// now clears it too.
    ///
    /// The wilderness half of the <c>visible</c> is not redundant with the button's placement: the
    /// variable outlives the window, so opening the panel on a real title and then clicking
    /// unclaimed land would otherwise leave it up over the placeholder.
    /// </summary>
    private static GuiNode TitleLorePanel(ScriptedGui? wilderness)
        => GuiBuilder.Widget("gen_title_lore_panel")
            .DataContext("[TitleViewWindow.GetTitle]")
            .Visible(wilderness is null
                ? GuiExpr.VariableExists("gen_title_lore")
                : GuiExpr.And(
                    GuiExpr.VariableExists("gen_title_lore"),
                    GuiExpr.Not(wilderness.IsShown())))
            .Gap().Position(630, 80)
            .Size("480", "60%")
            .AllowOutside()
            // Explicit, as vanilla 1.20 now is on title_view_main_tab: the window it sits in became
            // `alwaystransparent = yes` in 1.20, and a panel the mouse falls through is no panel.
            .AlwaysTransparent(false)
            .Gap().Using("Window_Background", "Window_Decoration")
            .Gap().Add(GuiBuilder.VBox()
                .Comment("""
                    The width budget, because getting it wrong clips every line and the failure is
                    silent -- a max_width larger than the space available does not wrap early, it
                    overflows and the scrollbox crops it. Four things take a bite, in this order:

                        480  panel
                       - 36  this vbox's margin (Window_Margins would take 80, which is sized for a
                             full window and leaves a text panel this wide barely 300 usable)
                       - 35  Scrollbox_Margins, inside the scrollbox: 15 left, 20 right
                       - 13  the vertical scrollbar
                       = 396 usable, against a max_width of 370 below

                    Change any of those and the max_width has to move with it.
                    """)
                .Margin(18, 16)
                .Spacing(8)
                .Gap().Add(
                    GuiBuilder.HBox()
                        .ExpandingH()
                        .Gap()
                        .CommentNext("""
                            Matches Scrollbox_Margins' own left inset, which the body text below
                            picks up from inside the scrollbox and this row does not. Without it the
                            title hangs 15px to the left of the paragraphs it heads.
                            """)
                        .MarginLeft(15)
                        .Gap()
                        .CommentNext("""
                            Capped for the same reason as the body, minus the close button's own
                            width: generated realm names run long and this one is a single line, so
                            without it a bad name pushes the close button off the panel entirely.
                            """)
                        .Add(
                            GuiBuilder.TextSingle()
                                .Text(GuiExpr.Raw("Title.GetNameNoTooltip"))
                                .Format("#high")
                                .MaxWidth(370)
                                .Using("Font_Size_Medium"),

                            GuiBuilder.Expand(),

                            GuiBuilder.ButtonClose()
                                .OnClick(GuiExpr.VariableClear("gen_title_lore"))),

                    GuiBuilder.ScrollBox()
                        .ExpandingH()
                        .ExpandingV()
                        .Gap().Add(GuiBuilder.BlockOverride("scrollbox_content")
                            .Add(LoreBook()))));

    // ===========================================================================================
    // The council window
    // ===========================================================================================

    /// <summary>
    /// The colony's council: the one patch here that adds a mechanic rather than emptying a window
    /// for the wilderness dummy.
    ///
    /// It is in this writer because CK3 leaves no alternative. window_council.gui names every seat
    /// it draws, one <c>CouncilWindow.GetCouncillor('councillor_marshal')</c> at a time, with no
    /// datamodel over positions anywhere in it. A council position declared in script and not named
    /// here is invisible — the AI will still fill it, and nothing will report anything. AGOT ships
    /// the same shape for its Castellan and Admiral: new position files plus one window_council.gui
    /// override.
    ///
    /// ---- Three edits for five vanilla seats ----
    ///
    /// The layout already groups them: Chancellor and Steward share an hbox, Marshal and Spymaster
    /// share another, and both hboxes carry the <c>visible</c> that gets narrowed. Only the Court
    /// Chaplain sits loose in the top row and needs naming on its own.
    ///
    /// Its name appears twice in the file — the second is the celestial-ministry layout further
    /// down, which is gated behind HasAccessToMinistry anyway, and which no colonist has. The first
    /// match is the ordinary council. That was true before this was a tree and was a coincidence of
    /// search order; it is now a stated rule, and the second occurrence is the one without a
    /// <c>visible</c> of its own, so aiming at it would be caught rather than silently taken.
    ///
    /// Vanilla's SPOUSE seat is deliberately left alone. A colonist's wife advising him is not a
    /// court office, it is the same person he was already talking to, and it is the one vanilla seat
    /// whose premise survives on a frontier post.
    ///
    /// ---- Only with the Wilderness file set ----
    ///
    /// This used to ship unconditionally, on the belief that a .gui naming a scripted_gui that does
    /// not exist evaluates false. It does not: players with Wilderness off got every seat at once —
    /// the colony rows AND the vanilla rows, and the Warden beside the Chaplain in the top row. The
    /// colony seats were nameless ("Click to appoint a") because their positions never shipped, the
    /// top row's third seat pushed the window off the right edge of the screen, and five rows shared
    /// the height of three. Both the positive and the <c>Not()</c> guard came out visible, which is
    /// what a <c>visible</c> that fails to evaluate does. So WriteAll only calls this when the
    /// Wilderness set ships, and the mod then keeps vanilla's window untouched.
    ///
    /// <code>
    /// Related base files:
    ///   Wilderness/common/scripted_guis/00_wilderness_scripted_gui.txt      colony_council
    ///   Wilderness/common/council_positions/00_colony_council_positions.txt every seat named below
    ///   Wilderness/common/council_tasks/00_colony_council_tasks.txt         their default tasks
    ///   Wilderness/localization/english/wilderness_council_l_english.yml    position names
    /// </code>
    ///
    /// The position keys are a contract with that positions file, and getting it wrong is asymmetric:
    /// a position with no seat here is silently invisible, while a seat naming a position that does
    /// not exist draws an empty, nameless panel. A seat also needs its default task to exist, since
    /// the label comes from the active TASK rather than from the office.
    /// </summary>
    private static void PatchCouncilWindow(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "window_council.gui");
        if (doc is null) return;

        var colony = new ScriptedGui("colony_council", GuiScope.Root("CouncilWindow.GetCharacter"));

        doc.BlockWithComment("chancellor/steward row", "hbox = { # Chancellor + Steward")
           .AndVisible(colony.IsHidden());
        doc.BlockWithComment("marshal/spymaster row", "hbox = { # Marshal + Spymaster")
           .AndVisible(colony.IsHidden());
        doc.Widget("court chaplain seat", "tutorial_court_chaplain")
           .AndVisible(colony.IsHidden());

        // ONE loose seat rather than a row of its own, because the anchor is itself a seat in
        // vanilla's top row. The spouse stays, the nomad spymaster and the chaplain beside them go
        // invisible for a colonist, and a box container gives invisible children no width — so the
        // row a colonist reads is Spouse, Warden. That is the same mechanism vanilla's own
        // vizier/spouse swap relies on.
        //
        // Exactly one, because a council row fits exactly two. See CouncilRow.
        doc.BlockWithComment("warden seat",
                "widget_councillor_item = { # Spymaster (If Nomadic it's moved up here)")
           .InsertBefore(CouncilSeat(colony, "councillor_colony_warden", "bg_council_marshal.dds"));

        // Two whole new rows above vanilla's hidden ones. Three rows of two is vanilla's own shape,
        // and with the Warden riding along in the top row that is six cells for spouse + five
        // offices — the same grid a privy council draws, in the same space.
        doc.BlockWithComment("quartermaster/speaker row", "hbox = { # Chancellor + Steward")
           .InsertBefore(
                CouncilRow(colony, last: false,
                    CouncilSeat(colony, "councillor_colony_quartermaster", "bg_council_steward.dds"),
                    CouncilSeat(colony, "councillor_colony_speaker", "bg_council_chancellor.dds")),
                CouncilRow(colony, last: true,
                    CouncilSeat(colony, "councillor_colony_pathfinder", "bg_council_spymaster.dds"),
                    CouncilSeat(colony, "councillor_colony_preacher", "bg_council_chaplain.dds")));

        doc.Ship(modDir);
    }

    /// <summary>
    /// One council seat, in the shape vanilla gives its own — four datacontexts walking from the
    /// position to the councillor, then the illustration and the vignette over it.
    ///
    /// The datacontext chain is not decoration and the order is not free: the seat's label comes
    /// from <c>ActiveCouncilTask.GetPositionName</c>, so the widget has to reach the active TASK
    /// before it can name the OFFICE. That is also why every colony position carries a default task
    /// — a seat whose owner has no valid task for it renders as blank as a seat with no position.
    ///
    /// Every position key is a contract with
    /// BaseFilesToCopy/Wilderness/common/council_positions/00_colony_council_positions.txt, and the
    /// asymmetry of getting it wrong is worth knowing before editing either side: a position with no
    /// seat here is silently invisible, while a seat naming a position that does not exist draws an
    /// empty, nameless panel.
    ///
    /// Backgrounds are vanilla's council illustrations, matched by skill rather than by fiction:
    /// there is no frontier art to point at, and a stone chancellery behind the Speaker is a better
    /// wrong answer than an empty frame. The alpha is vanilla's own 0.6.
    /// </summary>
    private static GuiNode CouncilSeat(ScriptedGui colony, string position, string illustration)
        => GuiBuilder.Of("widget_councillor_item")
            .Comment(position)
            .Expanding()
            .DataContext($"[CouncilWindow.GetCouncillor('{position}')]")
            .DataContext("[GuiCouncilPosition.GetActiveCouncilTask]")
            .DataContext("[ActiveCouncilTask.GetPositionType]")
            .DataContext("[ActiveCouncilTask.GetCouncillor]")
            .Gap().Visible(colony.IsShown())
            .Gap().Add(
                GuiBuilder.Background()
                    .Texture($"gfx/interface/skinned/illustrations/council/{illustration}")
                    .FitType("centercrop")
                    .Alpha("0.6")
                    .Using("Mask_Rough_Edges"),

                GuiBuilder.Background().Gapped()
                    .Texture("gfx/interface/component_masks/mask_vignette.dds")
                    .Color("0.15", "0.15", "0.15", "1")
                    .Alpha("0.3"));

    /// <summary>
    /// One row of colony seats, in the shape of the Chancellor/Steward row it stands in place of.
    ///
    /// <b>Two seats, never three.</b> <c>widget_councillor_item</c> is declared
    /// <c>size = { 260 250 }</c> and its <c>layoutpolicy_horizontal = expanding</c> only ever grows
    /// it — nothing in Jomini shrinks a widget below its declared size to make a row fit. The
    /// council window is <c>Window_Size_MainTab</c>, 655 wide, of which about 600 survives the
    /// margins: two seats and their spacing come to 525, and a third hangs off the right edge of
    /// the frame, drawn and out of reach. That was the bug the colony council shipped with — six
    /// offices laid out three and three, two of them out of frame.
    ///
    /// The <c>visible</c> sits on the hbox rather than on each seat, so the row is one question
    /// asked once. <paramref name="last"/> adds the <c>margin_bottom</c> vanilla puts on the last
    /// council row only, so a colony council occupies the same space on screen as a privy council.
    /// </summary>
    private static GuiNode CouncilRow(ScriptedGui colony, bool last, params GuiNode[] seats)
    {
        var row = GuiBuilder.HBox()
            .Comment("Colony council")
            .Expanding()
            .Margin(10, 0);

        if (last) row.MarginBottom(5);

        return row
            .Spacing(5)
            .Gap().Visible(colony.IsShown())
            .Gap().Add(seats);
    }

    // ===========================================================================================
    // The bookmark tab
    // ===========================================================================================

    /// <summary>
    /// Adds a line to the frontend's date tab, which vanilla builds as a bare year and nothing else.
    ///
    /// Nothing about vanilla's own widget is retyped: the year block stays exactly as written and
    /// the new line goes in after it, so a CK3 patch that restyles the year carries straight
    /// through.
    ///
    /// <code>
    /// Related base files: NONE.
    ///
    /// Related generated files, written elsewhere:
    ///   Emit/History/BookmarkWriter.cs   GroupSubtitleKey, and the loc behind it
    /// </code>
    ///
    /// The subtitle asks whether that key resolves to anything before drawing, so a run that wrote
    /// no bookmark wrote no key either and the line simply does not appear — rather than rendering
    /// the key name, which is what a <c>text</c> pointing at nothing does.
    /// </summary>
    private static void PatchBookmarkTab(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "gui", "gui", "frontend_bookmarks.gui");
        if (doc is null) return;

        // Anchored on what the widget SAYS, not on its name. `name = "year"` looks like the obvious
        // anchor and is the wrong one: the file has two, and the first belongs to the bookmark row
        // in the sidebar, which is a different widget showing the bookmark's own year.
        // `[BookmarkGroup.GetName]` is only ever the tab — asked for as unique rather than assumed
        // to be, so a vanilla change that introduces a second one skips the file instead of
        // patching whichever came first.
        var year = doc.Unique("date tab year",
            n => !n.IsBlock && n.Key == "text" && n.Value == "\"[BookmarkGroup.GetName]\"");

        // The year TEXT is the anchor; the widget holding it is what the new line goes after.
        // Reaching the container by walking up from the anchor is most of why this is a tree: the
        // writer this replaces searched backwards for the nearest `text_single = {` and then
        // brace-matched forward to find where it ended, with its own comment- and string-aware
        // scanner to do it.
        doc.At("date tab subtitle", year.Node?.Parent).InsertAfter(BookmarkTabSubtitle());

        ShowSelectedBookmarkName(doc);

        doc.Ship(modDir);
    }

    /// <summary>
    /// The second line under the year on the bookmark tab — see
    /// <see cref="BookmarkWriter.GroupSubtitleKey"/> for what fills it.
    ///
    /// A sibling of vanilla's "year" text rather than a replacement for it, so vanilla keeps
    /// authoring the year itself: the line this writer owns is only ever the one it adds.
    ///
    /// The <c>visible</c> is what makes the splice safe to ship unconditionally. A run that wrote no
    /// bookmark wrote no subtitle key either, and a <c>text</c> pointing at a key with nothing
    /// behind it renders the key — so the widget asks first, exactly as the title-lore button does.
    ///
    /// With additional bookmarks there are three tabs sharing this one widget, and
    /// <c>BookmarkGroup</c> offers its localised name and nothing else to tell them apart — so each
    /// additional tab is recognised by that name and reads its own <c>_sub</c> key, and anything
    /// else falls through to the start date's. A tag a run does not use has an empty name, which no
    /// tab is called.
    /// </summary>
    private static GuiNode BookmarkTabSubtitle()
    {
        var subtitle = GuiExpr.Localize(GuiExpr.Literal(BookmarkWriter.GroupSubtitleKey));
        foreach (string tag in (string[])["late", "middle", "early"])
        {
            string group = $"{BookmarkWriter.GroupKey}_{tag}";
            subtitle = GuiExpr.Raw(
                $"Select_CString( EqualTo_string( BookmarkGroup.GetName, Localize( '{group}' ) ), "
                + $"Localize( '{group}_sub' ), {subtitle.Inner} )");
        }

        return GuiBuilder.TextSingle("gen_bookmark_group_subtitle")
            .Text(subtitle)
            // The year's own `#high` minus its bold: `#weak` is a grey-brown meant for dark panels,
            // and on the tab's stone frame it all but vanishes. Size alone keeps this line second.
            .Format("#high;glow_color:{0,0,0,1}")
            .Using("Font_Size_Small", "Font_Type_Flavor")
            .MaxWidth(190)
            .Visible(GuiExpr.Not(GuiExpr.StringIsEmpty(subtitle)));
    }

    /// <summary>
    /// Stops the bookmark's own tab going blank the moment it is selected.
    ///
    /// Vanilla fades the name off the selected row — with three or six bookmarks in a group that
    /// reads as the selected one stepping aside for the panel that now names it. This mod ships
    /// exactly one bookmark, so it is selected from the moment the screen opens and its name is
    /// never once drawn: the tab is the bare ornament and nothing else.
    ///
    /// The state is left in place and its alpha flipped, rather than the state being cut. It is
    /// paired with a <c>bookmark_tab_reset</c> state that fades the name back in, and a widget that
    /// can be animated to 1 but never to 0 is a widget whose two animations disagree.
    ///
    /// Best-effort, and deliberately not a shipping condition: a hidden bookmark name is a cosmetic
    /// loss, and refusing to write the file over it would cost the date-tab subtitle too.
    /// </summary>
    private static void ShowSelectedBookmarkName(GuiDocument doc)
    {
        // Identified by what the state DOES. The writer this replaces walked four IndexOf hops from
        // a texture path and then guarded the result with `alpha - at > 400` — a character distance
        // standing in for "is this still the same block".
        var fades = doc.Nodes()
            .Where(n => n.IsBlock
                && n.Key == "state"
                && n.Field("trigger_when") == "\"[GameSetup.IsBookmarkSelected( Bookmark.Self )]\""
                && n.Field("alpha") == "0")
            .ToList();

        if (fades.Count != 1)
        {
            Console.WriteLine("  gui: frontend_bookmarks.gui — left the selected bookmark's name "
                + $"hidden; vanilla no longer fades it where it used to ({fades.Count} candidates)");
            return;
        }

        fades[0].Set("alpha", "1");
    }
}
