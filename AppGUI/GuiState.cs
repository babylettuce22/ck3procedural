using System.Text.Json;
using System.Text.Json.Serialization;
using Ck3MapGen.Config;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The bits of the window that ought to survive closing it: where it was, how it was split, and
/// what it was pointed at.
///
/// Deliberately only the window. Settings themselves are *not* remembered here — a map is defined
/// by its heightmap plus its config, and silently reloading the last session's tuning would make
/// the tool's defaults depend on invisible state on disk. Config that is worth keeping is saved
/// explicitly as a preset, where it has a name and a file you can see.
/// </summary>
public sealed class GuiState
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; } = 1500;
    public int Height { get; set; } = 950;
    public bool Maximized { get; set; }

    /// <summary>
    /// The screen DPI the splitter sizes below were measured at; 0 in a file from before it was
    /// recorded, which is read as 96. <see cref="Load"/> rescales them to this screen, so a file
    /// carried to a scaled display — or the 96-DPI defaults on one — doesn't open with a cramped pane.
    /// </summary>
    public int LayoutDpi { get; set; }

    public int SettingsWidth { get; set; } = 430;
    /// <summary>The log's height while open; it folds to its header row when <see cref="LogOpen"/> is off.</summary>
    public int LogHeight { get; set; } = 200;
    public bool LogOpen { get; set; }

    /// <summary>The <see cref="Workspace"/> and World view on screen at close, by name.</summary>
    public string? Workspace { get; set; }
    public string? WorldView { get; set; }

    public string? HeightmapPath { get; set; }

    /// <summary>
    /// The size <see cref="HeightmapPath"/> is resampled to on load, when its own size is one the
    /// heightmap packer cannot tile and the offer to fix it was accepted. Kept so the offer is
    /// answered once per file rather than at every launch; re-checked against the file on the way
    /// back in, because the file may have been redrawn since.
    /// </summary>
    public int? HeightmapFitWidth { get; set; }

    /// <inheritdoc cref="HeightmapFitWidth"/>
    public int? HeightmapFitHeight { get; set; }

    /// <summary>
    /// Whether <see cref="HeightmapPath"/> is to be built at its own size even though that size is
    /// not one CK3 is known to render: the "build anyway, to test it" answer to the same offer the
    /// fit comes from. Remembered for the same reason, and replaced by whatever is answered for
    /// the next file chosen.
    /// </summary>
    public bool HeightmapAllowUnverifiedSize { get; set; }

    public string? View { get; set; }

    /// <summary>The last mode chosen in each strip category, so switching categories lands back
    /// where the user left that category rather than on its first entry.</summary>
    public Dictionary<string, string>? CategoryViews { get; set; }

    /// <summary>The settings section the pane was left on. Null or unknown means "All".</summary>
    public string? SettingsSection { get; set; }

    /// <summary>Recently opened heightmaps, newest first, for the chip's dropdown.</summary>
    public List<string>? RecentHeightmaps { get; set; }

    /// <summary>Where the last exported view PNG went.</summary>
    public string? ExportDir { get; set; }

    /// <summary>
    /// The dark palette. Read by <see cref="Theme.Dark"/> once at startup, so a change made from
    /// the View menu lands at the next launch.
    /// </summary>
    public bool DarkMode { get; set; }

    /// <summary>Whether the first-launch walkthrough has had its one uninvited showing.</summary>
    public bool WelcomeShown { get; set; }
    public string? PresetDir { get; set; }

    /// <summary>The Heightmap tab's own window facts: its splitter, and where its preset dialogs open.</summary>
    public int ForgeLeftWidth { get; set; }

    /// <inheritdoc cref="ForgeLeftWidth"/>
    public string? ForgePresetDir { get; set; }

    /// <summary>Where the Climate tab's import/export dialogs open.</summary>
    public string? ClimatePaintDir { get; set; }

    /// <summary>
    /// The Climate tab's "Use automatic climate" switch. Remembered beside the autosaved paint it
    /// qualifies: restoring the paint without the switch would put a bypassed paint back in use.
    /// </summary>
    public bool ClimateAutomatic { get; set; }

    /// <summary>Where the Climate tab's paint is kept between sessions, beside this file.</summary>
    public static string ClimatePaintAutosave => System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(Path_)!, "climate_paint.png");

    /// <summary>Where the impassable page's import/export dialogs open.</summary>
    public string? ImpassablePaintDir { get; set; }

    /// <summary>Where the impassable page's paint is kept between sessions, beside this file.</summary>
    public static string ImpassablePaintAutosave => System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(Path_)!, "impassable_paint.png");

    /// <summary>Which page of the Masks workspace was on screen.</summary>
    public string? MasksPage { get; set; }

    public string? LaunchArgs { get; set; } = "-debug_mode -developer -skip";
    public bool CloseOnLaunch { get; set; } = true;
    /// <summary>
    /// Where the game and the launcher's mod folder were last found, and what the last mod written
    /// was called.
    ///
    /// Remembered for the same reason the heightmap path is: they are answers about *this machine*
    /// rather than decisions about the map, and re-answering them every launch is work the user has
    /// already done. <see cref="Core.GameLocator"/> searches on every launch regardless — this only
    /// wins over the search when it still points at something real, which is what makes a hand-picked
    /// folder stick even on a machine where the search would have found a different install.
    /// </summary>
    public string? GameDir { get; set; }

    /// <inheritdoc cref="GameDir"/>
    public string? ModRoot { get; set; }

    /// <inheritdoc cref="GameDir"/>
    public string? ModName { get; set; }

    /// <summary>The last mod folder actually written, which is what "Open mod folder" opens.</summary>
    public string? LastModDir { get; set; }

    /// <summary>
    /// Worlds whose update the user turned down when opening them, by folder, with the version
    /// that was on offer: the question is asked once per world per version, not at every open.
    /// </summary>
    public Dictionary<string, string> SkippedWorldUpdates { get; set; } = [];

    /// <summary>
    /// What the last Quick world was made with, so the Quick page opens on it. A convenience, like
    /// the window's position: the seed in it is ignored and a fresh one drawn each visit.
    /// </summary>
    public QuickChoices? Quick { get; set; }

    /// <summary>
    /// The Azgaar page's last files and answers, so coming back after reworking the map in Azgaar
    /// is one click. Files that have since moved are dropped when the page opens.
    /// </summary>
    public AzgaarChoices? Azgaar { get; set; }

    /// <summary>
    /// The start page's "Remember my choice": when on, the next launch skips the start page and
    /// opens straight into <see cref="StartWith"/>, the card picked while it was on. Turning it off
    /// forgets the choice as well, so turning it back on never revives an old one silently.
    /// </summary>
    public bool RememberStartChoice { get; set; }

    /// <summary>The Quick history chronicle's "Highlights only": the biggest news alone while the years pass.</summary>
    public bool QuickHighlightsOnly { get; set; } = true;

    /// <summary>"Azgaar", "Quick" or "Complex": where a remembered launch opens. Null until a card is picked.</summary>
    public string? StartWith { get; set; }

    /// <summary>
    /// What the last run of each kind cost, phase by phase — the whole basis of the progress
    /// estimate. Two of them because writing the mod runs a dozen phases a preview never does, so
    /// one shared profile would over-predict every preview and under-predict every write.
    ///
    /// This <em>is</em> remembered across sessions, unlike settings: it is a measurement of the
    /// machine rather than a decision by the user, so restoring it silently is right, and the worst
    /// a stale one can do is make a bar move at the wrong speed once.
    /// </summary>
    public RunProfile PreviewRun { get; set; } = new();

    /// <inheritdoc cref="PreviewRun"/>
    public RunProfile WriteRun { get; set; } = new();

    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static string Path_ => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Ck3MapGen", "gui.json");

    /// <summary>
    /// Never throws. A corrupt or unreadable state file must cost the window's position and nothing
    /// else — refusing to open because a convenience file is malformed would be absurd.
    /// </summary>
    public static GuiState Load()
    {
        GuiState state;
        try
        {
            state = File.Exists(Path_)
                ? JsonSerializer.Deserialize<GuiState>(File.ReadAllText(Path_)) ?? new GuiState()
                : new GuiState();
        }
        catch (Exception)
        {
            state = new GuiState();
        }

        state.RescaleLayout();
        return state;
    }

    /// <summary>
    /// Brings the splitter sizes to this screen's DPI; see <see cref="LayoutDpi"/>. The window's own
    /// bounds are left alone: they are checked against the scaled minimum size on the way back in.
    /// </summary>
    private void RescaleLayout()
    {
        int from = LayoutDpi > 0 ? LayoutDpi : 96;
        if (from != Dpi.System)
        {
            SettingsWidth = SettingsWidth * Dpi.System / from;
            LogHeight = LogHeight * Dpi.System / from;
            ForgeLeftWidth = ForgeLeftWidth * Dpi.System / from;
        }
        LayoutDpi = Dpi.System;
    }

    /// <inheritdoc cref="Load"/>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path_)!);
            File.WriteAllText(Path_, JsonSerializer.Serialize(this, Format));
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>One recorded run: how big the map was, and what each phase cost on it.</summary>
public sealed class RunProfile
{
    /// <summary>Province raster megapixels, which is what phase durations are scaled by.</summary>
    public double Megapixels { get; set; }

    public List<PhaseTime> Phases { get; set; } = [];
}

/// <summary>One phase of a recorded run.</summary>
public sealed class PhaseTime
{
    public string Name { get; set; } = "";
    public double Ms { get; set; }
}

/// <summary>
/// A named settings file: every knob in <see cref="MapConfig"/>, as JSON.
///
/// The map size properties are not written. They are set from the heightmap on every run and are
/// not a user's to choose, so a preset that carried them would either be ignored or — worse — be
/// believed, and a config claiming a size the image disagrees with is a silent CK3 failure.
/// </summary>
internal static class Preset
{
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    /// <summary>Set from the image every run; see <see cref="MapConfig.Width"/>.</summary>
    private static readonly string[] FromImage =
        [nameof(MapConfig.Width), nameof(MapConfig.Height),
         nameof(MapConfig.WorldWidth), nameof(MapConfig.WorldHeight)];

    /// <summary>
    /// Lives on the config only because the PropertyGrid needs somewhere to put it, and decides
    /// what the grid shows rather than what the map is. Carrying it would let someone else's
    /// preset change your view.
    /// </summary>
    private static readonly string[] ViewOnly = [nameof(MapConfig.ShowAdvancedSettings)];

    private static bool Saved(System.Reflection.PropertyInfo p)
        => !FromImage.Contains(p.Name) && !ViewOnly.Contains(p.Name);

    public static void Save(MapConfig config, string path)
    {
        var values = Settable(config)
            .Where(Saved)
            .ToDictionary(p => p.Name, p => p.GetValue(config));

        File.WriteAllText(path, JsonSerializer.Serialize(values, Format));
    }

    /// <summary>
    /// Applies a preset over the live config in place, so the PropertyGrid keeps pointing at the
    /// same object. Unknown keys are skipped rather than fatal: a preset written before a setting
    /// existed should still load, minus that setting.
    /// </summary>
    /// <returns>How many settings were applied.</returns>
    public static int Load(MapConfig config, string path) => LoadJson(config, File.ReadAllText(path));

    /// <summary>As <see cref="Load"/>, from the JSON itself — such as the block in a mod's <c>proctool.txt</c>.</summary>
    public static int LoadJson(MapConfig config, string json)
    {
        var document = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? [];

        int applied = 0;
        foreach (var property in Settable(config))
        {
            if (!Saved(property)) continue;
            if (!document.TryGetValue(property.Name, out var element)) continue;

            var value = element.Deserialize(property.PropertyType);
            if (value is null) continue;

            property.SetValue(config, value);
            applied++;
        }

        // A full record written before the circulation model existed (2026-12-16) was made with the
        // band model. Left to the new default it would regenerate as a different world — the
        // climate moves the rivers, and the rivers the provinces — so it keeps the model it had.
        // A partial preset that says nothing about the climate leaves the setting alone.
        if (!document.ContainsKey(nameof(MapConfig.ClimateMethod))
            && document.ContainsKey(nameof(MapConfig.ConvectiveRainStrength)))
        {
            config.ClimateMethod = ClimateMethod.Bands;
        }

        return applied;
    }

    /// <summary>
    /// Puts every setting a preset carries back to its default, in place, so the PropertyGrid keeps
    /// pointing at the same object. What a preset leaves alone — the map size, the grid's view
    /// switch — is left alone here too.
    /// </summary>
    public static void Reset(MapConfig config)
    {
        var fresh = new MapConfig();
        foreach (var property in Settable(config))
            if (Saved(property)) property.SetValue(config, property.GetValue(fresh));
    }

    /// <summary>
    /// Whether every setting a preset carries is at its default: compared as a preset would write
    /// them, so a list or object setting compares by content rather than by reference.
    ///
    /// The seed is not compared. The window rolls a fresh one at every launch, so it differs from
    /// the default without anyone having chosen anything.
    /// </summary>
    public static bool IsDefault(MapConfig config)
    {
        var fresh = new MapConfig();
        foreach (var property in Settable(config))
        {
            if (!Saved(property) || property.Name == nameof(MapConfig.Seed)) continue;
            string mine = JsonSerializer.Serialize(property.GetValue(config));
            string theirs = JsonSerializer.Serialize(property.GetValue(fresh));
            if (mine != theirs) return false;
        }
        return true;
    }

    private static IEnumerable<System.Reflection.PropertyInfo> Settable(MapConfig config)
        => config.GetType().GetProperties()
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0);
}
