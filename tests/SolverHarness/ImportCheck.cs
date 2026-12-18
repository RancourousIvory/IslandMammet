using System;
using System.IO;
using System.Linq;
using IslandMammet;

public static class ImportCheck
{
    public static void Run(IslandData data, string file)
    {
        var text = File.ReadAllText(file);
        foreach (var variant in new[] { text, text.Replace("\n", "\r\n") })
        {
            var r = SquawkbotImport.Parse(variant, data, new DateTime(2026, 11, 21, 19, 0, 0, DateTimeKind.Utc));
            if (r.Week == null) { Console.WriteLine("  FAILED: " + string.Join("; ", r.Problems)); continue; }
            var w = r.Week;
            Console.WriteLine($"  Season {w.Season}, week {w.WeekStart:yyyy-MM-dd HH:mm} ({w.WeekStart.DayOfWeek}), rank {w.Rank}, total {w.TotalValue}");
            foreach (var d in w.Days)
                Console.WriteLine(d.Rest ? $"    C{d.Cycle}: rest" :
                    $"    C{d.Cycle}: {string.Join(" > ", d.Main.Select(id => data.Crafts[id].Name))}{(d.Fourth != null ? " | 4th: " + string.Join(" > ", d.Fourth.Select(id => data.Crafts[id].Name)) : "")}  value {d.Value}");
            foreach (var p in r.Problems) Console.WriteLine("    problem: " + p);
        }
    }
}
