using System;
using System.Collections.Generic;
using System.Linq;

namespace IslandMammet;

/// <summary>
/// Workshop supply mechanics, from community research (see docs/workshop-mechanics.md).
/// Each craft follows one of 12 weekly paths: peak cycle 2-7, weak or strong.
/// </summary>
public static class SupplyModel
{
    public const int Patterns = 12;

    /// <summary>Supply value at the start of cycle 1..7 for each path, with nothing crafted.</summary>
    private static readonly int[][] Base =
    [
        [-4, -8, 2, 2, 2, 2, 2],      // 2 weak
        [-8, -15, 0, 0, 0, 0, 0],     // 2 strong
        [0, -4, -8, 2, 2, 2, 2],      // 3 weak
        [0, -7, -15, 0, 0, 0, 0],     // 3 strong
        [0, 0, -4, -8, 2, 2, 2],      // 4 weak
        [0, 0, -7, -15, 0, 0, 0],     // 4 strong
        [0, 0, 0, -4, -8, 2, 2],      // 5 weak
        [0, 0, 0, -7, -15, 0, 0],     // 5 strong
        [0, -1, 4, 0, -4, -8, 2],     // 6 weak
        [0, -1, 7, 0, -7, -15, 0],    // 6 strong
        [0, -1, 7, 4, 0, -4, -8],     // 7 weak
        [0, -1, 7, 7, 0, -7, -15],    // 7 strong
    ];

    public static int PeakCycle(int pattern) => pattern / 2 + 2;
    public static bool IsStrong(int pattern) => pattern % 2 == 1;
    public static string Describe(int pattern) => $"C{PeakCycle(pattern)} {(IsStrong(pattern) ? "strong" : "weak")}";

    public static int BaseSupply(int pattern, int cycle) => Base[pattern][cycle - 1];

    /// <summary>0 Nonexistent, 1 Insufficient, 2 Sufficient, 3 Surplus, 4 Overflowing.</summary>
    public static int Tier(int supply) => supply switch
    {
        <= -9 => 0,
        <= -1 => 1,
        <= 7 => 2,
        <= 15 => 3,
        _ => 4,
    };

    public static readonly int[] TierRatio = [160, 130, 100, 80, 60];
    public static readonly string[] TierName = ["Nonexistent", "Insufficient", "Sufficient", "Surplus", "Overflowing"];

    /// <summary>0 Skyrocketing … 4 Plummeting, from the change in supply since the previous cycle.</summary>
    public static int Shift(int delta) => delta switch
    {
        <= -6 => 0,
        <= -1 => 1,
        0 => 2,
        <= 5 => 3,
        _ => 4,
    };

    /// <summary>
    /// Which of the 12 paths are consistent with what was seen for one craft this season.
    /// <paramref name="soldBefore"/>(cycle, hour) = how many of this craft we had sold by that point.
    /// Falls back to all paths if nothing fits (the model is approximate).
    /// </summary>
    public static List<int> Candidates(int[]? observed, int[] readHour, Func<int, int, int> soldBefore)
    {
        var all = Enumerable.Range(0, Patterns).ToList();
        if (observed == null)
            return all;

        var fits = all.Where(p =>
        {
            for (var c = 1; c <= 7; c++)
            {
                var raw = observed[c - 1];
                if (raw < 0)
                    continue;
                var tier = (raw >> 4) & 0xF;
                var shift = raw & 0xF;
                var supply = Base[p][c - 1] + soldBefore(c, Math.Max(0, readHour[c - 1]));
                if (Tier(supply) != tier)
                    return false;

                // Cycle 1's shift mixes in last season, so only check later cycles. It's unclear how
                // the game counts our own sales into the shift, so only use it when we sold none
                // of this craft since the previous cycle began.
                if (c >= 2 && soldBefore(c, Math.Max(0, readHour[c - 1])) == soldBefore(c - 1, 0))
                {
                    if (Shift(Base[p][c - 1] - Base[p][c - 2]) != shift)
                        return false;
                }
            }
            return true;
        }).ToList();

        return fits.Count > 0 ? fits : all;
    }
}
