# World-state events

Static world-state one-offs live in `BaseFilesToCopy/Core/events/gen_world_events.txt`.
Their supporting files share the `gen_world_events` prefix. Core copies these into
every generated world; no generator changes or generated IDs are required.

## A Season of Swords — gen_world_events.0001

Each January 1, an appended `yearly_global_pulse` on_action runs one global census.
An eligible realm is an independent landed ruler of county rank or above. A ruler
counts once if `is_at_war = yes`, including participation as an ally or in an
internal war. Wars fought only by their vassals do not count for that ruler.
Landless adventurers and independent barons are excluded from both counts.

At least 10 eligible realms and a war share of at least 25% dispatch the event to
all currently available adult landed players of county rank or above, including
vassals. This is one occurrence per world campaign, preserved across succession
by `gen_world_season_of_swords_seen`. The first actual delivery marks it seen;
an observer campaign or a year without eligible players does not consume it.
There is no lower-threshold fallback or random chance after passing the gates.

Buying supplies costs vanilla income-scaled `minor_gold_value` and gives +5%
levy reinforcement for two years. Hospitality costs `tiny_gold_value` and grants
`minor_prestige_gain`. Both paid options require enough gold. Continuing ordinary
business is always available and has an explicit tooltip describing the outcome.
The supplies option has alternate wording for a player already at war.

Tune the minimum realm count and percentage in
`common/script_values/gen_world_events_values.txt`.
Annual `GEN_WORLD_WAR` entries in debug.log record year, realm count, warring
realm count and percentage, even after the event has occurred. These measurements
were the basis for the threshold: one 1178-1308 campaign (Oct 2026) never passed
31%, sat at 11-22% most years, and reached 25% or more in 7 of 131 years. The
original 50% gate therefore never fired; 25% marks an unusually warlike year.

## The Quiet Years — gen_world_events.0002

The counterpart to A Season of Swords, read off the same census. Each census year
with at least 10 eligible realms and fewer than 14% of them at war adds one to
`gen_world_quiet_years`; any other year resets it to 0. When it reaches 2, the event
goes to the same recipients as 0001, once per campaign
(`gen_world_quiet_years_seen`). The two cannot fire in the same year.

The thresholds are relative to how much war these worlds actually have. On the
measured 1178-1308 campaign the median year had 18.6% of realms at war and a quarter
of years were under 16%. Under 14% two years running first happened in 1204, then
1273, 1278 and 1306. An absolute "under 8% for three years" never happened.

Options, each showing its trade-off:
- Mend the roads and markets: `minor_gold_value` now, then +5% domain tax and +5%
  development growth for five years.
- Keep the levies drilling: free, +15% levy size and -5% domain tax for five years.
- Let the court celebrate: `tiny_gold_value`, a minor stress loss.
- Peace needs no help from us: nothing.

The `GEN_WORLD_WAR` debug.log line now also prints `quiet_years`. Tune both numbers
in `common/script_values/gen_world_events_values.txt`.

To force it: `effect set_global_variable = { name = gen_world_quiet_years value = 2 }`,
then `event gen_world_events.0002` (disposable save: this marks it seen).

## The recurring four — gen_world_events.0003 to .0006

Added December 2026. Same census, same recipients. Unlike 0001 and 0002 these can
happen more than once in a campaign. The yearly on_action decides when and sets the
cooldown, so the events themselves only check the recipient; a year with no eligible
player still uses the occurrence up. The census now skips the wilderness and ruins
holders (`has_trait = wilderness`), which also takes them out of the war share.

| ID | Title | Fires when | Again |
| --- | --- | --- | --- |
| 0003 | The Breaking of Realms | 10+ more realms than last year and 30%+ growth | 20-year cooldown |
| 0004 | The Map Redrawn | realm count at or under 75% of its high point (20+) | after the count climbs and falls again |
| 0005 | The Great Realm | the largest realm holds 40%+ of all realm counties | 50-year cooldown |
| 0006 | Crowns Too Heavy | 10%+ of realms, and at least 4, ruled by a child under 16 | 30-year cooldown |

0003 and 0004 are measured against four recorded campaigns (160 census years, Oct-Nov
2026). Realm counts in these worlds are far from steady: one campaign went 19 -> 91 ->
63 -> 160 in seventy years. The 0003 gate passed four times (33->79, 88->132, 39->58,
29->39); 0004 passed once (91 -> 67 over eleven years). 0005 and 0006 are NOT measured
over time: start-date worlds had a largest realm of 24-28% and 2-5% of rulers under 20,
so both thresholds are guesses at "well past normal". The `GEN_WORLD_WAR` line now
prints `new_realms`, `growth`, `peak`, `largest_share` and `child_realms` so a played
campaign can settle them.

0005 is told three ways: to the great ruler, to their vassals, and to everyone else.
The great ruler chooses between a triumph (gold for prestige) and assurances (prestige
for +15 independent ruler opinion, ten years); everyone else between gifts (gold for
+20 opinion from the great ruler) and walls (gold for +25% garrisons, ten years).

The text of 0003, 0004 and 0006 prints the counted numbers through the
`gen_world_text_*_value` script values. The fractions in 0005 and 0006 ("two counties
in every five", "one court in ten") are written out: change them with the thresholds.

To force one: `effect gen_world_war_census_effect = yes`, then `event
gen_world_events.0003` (and so on). 0003 and 0004 print a "before" number of 0 unless
`effect set_global_variable = { name = gen_world_text_courts_before value = 40 }` is
run first.

## In-game checks

Use a freshly generated world in debug mode. In a landed adult player's console:

1. `effect gen_world_war_census_effect = yes` takes a current census; inspect
   debug.log for `GEN_WORLD_WAR`.
2. To test the event window without waiting for widespread wars, run
   `effect set_global_variable = { name = gen_world_realm_count value = 10 }`, then
   `effect set_global_variable = { name = gen_world_war_percent value = 25 }`, then
   `event gen_world_events.0001`. Use a disposable save: this marks the event seen.
3. Check all options and the supplies wording at peace and at war. Check that
   insufficient funds hide the paid options and that the free option stays usable.
4. For trigger boundaries, test the scripted trigger with a census of 10 realms
   and war percentages below/at 25, then a census of 9 realms at 100. Only the
   10-realms/25% case should pass. A census with zero realms must stay at 0%.
5. Test dispatch with `effect trigger_event = { on_action = gen_world_events_yearly }`:
   it recomputes the real census. It must not recur after delivery or succession.
   In multiplayer, each eligible player must receive the same first occurrence.

Static checks: mod-verify's `verify.sh --static`, then EventFlow `chain
gen_world_events` and `check` against the verified world. Runtime trigger timing,
multiplayer delivery and natural incidence still require the in-game checks above.
