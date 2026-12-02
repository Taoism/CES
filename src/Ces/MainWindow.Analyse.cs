using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Ces.Analysis;
using Ces.Compare;
using Ces.Controls;
using Ces.Disc;
using Ces.Dialogs;
using Ces.Model;
using Ces.Probe;
using Ces.SpotUi;
using LineChart = Ces.Controls.LineChart;
using Path = System.IO.Path;

namespace Ces;

/// <summary>
/// Analyse mode: one source checked for trouble — the whole title, or the seconds around a reported time. One read of
/// the title feeds every tool (a tab each): Overview, Duped frames, Bad picture, Bad video, Bad audio, Black &amp;
/// silence, Interlacing, Bitrate. Around a time it also shows every frame as a filmstrip. Its source is its own,
/// separate from the Compare sources.
/// </summary>
public sealed partial class MainWindow
{
    private Grid _anBody = null!;
    private readonly FolderTree _anTree = new();
    private bool _anTreeRevealed;
    private readonly StackPanel _anSourceCard = new() { Spacing = 4 };
    private readonly ComboBox _glAudio = new() { MinWidth = 220 };
    private readonly TextBox _glAt = new() { PlaceholderText = "e.g. 1:46:09", Width = 120 };
    private readonly NumericUpDown _glSpan = new() { Minimum = 1, Maximum = 300, Value = 10, FormatString = "0", Width = 110 };
    private readonly CheckBox _glHarmless = new() { Content = "Show harmless", IsChecked = true };
    private readonly CheckBox _glGpu = new() { Content = "GPU (fast)" };
    private readonly TabControl _anTabs = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly Dictionary<string, StackPanel> _anPages = [];
    private readonly Dictionary<string, Ellipse> _anDots = [];

    private CompareItem? _anItem;
    private GlitchReport? _glWhole;
    private GlitchReport? _glNear;
    private double _glNearTime;
    private List<StripFrame> _glStrip = [];

    /// <summary>Small copies of the filmstrip frames, shared by every tab that shows the strip.</summary>
    private readonly Dictionary<string, Bitmap> _stripThumbs = [];

    /// <summary>Full-size frames on screen in the strips' previews (disposed when the pages are rebuilt).</summary>
    private readonly List<Bitmap> _stripPreviews = [];

    /// <summary>Per tab: shows a strip frame in that tab's preview.</summary>
    private readonly Dictionary<string, Action<StripFrame>> _stripShow = [];

    private Grid BuildAnalyseView()
    {
        // ---- left: the source ----
        var openFile = new Button { Content = "Open file…" };
        openFile.Click += async (_, _) => await AnalyseOpenFileAsync();
        var openFolder = new Button { Content = "Open disc folder…" };
        openFolder.Click += async (_, _) => await AnalyseOpenFolderAsync();
        _busyDisabled.AddRange([openFile, openFolder]);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, Children = { openFile, openFolder } };
        var hint = new TextBlock
        {
            Text = "Double-click a file or disc folder in the tree, or drop one here. Then check its whole title, or only the seconds around a time someone reported.",
            TextWrapping = TextWrapping.Wrap,
            Classes = { "muted" },
            FontSize = 12,
        };
        var left = new DockPanel { Margin = new Thickness(10, 10, 4, 10) };
        var leftTop = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "Source", Classes = { "h2" } }, buttons, hint } };
        DockPanel.SetDock(leftTop, Dock.Top);
        left.Children.Add(leftTop);
        _anTree.ActivateText = "Analyse";
        _anTree.Roots = FolderNode.Roots(p => SourceOpener.MediaExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase) || Ces.Vfs.Vfs.IsRarSet(p)).ToList();
        _anTree.NodeActivated += async node => await OpenAnalyseSourceAsync(node.FullPath);
        _busyDisabled.Add(_anTree);
        var cardLabel = new TextBlock { Text = "Opened source", Classes = { "header" }, Margin = new Thickness(2, 8, 0, 6) };
        var cardBox = new DockPanel();
        DockPanel.SetDock(cardLabel, Dock.Top);
        cardBox.Children.Add(cardLabel);
        cardBox.Children.Add(new ScrollViewer { Content = _anSourceCard, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        var split = new Grid { RowDefinitions = new RowDefinitions("3*,5,*"), Margin = new Thickness(0, 10, 0, 0) };
        split.Children.Add(_anTree);
        var rowSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows };
        Grid.SetRow(rowSplitter, 1);
        split.Children.Add(rowSplitter);
        Grid.SetRow(cardBox, 2);
        split.Children.Add(cardBox);
        left.Children.Add(split);

        // ---- right: what to check, then one tab per tool ----
        Avalonia.Automation.AutomationProperties.SetName(_glAudio, "Audio tracks to check");
        Avalonia.Automation.AutomationProperties.SetName(_glAt, "Check around time");
        Avalonia.Automation.AutomationProperties.SetName(_glSpan, "Seconds each side");
        ToolTip.SetTip(_glAt, "A time in this source (its own playing time), like 1:46:09 or 6369.5");
        ToolTip.SetTip(_glSpan, "Seconds checked before and after the time");
        _glGpu.IsChecked = _settings.AnalyseGpu;
        Avalonia.Automation.AutomationProperties.SetName(_glGpu, "Decode on the GPU");
        ToolTip.SetTip(_glGpu, "Decode the video on the graphics card: a whole title is checked about twice as fast. GPU decoders hide damaged picture data without reporting it, so decoder errors are not listed — damage that shows in the picture (green blocks, odd, frozen or missing frames) is still found. Leave it off to be sure.");
        ToolTip.SetTip(_glHarmless, "Also list what is explained and not damage: strobe light, flashes, edited stills, percussion clicks in every audio track, fades");
        var whole = new Button { Content = "Check whole title", Classes = { "accent" } };
        whole.Click += async (_, _) => await RunGlitchScanAsync(null);
        ToolTip.SetTip(whole, "Reads the title once from start to end and runs every tool on it (every frame, sampled full-size frames, every picked audio track)");
        var near = new Button { Content = "Check" };
        near.Click += async (_, _) => await CheckTypedTimeAsync();
        _glAt.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
                await CheckTypedTimeAsync();
        };
        _busyDisabled.AddRange([whole, near]);
        _glHarmless.IsCheckedChanged += (_, _) => RefreshGlitchResults();
        var bar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 6 };
        bar.Children.AddRange([Muted("Audio", 13), _glAudio, whole, _glGpu,
            new Border { Width = 1, Height = 22, Background = Brushes.Gray, Opacity = 0.4 },
            Muted("Around", 13), _glAt, Muted("±", 13), _glSpan, Muted("s", 13), near, _glHarmless]);
        foreach (var c in bar.Children.OfType<Control>())
            c.VerticalAlignment = VerticalAlignment.Center;

        foreach (var (id, name, _) in AnalyseTools.All)
        {
            var dot = new Ellipse { Width = 8, Height = 8, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
            _anDots[id] = dot;
            var page = new StackPanel { Spacing = 12, Margin = new Thickness(0, 8, 8, 8) };
            _anPages[id] = page;
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { dot, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } } };
            var tab = new TabItem { Header = header, Content = new ScrollViewer { Content = page }, Tag = id };
            Avalonia.Automation.AutomationProperties.SetName(tab, name);
            _anTabs.Items.Add(tab);
        }
        var right = new DockPanel { Margin = new Thickness(4, 10, 10, 6) };
        DockPanel.SetDock(bar, Dock.Top);
        right.Children.Add(bar);
        right.Children.Add(_anTabs);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions($"{Math.Clamp(_settings.SidebarWidth, 200, 800).ToString(CultureInfo.InvariantCulture)},5,*") };
        body.Children.Add(left);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        body.Children.Add(splitter);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);
        _anBody = body;
        RefreshAnalyseSource();
        return body;
    }

    /// <summary>First time in Analyse mode: open the tree where the last source came from.</summary>
    private void AnalyseShown()
    {
        if (_anTreeRevealed)
            return;
        _anTreeRevealed = true;
        if (Directory.Exists(_settings.LastFolder))
            _anTree.Reveal(_settings.LastFolder, expand: true);
    }

    private void ShowTool(string tool)
    {
        foreach (var t in _anTabs.Items.OfType<TabItem>())
        {
            if ((string?)t.Tag == tool)
                _anTabs.SelectedItem = t;
        }
    }

    private async Task AnalyseOpenFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Media file, ISO or RAR set to check",
            SuggestedStartLocation = await StartFolderAsync(),
            FileTypeFilter =
            [
                new FilePickerFileType("Media, ISO, RAR sets, disc files") { Patterns = SourceOpener.MediaExtensions.Select(e => "*" + e).Concat(["*.rar", "*.mpls", "*.ifo", "*.bdmv"]).ToList() },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } p)
            await OpenAnalyseSourceAsync(p);
    }

    private async Task AnalyseOpenFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Blu-ray (BDMV), DVD (VIDEO_TS) or release folder to check",
            SuggestedStartLocation = await StartFolderAsync(),
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } p)
            await OpenAnalyseSourceAsync(p);
    }

    /// <summary>Opens <paramref name="path"/> as the source to check (the one before is closed).</summary>
    private async Task OpenAnalyseSourceAsync(string path)
    {
        if (_tools == null)
        {
            await NotifyAsync("Analyse needs ffmpeg: set its folder in File › Settings.", MessageKind.Warning);
            return;
        }
        await RunJobAsync("Opening source", async ct =>
        {
            SetStatus("Opening " + path);
            try
            {
                var src = await SourceOpener.OpenAsync(path, _settings.IncludeShortPlaylists, ct);
                var item = new CompareItem { Source = src, Title = src.MainTitle! };
                await new MediaProber(_tools).ProbeAsync(src, item.Title, ct);
                var old = _anItem;
                _anItem = item;
                _glWhole = null;
                _glNear = null;
                SetStrip([]);
                _settings.LastFolder = Path.GetDirectoryName(src.Path.TrimEnd('\\', '/')) ?? _settings.LastFolder;
                AppendLog($"Analyse: opened {src.DisplayName}: {item.Title}");
                if (old != null)
                    await SourceOpener.CloseAsync(old.Source);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                await MessageBox.ShowAsync(this, $"Could not open\n{path}\n\n{ex.Message}", MessageKind.Error);
            }
        });
        RefreshAnalyseSource();
    }

    private void RefreshAnalyseSource()
    {
        _anSourceCard.Children.Clear();
        if (_anItem is not { } it)
        {
            _anSourceCard.Children.Add(Muted("Nothing opened yet."));
        }
        else
        {
            var panel = new StackPanel { Spacing = 3 };
            panel.Children.Add(new TextBlock { Text = it.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (it.Title.Info is { } inf)
            {
                var v = inf.Video;
                panel.Children.Add(Muted(string.Join(" · ", new[]
                {
                    Format.Time(it.Title.Duration, false),
                    v is { Width: > 0 } ? $"{v.Width}×{v.Height} {v.CodecDisplay}" : "",
                    v?.FrameRateText ?? "",
                    $"{inf.Audio.Count()} audio",
                }.Where(x => x.Length > 0))));
            }
            if (it.Source.Kind != SourceKind.File)
                panel.Children.Add(Muted("Title: " + it.Title.Name));
            ToolTip.SetTip(panel, it.Source.Path);
            _anSourceCard.Children.Add(new Border { Classes = { "card" }, Child = panel });
        }
        RefreshGlitchAudio();
        RefreshGlitchResults();
    }

    private void RefreshGlitchAudio()
    {
        var tracks = _anItem?.Title.Info?.Audio.ToList() ?? [];
        var choices = new List<string> { tracks.Count > 0 ? "All audio tracks" : "No audio" };
        if (tracks.Count > 0)
            choices.Add("No audio");
        choices.AddRange(tracks.Select((t, k) => GlitchScanner.AudioName(tracks, k)));
        _glAudio.ItemsSource = choices;
        _glAudio.SelectedIndex = 0;
    }

    private List<int>? GlitchTracks()
    {
        var count = _anItem?.Title.Info?.Audio.Count() ?? 0;
        if (count == 0)
            return [];
        return _glAudio.SelectedIndex switch
        {
            <= 0 => null,
            1 => [],
            var i => [i - 2],
        };
    }

    private async Task CheckTypedTimeAsync()
    {
        if (Format.TryParseTime(_glAt.Text, out var t))
            await RunGlitchScanAsync(t);
        else
            await NotifyAsync("Type a time like 1:46:09 (hours:minutes:seconds) or 6369.5 (seconds).");
    }

    private async Task RunGlitchScanAsync(double? at)
    {
        if (_tools == null || _anItem is not { } it)
        {
            await NotifyAsync("Open a source first: double-click a file in the tree, or Open file….");
            return;
        }
        if (at is { } t0 && it.Title.Duration > 0 && t0 > it.Title.Duration)
        {
            await NotifyAsync($"{Format.Time(t0, false)} is past the end of {it.Name} ({Format.Time(it.Title.Duration, false)}).");
            return;
        }
        _settings.AnalyseGpu = _glGpu.IsChecked == true;
        var opt = new GlitchScanOptions { At = at, Span = (double)(_glSpan.Value ?? 10), Tracks = GlitchTracks(), Gpu = _settings.AnalyseGpu };
        await RunJobAsync(at == null ? "Whole-title check" : $"Check around {Format.Time(at.Value, false)}", async ct =>
        {
            var scanner = new GlitchScanner(_tools, _temp);
            var prog = new Progress<string>(s => SetStatus($"{it.Name}: {s}"));
            var rep = await scanner.ScanAsync(it.Title, opt, prog, ct);
            if (at is { } t)
            {
                SetStatus($"{it.Name}: reading the frames around {Format.Time(t, false)}…");
                var strip = it.Title.Info?.Video != null ? await scanner.FilmstripAsync(it.Title, t - 1, t + 1, 960, ct) : [];
                _glNear = rep;
                _glNearTime = t;
                SetStrip(strip);
            }
            else
            {
                _glWhole = rep;
            }
            ShareWithCompare(it, rep);
            AppendLog($"{it.Name}: {rep.Verdict}{(rep.FromCache ? " (from cache)" : $" ({rep.Seconds:0} s)")}");
            SetStatus($"{it.Name}: {rep.Verdict}.");
        });
        RefreshGlitchResults();
    }

    private void SetStrip(List<StripFrame> strip)
    {
        foreach (var b in _stripThumbs.Values)
            b.Dispose();
        _stripThumbs.Clear();
        _glStrip = strip;
        foreach (var f in strip)
        {
            try
            {
                using var s = File.OpenRead(f.Png);
                _stripThumbs[f.Png] = Bitmap.DecodeToWidth(s, 150);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
            {
                // a frame that cannot be read is left out
            }
        }
    }

    /// <summary>A click on a chart: inside the filmstrip shows that frame in the tab's preview, elsewhere checks there.</summary>
    private async Task PickGlitchTimeAsync(string tool, double t, bool near)
    {
        if (near && _glStrip.Count > 0 && t >= _glStrip[0].Time - 0.05 && t <= _glStrip[^1].Time + 0.05 && _stripShow.TryGetValue(tool, out var show))
        {
            show(_glStrip.MinBy(f => Math.Abs(f.Time - t))!);
            return;
        }
        _glAt.Text = Format.Time(t, false);
        await RunGlitchScanAsync(t);
    }

    // ================= the tool pages =================

    private void RefreshGlitchResults()
    {
        foreach (var b in _stripPreviews)
            b.Dispose();
        _stripPreviews.Clear();
        _stripShow.Clear();
        foreach (var (id, _, about) in AnalyseTools.All)
        {
            var page = _anPages[id];
            page.Children.Clear();
            var worst = new[] { _glNear, _glWhole }.OfType<GlitchReport>().Select(r => id == AnalyseTools.Overview ? r.Findings.FirstOrDefault(f => f.Tool == id)?.Level ?? -1 : r.WorstOf(id)).DefaultIfEmpty(-1).Max();
            var dot = _anDots[id];
            dot.IsVisible = worst >= 1;
            if (worst >= 1)
                dot.Bind(Shape.FillProperty, dot.GetResourceObservable(LevelBrush(worst)));
            if (id != AnalyseTools.Overview)
                page.Children.Add(Muted(about, 13));
            if (_anItem is not { } it)
            {
                if (id == AnalyseTools.Overview)
                {
                    page.Children.Add(Muted(
                        "Analyse checks one release for trouble. One read of the title feeds every tool — duped frames, bad picture, bad video, bad audio, " +
                        "black & silence, interlacing, bitrate — and tells harmless look-alikes (strobe light, flashes, edited stills, percussion, fades) apart from damage.\n\n" +
                        "Open a source on the left, then “Check whole title” (a few minutes for a film), or type the time someone reported " +
                        "(for example 1:46:09) next to “Around” to check only those seconds and see every frame there.", 13));
                }
                continue;
            }
            if (_glNear == null && _glWhole == null)
            {
                page.Children.Add(Muted(id == AnalyseTools.Overview
                    ? $"{it.Name} is open. “Check whole title” reads it once from start to end and runs every tool. " +
                      "“Around” checks only the seconds around a time — type the time someone reported, e.g. 1:46:09 — and shows every frame there. " +
                      "Times are this source's own playing time."
                    : "Not checked yet: “Check whole title”, or a time next to “Around”.", 13));
                continue;
            }
            if (_glNear != null)
                AddReport(page, id, _glNear, $"Around {Format.Time(_glNearTime)} ({Format.Time(_glNear.Start, false)}–{Format.Time(_glNear.End, false)})", near: true);
            if (_glWhole != null)
                AddReport(page, id, _glWhole, "Whole title", near: false);
        }
    }

    private void AddReport(StackPanel page, string tool, GlitchReport rep, string title, bool near)
    {
        page.Children.Add(tool == AnalyseTools.Overview ? OverviewCard(rep, title) : ToolCard(tool, rep, title));
        if (tool == AnalyseTools.Overview)
        {
            if (near && rep.FramePoints.Count > 0)
            {
                var x = rep.FramePoints.Select(p => p[0]).ToList();
                page.Children.Add(Chart(tool, near, "Every frame: brightness (1) and change from the frame before (2) — click to look at a moment",
                [
                    new AnalyseLine { Name = "1", X = x, Y = rep.FramePoints.Select(p => p[1]).ToList() },
                    new AnalyseLine { Name = "2", X = x, Y = rep.FramePoints.Select(p => p[2]).ToList() },
                ]));
            }
            if (!near && rep.ChangePerSecond.Count > 0)
            {
                page.Children.Add(Chart(tool, near, "Whole title: largest picture change in each second — click to check that moment",
                [
                    new AnalyseLine { Name = "1", X = rep.ChangePerSecond.Select((_, i) => rep.Start + i + 0.5).ToList(), Y = rep.ChangePerSecond.Select(v => (double)v).ToList() },
                ]));
            }
        }
        foreach (var c in rep.Charts.Where(c => c.Tool == tool))
            page.Children.Add(Chart(tool, near, c.Title, c.Lines));
        if (near && _glStrip.Count > 0 && tool is AnalyseTools.Overview or AnalyseTools.Dupes or AnalyseTools.Picture or AnalyseTools.Interlace)
            page.Children.Add(Filmstrip(tool, rep));
    }

    private LineChart Chart(string tool, bool near, string title, List<AnalyseLine> lines)
    {
        var chart = new LineChart { Title = title, Height = 200 };
        chart.XFormat = v => Format.Time(v, near);
        chart.YFormat = v => v.ToString(Math.Abs(v) < 10 ? "0.#" : "0", CultureInfo.InvariantCulture);
        chart.SetSeries(lines.Select((l, i) => new ChartSeries(l.Name, Palette[i % Palette.Length], l.X.ToArray(), l.Y.ToArray())));
        chart.XPicked += async (_, t) => await PickGlitchTimeAsync(tool, t, near);
        return chart;
    }

    /// <summary>The overall result and one line per tool (click to open its tab), then the worst places of all tools.</summary>
    private Border OverviewCard(GlitchReport rep, string title)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = title, Classes = { "header" } });
        panel.Children.Add(Muted("Checked: " + string.Join(" · ", rep.Streams) + (rep.FromCache ? " · from the results cache" : $" · {rep.Seconds:0} s")
            + (rep.PictureSamples > 0 ? $" · {rep.PictureSamples} frames at full size" : "")));
        foreach (var f in rep.Findings.Where(f => f.Tool == AnalyseTools.Overview))
            panel.Children.Add(FindingLine(f.Level, f.Area, f.Text));

        var tools = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12, RowSpacing = 3, Margin = new Thickness(0, 6, 0, 0) };
        var r = 0;
        foreach (var (id, name, _) in AnalyseTools.All.Skip(1))
        {
            tools.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var worst = rep.WorstOf(id);
            var open = new Button { Content = name, Padding = new Thickness(8, 1), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            var tool = id;
            open.Click += (_, _) => ShowTool(tool);
            AddCell(tools, open, r, 0);
            var line = new TextBlock { Text = ToolSummary(rep, id), FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            if (worst >= 1)
                line.Bind(TextBlock.ForegroundProperty, line.GetResourceObservable(LevelBrush(worst)));
            AddCell(tools, line, r, 1);
            r++;
        }
        panel.Children.Add(tools);

        var worstPlaces = rep.Events.Where(e => e.Level > 0).OrderByDescending(e => e.Level).ThenBy(e => e.Time).Take(25).OrderBy(e => e.Time).ToList();
        if (worstPlaces.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "Places to look at", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            panel.Children.Add(EventsGrid(worstPlaces, showTool: true));
            var more = rep.Events.Count(e => e.Level > 0) - worstPlaces.Count;
            if (more > 0)
                panel.Children.Add(Muted($"… and {more} more in the tools' tabs."));
        }
        return new Border { Classes = { "card" }, Child = panel };
    }

    /// <summary>"2 damage · 3 to look at · 5 harmless", or the tool's first finding when it found no events.</summary>
    private static string ToolSummary(GlitchReport rep, string tool)
    {
        var events = rep.Events.Where(e => e.Tool == tool).ToList();
        var findings = rep.Findings.Where(f => f.Tool == tool).ToList();
        var damage = events.Count(e => e.Level >= 2) + findings.Count(f => f.Level >= 2);
        var look = events.Count(e => e.Level == 1) + findings.Count(f => f.Level == 1);
        var harmless = events.Count(e => e.Level == 0);
        var parts = new List<string>();
        if (damage > 0)
            parts.Add($"{damage} damage");
        if (look > 0)
            parts.Add($"{look} to look at");
        if (harmless > 0)
            parts.Add($"{harmless} harmless");
        if (parts.Count > 0)
        {
            var top = findings.Where(f => f.Level >= 1).OrderByDescending(f => f.Level).FirstOrDefault();
            return string.Join(" · ", parts) + (top != null ? " — " + Short(top.Text) : "");
        }
        return findings.Count > 0 ? Short(findings[0].Text) : "nothing found";
    }

    private static string Short(string text)
    {
        var cut = text.IndexOfAny([':', ';']);
        var s = cut is > 20 and < 120 ? text[..cut] : text;
        return s.Length > 140 ? s[..137] + "…" : s;
    }

    /// <summary>A tool's findings, tables and events for one report.</summary>
    private Border ToolCard(string tool, GlitchReport rep, string title)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = title, Classes = { "header" } });
        var findings = rep.Findings.Where(f => f.Tool == tool).OrderByDescending(f => f.Level).ToList();
        foreach (var f in findings)
            panel.Children.Add(FindingLine(f.Level, f.Area, f.Text));
        foreach (var t in rep.Tables.Where(t => t.Tool == tool))
            panel.Children.Add(TableGrid(t));
        var events = rep.Events.Where(e => e.Tool == tool).ToList();
        var shown = events.Where(e => _glHarmless.IsChecked == true || e.Level > 0).ToList();
        if (shown.Count > 0)
        {
            panel.Children.Add(EventsGrid(shown.Take(500).ToList(), showTool: false));
            if (shown.Count > 500)
                panel.Children.Add(Muted($"… and {shown.Count - 500} more (Analyse › Copy results lists all)."));
        }
        var hidden = events.Count - shown.Count;
        if (hidden > 0)
            panel.Children.Add(Muted($"{hidden} harmless event{(hidden == 1 ? "" : "s")} hidden (tick “Show harmless”)."));
        if (findings.Count == 0 && events.Count == 0)
            panel.Children.Add(Muted(tool is AnalyseTools.Audio && rep.Streams.All(s => !s.StartsWith("audio", StringComparison.Ordinal)) ? "No audio track was checked." : "Nothing found."));
        return new Border { Classes = { "card" }, Child = panel };
    }

    private Grid EventsGrid(List<GlitchEvent> events, bool showTool)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(showTool ? "Auto,Auto,Auto,Auto,*" : "Auto,Auto,Auto,*"), ColumnSpacing = 12, RowSpacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        var r = 0;
        foreach (var e in events)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var time = new Button
            {
                Content = (e.Approximate ? "≈ " : "") + Format.Time(e.Time),
                Padding = new Thickness(6, 1),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Top,
            };
            ToolTip.SetTip(time, "Check the seconds around this moment and show its frames");
            var at = e.Time;
            time.Click += async (_, _) =>
            {
                _glAt.Text = Format.Time(at, false);
                await RunGlitchScanAsync(at);
            };
            var c = 0;
            AddCell(grid, time, r, c++);
            if (showTool)
                AddCell(grid, new TextBlock { Text = AnalyseTools.NameOf(e.Tool), FontSize = 12, Classes = { "muted" }, Margin = new Thickness(0, 3, 0, 0) }, r, c++);
            AddCell(grid, new TextBlock { Text = e.Stream, FontSize = 12, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) }, r, c++);
            var kind = new TextBlock { Text = (e.Level == 2 ? "⚠ " : e.Level == 1 ? "• " : "") + e.Kind, FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 3, 0, 0) };
            kind.Bind(TextBlock.ForegroundProperty, kind.GetResourceObservable(LevelBrush(e.Level)));
            AddCell(grid, kind, r, c++);
            AddCell(grid, new SelectableTextBlock { Text = EventText(e), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) }, r, c);
            r++;
        }
        return grid;
    }

    private static StackPanel TableGrid(AnalyseTable t)
    {
        var grid = new Grid { ColumnSpacing = 18, RowSpacing = 2, Margin = new Thickness(0, 6, 0, 2) };
        foreach (var _ in t.Columns)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var c = 0; c < t.Columns.Count; c++)
            AddCell(grid, new TextBlock { Text = t.Columns[c], FontSize = 12, FontWeight = FontWeight.SemiBold, Classes = { "muted" } }, 0, c);
        var r = 1;
        foreach (var row in t.Rows)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < row.Count && c < t.Columns.Count; c++)
                AddCell(grid, new TextBlock { Text = row[c], FontSize = 12 }, r, c);
            r++;
        }
        return new StackPanel { Spacing = 2, Children = { new TextBlock { Text = t.Title, FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) }, grid } };
    }

    private static string EventText(GlitchEvent e) =>
        e.Text + (e.Count > 1 && !e.Text.Contains(e.Count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) ? $" (×{e.Count})" : "");

    private static string LevelBrush(int level) => level == 2 ? "FindingBadBrush" : level == 1 ? "FindingWarnBrush" : "MutedTextBrush";

    private static SelectableTextBlock FindingLine(int level, string area, string text)
    {
        var t = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        var head = new Avalonia.Controls.Documents.Run((level == 2 ? "⚠ " : level == 1 ? "• " : "") + area + ": ") { FontWeight = FontWeight.SemiBold };
        head.Bind(Avalonia.Controls.Documents.TextElement.ForegroundProperty, t.GetResourceObservable(LevelBrush(level)));
        t.Inlines!.Add(head);
        t.Inlines.Add(new Avalonia.Controls.Documents.Run(text));
        return t;
    }

    private static void AddCell(Grid grid, Control c, int row, int col)
    {
        Grid.SetRow(c, row);
        Grid.SetColumn(c, col);
        grid.Children.Add(c);
    }

    /// <summary>Every frame of the strip as a thumbnail (flagged frames outlined), with this tab's own large preview.</summary>
    private Border Filmstrip(string tool, GlitchReport rep)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = $"Every frame from {Format.Time(_glStrip[0].Time)} to {Format.Time(_glStrip[^1].Time)} — click one to see it large", Classes = { "header" } });
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4 };
        var preview = new Image { Stretch = Stretch.Uniform, MaxHeight = 560, HorizontalAlignment = HorizontalAlignment.Left };
        var caption = new TextBlock { FontSize = 12, Classes = { "muted" } };
        void Show(StripFrame f)
        {
            var old = preview.Source as Bitmap;
            var bmp = TryLoadBitmap(f.Png);
            preview.Source = bmp;
            if (bmp != null)
                _stripPreviews.Add(bmp);
            if (old != null && _stripPreviews.Remove(old))
                old.Dispose();
            caption.Text = $"Frame at {Format.Time(f.Time)}" + (_anItem != null ? $" · {_anItem.Name}" : "");
        }
        var fps = rep.Fps > 0 ? rep.Fps : 24;
        // the events this tab is about outline the frames (the overview: every video event)
        var marks = rep.Events.Where(e => e.Stream == "video" && (tool == AnalyseTools.Overview || e.Tool == tool)).ToList();
        foreach (var f in _glStrip)
        {
            var level = marks.Where(e => f.Time >= e.Time - 0.5 / fps && f.Time <= e.Time + e.Length + 0.5 / fps).Select(e => e.Level).DefaultIfEmpty(-1).Max();
            var img = new Image { Source = _stripThumbs.GetValueOrDefault(f.Png), Width = 150, Stretch = Stretch.Uniform };
            var cell = new StackPanel { Spacing = 1, Children = { img, new TextBlock { Text = Format.Time(f.Time), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center } } };
            var border = new Border { Child = cell, BorderThickness = new Thickness(2), Padding = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand) };
            if (level >= 0)
                border.Bind(Border.BorderBrushProperty, border.GetResourceObservable(LevelBrush(level)));
            if (Math.Abs(f.Time - _glNearTime) < 0.5 / fps)
                border.Background = new SolidColorBrush(Color.FromArgb(60, 128, 160, 255));
            ToolTip.SetTip(border, Format.Time(f.Time) + (level == 2 ? " · looks damaged" : level == 1 ? " · worth a look" : level == 0 ? " · explained (harmless)" : ""));
            var frame = f;
            border.PointerPressed += (_, _) => Show(frame);
            wrap.Children.Add(border);
        }
        panel.Children.Add(wrap);
        panel.Children.Add(caption);
        panel.Children.Add(preview);
        _stripShow[tool] = Show;
        Show(_glStrip.MinBy(f => Math.Abs(f.Time - _glNearTime))!);
        return new Border { Classes = { "card" }, Child = panel };
    }

    // ================= text =================

    /// <summary>The Analyse results as plain text (Copy results / Save results as text).</summary>
    private string AnalyseText()
    {
        if (_anItem is not { } it || (_glWhole == null && _glNear == null))
            return "";
        var sb = new StringBuilder();
        sb.AppendLine("CES Analyse · " + it.Name);
        void Part(string title, GlitchReport rep)
        {
            sb.AppendLine().AppendLine(title).AppendLine("Checked: " + string.Join(" · ", rep.Streams));
            AnalyseReportText.Write(sb, rep, all: true);
        }
        if (_glNear != null)
            Part($"Around {Format.Time(_glNearTime)} ({Format.Time(_glNear.Start, false)}–{Format.Time(_glNear.End, false)})", _glNear);
        if (_glWhole != null)
            Part("Whole title", _glWhole);
        return sb.ToString();
    }

    private async Task CopyAnalyseAsync()
    {
        var text = AnalyseText();
        if (text.Length == 0)
        {
            await NotifyAsync("Nothing checked yet.");
            return;
        }
        if (Clipboard is { } cb)
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, text);
        SetStatus("Analyse results copied.");
    }

    private async Task SaveAnalyseAsync()
    {
        var text = AnalyseText();
        if (text.Length == 0)
        {
            await NotifyAsync("Nothing checked yet.");
            return;
        }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the check as text",
            SuggestedFileName = (_anItem != null ? Path.GetFileNameWithoutExtension(_anItem.Source.Path.TrimEnd('\\', '/')) : "analyse") + "-analyse.txt",
            SuggestedStartLocation = await StartFolderAsync(),
            FileTypeChoices = [new FilePickerFileType("Text") { Patterns = ["*.txt"] }],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            await File.WriteAllTextAsync(path, text, CancellationToken.None);
            SetStatus("Saved " + path);
        }
    }
}
