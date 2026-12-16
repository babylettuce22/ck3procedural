# Features in detail

This page holds the longer explanations behind the summary in the [README](../README.md).

- [Quick and Complex](#quick-and-complex)
- [Heightmaps and map size](#heightmaps-and-map-size)
- [Painting the climate](#painting-the-climate)
- [Finding the game and output folder](#finding-the-game-and-output-folder)
- [Editing worlds](#editing-worlds)
- [What is generated](#what-is-generated)
- [Azgaar imports](#azgaar-imports)
- [Vanilla cultures and faiths](#vanilla-cultures-and-faiths)
- [Languages, names and calendar](#languages-names-and-calendar)
- [Faith icons](#faith-icons)
- [Native rank titles](#native-rank-titles)
- [Coats of arms](#coats-of-arms)
- [How generation works](#how-generation-works)
- [Validation and current limits](#validation-and-current-limits)

## Quick and Complex

The start page offers two ways to make a world from scratch, and a third for
[Azgaar imports](#azgaar-imports). **Quick** asks for a few choices in four steps and leaves
everything else at good defaults; **Complex** is the full generator. They are not two
generators: a Quick run resets the settings to their defaults, writes its choices over them, and
runs the same pipeline and mod writer as Complex. Quick tends to give the most complete,
best-looking worlds, and a common path is to make a world there and fine-tune it in Complex.

### What Quick asks

- **Map:** a map type (Continents, Pangaea, Twin Continents, Inland Sea, One Great Island,
  Archipelago, [Tectonic](#tectonic-worlds), or one of the set pieces The Crater, The Drowned
  Crater, The Scar, The Rift, The Spine and The Wall), or **Import heightmap**. Then a seed,
  **Relief** (Lowlands, Standard or Highlands) and **Mountains** (Ranges or Classic; Tectonic
  has its own). **Shape the plates…** opens the Tectonic window, and **Surprise me** picks for
  you. Any other Forge preset in `assets\forge-presets` shows up as one more map type.
- **World:** Size (Small 4096×2048, Standard 8192×4096, Large 9216×4608, Vanilla 18432×9216, or
  Custom), Era (867, 1066 or 1178), Climate (Northern, Temperate, Warm or Whole globe) and
  Provinces (Fewer and larger, Balanced, or Many and smaller).
- **People:** Cultures and faiths, either Invented or Real CK3's own laid onto the map. Invented
  peoples add **Religion…**, **Inspiration…** (real-world culture and face themes, several at
  once) and Fantasy (None, Low or High, with **Race mix…**). Then Politics (Fragmented, Kingdoms
  or Hegemony, with **Governments…**), Rulers (Historical, Mixed, Women rule or Equal), and the
  extras Wilderness, Wars at the start, Native titles, Native realm names and Detailed paper map.
- **Review**, then **Create my world**. The done screen offers **Simulate its history** (the
  History workspace's simulation without its controls; the game begins in the year you stop
  it), **Edit this world**, **Settings in Complex** and **Make another**.

Every setting Quick does not ask about keeps its default, and a Quick world always gets
Additional Bookmarks. To change anything else, make the world in Quick and use **Settings
in Complex**.

### What only one of them does

Only Quick draws the set pieces (the crater, rift, wall and so on are placed by the seed, named,
and lettered on the paper map), gives Relief its regional form (some regions plains, others
rugged), takes several Inspiration themes at once, and has the Tectonic window. Its Religion,
Governments and Race mix dialogs are shortcuts: Complex reaches the same results through
individual settings. **Regen last** on the start page remakes the last Quick world exactly, with
the same choices and seed, over the same folder; **Make another** keeps the choices and rolls a
new seed.

Only Complex can **Preview** (F5) without writing a mod, change any setting (the grid has a
search box), start in any year or at any climate latitude, apply
[climate paint](#painting-the-climate) and impassable paint (a Quick run ignores both: its
climate is the one its page chose), choose the vanilla region for Real CK3 peoples (Quick lets
the seed decide), sculpt terrain, save and load presets, build a heightmap at a size CK3 is not
known to render, and run the full History workspace.

### Your own heightmap in Quick

**Import heightmap** takes a grayscale PNG, black for deep water and lighter for higher ground.
It is fitted to the size chosen on the World step, which must be one CK3 is known to render.
With an imported heightmap the seed, Relief and Mountains choices are hidden and the standard
terrain mix is used. To sculpt it, or to build at the image's own size, use Complex.

### Moving between them

**Edit this world** on the done screen opens the mod just written in the world editor, where its
realms, rulers, cultures and faiths are changed in place, without generating again. Run its
history first if you want one: the done screen's history is not available once the world is open
in the editor. **File > Return to generator** leaves the editor for Complex, with the world's
settings still there.

**Settings in Complex** opens the same world in Complex with all its settings, so anything can
be changed and the mod written again over the same folder; after a failed run, **Show details in
Complex** opens the log. Nothing flows the other way. Quick starts from the defaults every time,
so settings changed in Complex never leak into a Quick world. Before replacing them, Quick saves
them as a preset, which **Load preset** in Complex brings back. The Quick page always reopens on
the last Quick choices with a new seed.

## Heightmaps and map size

The heightmap supplies the map dimensions, coastline, and relief. Generation can rescale its
heights and carve navigable rivers, so the exported heightmap is not necessarily identical
to the input. A Forge preset supplies terrain in memory without a separate PNG export.

The code's known-rendering size list is **4096×2048, 5120×2560, 6144×3072, 8192×4096,
9216×4608, and 18432×9216**. Other dimensions can produce missing terrain in CK3.
Use `--fit-heightmap` to resample a PNG to a size in that list, or
`--allow-unverified-size` to explicitly try its original dimensions. These options are
mutually exclusive; fitting applies to PNG inputs, not Forge presets.

For images drawn on a different height scale, `--normalize-heightmap` or `--shift-heightmap`
can adapt sea level. Each accepts an optional source sea level on a 0–255 scale. The GUI
exposes the corresponding settings. An Azgaar JSON file must align with the heightmap;
it does not replace it.

### Tectonic worlds

The **Tectonic** map type builds the whole world from a simulation of drifting plates rather
than from noise. Plates carry continents across a wrapping grid: where two continents collide
the crust piles up into a mountain belt and, after long enough, the plates weld into one; ocean
floor dives under continents and raises volcanic ranges inland of the coast, or island arcs
where two oceans meet; plates pulling apart open new seas, and the largest continent is rifted
in two a few times a run. Ranges that stopped growing long ago are lower and more worn than
young ones, and hotspots leave chains of volcanic islands behind the plates passing over them.
The result is dressed with the same crest detail, rolling hills and erosion as the other map
types (`assets/forge-presets/tectonic.json`).

**Shape the plates…** on the Quick page's map step opens the Tectonic window beside the main
one. Its first group of dials is the world's story (plates, land, world age, restlessness, how
gathered or scattered the continents are, and where they start); changing one marks the preview
as out of date until **Run the plates**, which draws each step as it comes. World age is only
where a run stops by itself: **Keep running** takes the plates on past it for as long as you let
them, **Pause** takes the world from the step it stopped at, and scrubbing the replay back to an
earlier step offers **Use step N** to take the world from there instead. The step is saved with
the Quick choices, and a run stopped at a step is the same world, bit for bit, as one made
straight to it, so the world you watched is the one that gets generated (rifts come on fixed
steps rather than fractions of the run for this reason). Long runs keep their land: collisions
use continent up, and island arcs and coastal shelves build it back while the world is short of
its starting share.

**Arrange the start**, beside the view tabs, lays the plates out by hand before a run. It opens the
last run's own start (or the last hand-made one) with a handle on every plate and an arrow for
its heading, and colours every boundary by what it will become once the plates move: red where
continents will collide and a great range rise, orange where ocean dives under land, yellow
island arcs, purple rifts and grey slides, with the land shaded where ranges will stand. The
colours are the simulation's own reading of that start, recomputed as you edit. The tools are
Move (drag a handle), Steer (drag an arrow's tip for direction and speed), Split (draw a line
across a plate: the halves pull apart), Merge (click two plates) and Land (paint the first
continents; Shift sinks them); the selected plate's speed, heading and "hold still" sit under the
map. An arranged start is part of the world's story, so it waits for Run the plates, and it is
saved with the Quick choices; a run from it keeps the map's seams where they are, so things stay
where they were put. While a start is arranged by hand the Plates dial is locked (the layout has
its own count) and a line under it offers **Edit** and **Discard**; Reroll and Back to defaults
drop it too. Every change to the start can be taken back with **Undo** (Ctrl+Z) and put back with
Redo (Ctrl+Y), Discard included; Escape cancels a drag in progress, and otherwise leaves Arrange.

The Plates view tints each plate and draws an arrow from its middle for where it is heading, on
the finished world and on every frame while a run is watched. Frames are dressed with the same
preview stages as the finished world, so the picture keeps its look when the run ends. The grid
wraps but the map does not, so the finished world is cut where its edges cross the most sea; when
that is not where the run began, the last frame slides across to the new edges as the finished world fades in over it. While a
run goes, the log and the CK3 chips belong to the last finished world and are greyed. Keys: F5
runs the plates, Space pauses a run or plays the replay, and a double-click on a dial's name puts
it back to its default.

The second group dresses the finished run and shows as it moves (mountain height
and width, worn or jagged ranges, the coastline, volcanoes, and whether the sea closes the map
edges). The seed, Reroll and Back to defaults sit in the panel's footer, so they stay in reach
however far the dials scroll. Everything set there goes to the Quick page as it changes; the page's own relief choice
scales the mountains. Regional relief is not used for this type: the plates already decide
where the rugged ground is.

Forge output is handed to the generator as already on CK3's height scale, so the preset ends in a
**Fit to CK3** stage: nothing sits in the few steps under the waterline (19/255) where CK3 draws
water as wet ground, land runs from the first step above it to a peak under the ceiling, and
land heights are spread by rank like the shipped map types' so terrain tiers, the impassable cut
and the snow line see the hypsometry they were tuned on. The window measures its preview against
these and shows the result as the "Fitted for CK3" chips. `--verify-tectonic-window [capture.png]`
drives the window off-screen.

## Painting the climate

The **Climate** tab paints the kind of environment you want over the heightmap, in Köppen-map
colours: choose a climate from the palette (rainforest, monsoon, savanna, hot desert, steppe,
Mediterranean, oceanic, humid subtropical, continental, subarctic, tundra, with cold desert,
cold steppe and ice cap under *More climates*) and brush it over a region. Each brush is a
climate profile — a sea-level temperature, a seasonal swing, a yearly rainfall and its summer
share — rather than a finished biome, so the generator blends the paint into its own climate by
stroke weight, applies the lapse rate from the real relief, and only then classifies. A rainforest
brush over a range gives tropical lowland and cooler highland; overlapping soft strokes give a
transition rather than a border. Three views show what you asked for (*Paint*), what the model
now predicts (*Climate*), and an approximate landscape (*Landscape*); the prediction updates in
the background after each stroke.

An unvisited tab changes nothing, unpainted ground stays automatic, and **Use automatic climate**
bypasses the paint without deleting it. With an Azgaar export, its climate and biomes remain the
starting point and painted areas take precedence locally. The paint is saved beside a preset as
`<preset>.climate.png`, restored between sessions, and can be exported for `--climate-paint`.

## Finding the game and output folder

`Core/GameLocator.cs` searches Steam libraries and common installation locations. It also
resolves the user's Documents folder for the CK3 launcher mod directory, including redirected
Documents folders. Use **Game folder…** or CLI `--game` if automatic detection finds the
wrong installation.

Export produces a mod directory and a sibling `.mod` launcher file. On the CLI, a bare
`--mod` name is placed in the detected launcher mod directory; a path selects a specific
output directory. `--mod` without a value uses the default `proceduralmap` folder.

## Editing worlds

There are two editing paths:

- **A world generated in the current session:** inspectors and edit overlays update the
  generated world; the overwrite path re-emits affected content.
- **An existing generated mod:** use **Open generated world… (WIP)** or
  `--edit-world <directory>` to open its exported files. Edits
  are applied to source ranges, preserving comments, whitespace, UTF-8 BOMs, and unknown
  fields rather than regenerating the world.

Opening a world written by an older version asks first whether to update it: **Update its
files**, **Regenerate it**, or **Open as it is**. It is asked once per world per version, and a
world whose files have already been refreshed is not asked about again.

A world ships whole copies of the game's interface files, so one made on another version of CK3 can
show raw text or empty panels in some windows. From v0.97 each world records the CK3 version its
interface was made from. The start page, the world list and opening a world flag one that doesn't
match the installed game, and **Update its files** brings it up to date. Worlds written before v0.97
carry no such record and are not flagged.

The start page's **Edit a world** card (and **Edit a world…** in the File menu) lists the worlds in the mod folder (name, the version that wrote
each, when, and how many saved edits it carries) with **Open**, **Update…** and **Browse…** for a
world kept elsewhere.

Counties, duchies and kingdoms have a **De jure liege** field: choosing another title of the tier
above moves the title, with everything under it, to the end of that title in `landed_titles`.
Only the de jure map changes; who holds what and who answers to whom is left as it is. The move
is recorded with the other edits and made again when the world is regenerated. Baronies cannot be
moved between counties, and a title cannot be moved to the top level.

On a world of vanilla titles, a title can be renamed like any other. The new name is written over the
game's in this mod only, its adjective follows until it is given one of its own, and the title's
culture-specific names are dropped, since they would be shown instead of the new name.

The **Cultures** and **Faiths** views can be painted on. The bar above the map has a **Paint**
switch and a list of the world's cultures or faiths; with it on, dragging the left button across
the map gives every county the brush crosses that culture or faith, and the middle button pans.
A right-click loads the brush with whatever is under the cursor.
Each county painted is an ordinary edit to its provinces, so it is saved, reverted, checked and
carried over like one made in the inspector.

The **Holdings** view colours every barony by what stands in it (castle, city, temple, tribal
hold, nomad camp, temple citadel, or nothing yet), with a legend, both while generating and on an
opened world. On an opened world it is painted the same way, barony by barony rather than county
by county; wilderness is left alone. The first barony of a county is its capital, and the world
check refuses a held county whose capital has been emptied.

The last choice on the Holdings brush, **Wilderness (whole county)**, turns the counties a stroke
crosses into wilderness the way the generator writes it: held by the wilderness holder on its
government and under no liege, the capital a wilderness holding and the other baronies empty, its
people the Unsettled culture and faith. Whatever made it a town goes too: its settlement size and
districts (which CK3 1.21 draws a town's buildings from), its prosperity, and any holding or holder
dated for a later bookmark; a special building's own district stays. The stroke shows in the view
as it is drawn and becomes one change when the button is let go. A ruler the stroke leaves with no
land at all is offered to be removed along with the family who live with them (spouses and
descendants who hold nothing), so nobody is left standing about in the new wilds; someone a title's
past still names dies the day before the start instead of vanishing, and anyone on the start screen
stays. Removing a person also takes out what the start-of-game script does with them: alliances,
starting wars and artifacts handed over. `--make-wild <mod> <county>…` does the same from the
command line. A ruler left with a title and no county is named in the log, and
the world check flags them until they are given land. Granting a wild county to someone in
**People** settles it again: it takes their government, its capital the holding that government
builds, and its people their culture and faith. The brush is offered only on a world written with
a wilderness.

Every change to an opened world can be undone and redone (**Undo** and **Redo** on the toolbar,
Ctrl+Z and Ctrl+Y, from the main window or an inspector). A brush stroke is one step however many
counties it crossed. The **Changes** list on the left names each step since the world was opened
and marks the one the files on disk are at; clicking a step puts the world there. Undo reaches
back across a save, and across **Revert all**. While a world is open the window is an editor: the
generator's heightmap, seed, preview and settings leave the toolbar and the left pane, which shows
the world, a **Check world** button and the change list instead.

An opened world can also gain and lose things. **Add or remove** on the left pane makes a new
duchy, kingdom or empire (empty until titles are moved under it de jure, or titular), a new dynasty
with its founding house, and a new culture or faith as a copy of one the world has, under its own
name; it removes a title that has nothing left under it, a house (its members become lowborn), and
a culture or faith, whose counties and people go to the one named in its place. A copied culture is
added last in its file, the one place a campaign already saved on the world can take it. Counties
and baronies belong to the map and are neither added nor removed. Generated text elsewhere in the
mod that still names a removed key is listed in the log, not rewritten.

**People** opens everyone in the world's character history: a searchable list, rulers first, and
for whoever is picked a family tree of grandparents, parents, spouses and children, each a click
away. From there a person is added (alone, or as a child of the one on show) or deleted, given a
father, mother or house, married or unmarried on a date, given or stripped of a trait (picked from
every trait the game would load for the world, by its in-game name and category), and has
their birth and death dates changed; a title is granted to them, taken from them, or put under
another liege or none, all as of the start date. Double-clicking anyone opens the ordinary
inspector for their name, skills, culture, faith and gold. The editor refuses a parent who
descends from the child, a mother who is a man, a circle of lieges, and deleting someone a title
or the start screen still names.

Each of these is one undo step like any other edit; **Revert all** takes the world back to how it
was opened. They are saved in the mod's own files and are not recorded for a regenerate: generating
the mod again writes the generator's own people and titles. `--verify-world-surgery <directory>`
exercises every one of them on a throwaway copy of a written world.

Before a save, the edited world is checked across its files: title holders who do not exist, are
dead or are not yet born at the start date; lieges that are missing, unheld or do not outrank
their vassal; capitals and holy sites that are not counties of this world; cultures and faiths
nothing defines; counties with no baronies. Anything serious the session's edits introduced is
listed with the choice to go back or save anyway; what the world already had when opened is only
logged. `--check-world <directory>` runs the same check from the command line and exits 1 when it
finds a problem.

The existing-world editor exposes supported fields for titles, provinces, cultures, faiths,
characters, dynasties, houses, holy sites, and coats of arms. Matching bookmark display names
are updated when a character is renamed. **Save edits** writes changed files and backs up
the originals under `%LOCALAPPDATA%\Ck3MapGen\WorldBackups`. It refuses to save if a loaded
file has changed externally; reopen the world to load those changes.

Saving also records the edits in `proctool_edits.json` beside the mod, the same file a
generating session keeps, so writing that mod again (from the window or the command line) lays
them back over the new world. This covers title names, colours, capitals, development and realm
words; culture and faith names, colours and properties; religion names; a ruler's name, skills,
traits, gold, prestige, dread and legitimacy; dynasty and house names and arms; moved holy
sites; and a province's culture, faith and holding. The log names anything saved that is not
covered, such as a special district slot or a character who holds no title. Each edit is matched by key and generated name, so
it only lands where the same title, culture, faith or ruler is generated again. An edit that
finds nothing to land on is listed in the log with the reason (the key is gone, or it now belongs
to something generated under another name) and stays in `proctool_edits.json`, so it is tried
again on the next write; **Revert all** discards those along with the rest.

Files changed by hand are kept the same way. Every write records what it wrote
(`proctool_manifest.json`), so the next write can tell which files were changed, added or deleted
since. Those are copied to `%LOCALAPPDATA%\Ck3MapGen\WorldBackups` and put back over the new
world, unless the generator now writes that file differently; then the new file stays, the log
says so, and the hand-edited copy is in the backup.

**Update an old world…** on the start page offers two things for a world an older version wrote.
*Update its files* copies in this version's hand-written content and interface patches and leaves
everything generated alone. *Regenerate it* (`--regenerate-world <mod folder>`) writes the whole
world again from its own record: the same heightmap, seed and settings, with saved edits and
hand-edited files carried across. Before clearing anything it checks that this version still cuts
the same counties from the map and stops if it does not (`--force` writes anyway), and it backs up
everything except `gfx` first. Afterwards it reports how many titles, cultures, faiths and rulers
came back under the same key and name. *Regenerate fresh* (`--regenerate-world <mod folder>
--fresh`) is the same write with nothing carried across: the world comes out as the generator
makes it, without the edits saved in the world editor, anything added or removed there, or files
changed by hand. It says how many of each it is about to leave out and asks first; all of them are
in the backup, and the edits file is taken out of the mod so a later regenerate does not bring them
back. A history accepted for the world is part of its record and stays. The same thing is a button
in the world editor, **Regenerate fresh…** on the left pane: it lists what will be left out, unsaved
changes included, regenerates, and reopens the world. A world whose heightmap came from the Forge or a noise
source has no file path on record, so it is regenerated from the window instead: load the same
source and Write mod onto the same folder.

**Saved campaigns** are protected by a save check on all three ways a written world changes. It
compares what a save holds on to in the world's files, before and after, by rules measured in the
game (CK3 1.21.1) and not assumed:

- Cultures are matched to a save by their place in the list, not by name. One added ahead of the
  others, or one removed, silently swaps every later culture's people. Adding one last is safe.
- Titles are matched by key. A key that disappears takes that title's saved state with it, and a
  barony moved to another province moves land between counties.
- A struggle removed while one is under way crashes the campaign on its first day.
- Anything else removed (a trait, building, modifier, law and so on) is dropped from the campaign
  and the game plays on. This is reported, not refused.

*Update its files* runs the check first and changes nothing if a save would break, unless you say
to go ahead (`--force` on the command line). *Regenerate it* can only know once it has written, so
it reports the verdict afterwards and points to the backup. The world editor asks before a save
that would break campaigns, and after a save says when edits only reach new games: a campaign in
progress picks up names and colours, but keeps its own de jure map and its own county culture,
faith and holdings. `--save-check <world as it was> <world as it is>` runs the same comparison on
any two copies of a world, and exits with 1 when a save would break.

This is an editor for the generator's output layout, not an arbitrary CK3 mod or save-game
editor. Opening a world requires `descriptor.mod`, `map_data/provinces.png`, and
`common/landed_titles/00_landed_titles.txt`. Only map layers recoverable from the exported
mod are available; unsaved simulation layers are not reconstructed. Editing does not
regenerate historical prose or portrait DNA.

## What is generated

Output depends on the settings, available game data, and generated world. The main groups are:

| Area | Content |
| --- | --- |
| Map data | Heightmap, packed/indirection atlases, province and river rasters, province definitions, adjacencies, terrain, and seasons. |
| Map graphics | Terrain textures and masks, water and snow textures, flatmap, holding locators, trees, animals, bridges, and map objects. |
| Titles and settlements | De jure hierarchy, realm borders, capitals, holdings, development, and title names and colours. |
| Peoples and religions | Cultures, heritages, languages, name lists, faiths, faith icons, doctrines, holy sites, and ethnicities. |
| Characters and history | Rulers, houses, dynasties and their coats of arms, ancestors, formation history, starting wars, bookmarks, portraits, and chronicles. |
| Military and artifacts | Generated men-at-arms and associated innovations, regalia, and composed weapon and armour assets. |
| Regional content | Centers of the World and wonders, regional struggles, routes, Silk Road and steppe content, and formation decisions. |
| Governments | Government assignment, administrative and nomadic content, hegemony support, and dynastic-cycle integration. |
| Optional systems | Wilderness and colonisation, county ruins, fantasy racial traits and morphology, and generated Restorationist and inversion-cult societies. |
| Integration | Localization, GUI changes, defines, and compatibility declarations and patches for the replacement world. |

Many systems combine generated files with hand-maintained file sets in `BaseFilesToCopy/`.
Wilderness, ruins, and fantasy content are gated by their settings; ruins also require
wilderness. Fantasy ethnicities are off by default. Societies combine generated world state
with the static `Societies` file set; they are off by default and hidden in the normal
settings, and `--societies` turns them on. The older `SocietyPrototype` set is a separate
reference implementation; `--society-prototype` ships it in place of the generated societies.
The presence of a magic setting does not represent a completed procedural magic system.

Adult heads of generated faiths begin office with at least 20 Learning. Spiritual heads receive
at least three-star Learning education; temporal heads keep their existing education specialty.
This applies at the starting bookmarks and to successors or newly created heads in play.
Higher skills and education are retained, and childhood education proceeds normally.

Generated faiths that already elect their spiritual head register new duchy-tier sees with a
permanent Synod Seat. Registration follows the founding title transfer by a day; a yearly check
by the Head of Faith repairs missing registrations, including sees in older saves. Existing seats
keep their succession and survival rules. Temple baronies and the Head of Faith receive no new
seats. A personal appointment marked `gen_synod_personal` is removed when its holder receives a
permanent seat or becomes Head of Faith. Personal titles are excluded from permanent-seat recovery.
Generated clerical-region faiths skip vanilla's automatic cardinal refills and seeding toward ten.
Their Head of Faith can instead use **Appoint Synod Member** to give an eligible same-faith cleric
a personal seat, and a ruler can petition the head to seat their court chaplain. Both routes share
one allowance (one personal seat per three permanent seats, minimum one), charge only when the
seat is granted, and recheck eligibility and capacity on acceptance; see
`docs/synod-personal-appointments.md`. Their see-founding, influence-vote, and Legation
eligibility systems remain in place.

Run `python tools/verify_synod_registration.py --game "<CK3 game directory>"` to check the scripts'
vanilla fallback bodies, references, persistent links, and localization encoding. This checks
source compatibility; [the runtime checklist](synod-registration-checks.md) covers actual elections,
title changes, and save/reload behavior in CK3.

### What a heritage's people want

CK3 1.21 gives every heritage trade-good tastes: its housing wants a comfort food, its courts a
finery and its temples a votive good, and many have a regional custom besides (castles that want
wine, garrisons that want horses). A need that is met pays out in popular opinion, prosperity,
prestige or tax, and raises that good's price in the local market. Generated heritages get the
same: one housing, one court-finery and one votive taste each, and up to two customs.

A people tends to want what its homeland has. Each taste is a seeded draw weighted by how common
vanilla makes it and by how much richer the heritage's home counties are in the good (or in what
the good is made from) than the world at large, so most needs can be met at home and some have to
be traded for. Fantasy races lean the draw (dwarves towards gold and gems, wood elves honey and
amber, gnomes copper and ceramics) and each has a custom of its own, such as dwarven castles and
cities wanting gold for their mints. Customs that sit on tribal buildings are only given to
undeveloped peoples.

Only vanilla's own tastes are used, so the heritage tooltip and the buildings describe them
without anything being overridden. Vanilla heritages placed on the map keep their own. The
generation log tallies the world's choices under `heritage demands`, and each heritage's block in
`common/culture/pillars/00_generated_pillars.txt` has a comment saying what its home is rich in.
The same seed and settings give the same tastes.

## Azgaar imports

The importer uses the export's names and name bases, province and state domains, political
hierarchy, government forms, religions and their ancestry, cultures, climate, and biomes.
Imported climate is combined with the local model's seasonal and relief detail. Terrain
relief still comes from the heightmap. Race tags on imported cultures can inform fantasy
ethnicities when that feature is enabled.

The generator fills in content the export does not supply, including CK3 characters,
dynasties, and prehistory. Importing is a translation into CK3's hierarchy and systems;
settings that conflict with imported data are identified in the GUI.

## Vanilla cultures and faiths

`ContentSource` (`--content vanilla`) lays a region of CK3's real world onto the generated
map. The generator picks a window of vanilla's map holding about as many counties as the
generated map has, shaped like its land, and projects the map onto it. Several seeded windows
are tried, and the one whose peoples best suit the generated land wins. `VanillaRegion`
(`--vanilla-region world_europe`) confines the window to one or more of vanilla's geographical
regions; a region smaller than the map is taken whole with its nearest neighbours.

- **Titles.** Every empire, kingdom, duchy, county and barony is a vanilla title with its
  vanilla name, arms and culture-specific names. They are laid on top down: the map's empires
  take vanilla empires, their kingdoms that empire's kingdoms, and so on, so every title keeps
  the generated map's shape and sits inside its real parent.
- **Characters.** Each ruler is the character vanilla's history has holding that title at the
  start date, written with their vanilla traits, parents, marriages and dynasty, plus enough
  of their family (ancestors, siblings, children, spouses) to make a house. A title vanilla gives
  nobody, or a county vanilla keeps in a king's demesne, keeps a generated ruler.
- **Cultures and faiths.** Each county has the culture and faith its vanilla county had at the
  Advancement Year. Vanilla definitions, name lists, innovations, doctrines and localisation are
  used unchanged; the mod only references their keys.
- **Realms.** The independent realms and their vassal dukes are vanilla's own at that date. Each
  ruler sits in the realm's vanilla capital, or in a county of the real ruler's own people and
  faith, so the Byzantine emperor is Greek and Orthodox.
- **Holy sites and heads of faith.** Holy sites stand in their vanilla counties when the map has
  them, and heads of faith such as the Papacy are seated in their vanilla capitals.

With an Azgaar import the export's hierarchy and states are kept and vanilla titles are laid
onto them the same way. The mode cannot be combined with fantasy ethnicities.

To see what the installed game offers, or one culture or faith in full:

```powershell
dotnet run -- --vanilla-catalog
dotnet run -- --vanilla-catalog catholic
```

## Languages, names and calendar

Generated names use a phonology, lexicon, and language flavour. Heritages have related
language families and cultures have dialects, so related peoples can share recognizable
name elements. Faith names can use a liturgical register. Azgaar imports also use the
export's names and Markov name bases.

The world also gets its own calendar in the language of its most widespread people: twelve
month names, often built from that language's words for the season and for "moon", and an era
after every year ("12 Talvenmoon 900 TR"). Names can be typed on the Calendar tab (or with
`--calendar-era` and `--calendar-months`); anything left blank is generated, and an Azgaar
export's own era is used before a generated one. Turn it off with World Calendar in World State,
or `--no-calendar`. Worlds using vanilla cultures and faiths keep CK3's calendar.

To sample a language without generating a map:

```powershell
dotnet run -- --languages Norse 4242 family
```

Omit the flavour name to sample all flavours. The implementation lives in
`MapGen/Language/`: `Language.cs`, `Phonology.cs`, `Lexicon.cs`, and `LanguageFlavour.cs`.

## Faith icons

Every generated faith gets its own icon, rendered as a relief: a symbol raised from metal,
stone or wood, lit from the upper left, in vanilla's 100×100 format.

- **Religions share a symbol.** Each religion takes one motif family (suns, crescents, crosses,
  a world tree, knots, wheels, antlers and so on), chosen from its faiths' tenets and
  whether it is Abrahamic-shaped. No two religions share a family. Faiths within it vary the
  motif, frame and material, as vanilla's Christian faiths are all crosses.
- **Material follows standing.** Unreformed faiths are carved in wood, stone, bone or iron;
  reformed ones are cast in bronze, verdigris, silver or jade; Abrahamic-shaped faiths and faiths
  with a head are gold, silver, electrum, obsidian or enamel. Unreformed faiths also get the icon
  they will show once reformed.
- **The inlay is the faith's colour.** Gems, bosses and medallion fields are enamelled in the
  faith's map colour, and redrawn when the colour is edited.

Choosing a vanilla icon in the Faith inspector replaces the generated one. Turn the feature off
with Generated Faith Icons in Cultures and faiths. The designs live in `MapGen/Peoples/FaithIcons.cs`
and the renderer in `Emit/Relief/`.

## Native rank titles

Optional, and off by default. With Native rank titles on (Cultures and faiths, or the Quick
generator's People step), each generated culture styles its rulers in its own language. Its
counts, dukes, kings and emperors, and its chieftains, governors and priest-rulers, get words
built from its tongue's roots. A duke is war + lord and an emperor is great + king, so sister
cultures end up with related words. Native realm names does the same for Barony, County,
Duchy, Kingdom and Empire. The two options work independently.

- **Variants follow the ruler's situation.** A sovereign duke is a prince. March, palatinate
  and castellany contracts have their own titles. A ruler holding two or more duchies or
  kingdoms is a grand duke or high king. A people ruled under another religion takes its
  crown's words from that religion's holy tongue.
- **A realm uses its top liege's words**, as the English vocabularies do.
- **Hovering a native word in game shows its English equivalent** (King, Margrave, Duchy). Turn
  this off with Native rank tooltips.

To sample the words for a language, `--languages` prints them. The coining is in
`MapGen/Titles/NativeTitles.cs` and the game files in `Emit/Culture/NativeRankWriter.cs`. From the command
line: `--native-titles`, `--native-realms`, `--no-rank-tooltips`.

## Coats of arms

Dynasty and house arms are rolled with vanilla's own heraldry rules, read from the installed
game: its weighted templates, tincture lists and emblem lists, with the regional sets (kamon,
Byzantine rondels, steppe tamgas, Iberian bordures and so on) chosen by the same culture and
faith triggers the game uses. A main house bears its dynasty's arms; a cadet bears them in
another livery with a cadency mark. Everything is written out, so the bookmark screen and the
Ruler inspector show real shields. Without a game install, a small fixed set is used instead.
The rules are run in `Emit/Culture/VanillaHeraldry.cs`.

## How generation works

`Core/Generator.Generate` derives the map: terrain input, optional Azgaar binding, climate,
drainage, major-river carving, province partitioning, terrain classification, and title
hierarchy. Preview layers are published as these stages finish.

`Core/Generator.WriteMod` exports the map and calls `Emit/ContentWriter.cs` to build and
write the world content. Its first step, `ContentWriter.BuildWorld`
(`Emit/ContentWriter.World.cs`), decides the social layers (development, wilderness,
cultures, realms, governments, faiths, cultivation, routes, water names) into a `WorldModel`
without writing any files; the writers then emit from it. Some raster work runs alongside
content and history generation. The installed game's vocabulary and data influence cultures,
faiths, regiments, graphics, and compatibility output.

A seed is useful for repeatable comparisons, but **a seed and heightmap alone are not a
complete reproducibility record**. Keep the configuration, optional Azgaar/Forge input,
generator and Forge revisions, installed game data, and required assets as well. Exported
watermarks include a generation timestamp, so whole-folder byte identity is not promised.

The History simulation also maintains political alliances between nearby independent adult
rulers. Shared threats, house relations, and religious compatibility influence agreement;
each ruler has at most three allies. Agreements are reviewed at succession and periodically,
and direct allies may accept or refuse calls to war. Committed support influences warfare and
is divided across simultaneous wars. Losing independence ends an external agreement.
Independent theocrats can negotiate same-faith political agreements without marriage; their
successors are appointed adult clerics rather than child heirs. This does not simulate a full
marriage market or let vassals form independent military coalitions.

Applying a history carries its surviving alliances and allied war participants into the main
bookmark, rather than inventing a replacement external alliance network. The saved history
also keeps offer cooldowns, ongoing wars, truces, and claims for continuation. The History
workspace exposes an **Alliances** rule and lists each realm's allies in the map readout.

## Validation and current limits

The repository includes focused diagnostic checks:

```powershell
dotnet run -- --verify-world-editor
dotnet run -- --verify-compose

dotnet run -- --verify-history-alliances
```

The world-editor check exercises edits in a disposable fixture. An optional mod path also
checks that opening and saving an unchanged existing world preserves bytes and timestamps.
The composition check compares weapon attachment and merged geometry.
The alliance check covers formation, calls and refusals, shared military commitments,
clerical succession, neutrality, deterministic yearly runs, and diplomatic save/resume.

These checks do not establish that a generated mod works in CK3. Changes to emitted content
also need an export, validation with a matching **ck3-tiger**, and in-game inspection. Map
rendering, locators, portraits, and scripted gameplay require runtime checks; a successful
C# build cannot validate them. Generation time and memory use depend on map size and enabled
features.
