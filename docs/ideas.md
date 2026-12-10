# Ideas

A loose collection of directions the generator could grow in. Nothing here is promised or
scheduled. Each idea names what it would build on, so it's clear how far it is from what
already exists, and carries a rough size: **S** (a setting or a preset), **M** (a new stage
or content set), **L** (a new system).

The ideas are in three groups: the worlds we let people make, the generator itself, and the
features that already ship.

---

## 1. The worlds we allow

Today a world is chosen along a handful of axes: map type (continents, archipelago, pangaea,
inland sea, crater, rift, scar, spine, wall and so on), size, climate band, era, politics,
peoples and fantasy level. Most of the ideas below add a new axis rather than a new value on
an old one.

### World premises (M)

A "premise" is a single choice that sets several others and adds one rule of its own. The
Quick generator already works by filling in ordinary settings, so a premise is mostly a named
bundle plus a small content set.

- **After the fall.** One hegemony ruled everything and broke a generation ago. History runs
  with a forced unification and then a forced collapse; ruins are dense along the old
  imperial roads; every successor realm holds a claim on the old capital; one shared
  "imperial" language survives as a court and liturgical tongue.
- **The young world.** Very early era, most of the map wilderness, a few river-valley
  cradles with high development. Colonisation is the whole game. Faiths are few and local.
- **The drowned world.** Sea level raised after settlement was simulated, so old capitals
  sit on the coast or under it, realms are split across new straits, and ruins appear on
  islands that used to be hills.
- **The long winter.** Climate bands pushed toward the pole *after* history is simulated, so
  the north holds over-built, half-abandoned realms and the south is crowded.
- **Two worlds meeting.** Twin continents whose histories are simulated separately, with no
  shared faith, language family or innovations, and a first-contact situation at the start
  date.

### Uneven worlds (M)

Generated worlds tend to be evenly developed everywhere. Real ones aren't. A "centre of
gravity" setting could pick one to three core regions that get an early start in the history
simulation (more years, more development, older dynasties, larger faiths) while the rest
stays tribal or empty. It would give players the choice the vanilla map gives: start at the
rich centre or on the frontier.

### Maps with a point of view (S–M)

The set-piece map types (crater, rift, wall, spine) are the most memorable. More in that
spirit:

- **The strait.** Two land masses that nearly touch at one narrow crossing, with a great city
  forced onto it.
- **The river.** One enormous navigable river system with desert either side; every realm is
  a stretch of bank.
- **The ring.** Land around a central sea too wide to cross early, with the far shore only
  reachable by the long way round.
- **The stair.** A high plateau, a middle shelf and a coastal lowland, with passes as the
  only ways between them. The mountain-pass work already identifies these.
- **The shattered coast.** Fjords and skerries on one side, a smooth dune coast on the other.

### Wrapped and partial worlds (L)

Climate already supports a whole-globe band. A matching option could make the map a slice of
a larger world: realms on the edge are marked as the near end of something bigger, with
off-map powers that send traders, raiders, exiles and the occasional invasion through edge
provinces. This gives small maps an outside without needing land for it.

### Non-human worlds done properly (M)

With fantasy on, races currently share one world model. Two additions would make a race
world feel different rather than re-skinned:

- **Race-shaped geography.** Dwarves prefer and found realms in high relief, and get holdings
  on ground humans treat as impassable; elves keep old forest and their borders *are* the
  forest edge; orcs hold steppe and badland. The relief tiers and climate families already
  exist to drive this.
- **A world with no humans**, or one where humans are the newcomers confined to a coast.

### Seeds worth sharing (S)

A world is a seed plus choices, and the Quick page already prints them on one line. Turn
that line into a short share code that can be pasted into the start page, and add a small
gallery of hand-picked codes ("worlds we liked") to the release.

---

## 2. The generator

### History you can read back (M)

The history simulation decides who holds what, but most of what happened is thrown away once
the borders are drawn. Keep more of it and show it:

- **A timeline per title and per dynasty** in the inspectors: founded, conquered, split,
  inherited, lost.
- **Named events.** The simulation already knows a war was long, or that a realm fell in one
  generation. Give the notable ones names ("the War of the Three Rivers", "the Sundering of
  Hallar") built from the language system, and reuse those names in title history, character
  memories, artifact descriptions and struggle text.
- **An in-game history book** that draws on the same record, in the manner of the existing
  runtime chronicle.

### Consequences that reach the start date (M)

Small additions that turn simulated history into things the player meets on day one:

- **Old claims.** Dynasties that lost a title within living memory start with claims on it,
  and a matching opinion penalty toward the holder.
- **Exile courts.** A deposed dynasty survives as landless adventurers or as guests at a
  rival court, instead of disappearing.
- **Lost capitals.** A realm that moved its capital leaves a ruin or a holy site behind.
- **Founder cults.** A dynasty founder with a long, successful reign becomes a saint or an
  ancestor figure in the realm's faith.
- **Border scars.** Counties that changed hands often start with low control and mixed
  culture.

### Peoples that move (L)

Cultures are placed and then history happens on top. Letting peoples migrate *during* the
simulation would produce the patterns that make real maps interesting: a language family
split by a later arrival, an island of an old culture in the hills, a ruling culture over a
different peasant one, a diaspora along a trade route. Dialect relationships already exist,
so the language side is mostly bookkeeping; the hard part is settlement and county culture.

### Economy as a map layer (M)

Trade goods, entrepots, routes and districts now exist for 1.21. A coarse resource layer
underneath them, produced from geology and climate (metals in old mountains, salt on dry
coasts, timber, furs, dyes, incense), would let several systems agree with each other: where
cities grow, which routes matter, what a culture's men-at-arms and artifacts are made of,
what wars in the simulation were fought over.

### Natural wonders and named geography (M)

The map has landmark modifiers and a named-places pass. Go further and let the terrain
nominate its own features: the highest peak, the longest river, the largest lake, the
narrowest strait, the biggest island, a lone volcano. Each gets a generated name, a label on
the paper map, a travel point of interest, and sometimes a holy site or a wonder. Faiths can
then be *about* their landscape: a river faith, a mountain faith.

### Sea worlds (M)

Archipelago maps exist, but the sea is mostly empty space. Named seas and currents, sea
lanes on the paper map, pirate havens on small islands, thalassocratic realms that are
drawn as coasts rather than areas, and naval-leaning cultures and governments would make
water-heavy maps play as well as they look.

### Climate that changes within a game (L)

Seasons are written already. A slow drift over centuries (a warm period, then a cold one)
would move the farmable frontier, feed the wilderness and ruin systems, and give long
campaigns a second act. This is the in-play counterpart of the "long winter" premise.

### Faster iteration (S–M)

- **Stage caching** so changing a people or politics choice doesn't rebuild terrain.
- **A "reroll this part" button**: keep the land, reroll the peoples; keep the peoples,
  reroll history; keep everything, reroll names.
- **A low-resolution draft run** that produces the full world model in seconds for preview,
  with the expensive rasters only written on export.

### A world report (S)

After each run, write a one-page summary beside the mod: counts of realms by tier, the
largest realms, faith and culture shares, how much land is wilderness, how many wars are
live, and anything unusual ("no empire formed", "one faith holds 70% of the map"). Useful
for players choosing a start, and for catching bad worlds before loading the game.

---

## 3. Features we already have

### Quick generator

- **"Surprise me"** that rolls every choice, but from a curated set of combinations known to
  give good worlds, and tells the player what it picked.
- **A preview of consequences.** As choices change, show a line or two of what they mean
  ("about 40 realms, 3 faith families, a third of the map unsettled").
- **Choosing a start during generation.** The live run map already shows realms forming.
  Let the player pin a realm they like the look of and get it as a bookmark character.

### Editing and the loaded-world editor

- **Paint tools.** Brush cultures, faiths and realm borders directly onto the map, instead
  of editing title by title.
- **Merge and split** for titles, with the de jure tree repaired automatically.
- **A family-tree editor** to go with the planned ruler inspector.
- **"Make this a bookmark."** Pick any ruler in the editor and add them to the bookmark
  screen with a generated blurb.
- **Undo history that survives a restart**, since edits to a loaded world can be long work.

### Cultures and languages

- **Loanwords and substrate names.** Where one people replaced another, keep some of the
  older river and mountain names. This is the cheapest way to make a map read as old.
- **Exonyms.** Neighbours call a realm something different from what it calls itself; the
  native-realm-names option could show the local name to its own people and an exonym to
  others.
- **A pronunciation line** in the culture inspector, and optional simpler spellings for
  players who find the generated names hard to read.
- **Sayings and epithets.** A small generated stock of proverbs and ruler nicknames per
  culture, used in event text and chronicles.

### Faiths

- **Schisms with a cause.** When the simulation splits a faith, record what the split was
  about (a doctrine, a disputed head, a lost holy city) and write that into both faiths'
  descriptions and their hostility.
- **Pilgrimage roads.** Join holy sites to the route network, so a faith has a geography
  that can be travelled, blocked and fought over.
- **Relics with provenance.** Tie generated artifacts to named saints, founders and battles
  from the history record.
- **Calendar feasts.** The world calendar has named months; give each faith two or three
  feast days that fire a small yearly event.

### Fantasy races

Orcs, gnomes, elves, dwarves and the Hornborn each have a signature mechanic. Ideas for
going wider rather than deeper:

- **Mixed realms.** Content for a ruler whose subjects are mostly another race: court
  positions, a tolerance law track, a succession problem when lifespans differ.
- **Long-lived memory.** An elf or dwarf who was alive for events in the history record
  starts with memories of them, and can be asked about them.
- **Race-specific ruins.** A dwarf hold ruin, an elven grove, an orc cairn field, each with
  its own exploration text and finds.
- **A sixth people** chosen by players. A short poll would say more than guessing.
- **More events for the Book of Grudges.** The dwarven grudge ledger has seven events (a
  wrong entered, the book inherited, the price refused, the ink dried at ten years, allied
  to the named, and on the offender's side being named and the demand itself). The rest is
  told by a toast or not at all. Places an event would earn its keep:
  - *Settlements that are only a toast today:* the blood-price paid, a War of Reckoning
    won, the offender dead by the house's hand, the offender dead with no heir.
  - *Oaths:* an oath kept, and an oath broken. These are the moments the mechanic builds
    toward and neither has a scene.
  - *The debt moving:* an entry passing to the offender's heir, seen from both sides (the
    heir who inherits a wrong they did not do is the more interesting one).
  - *A wrong repeated:* an entry deepening because the same person did it again.
  - *A feud mended* when the rivalry ends.
  - *Between the milestones, where nothing fires now:* kin pressing the keeper about an
    old entry; meeting the named at a feast, on the road or at a council; the offender
    coming unasked to make amends or to bargain the price down; a courtier offering to
    settle it quietly; the keeper's heir asking what the book will leave them.
  - *The dispossessed keeper:* a landless head carrying the book as an adventurer, who
    cannot declare a War of Reckoning and so has only the price and the knife.

### Wilderness, colonies and ruins

- **Expeditions.** Send a party into unsettled land before colonising it; it comes back with
  a map, a find, a disease, or not at all.
- **Things that live there.** Wilderness that pushes back in specific ways depending on
  terrain: fever in the marsh, raiders from the steppe, something worse in the old ruins.
- **Reclaiming a ruin as a goal**, with stages, rather than a single decision: clear it,
  resettle it, restore the old name or give it a new one.
- **Ruins that explain themselves.** Each ruin gets its cause from the history record
  (plague, war, drought, abandonment), shown when the player first looks at it.

### Societies

Societies are hidden while unfinished. When they return, generating them from the world
rather than shipping fixed ones would suit the tool: a society *is* a remnant of a fallen
realm, a persecuted faith, a guild on a trade route or the keepers of a wonder, with its
aims derived from that origin.

### Heraldry, portraits and artifacts

- **Arms that speak.** Charges chosen from the realm's land and history: a river realm
  bears waves, a house founded in a named battle bears a memento of it, cadet houses
  difference their parent's arms.
- **Regional armour and dress** driven by the resource layer above and by climate, so a
  realm's soldiers look like where they come from.
- **Named swords with a past.** The composed weapons already exist; give the best ones an
  owner chain from the history record.

### Paper map and presentation

- **A printable poster export** of the inked paper map at high resolution, with a legend,
  compass rose and title cartouche. People like to share their worlds.
- **A world-history export** as a readable document or wiki-style pages.
- **Map modes** for the things only this tool knows: age of settlement, how often a county
  changed hands, language family.

### Imports

- **A second import path** for worlds built in other map tools, or from a plain set of
  layers (height, political, culture) with a small legend file.
- **Partial imports.** Bring only the coastline and let the generator do the rest, or bring
  only the political borders onto generated land.
- **Round trip.** Export a generated world's borders and names back out, so it can be drawn
  on elsewhere and re-imported.

---

## Picking from this list

If only a few of these were done, the ones that seem to give the most for the least are:

1. **Named historical events**, reused across titles, chronicles, artifacts and faiths.
   Almost every other system gets richer for free.
2. **Old claims, exile courts and border scars**, so simulated history is felt on day one.
3. **World premises**, starting with "after the fall", because they change how a world
   plays and not only how it looks.
4. **Share codes and a world report**, which are small and make worlds easier to talk about.
5. **Named natural features**, which make the map itself memorable.
