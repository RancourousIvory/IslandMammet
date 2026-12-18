using System;
using System.Collections.Generic;
using System.Linq;
#if !SOLVER_HARNESS
using Dalamud.Plugin.Services;
using Dalamud.Utility;
#endif
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace IslandMammet;

public sealed record Material(uint PouchId, int Amount);

public sealed class CraftInfo
{
    public uint Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int Hours { get; init; }
    public int BaseValue { get; init; }
    public int LevelReq { get; init; }
    public uint[] Themes { get; init; } = [];
    public Material[] Materials { get; init; } = [];

    public bool SharesTheme(CraftInfo other) => Themes.Any(t => other.Themes.Contains(t));
}

/// <summary>A building tier, e.g. "Workshop III", and what it costs.</summary>
public sealed record BuildingTier(int Kind, int Level, int RankReq, string Name, Material[] Materials);

public enum SourceKind { Gathering, Cropland, Pasture, Granary, Other }

/// <summary>Where a material comes from; X/Y are island map coordinates for gathering spots.</summary>
public sealed record MaterialSource(SourceKind Kind, string Text, float X = 0, float Y = 0)
{
    public bool HasLocation => Kind == SourceKind.Gathering;
    public override string ToString() => HasLocation ? $"{Text} ({X:0.0}, {Y:0.0})" : Text;
}

/// <summary>
/// A sanctuary tool recipe. <c>KeyItemId</c> is the MJIKeyItem row.
/// </summary>
public sealed record ToolRecipe(uint RecipeId, uint KeyItemId, string Name, Material[] Materials)
{
    /// <summary>
    /// Whether a tool (MJIKeyItem row) is owned, the way the game's own check does it: the byte is row / 8, but
    /// the bit is (row - 1) % 8. So rows 8 and 16 are the top bit of the byte after the one you'd expect.
    /// </summary>
    public static bool IsOwned(ReadOnlySpan<byte> flags, uint row) =>
        row > 0 && row / 8 < flags.Length && (flags[(int)(row / 8)] & (1 << (int)((row - 1) % 8))) != 0;
}

/// <summary>A non-tool island recipe (feed, restraints) and the storehouse item it makes.</summary>
public sealed record ProductRecipe(uint RecipeId, uint ProductPouchId, int Yield, Material[] Materials);

public sealed record LandmarkInfo(uint Id, string Name, Material[] Materials, bool NeedsUnlock);

/// <summary>Island Sanctuary tables read from the game's Excel sheets once at load.</summary>
/// <summary>Excel access, so the tables can be loaded by Dalamud or by a plain Lumina test harness.</summary>
public interface ISheets
{
    ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T>;
    SubrowExcelSheet<T> Subrows<T>() where T : struct, IExcelSubrow<T>;
}

#if !SOLVER_HARNESS
public sealed class DalamudSheets(IDataManager data) : ISheets
{
    public ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T> => data.GetExcelSheet<T>();
    public SubrowExcelSheet<T> Subrows<T>() where T : struct, IExcelSubrow<T> => data.GetSubrowExcelSheet<T>();
}
#endif

public sealed class IslandData
{
    public const int KindCabin = 0, KindWorkshop = 1, KindGranary = 2;

    public Dictionary<uint, CraftInfo> Crafts { get; } = new();
    public Dictionary<uint, string> PouchNames { get; } = new();
    /// <summary>MJIItemPouch row → Item id, for live counts from the currency buckets.</summary>
    public Dictionary<uint, uint> PouchItems { get; } = new();
    public Dictionary<uint, string> ThemeNames { get; } = new();

    /// <summary>Workshop tier (1-based) → value ratio in percent.</summary>
    public int[] WorkshopRatio { get; private set; } = [];

    /// <summary>Popularity type → ratio in percent (Very High 140 … Low 80).</summary>
    public int[] PopularityRatio { get; private set; } = [];

    /// <summary>Popularity pattern row → craft id → popularity type.</summary>
    public byte[][] Popularity { get; private set; } = [];

    /// <summary>Number of landmarks → groove cap.</summary>
    public int[] GrooveCap { get; private set; } = [];

    /// <summary>Island rank → XP needed to reach the next rank (0 at max).</summary>
    public uint[] ExpToNext { get; private set; } = [];

    public List<BuildingTier> Buildings { get; } = new();

    /// <summary>Building model id → (kind, level, still under construction), for reading plot placements.</summary>
    public Dictionary<ushort, (int Kind, int Level, bool Building)> BuildingBySgb { get; } = new();
    public List<ToolRecipe> Tools { get; } = new();
    public List<ProductRecipe> ProductRecipes { get; } = new();
    public List<LandmarkInfo> Landmarks { get; } = new();
    public Dictionary<uint, (string Vision, string Objective)> Progress { get; } = new();

    /// <summary>Village development level each building plot (cabin excluded) / landmark slot needs.</summary>
    public List<int> BuildingPlotDevLevels { get; } = new();
    public List<int> LandmarkSlotDevLevels { get; } = new();

    public int MaxRank => ExpToNext.Length == 0 ? 20 : ExpToNext.Length - 1;

    public IslandData(ISheets data)
    {
        foreach (var p in data.Sheet<MJIItemPouch>())
            if (p.Item.RowId != 0)
            {
                PouchNames[p.RowId] = p.Item.Value.Name.ExtractText();
                PouchItems[p.RowId] = p.Item.RowId;
            }

        foreach (var t in data.Sheet<MJICraftworksObjectTheme>())
            ThemeNames[t.RowId] = t.Name.ExtractText();

        foreach (var r in data.Sheet<MJICraftworksObject>())
        {
            if (r.Item.RowId == 0)
                continue;
            Crafts[r.RowId] = new CraftInfo
            {
                Id = r.RowId,
                Name = ShortName(r.Item.Value.Name.ExtractText()),
                Hours = r.CraftingTime,
                BaseValue = r.Value,
                LevelReq = r.LevelReq,
                Themes = r.Theme.Where(t => t.RowId != 0).Select(t => t.RowId).ToArray(),
                Materials = r.Material.Zip(r.Amount)
                    .Where(m => m.First.RowId < 255 && m.Second > 0)
                    .Select(m => new Material(m.First.RowId, m.Second)).ToArray(),
            };
        }

        WorkshopRatio = data.Sheet<MJICraftworksRankRatio>().Select(r => (int)r.Ratio).ToArray();
        PopularityRatio = data.Sheet<MJICraftworksPopularityType>().Select(r => (int)r.Ratio).ToArray();
        Popularity = data.Sheet<MJICraftworksPopularity>()
            .Select(r => r.Popularity.Select(p => (byte)p.RowId).ToArray()).ToArray();
        GrooveCap = data.Sheet<MJICraftworksTension>().Select(r => (int)r.Unknown0).ToArray();
        ExpToNext = data.Sheet<MJIRank>().Select(r => r.ExpToNext).ToArray();

        foreach (var row in data.Subrows<MJIBuilding>())
        {
            foreach (var b in row)
            {
                Buildings.Add(new BuildingTier((int)b.RowId, b.SubrowId + 1, b.Unknown1,
                    b.Name.Value.Text.ExtractText(), Mats(b.Material.Select(m => m.RowId), b.Amount.Select(a => (int)a))));

                // First model = finished building; the middle ones are construction stages.
                var models = b.Sgb.Select(s => s.RowId).ToList();
                for (var i = 0; i < models.Count; i++)
                {
                    var id = (ushort)models[i];
                    if (id == 0) continue;
                    var finished = id == models[0];
                    if (!BuildingBySgb.ContainsKey(id) || finished)
                        BuildingBySgb[id] = ((int)b.RowId, b.SubrowId + 1, !finished);
                }
            }
        }

        foreach (var l in data.Sheet<MJILandmark>())
            if (l.RowId != 0)
                Landmarks.Add(new LandmarkInfo(l.RowId, l.Name.Value.Text.ExtractText(),
                    Mats(l.Material.Select(m => m.RowId), l.Amount.Select(a => (int)a)), l.UnlockLink != 0));

        // Building plots (not the cabin) and landmark slots: village development level each needs.
        foreach (var place in data.Sheet<MJIBuildingPlace>())
        {
            if (place.RowId == 0) continue;
            var sgb = (ushort)place.SGB.RowId;
            if (BuildingBySgb.TryGetValue(sgb, out var b) && b.Kind == KindCabin) continue;
            BuildingPlotDevLevels.Add(place.Unknown3);
        }
        foreach (var place in data.Sheet<MJILandmarkPlace>())
            LandmarkSlotDevLevels.Add(place.Unknown3);

        foreach (var r in data.Sheet<MJIRecipe>())
        {
            var pouchIds = r.Material.Select(m => m.RowId < 255 && m.RowId > 0 ? m.Value.ItemPouch.RowId : uint.MaxValue).ToList();
            if (r.KeyItem.RowId == 0)
            {
                if (r.ItemPouch.RowId != 0)
                    ProductRecipes.Add(new ProductRecipe(r.RowId, r.ItemPouch.RowId, r.Yield,
                        Mats(pouchIds, r.Amount.Select(a => (int)a))));
                continue;
            }
            Tools.Add(new ToolRecipe(r.RowId, r.KeyItem.RowId, r.KeyItem.Value.Item.Value.Name.ExtractText(),
                Mats(pouchIds, r.Amount.Select(a => (int)a))));
        }

        foreach (var p in data.Sheet<MJIProgress>())
            Progress[p.RowId] = (p.Vision.ExtractText(), p.Objective.ExtractText());

        LoadSources(data);
    }

    // ------------------------------------------------------------ sources

    public const uint IslandTerritory = 1055;
    public uint IslandMap { get; private set; }

    /// <summary>Where each storehouse item comes from.</summary>
    public Dictionary<uint, MaterialSource> Sources { get; } = new();

    private void LoadSources(ISheets data)
    {
        var territory = data.Sheet<TerritoryType>().GetRow(IslandTerritory);
        var map = territory.Map.Value;
        IslandMap = territory.Map.RowId;
        // Dalamud's MapUtil is the game's own conversion (arch review 2026-12-12: the 41/scale formula was off by up to 0.045).
        float ToMap(int raw, int offset) => Dalamud.Utility.MapUtil.ConvertWorldCoordXZToMapCoord(raw, map.SizeFactor, offset);

        var pouchByItem = data.Sheet<MJIItemPouch>().Where(p => p.Item.RowId != 0)
            .ToDictionary(p => p.Item.RowId, p => p.RowId);

        // Gathering spots (the densest node area from the island gathering log).
        foreach (var g in data.Sheet<MJIGatheringItem>())
            if (g.Item.RowId != 0 && pouchByItem.TryGetValue(g.Item.RowId, out var pouch))
                Sources[pouch] = new MaterialSource(SourceKind.Gathering, "Gather",
                    MathF.Round(ToMap(g.X, map.OffsetX), 1), MathF.Round(ToMap(g.Y, map.OffsetY), 1));

        // Granary rare materials. (The sheet's area-name link points at the wrong text table, so no area names.)
        foreach (var a in data.Sheet<MJIStockyardManagementArea>())
            if (a.RareMaterial.RowId < 255 && !Sources.ContainsKey(a.RareMaterial.RowId))
                Sources[a.RareMaterial.RowId] = new MaterialSource(SourceKind.Granary, "Granary expedition (rare)");

        // Everything else by storehouse category.
        foreach (var p in data.Sheet<MJIItemPouch>())
        {
            if (p.Item.RowId == 0 || Sources.ContainsKey(p.RowId))
                continue;
            var category = p.Category.Value.Singular.ExtractText();
            Sources[p.RowId] = p.Category.RowId switch
            {
                4 => new MaterialSource(SourceKind.Cropland, "Cropland"),
                5 => new MaterialSource(SourceKind.Pasture, "Pasture leavings"),
                _ => new MaterialSource(SourceKind.Other, category),
            };
        }
    }

    public string Pouch(uint id) => PouchNames.TryGetValue(id, out var n) ? n : $"#{id}";

    /// <summary>Name of an island item by its Item id (e.g. animal feed), via the storehouse.</summary>
    public string ItemName(uint itemId)
    {
        foreach (var (pouch, item) in PouchItems)
            if (item == itemId)
                return Pouch(pouch);
        return $"item {itemId}";
    }

    public int GrooveCapFor(int landmarks) =>
        GrooveCap.Length == 0 ? 45 : GrooveCap[Math.Clamp(landmarks, 0, GrooveCap.Length - 1)];

    public int WorkshopRatioFor(int tier) =>
        WorkshopRatio.Length == 0 ? 100 : WorkshopRatio[Math.Clamp(tier, 1, WorkshopRatio.Length - 1)];

    public int PopularityRatioFor(int patternRow, uint craftId)
    {
        if (patternRow < 0 || patternRow >= Popularity.Length) return 100;
        var row = Popularity[patternRow];
        if (craftId >= row.Length) return 100;
        var type = row[craftId];
        return type < PopularityRatio.Length && PopularityRatio[type] > 0 ? PopularityRatio[type] : 100;
    }

    private static Material[] Mats(IEnumerable<uint> ids, IEnumerable<int> amounts) =>
        ids.Zip(amounts).Where(m => m.First < 255 && m.Second > 0)
            .Select(m => new Material(m.First, m.Second)).ToArray();

    private static string ShortName(string name)
    {
        foreach (var prefix in new[] { "Isleworks ", "Island " })
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                return name[prefix.Length..];
        return name;
    }
}
