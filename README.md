# Island Mammet

> [!NOTE]
> **AI disclosure:** This plugin was created with the use of AI (Anthropic's Claude).

A Dalamud plugin (API 15) for Island Sanctuary: daily chore reminders, a built-in workshop planner, and a rank-up todo list.

The checklist window (`/island`, or `/islandmammet`) has four tabs: **Chores**, **Workshop plan**, **Rank up**, **Settings**.

## Chores

| Chore | Done when | Resets |
|---|---|---|
| **Pasture** | No animal has leavings waiting, every animal is under care (not halted), and the storehouse has enough of each feed for the next two daily resets (one per animal under care per day) | Daily, 08:00 UTC |
| **Cropland** | No plot has produce waiting, every planted plot is under care, and (optional) no plot is empty | Daily |
| **Granary** | Every built granary has nothing to collect and an expedition still running | Daily |
| **Workshop – daily look** | You opened the workshop agenda this island day | Daily |
| **Workshop – next week** | All 7 cycles of next week were seen scheduled (every built workshop has crafts) or set as rest days | Weekly, Tue 08:00 UTC |

The plugin reads the game's own island data, so it only learns state **while you're on the island**. Off the island it shows the last values it saw. Anything it last saw before today's reset counts as not done.

## Reminder window

A small borderless window (like Accountant's timers) lists the chores still open, with a few words on each (`3 to collect`, `1 idle`, `not checked`) and the time to the next island reset.

- It's shown whenever chores are open and hides itself when everything is done. It also hides in duties, combat and cutscenes (each configurable).
- Drag it where you want it, then tick **Lock position** in settings. The background opacity is adjustable.
- Hover a row for the full detail. Left-click opens the checklist; right-click marks that chore done (or undone).
- **×** hides it until the next island day. Leaving the island or typing `/island check` brings it back.
- Server info bar entry (`Island 3/5`); click it to open the checklist.
- `/island` opens the checklist.

It also shows a line (each can be turned off in Settings) when:

- tomorrow's agenda differs from the plan;
- you're short on materials for rank-up work you can already do (off by default);
- **Ready to build:** an upgrade, new building, landmark or tool is unlocked and the storehouse already covers it, with the approximate XP. Building takes 11–12 hours, so starting promptly speeds up ranking;
- **Island quest:** the current objective is to speak or report to someone (the felicitous furball, the digger). Visions are worth about 20,000 XP and clear new land;
- **Empty slot:** a cleared building plot or landmark slot has nothing on it (for example room for a 4th workshop, worth 1,680 workshop XP a day).

## Workshop agenda

The game only keeps the agenda in memory while the agenda window is open, and only for the cycle on screen. To let the plugin see it:

1. Open the workshop agenda on the island. An **Island Mammet panel** appears docked to its right.
2. Click **Scan both weeks** there (or page through the days yourself). The scan pages through every working day of both weeks (rest days come from the game's own rest-day list), waits for each one to finish loading (next week's days come from the server the first time), retries any that don't, and then returns to the day you were on.

The panel also shows next week's status (n/7 set), whether tomorrow matches the plan, and, if agenda writing is enabled, **Fill this week / Fill next week from plan**. It can be turned off in Settings.

## Workshop plan

A built-in solver plans the rest of this week and a draft of next week. It doesn't talk to Discord; it uses the game's own numbers and the community's research on supply (see [docs/workshop-mechanics.md](docs/workshop-mechanics.md)).

- **XP:** each workshop earns a flat 70 XP per hour while crafting, whatever it makes, so every plan fills all 24 hours. Craft choice only changes cowries.
- **Value:** base value × workshop tier × groove × popularity × supply, doubled for efficiency-bonus crafts, using the game's tables and 32-bit maths.
- **Supply:** each craft follows one of 12 weekly paths (peak on cycle 2–7, weak or strong). Each day the plugin records the supply and demand shift your island shows and rules out paths that don't fit. Unknown paths are averaged, so early-week plans are estimates. The plan shows how much of each day's value comes from known supply.
- **Rest days:** the ones set in game, once you've opened the agenda. Turn off **Plan around the rest days set in game** to have it pick them instead: cycle 1 when planning a fresh week, plus the weakest remaining day.
- **Materials:** by default the plan only uses crafts your storehouse can cover; anything left out is listed. Next week only gets what this week leaves over. You can also exclude crafts by hand.
- **Layout:** "Workshops 1–3" plus "Workshop 4", like Squawkbot.

To feed it, once a day on the island open the agenda's **supply & demand** view (that's when the game loads supply data), and open the agenda itself so it can see what you scheduled.

### Workshop materials

**Materials for this plan** on the Workshop plan tab lists everything the plan needs: storehouse count / needed, how many are left, and where each comes from (click a gathering spot to flag it on the map).

A **Workshop materials** widget, which works like the Needed widget, lists what's still short. By default it covers the rest of this week (from today) plus next week, and only shows on the island. It totals materials the way the game's **Material Allocation** does. Days already set in the agenda count the crafts actually set there (today, only crafts that haven't started yet). Days not set yet count the active plan's crafts (an imported Squawkbot post or Island Mammet's own). A day's agenda is known once you've viewed it, or after **Scan both weeks**.

### Importing a Squawkbot post

Squawkbot (Overseas Casuals Discord) knows supply peaks before the week starts, which the built-in solver can't. To use its plan instead:

1. In Discord, copy the whole post, from "Season …" down to "Total Weekly Value". A weekly recommendation and a `/this_week` or `/alts` reply in the same format both work.
2. On the Workshop plan tab, open **Import a Squawkbot post** and click **Paste from clipboard and import**.

- The post is matched to its week by the dates in its first line, so you can import next week's post early.
- While a post is imported for a week, it's the plan for that week: agenda checks, the reminder window's "tomorrow differs" line, and **Set in agenda** all use it. Switch between **Squawkbot plan** and **Island Mammet plan** with the radio buttons; Island Mammet's own estimate is shown alongside.
- With fewer than 4 workshops, every workshop uses the "First 3 / All Workshops" schedule.
- The plan lists crafts above your rank, a rank mismatch with the post, and materials your storehouse is short on.
- Values shown are Squawkbot's.

### Setting the agenda from the plan

Off by default. Turn on **Let Island Mammet fill the agenda** in Settings, open the workshop agenda on the island, and use **Set in agenda** on a day (or **Set remaining days / Set next week**).

- It sends the same scheduling requests as picking crafts in the agenda window, a few a second, and waits for each day to load first.
- It only fills days whose workshops are all empty, never removes or replaces crafts, and skips days set as rest days in game (change rest days yourself), days that have already started, and days with a craft you haven't unlocked.
- After each day it re-reads the agenda and stops if the crafts or their start hours don't match the plan.
- Next week's plan is an estimate until supply peaks show up, so setting one day at a time earns more than setting the whole week on Tuesday.
- Third-party tools are against the game's terms of service, and anything that acts on the server carries more risk than just reading.

## Rank up

- XP toward the next rank and an **estimated rank-up time** from the workshop queue: crafts set in the agenda (70 XP per craft hour, counted when each craft finishes), the active plan for days not set yet, then the full-schedule average after next week. Workshop XP only; gathering and other island XP would make it sooner.
- If anything is ready to build: when you'd rank up if you started it all now (counted 12 hours later).
- **Gathering:** about how many nodes (≈10 XP each by hand; a summit lap is about 100 XP) would rank you up before the next island reset, on top of the workshop XP landing by then, and how many it would take on their own.
- The current island objective, straight from the game, highlighted when it's a quest waiting to be picked up.
- Rank-up items, ready ones first and then by XP, each with storehouse **have / need** per material:
  - building upgrades unlocked now or at the next rank (cabin, workshops, granaries);
  - new buildings for empty cleared plots (a missing workshop first, then a granary);
  - a landmark for each empty landmark slot (the one your storehouse is closest to covering);
  - sanctuary tools whose recipe is unlocked but not yet made.
- **First crafts:** unlocked feed and restraint recipes you haven't crafted yet. The first craft of each gives a one-time XP bonus. The game doesn't say what you've crafted, so a recipe counts as done once its product has been in your storehouse, or when you tick it.
- **XP figures are approximate** and come from levelling guides, because the game data doesn't include them: tier IV upgrades ≈7,500, tier V ≈12,000, a landmark's first build ≈2,400, a vision ≈20,000. Tiers no guide quotes show no XP. See [docs/rank-up-research.md](docs/rank-up-research.md).

Unlock ranks and costs come from the game data. The Overseas Casuals Leveling Guide has the tips and context.

### Needed

A ReSanctuary-style todo list, with targets added up from the rank-up items instead of typed in:

- One row per material: storehouse count / total needed, how many are left, and where it comes from (gathering spot with map coordinates, cropland, pasture leavings, or granary expedition).
- Granary-expedition materials are shown in blue in the tables and both widgets: they can't be gathered or farmed, only brought back by a granary.
- **★ Next build:** materials for the unlocked item closest to ready (fewest materials short) are listed first, so gathering goes toward the next XP chunk.
- Click a gathering spot to put a flag on the island map.
- Options: include next rank's upgrades, hide finished rows.
- A small **Needed widget** (on by default, island only) lists what's still short; hover for the source, click to flag the spot.

## Language support

English game clients only, for now. Want another language? [Open an issue](https://github.com/RancourousIvory/IslandMammet/issues/new) and say which one you play in.

## Install

Island Mammet isn't in the official Dalamud plugin list. Add the Mammet plugins repository instead (one URL for all of them):

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this URL into an empty row, click **+**, tick **Enabled**, and **Save**:
   ```
   https://raw.githubusercontent.com/RancourousIvory/MammetPlugins/main/repo.json
   ```
3. Type `/xlplugins`, search for **Island Mammet** and install it. Updates arrive through the plugin installer like any other plugin.

Custom repositories aren't reviewed by the Dalamud team. Only add repositories you trust.

## Building from source

1. Build: `dotnet build -c Release` in `IslandMammet/` (needs the .NET 10 SDK and XIVLauncher installed).
2. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations** → add
   the full path to `IslandMammet\bin\Release\IslandMammet.dll` in your clone → Save.
3. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins** → enable **Island Mammet**.

After a rebuild, disable and re-enable the plugin (or turn on auto-reload in the dev plugin list).

## Releasing

Push a version tag such as `v0.1.0.0`. The Release workflow builds the plugin with that version, attaches `latest.zip` to a GitHub release, and updates `repo.json` on `main`. The [MammetPlugins](https://github.com/RancourousIvory/MammetPlugins) repository picks the new version up from there.

## Testing the solver outside the game

`tests/SolverHarness` runs the solver against your installed game data:

```
dotnet run -c Release --project tests/SolverHarness -- "<FFXIV>\game\sqpack" 20 10
```

(args: sqpack folder, island rank, popularity row)

## License

Island Mammet is licensed under the [GNU Affero General Public License v3.0](LICENSE).
