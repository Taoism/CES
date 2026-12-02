using System.Globalization;
using System.Net;
using System.Text;
using Ces.Analysis;
using Ces.Compare;
using Ces.Model;

namespace Ces.Report;

/// <summary>
/// The Analyse results of the compared sources picked for Analyse (playback glitches, duped frames, bad picture /
/// video / audio …) for the HTML report, report.txt and the plain summary.
/// </summary>
public static class AnalyseSection
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The sources picked for Analyse that have a result, with their number in the source list.</summary>
    public static List<(int Index, CompareItem Item, GlitchReport Report)> Analysed(IReadOnlyList<CompareItem> items) =>
        items.Select((it, i) => (Index: i, Item: it, Report: it.Analysis))
             .Where(x => x.Item.AnalyseSelected && x.Report != null)
             .Select(x => (x.Index, x.Item, x.Report!))
             .ToList();

    /// <summary>What was checked: "whole title" or "0:10:00 – 0:10:20", with GPU decoding noted.</summary>
    public static string Scope(GlitchReport rep) =>
        (rep.Whole ? "whole title" : $"{Format.Time(rep.Start, false)} – {Format.Time(rep.End, false)}") + (rep.Gpu ? ", GPU decoding (decoder errors not checked)" : "");

    /// <summary>The HTML section ("" when no source was analysed).</summary>
    public static string Html(IReadOnlyList<CompareItem> items)
    {
        var list = Analysed(items);
        if (list.Count == 0)
            return "";
        var sb = new StringBuilder("<section><h2>Analyse</h2><p class=\"muted\">Each source checked on its own for what makes playback glitch "
            + "(damaged or missing frames, timestamp jumps, bad audio …). <b style=\"color:var(--bad)\">Red</b> looks like damage, "
            + "<b style=\"color:var(--warn)\">amber</b> is worth a look; harmless events (flashes, strobe light) are left out.</p><div class=\"cards\">");
        foreach (var (index, item, rep) in list)
        {
            sb.Append("<div class=\"card\"><h3><span class=\"chip c").Append(index % 6).Append("\">").Append(index + 1).Append("</span> ")
              .Append(H(item.Name)).Append("</h3><p").Append(rep.Suspicious > 0 ? " style=\"color:var(--bad-text)\"" : "").Append("><b>")
              .Append(H(Cap(rep.Verdict))).Append("</b> <span class=\"muted\">· ").Append(H(Scope(rep)))
              .Append(rep.Frames > 0 ? " · " + rep.Frames.ToString("N0", Inv) + " frames" : "").Append("</span></p>");
            foreach (var (id, name, _) in AnalyseTools.All.Skip(1))
            {
                var findings = rep.Findings.Where(f => f.Tool == id).OrderByDescending(f => f.Level).ToList();
                var events = rep.Events.Where(e => e.Tool == id && e.Level > 0).OrderBy(e => e.Time).ToList();
                if (findings.Count == 0 && events.Count == 0)
                    continue;
                var worst = rep.WorstOf(id);
                sb.Append("<p style=\"margin:10px 0 2px\"><b>").Append(H(name)).Append("</b>")
                  .Append(worst == 2 ? " <span style=\"color:var(--bad)\">· damage</span>" : worst == 1 ? " <span style=\"color:var(--warn)\">· look at</span>" : "")
                  .Append("</p><ul class=\"findings\">");
                foreach (var f in findings)
                    Li(sb, f.Level, f.Area, f.Text);
                const int MaxEvents = 30;
                foreach (var e in events.Take(MaxEvents))
                    Li(sb, e.Level, (e.Approximate ? "≈" : "") + Format.Time(e.Time) + " · " + e.Stream, e.Kind + ": " + e.Text);
                if (events.Count > MaxEvents)
                    sb.Append("<li class=\"muted\">… and ").Append(events.Count - MaxEvents).Append(" more (report.txt lists them all)</li>");
                sb.Append("</ul>");
            }
            sb.Append("</div>");
        }
        sb.Append("</div></section>");
        return sb.ToString();
    }

    /// <summary>The report.txt part: each analysed source as the Analyse text report.</summary>
    public static string Text(IReadOnlyList<CompareItem> items)
    {
        var list = Analysed(items);
        if (list.Count == 0)
            return "No source was analysed.";
        var sb = new StringBuilder();
        foreach (var (index, item, rep) in list)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[{index + 1}] {item.Name} · {Scope(rep)}");
            AnalyseReportText.Write(sb, rep, all: false);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>One line in everyday words per analysed source (the plain summary).</summary>
    public static List<string> Plain(IReadOnlyList<CompareItem> items) =>
        Analysed(items).Select(x =>
        {
            var line = $"Source {x.Index + 1} ({x.Item.Name}): {x.Report.Verdict}";
            var worst = x.Report.Events.Where(e => e.Level >= 2).OrderBy(e => e.Time).Take(3).Select(e => $"{Format.Time(e.Time, false)} ({e.Kind.ToLowerInvariant()})").ToList();
            if (worst.Count > 0)
                line += " — first at " + string.Join(", ", worst);
            return line + (x.Report.Whole ? "." : $" in the part checked ({Scope(x.Report)}).");
        }).ToList();

    private static void Li(StringBuilder sb, int level, string area, string text) =>
        sb.Append("<li class=\"l").Append(Math.Clamp(level, 0, 2)).Append("\"><b>").Append(H(area)).Append("</b> ").Append(H(text)).Append("</li>");

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string H(string s) => WebUtility.HtmlEncode(s);
}
