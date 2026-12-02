using System.Text;
using Ces.Model;

namespace Ces.Analysis;

/// <summary>An Analyse report as plain text, tool by tool (CLI output, Copy / Save as text).</summary>
public static class AnalyseReportText
{
    public static string Mark(int level) => level == 2 ? "!!" : level == 1 ? " !" : "  ";

    /// <summary>
    /// Writes <paramref name="rep"/>: the overall result, then each tool's findings, tables and events.
    /// <paramref name="all"/> also lists harmless events; <paramref name="only"/> limits the tools (ids or names).
    /// Returns how many harmless events were left out.
    /// </summary>
    public static int Write(StringBuilder sb, GlitchReport rep, bool all, ISet<string>? only = null)
    {
        foreach (var f in rep.Findings.Where(f => f.Tool == AnalyseTools.Overview))
            sb.AppendLine($"  {Mark(f.Level)} {f.Area}: {f.Text}");
        var hidden = 0;
        foreach (var (id, name, _) in AnalyseTools.All.Skip(1))
        {
            if (only != null && !only.Contains(id) && !only.Contains(name))
                continue;
            var findings = rep.Findings.Where(f => f.Tool == id).OrderByDescending(f => f.Level).ToList();
            var events = rep.Events.Where(e => e.Tool == id).ToList();
            var shown = events.Where(e => all || e.Level > 0).ToList();
            hidden += events.Count - shown.Count;
            var tables = rep.Tables.Where(t => t.Tool == id).ToList();
            if (findings.Count == 0 && shown.Count == 0 && tables.Count == 0)
                continue;
            var worst = rep.WorstOf(id);
            sb.AppendLine().AppendLine($"  -- {name}{(worst == 2 ? " (damage)" : worst == 1 ? " (look at)" : "")}");
            foreach (var f in findings)
                sb.AppendLine($"  {Mark(f.Level)} {f.Area}: {f.Text}");
            foreach (var t in tables)
                Table(sb, t);
            foreach (var e in shown)
                sb.AppendLine($"  {Mark(e.Level)} {(e.Approximate ? "≈" : " ")}{Format.Time(e.Time)}  {e.Stream,-12} {e.Kind}: {e.Text}");
        }
        return hidden;
    }

    private static void Table(StringBuilder sb, AnalyseTable t)
    {
        sb.AppendLine($"     {t.Title}");
        var widths = t.Columns.Select((c, i) => Math.Max(c.Length, t.Rows.Select(r => i < r.Count ? r[i].Length : 0).DefaultIfEmpty(0).Max())).ToList();
        sb.AppendLine(("       " + string.Join("  ", t.Columns.Select((c, i) => c.PadRight(widths[i])))).TrimEnd());
        foreach (var r in t.Rows)
            sb.AppendLine(("       " + string.Join("  ", r.Select((c, i) => c.PadRight(i < widths.Count ? widths[i] : 0)))).TrimEnd());
    }
}
