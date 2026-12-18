using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace IslandMammet;

/// <summary>One day of a plan stored in the config (imported from Squawkbot).</summary>
public class ImportedDay
{
    public int Cycle { get; set; }
    public bool Rest { get; set; }
    public List<uint> Main { get; set; } = new();
    public List<uint>? Fourth { get; set; }

    /// <summary>Squawkbot's estimate for the day (with groove when given, else grooveless).</summary>
    public int? Value { get; set; }
}

public class ImportedWeek
{
    public DateTime WeekStart { get; set; }
    public int Season { get; set; }
    public int? Rank { get; set; }
    public int? TotalValue { get; set; }
    public DateTime ImportedUtc { get; set; }
    public List<ImportedDay> Days { get; set; } = new();
}

/// <summary>
/// Reads a Squawkbot recommendation post copied from Discord, e.g.
/// "Season 223 (Nov 24 - 30) Recommendations for Rank 9 / Cycle 2 / All Workshops / :OC_X: Parsnip Salad (4h) …".
/// </summary>
public static class SquawkbotImport
{
    private static readonly Regex Header = new(@"Season\s+(\d+)\s*\((\w{3})\s+(\d{1,2})", RegexOptions.IgnoreCase);
    private static readonly Regex RankRx = new(@"for\s+Rank\s+(\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex CycleRx = new(@"^\s*Cycle\s+(\d)\s*$", RegexOptions.IgnoreCase);
    private static readonly Regex CraftRx = new(@"([A-Za-z][A-Za-z' \-]*?)\s*\((\d+)\s*h\)\s*$");
    private static readonly Regex NumberRx = new(@"^\s*([\d,]+)\b");
    private static readonly Regex EmojiRx = new(@":[A-Za-z0-9_]+:");

    public sealed record Result(ImportedWeek? Week, List<string> Problems);

    public static Result Parse(string text, IslandData data, DateTime nowUtc)
    {
        var problems = new List<string>();
        var week = new ImportedWeek { ImportedUtc = nowUtc };

        var header = Header.Match(text);
        if (!header.Success)
            return new Result(null, ["Couldn't find the \"Season N (Mon DD - …)\" line. Copy the whole Squawkbot post."]);

        week.Season = int.Parse(header.Groups[1].Value);
        week.WeekStart = WeekStartFrom(header.Groups[2].Value, int.Parse(header.Groups[3].Value), nowUtc);
        var rank = RankRx.Match(text);
        if (rank.Success)
            week.Rank = int.Parse(rank.Groups[1].Value);

        var names = data.Crafts.Values.ToDictionary(c => Normalize(c.Name), c => c.Id);

        ImportedDay? day = null;
        List<uint>? section = null;
        var expect = Expect.None;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = EmojiRx.Replace(rawLine, " ").Trim();
            if (line.Length == 0 || line == ".")
                continue;

            var cycle = CycleRx.Match(line);
            if (cycle.Success)
            {
                day = new ImportedDay { Cycle = int.Parse(cycle.Groups[1].Value) };
                week.Days.RemoveAll(d => d.Cycle == day.Cycle);
                week.Days.Add(day);
                section = null;
                expect = Expect.None;
                continue;
            }

            if (line.StartsWith("Total Weekly Value", StringComparison.OrdinalIgnoreCase))
            {
                day = null;
                expect = Expect.Total;
                continue;
            }

            // Numbers following "Grooveless Value", "With N Groove" or "Total Weekly Value".
            if (expect != Expect.None && NumberRx.Match(line) is { Success: true } num)
            {
                var value = int.Parse(num.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture);
                if (expect == Expect.Total) week.TotalValue = value;
                else if (day != null) day.Value = value; // groove value overwrites grooveless when both are given
                expect = Expect.None;
                continue;
            }

            if (line.StartsWith("Grooveless Value", StringComparison.OrdinalIgnoreCase) ||
                (line.StartsWith("With ", StringComparison.OrdinalIgnoreCase) && line.EndsWith("Groove", StringComparison.OrdinalIgnoreCase)))
            {
                expect = Expect.DayValue;
                continue;
            }

            if (day == null)
                continue;

            if (line.Contains("Rest", StringComparison.OrdinalIgnoreCase) && !CraftRx.IsMatch(line))
            {
                day.Rest = true;
                continue;
            }

            if (line.StartsWith("All Workshops", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("First 3 Workshops", StringComparison.OrdinalIgnoreCase))
            {
                section = day.Main;
                continue;
            }

            if (line.StartsWith("4th Workshop", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Workshop 4", StringComparison.OrdinalIgnoreCase))
            {
                day.Fourth = new List<uint>();
                section = day.Fourth;
                continue;
            }

            var craft = CraftRx.Match(line);
            if (craft.Success)
            {
                section ??= day.Main;
                var name = craft.Groups[1].Value.Trim();
                if (names.TryGetValue(Normalize(name), out var id) ||
                    TryFuzzy(names, Normalize(name), out id))
                {
                    section.Add(id);
                    var hours = int.Parse(craft.Groups[2].Value);
                    if (data.Crafts[id].Hours != hours)
                        problems.Add($"Cycle {day.Cycle}: {name} is {data.Crafts[id].Hours}h in game, post says {hours}h.");
                }
                else
                {
                    problems.Add($"Cycle {day.Cycle}: unknown craft \"{name}\".");
                }
            }
        }

        week.Days.Sort((a, b) => a.Cycle.CompareTo(b.Cycle));
        foreach (var d in week.Days.Where(d => !d.Rest))
        {
            if (d.Fourth is { Count: 0 }) d.Fourth = null;
            foreach (var (label, seq) in new[] { ("", d.Main), (" (4th workshop)", d.Fourth ?? []) })
            {
                var hours = seq.Sum(id => data.Crafts[id].Hours);
                if (seq.Count > 0 && hours != 24)
                    problems.Add($"Cycle {d.Cycle}{label}: crafts add up to {hours}h, not 24h.");
            }
            if (d.Main.Count == 0)
                problems.Add($"Cycle {d.Cycle}: no crafts found.");
        }

        if (week.Days.Count == 0)
            return new Result(null, ["No \"Cycle N\" sections found in the text."]);

        return new Result(week, problems);
    }

    private enum Expect { None, DayValue, Total }

    /// <summary>The Tuesday 08:00 UTC that starts the season, picking the year closest to now.</summary>
    private static DateTime WeekStartFrom(string month, int dayOfMonth, DateTime nowUtc)
    {
        var m = DateTime.ParseExact(month[..3], "MMM", CultureInfo.InvariantCulture).Month;
        var candidates = new[] { nowUtc.Year - 1, nowUtc.Year, nowUtc.Year + 1 }
            .Select(y => new DateTime(y, m, Math.Min(dayOfMonth, DateTime.DaysInMonth(y, m)), 8, 0, 0, DateTimeKind.Utc))
            .OrderBy(d => Math.Abs((d - nowUtc).TotalDays))
            .First();
        return IslandTime.WeekStart(candidates.AddHours(1));
    }

    public static string Normalize(string s) =>
        new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static bool TryFuzzy(Dictionary<string, uint> names, string key, out uint id)
    {
        // Handles prefixes like "Isleworks"/"Island" left on either side.
        foreach (var (name, craft) in names)
        {
            if (name.EndsWith(key, StringComparison.Ordinal) || key.EndsWith(name, StringComparison.Ordinal))
            {
                id = craft;
                return true;
            }
        }
        id = 0;
        return false;
    }

    /// <summary>The workshop schedule for workshop <paramref name="index"/> of <paramref name="workshops"/>.</summary>
    public static List<uint> ScheduleFor(List<uint> main, List<uint>? fourth, int index, int workshops) =>
        fourth != null && workshops >= 4 && index == 3 ? fourth : main;
}
