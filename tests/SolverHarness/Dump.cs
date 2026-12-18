using System;
using System.Linq;
using System.Reflection;
using Lumina;
using Lumina.Excel;

public static class Dump
{
    public static void Run(GameData gd, string sheet)
    {
        var t = typeof(Lumina.Excel.Sheets.Item).Assembly.GetType("Lumina.Excel.Sheets." + sheet)!;
        var isSub = t.GetInterfaces().Any(i => i.Name.StartsWith("IExcelSubrow"));
        var m = typeof(GameData).GetMethods().First(x => x.Name == (isSub ? "GetSubrowExcelSheet" : "GetExcelSheet") && x.GetParameters().Length == 2).MakeGenericMethod(t);
        var s = (System.Collections.IEnumerable)m.Invoke(gd, new object?[] { null, null })!;
        var props = t.GetProperties().Where(p => p.Name is not ("ExcelPage" or "RowOffset")).ToArray();
        Console.WriteLine(string.Join(" | ", props.Select(p => p.Name)));
        var n = 0;
        foreach (var r in s)
        {
            var rows = isSub ? ((System.Collections.IEnumerable)r).Cast<object>() : new[] { r };
            foreach (var row in rows)
            {
                Console.WriteLine(string.Join(" | ", props.Select(p => Fmt(p.GetValue(row)))));
                if (++n > 4000) return;
            }
        }
    }
    static string Fmt(object? v)
    {
        if (v == null) return "null";
        var t = v.GetType();
        if (t.Name.StartsWith("RowRef")) return "#" + t.GetProperty("RowId")!.GetValue(v);
        if (t.Name.StartsWith("Collection")) return "[" + string.Join(",", ((System.Collections.IEnumerable)v).Cast<object>().Select(Fmt)) + "]";
        if (t.Name == "ReadOnlySeString") return "'" + v.ToString() + "'";
        return v.ToString()!;
    }
}
