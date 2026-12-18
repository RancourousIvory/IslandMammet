using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using IslandMammet;
using Lumina;
using Lumina.Excel;
using Lumina.Text.ReadOnly;

// Usage: SolverHarness <sqpack dir> [rank] [popularity row]
var sqpack = args.Length > 0 ? args[0] : @"C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack";
var rank = args.Length > 1 ? int.Parse(args[1]) : 20;
var pop = args.Length > 2 ? int.Parse(args[2]) : 10;

var data = new IslandData(new LuminaSheets(new GameData(sqpack)));
Console.WriteLine($"{data.Crafts.Count} crafts, groove caps {string.Join(",", data.GrooveCap)}, ratio IV={data.WorkshopRatioFor(4)}");

SourceCheck.Print(data);
var fails = 0;
void Check(bool ok, string what) { if (!ok) { fails++; Console.WriteLine($"!! FAIL {what}"); } else Console.WriteLine($"   ok {what}"); }
Check(data.Crafts.Count >= 50, $"workshop crafts load ({data.Crafts.Count})");
Check(data.Crafts.Values.All(c => c.Hours is 4 or 6 or 8), "every craft takes 4, 6 or 8 hours");
var gathered = data.Sources.Values.Where(v => v.Kind == SourceKind.Gathering).ToList();
Check(gathered.Count > 0 && gathered.All(v => v.X is >= 1 and <= 42 && v.Y is >= 1 and <= 42), $"gathering spots ({gathered.Count}) are on the map (1-42)");
Check(data.PouchNames.Keys.All(data.Sources.ContainsKey), "every storehouse item has a source");
var tue = new DateTime(2026, 12, 8, 8, 0, 0, DateTimeKind.Utc);
Check(IslandTime.WeekStart(tue.AddMinutes(-1)) == tue.AddDays(-7) && IslandTime.WeekStart(tue) == tue && IslandTime.CycleNumber(tue.AddDays(6).AddHours(23)) == 7,
    "island week starts Tuesday 08:00 UTC, cycles 1-7");
if (args.Contains("--dump")) { Dump.Run(new GameData(sqpack), args[^1]); return; }
if (args.Contains("--import")) { ImportCheck.Run(data, args[^1]); return; }
if (args.Contains("--compare")) { Compare.Run(data); PopularityFit.Run(data); return; }

// 1) Next week: nothing known but popularity.
Run("Next week (supply unknown)", new SolverInput
{
    Data = data, Rank = rank, WorkshopTiers = [4, 4, 4, 4], GrooveCap = 45, PopularityRow = pop,
    FirstCycle = 1, RestsRemaining = 2,
}, true);

// 2) Mid-week with every peak known (random but fixed paths), planning from cycle 4.
var rng = new Random(42);
var known = data.Crafts.Keys.ToDictionary(id => id, _ => new List<int> { rng.Next(SupplyModel.Patterns) });
Run("Cycle 4 onward, all peaks known", new SolverInput
{
    Data = data, Rank = rank, WorkshopTiers = [4, 4, 4, 4], GrooveStart = 27, GrooveCap = 45, PopularityRow = pop,
    FirstCycle = 4, RestsRemaining = 1, Candidates = known,
}, false);

// 3) Low rank island: 3 workshops, rank 9.
Run("Rank 9, 3 workshops", new SolverInput
{
    Data = data, Rank = 9, WorkshopTiers = [2, 2, 2], GrooveCap = 15, PopularityRow = pop,
    FirstCycle = 1, RestsRemaining = 2,
}, true);

// 4) Workshop V.
Run("Rank 20, Workshop V", new SolverInput
{
    Data = data, Rank = rank, WorkshopTiers = [5, 5, 5, 5], GrooveCap = 45, PopularityRow = pop,
    FirstCycle = 1, RestsRemaining = 2,
}, true);
Check(data.WorkshopRatioFor(5) == 140, "Workshop V ratio is 140%");

// 5) Rest days set in game are kept.
var fixedRests = new Solver(new SolverInput
{
    Data = data, Rank = 9, WorkshopTiers = [2, 2, 2], GrooveCap = 15, PopularityRow = pop,
    FirstCycle = 1, RestsRemaining = 2, FixedRests = [3, 5],
}).Plan(true);
Check(fixedRests.Days.Where(d => d.Rest).Select(d => d.Cycle).SequenceEqual([3, 5]), "plans around fixed rest days");

// 6) Too few crafts to fill a day: rest, with a note, instead of a nonsense value.
var oneCraft = data.Crafts.Values.First(c => c.LevelReq <= 9).Id;
var impossible = new Solver(new SolverInput
{
    Data = data, Rank = 9, WorkshopTiers = [2, 2, 2], GrooveCap = 15, PopularityRow = pop,
    FirstCycle = 1, RestsRemaining = 2, Excluded = data.Crafts.Keys.Where(id => id != oneCraft).ToHashSet(),
}).Plan(true);
Check(impossible.Total == 0 && impossible.Days.Count == 7 && impossible.Days.All(d => d.Rest) && impossible.Notes.Count == 1,
    "an impossible week is worth 0 and says why");

// Flags read in game from an island with every tool up to row 15 except the Steel Hammer (row 14).
byte[] toolFlags = [0x7F, 0xDF, 0x00];
Check(Enumerable.Range(1, 19).Where(r => ToolRecipe.IsOwned(toolFlags, (uint)r)).SequenceEqual([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 15]),
    "owned tools match the game's flags");

Console.WriteLine(fails == 0 ? "\nAll checks passed." : $"\n{fails} check(s) failed.");
Environment.ExitCode = fails == 0 ? 0 : 1;

void Run(string title, SolverInput input, bool next)
{
    var sw = Stopwatch.StartNew();
    var plan = new Solver(input).Plan(next);
    Console.WriteLine($"\n== {title}: {plan.Total:N0} cowries in {sw.ElapsedMilliseconds} ms");
    Check(plan.Total > 0, $"{title}: plan earns something");
    Check(plan.Days.Count(d => d.Rest) <= input.RestsRemaining, $"{title}: no more rest days than left ({input.RestsRemaining})");
    Check(plan.Days.Where(d => !d.Rest).SelectMany(d => d.Main.Concat(d.Fourth ?? [])).All(id => data.Crafts[id].LevelReq <= input.Rank),
        $"{title}: only crafts unlocked at rank {input.Rank}");
    Check(plan.Days.Where(d => !d.Rest).All(d => d.Main.Sum(id => data.Crafts[id].Hours) == 24 && (d.Fourth == null || d.Fourth.Sum(id => data.Crafts[id].Hours) == 24)),
        $"{title}: every workshop day fills 24 hours");
    foreach (var d in plan.Days)
    {
        if (d.Rest) { Console.WriteLine($"  C{d.Cycle}: rest"); continue; }
        string Seq(List<uint> s) => string.Join(" > ", s.Select(id => $"{data.Crafts[id].Name}({data.Crafts[id].Hours})"));
        Console.WriteLine($"  C{d.Cycle}: {d.Value:N0} (certain {d.Certainty:P0})  x{d.MainCount}: {Seq(d.Main)}");
        if (d.Fourth != null) Console.WriteLine($"        x1: {Seq(d.Fourth)}");
    }
}

sealed class LuminaSheets(GameData g) : ISheets
{
    public ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T> => g.GetExcelSheet<T>()!;
    public SubrowExcelSheet<T> Subrows<T>() where T : struct, IExcelSubrow<T> => g.GetSubrowExcelSheet<T>()!;
}

static class SeStringText
{
    public static string ExtractText(this ReadOnlySeString s) => s.ToString();
}

// Quick source check (prints a few materials and their sources).
public static class SourceCheck
{
    public static void Print(IslandData data)
    {
        foreach (var id in new uint[] { 0, 14, 15, 13, 27, 31, 44, 56, 83, 61 })
            System.Console.WriteLine($"  {data.Pouch(id)} -> {(data.Sources.TryGetValue(id, out var s) ? s.ToString() : "?")}");
    }
}
