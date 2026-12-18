# Workshop mechanics (research notes)

Sources, read 2026-11-21:
- Overseas Casuals Discord, #island-information → "Crunchy Workshop Info" (Mienna) and "Leveling Guide".
- "Island Sanctuary Supply Calculator 2.1" Google Sheet, Constants tab
  (docs.google.com/spreadsheets/d/1bdE1gqTpxbrR4EZlXISittLyxpYKh4DskAxi7zXPiAM).
- Game data via Lumina (MJICraftworks* sheets) and FFXIVClientStructs (MJIManager, AgentMJIPouch).

## XP

Each workshop earns 70 island XP per hour while crafting, regardless of the craft.
Max per week = 4 workshops × 24 h × 5 working cycles × 70 = 33,600 XP.
Craft choice never changes XP; only idle hours lose it. The solver therefore maximises cowries
subject to filling all 24 hours.

## Value of one finished craft

```
craftValue = floor(base × workshopRatio × (100 + groove) / 100)     // 32-bit float maths since 6.4
final      = floor(craftValue × popularityRatio × supplyRatio)
if efficient: final × 2 (and it counts as 2 items sold for supply)
```

| Factor | Values | Game sheet |
|---|---|---|
| Workshop tier I–V | 1.0 / 1.1 / 1.2 / 1.3 / 1.4 | MJICraftworksRankRatio |
| Supply | Nonexistent 1.6, Insufficient 1.3, Sufficient 1.0, Surplus 0.8, Overflowing 0.6 | MJICraftworksSupplyDefine |
| Popularity | Very High 1.4, High 1.2, Average 1.0, Low 0.8 | MJICraftworksPopularity → PopularityType |

- Efficiency bonus: craft shares a theme with the previous craft in the same workshop and is a different item.
- Groove +1 when an efficient craft *starts*; capped by landmarks (max 45); resets at cycle 1.
- Crafts finishing in the same hour use the same groove.
- Sold quantity is added to supply after each hour where a craft finishes.

## Supply

Supply value tiers: Nonexistent ≤ −9, Insufficient −8…−1, Sufficient 0…7, Surplus 8…15, Overflowing ≥ 16.

Demand shift (change since previous cycle): Skyrocketing ≤ −6, Increasing −5…−1, None 0,
Decreasing +1…+5, Plummeting ≥ +6.

Every craft follows one of 12 weekly paths (peak cycle 2–7 × weak/strong). Supply at the start of
each cycle with nothing crafted:

| Peak | C1 | C2 | C3 | C4 | C5 | C6 | C7 |
|---|---|---|---|---|---|---|---|
| 2 Weak | −4 | −8 | 2 | 2 | 2 | 2 | 2 |
| 2 Strong | −8 | −15 | 0 | 0 | 0 | 0 | 0 |
| 3 Weak | 0 | −4 | −8 | 2 | 2 | 2 | 2 |
| 3 Strong | 0 | −7 | −15 | 0 | 0 | 0 | 0 |
| 4 Weak | 0 | 0 | −4 | −8 | 2 | 2 | 2 |
| 4 Strong | 0 | 0 | −7 | −15 | 0 | 0 | 0 |
| 5 Weak | 0 | 0 | 0 | −4 | −8 | 2 | 2 |
| 5 Strong | 0 | 0 | 0 | −7 | −15 | 0 | 0 |
| 6 Weak | 0 | −1 | 4 | 0 | −4 | −8 | 2 |
| 6 Strong | 0 | −1 | 7 | 0 | −7 | −15 | 0 |
| 7 Weak | 0 | −1 | 7 | 4 | 0 | −4 | −8 |
| 7 Strong | 0 | −1 | 7 | 7 | 0 | −7 | −15 |

Actual supply = table value + everything you have sold of that craft earlier in the season.

## What is knowable when

- Before the season starts: only next week's popularity (MJIManager.NextPopularity).
- C1: what peaks C2. C2: strong C3 peaks; C4/5 vs C6/7/3W. C3: C4 peaks, C5 peaks, 6 Weak.
- C4: every peak known.
- Cycle-1 demand shift mixes in last season's ending supply, so C2 weak vs strong can be ambiguous.

Squawkbot and the community also use cross-player "imposter" test crafts and the rule that at most
4 strong / 4 weak peaks per cycle exist among items 1–50 (1 each among 51–60). A single player's
observations are weaker, so early-week plans are expected-value estimates.
