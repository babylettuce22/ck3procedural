using Ck3MapGen.GameGui;
using Ck3MapGen.Io;

namespace Ck3MapGen.Emit;

/// <summary>
/// The "Impassable Terrain" map mode: every passable province drawn solid black, so impassable land,
/// which keeps its own terrain texture, is the only thing left to see.
///
/// <code>
/// Related base files:
///   Core/gfx/interface/icons/flat_icons/map_modes/gen_impassable.dds   the picker icon
///   Core/localization/english/gen_map_modes_l_english.yml              name, tooltip, header
/// </code>
///
/// ---- Why it is data only ----
///
/// A map mode cannot colour provinces itself; <c>color_mode</c> picks one of the engine's built-in
/// colour sources. Two settings make one of them do this job anyway:
///
///  - <c>fill_in_impassable = no</c> leaves impassable provinces uncoloured, so the terrain shows
///    through. Sea is never coloured either.
///  - The overlay shader (<c>jomini_province_overlays.fxh</c>, CalcPrimaryProvinceOverlay) draws a
///    province as <c>PrimaryColor * GB_GradientColorMul</c>. A multiplier of 0 at full alpha with
///    both blends at 1 is flat black whatever colour the source gave, and a blend over 0.99 also
///    skips lighting and fog of war.
///
/// <c>counties</c> is the source because every passable province belongs to a county, owned or not,
/// so wilderness and unheld land go black too. No map names, like vanilla's Simple Terrain.
///
/// ---- What it does not do ----
///
/// At the flat-map zoom (step 21, a global define) the terrain mesh gives way to the paper map for
/// every map mode. Passable land stays black there, and impassable land shows the parchment with its
/// hachures rather than its 3D texture. Keeping the texture at that zoom needs a patch to the paper
/// blend in <c>pdxterrain.shader</c>; not done.
///
/// Both files are patched from the installed game at every generation, so a CK3 update is picked up
/// by regenerating. If either anchor misses, that file does not ship: no map mode means the button
/// would open nothing, and no button means the mode is unreachable but harmless.
/// </summary>
public static class ImpassableMapMode
{
    public const string Key = "gen_impassable";
    public const string IconPath = "gfx/interface/icons/flat_icons/map_modes/gen_impassable.dds";

    public static void Write(string modDir, string gameDir)
    {
        if (WriteDefinition(modDir, gameDir)) WriteButton(modDir, gameDir);
    }

    /// <summary>
    /// The definition, added after vanilla's <c>simple_terrain</c> in vanilla's own file. A file of
    /// our own beside it would be tidier, but nothing shows the engine reads more than map_modes.txt
    /// from that folder (no vanilla DLC or workshop mod ships a second one), and patching the file it
    /// certainly reads also gives the block vanilla's <c>@zoom_step_*</c> variables.
    /// </summary>
    private static bool WriteDefinition(string modDir, string gameDir)
    {
        var patch = VanillaPatch.Open(gameDir, "impassable map mode", "gfx", "map", "map_modes", "map_modes.txt");
        if (patch is null) return false;

        // One set of parameters at every zoom step vanilla's filled modes switch at, so the look
        // does not change on the way out to the paper map.
        string Step(string zoom) => $$"""

            	gradient_parameters = {
            		zoom_step =					{{zoom}}

            		gradient_alpha_inside = 	1
            		gradient_alpha_outside = 	1
            		gradient_width = 			0
            		gradient_color_mult =		0
            		edge_width = 				0
            		edge_sharpness = 			0
            		edge_alpha = 				1
            		edge_color_mult = 			0
            		before_lighting_blend =		1
            		after_lighting_blend =		1
            	}
            """;

        string block = "\n\n# Procedural map: passable land black, impassable land as its terrain.\n"
            + $"{Key} = {{\n"
            + "\tcolor_mode = counties\n"
            + "\tselection = holding\n"
            + "\tfill_in_impassable = no\n"
            + "\n\tbarony_description = TERRAIN_MAP_MODE_TOOLTIP\n"
            + Step("@zoom_step_near")
            + Step("@zoom_step_mid")
            + Step("@zoom_step_far")
            + Step("@zoom_step_pre_flat_map")
            + Step("@zoom_step_flat_map")
            + "\n}";

        // The leading newline keeps "color_mode = simple_terrain" from matching as a header.
        patch.InsertAfterBlock("simple_terrain map mode", block, "\nsimple_terrain = {");
        return patch.Ship(modDir);
    }

    /// <summary>
    /// The picker button, a copy of vanilla's Simple Terrain button placed right after it, and the
    /// header line the picker shows while the mode is on, after Simple Terrain's.
    /// </summary>
    private static void WriteButton(string modDir, string gameDir)
    {
        var doc = GuiDocument.Open(gameDir, "impassable map mode button", "gui", "shared", "mapmodes.gui");
        if (doc is null) return;

        var vanillaButton = doc.Find("simple terrain button",
            n => n.IsBlock && n.Key == "icon_button_mapmode" && n.Name == "simple_terrain");
        if (vanillaButton.Node is { } source)
        {
            var button = source.Clone();
            button.Set("name", GuiNode.Quote(Key));

            var context = button.Descendants().FirstOrDefault(n => !n.IsBlock && n.Key == "datacontext");
            var icon = button.Descendants().FirstOrDefault(n => n.IsBlock && n.Key == "blockoverride"
                && n.Head.Contains("\"mm_icon\""));
            var buttonBlock = button.Descendants().FirstOrDefault(n => n.IsBlock && n.Key == "blockoverride"
                && n.Head.Contains("\"mm_button\""));

            if (context is null || icon is null || buttonBlock is null)
            {
                doc.Miss("simple terrain button", "its datacontext, mm_icon or mm_button has moved");
            }
            else
            {
                context.SetValue($"\"[GetMapMode( '{Key}' )]\"");
                // Explicit, as vanilla's Terrain button does: GetIcon looks the icon up by the
                // colour mode, which would be counties.dds, and that file does not exist.
                icon.Set("texture", GuiNode.Quote(IconPath));
                // Vanilla's hotkey belongs to Simple Terrain; a second button on it would steal it.
                buttonBlock.Children.RemoveAll(c => !c.IsBlock && c.Key == "shortcut");
                vanillaButton.InsertAfter(button);
            }
        }

        var vanillaHeader = doc.Find("simple terrain header",
            n => n.IsBlock && n.Key == "text_map_mode_header"
              && n.Field("visible") == "\"[IsMapMode('simple_terrain')]\"");
        if (vanillaHeader.Node is { } header)
        {
            var ours = header.Clone();
            ours.Set("visible", $"\"[IsMapMode('{Key}')]\"");
            ours.Set("text", "\"GEN_IMPASSABLE_HEADER\"");
            vanillaHeader.InsertAfter(ours);
        }

        doc.Ship(modDir);
    }
}
