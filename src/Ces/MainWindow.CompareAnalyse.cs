using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Ces.Analysis;
using Ces.Compare;

namespace Ces;

/// <summary>
/// Analyse for Compare sources: the "Analyse" tick on a source card picks it; Compare all checks the whole title of
/// each picked source and the report shows the results. A check made in Analyse mode of a compared source counts too.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The "Analyse" tick of a source card, with the result in a word once there is one.</summary>
    private CheckBox AnalysePick(int index, CompareItem item)
    {
        var box = new CheckBox { IsChecked = item.AnalyseSelected, FontSize = 12, Content = AnalysePickText(item) };
        Avalonia.Automation.AutomationProperties.SetName(box, $"Analyse source {index + 1}");
        ToolTip.SetTip(box, "Check this source for playback glitches (damaged or missing frames, timestamp jumps, bad audio …) "
            + "with Compare all, and show the result in the exported report. A whole-title check made before (here or in "
            + "Analyse mode) is used straight away.");
        box.IsCheckedChanged += (_, _) =>
        {
            item.AnalyseSelected = box.IsChecked == true;
            if (item.AnalyseSelected && item.Analysis == null && GlitchScanner.Cached(item.Title) is { } hit)
            {
                item.Analysis = hit.ForReport();
                AppendLog($"{item.Name}: Analyse result from the cache: {hit.Verdict}");
            }
            box.Content = AnalysePickText(item);
        };
        _cardControls.Add(box);
        return box;
    }

    private static string AnalysePickText(CompareItem item) =>
        item.AnalyseSelected && item.Analysis is { } rep
            ? $"Analyse · {rep.Verdict}{(rep.Whole ? "" : " (part)")}"
            : "Analyse";

    /// <summary>Compare all's Analyse step: a whole-title check of each source picked for Analyse.</summary>
    private async Task AnalyseCompareSourcesAsync(bool rerun)
    {
        var picked = _items.Where(i => i.AnalyseSelected).ToList();
        if (_tools == null || picked.Count == 0)
        {
            await NotifyAsync("Tick Analyse on the sources to check first.");
            return;
        }
        var todo = rerun ? picked : picked.Where(i => i.Analysis is not { Whole: true }).ToList();
        await RunJobAsync("Analyse (playback check)", async ct =>
        {
            var scanner = new GlitchScanner(_tools, _temp);
            for (var k = 0; k < todo.Count; k++)
            {
                var it = todo[k];
                var done = k;
                var prog = new Progress<string>(s =>
                {
                    SetStatus($"Analyse {done + 1}/{todo.Count} · {it.Name}: {s}");
                    if (PercentRegex().Match(s) is { Success: true } m)
                        SetProgress((done + double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 100) / todo.Count);
                });
                var rep = await scanner.ScanAsync(it.Title, new GlitchScanOptions { Gpu = _settings.AnalyseGpu }, prog, ct);
                it.Analysis = rep.ForReport();
                AppendLog($"Analyse · {it.Name}: {rep.Verdict}{(rep.FromCache ? " (from cache)" : $" ({rep.Seconds:0} s)")}");
            }
        });
        RebuildSourceCards();
    }

    /// <summary>A check made in Analyse mode of a source that is also being compared: it is picked and its result kept for the report.</summary>
    private void ShareWithCompare(CompareItem analysed, GlitchReport rep)
    {
        var same = _items.Where(c => string.Equals(c.Source.Path, analysed.Source.Path, StringComparison.OrdinalIgnoreCase) && c.Title.Name == analysed.Title.Name).ToList();
        foreach (var c in same)
        {
            // a whole-title result is not replaced by a check around one time
            if (rep.Whole || c.Analysis is not { Whole: true })
                c.Analysis = rep.ForReport();
            c.AnalyseSelected = true;
        }
        if (same.Count > 0)
            RebuildSourceCards();
    }

    [GeneratedRegex(@"(\d+) %")]
    private static partial Regex PercentRegex();
}
