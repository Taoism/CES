using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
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

namespace Ces;

/// <summary>
/// Analyse mode: a playback check of one source — the whole title, or the seconds around a reported time — for
/// decode errors, missing / repeated / odd / damaged frames, green blocks, black flashes, audio dropouts and clicks;
/// explained events (strobe light, flashes, edited stills, percussion) are told apart from damage. Around a time it
/// also shows every frame as a filmstrip. Its source is its own, separate from the Compare sources.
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
    private readonly StackPanel _glContent = new() { Spacing = 12 };
    private readonly LineChart _glFrameChart = new() { Title = "Every frame: brightness (1) and change from the frame before (2) — click to look at a moment", Height = 220 };
    private readonly LineChart _glOverview = new() { Title = "Whole title: largest picture change in each second — click to check that moment", Height = 200 };
    private readonly Image _glPreview = new() { Stretch = Stretch.Uniform, MaxHeight = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _glPreviewCaption = new() { FontSize = 12, Classes = { "muted" } };

    private CompareItem? _anItem;
    private GlitchReport? _glWhole;
    private GlitchReport? _glNear;
    private double _glNearTime;
    private List<StripFrame> _glStrip = [];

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

        // ---- right: the check ----
        Avalonia.Automation.AutomationProperties.SetName(_glAudio, "Audio tracks to check");
        Avalonia.Automation.AutomationProperties.SetName(_glAt, "Check around time");
        Avalonia.Automation.AutomationProperties.SetName(_glSpan, "Seconds each side");
        ToolTip.SetTip(_glAt, "A time in this source (its own playing time), like 1:46:09 or 6369.5");
        ToolTip.SetTip(_glSpan, "Seconds checked before and after the time");
        ToolTip.SetTip(_glHarmless, "Also list what is explained and not damage: strobe light, flashes, edited stills, percussion clicks in every audio track");
        var whole = new Button { Content = "Check whole title", Classes = { "accent" } };
        whole.Click += async (_, _) => await RunGlitchScanAsync(null);
        ToolTip.SetTip(whole, "Reads the title once from start to end (every frame and every picked audio track)");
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
        bar.Children.AddRange([Muted("Audio", 13), _glAudio, whole,
            new Border { Width = 1, Height = 22, Background = Brushes.Gray, Opacity = 0.4 },
            Muted("Around", 13), _glAt, Muted("±", 13), _glSpan, Muted("s", 13), near, _glHarmless]);
        foreach (var c in bar.Children.OfType<Control>())
            c.VerticalAlignment = VerticalAlignment.Center;
        _glFrameChart.XFormat = v => Format.Time(v);
        _glFrameChart.YFormat = v => v.ToString("0", CultureInfo.InvariantCulture);
        _glFrameChart.XPicked += async (_, t) => await PickGlitchTimeAsync(t);
        _glOverview.XFormat = v => Format.Time(v, false);
        _glOverview.YFormat = v => v.ToString("0", CultureInfo.InvariantCulture);
        _glOverview.XPicked += async (_, t) =>
        {
            _glAt.Text = Format.Time(t, false);
            await RunGlitchScanAsync(t);
        };
        var right = new DockPanel { Margin = new Thickness(4, 10, 10, 6) };
        DockPanel.SetDock(bar, Dock.Top);
        right.Children.Add(bar);
        right.Children.Add(new ScrollViewer { Content = _glContent, Margin = new Thickness(0, 8, 0, 0) });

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
                _glStrip = [];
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
        var opt = new GlitchScanOptions { At = at, Span = (double)(_glSpan.Value ?? 10), Tracks = GlitchTracks() };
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
                _glStrip = strip;
            }
            else
            {
                _glWhole = rep;
            }
            AppendLog($"{it.Name}: {rep.Verdict}{(rep.FromCache ? " (from cache)" : $" ({rep.Seconds:0} s)")}");
            SetStatus($"{it.Name}: {rep.Verdict}.");
        });
        RefreshGlitchResults();
    }

    /// <summary>A click on the frame chart: inside the filmstrip shows that frame, elsewhere checks there.</summary>
    private async Task PickGlitchTimeAsync(double t)
    {
        if (_glStrip.Count > 0 && t >= _glStrip[0].Time - 0.05 && t <= _glStrip[^1].Time + 0.05)
        {
            ShowStripFrame(_glStrip.MinBy(f => Math.Abs(f.Time - t))!);
            return;
        }
        _glAt.Text = Format.Time(t, false);
        await RunGlitchScanAsync(t);
    }

    private void RefreshGlitchResults()
    {
        _glContent.Children.Clear();
        if (_anItem is not { } it)
        {
            _glContent.Children.Add(Muted(
                "Analyse checks one release for what makes playback glitch: damaged or missing frames, frozen pictures, green blocks, " +
                "decoder errors, audio dropouts and clicks — and tells harmless look-alikes (strobe light, flashes, edited stills, percussion) apart from damage.\n\n" +
                "Open a source on the left, then “Check whole title” (a few minutes for a film), or type the time someone reported " +
                "(for example 1:46:09) next to “Around” to check only those seconds and see every frame there.", 13));
            return;
        }
        if (_glNear != null)
        {
            _glContent.Children.Add(GlitchCard($"Around {Format.Time(_glNearTime)} ({Format.Time(_glNear.Start, false)}–{Format.Time(_glNear.End, false)})", _glNear));
            if (_glNear.FramePoints.Count > 0)
            {
                _glFrameChart.SetSeries([
                    new ChartSeries("1", Palette[0], _glNear.FramePoints.Select(p => p[0]).ToArray(), _glNear.FramePoints.Select(p => p[1]).ToArray()),
                    new ChartSeries("2", Palette[1], _glNear.FramePoints.Select(p => p[0]).ToArray(), _glNear.FramePoints.Select(p => p[2]).ToArray()),
                ]);
                _glContent.Children.Add(_glFrameChart);
            }
            if (_glStrip.Count > 0)
                _glContent.Children.Add(Filmstrip(_glNear));
        }
        if (_glWhole != null)
        {
            _glContent.Children.Add(GlitchCard("Whole title", _glWhole));
            if (_glWhole.ChangePerSecond.Count > 0)
            {
                _glOverview.SetSeries([new ChartSeries("1", Palette[0],
                    _glWhole.ChangePerSecond.Select((_, i) => _glWhole.Start + i + 0.5).ToArray(), _glWhole.ChangePerSecond.Select(v => (double)v).ToArray())]);
                _glContent.Children.Add(_glOverview);
            }
        }
        if (_glContent.Children.Count == 0)
        {
            _glContent.Children.Add(Muted(
                $"{it.Name} is open. “Check whole title” reads every frame and the picked audio tracks once, from start to end. " +
                "“Around” checks only the seconds around a time — type the time someone reported, e.g. 1:46:09 — and shows every frame there. " +
                "Times are this source's own playing time.", 13));
        }
    }

    private Border GlitchCard(string title, GlitchReport rep)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = title, Classes = { "header" } });
        panel.Children.Add(Muted("Checked: " + string.Join(" · ", rep.Streams) + (rep.FromCache ? " · from the results cache" : $" · {rep.Seconds:0} s")));
        foreach (var f in rep.Findings.OrderByDescending(f => f.Level))
            panel.Children.Add(FindingLine(f.Level, f.Area, f.Text));

        var shown = rep.Events.Where(e => _glHarmless.IsChecked == true || e.Level > 0).ToList();
        if (shown.Count > 0)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"), ColumnSpacing = 12, RowSpacing = 4, Margin = new Thickness(0, 6, 0, 0) };
            var r = 0;
            foreach (var e in shown.Take(500))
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
                AddCell(grid, time, r, 0);
                AddCell(grid, new TextBlock { Text = e.Stream, FontSize = 12, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) }, r, 1);
                var kind = new TextBlock { Text = (e.Level == 2 ? "⚠ " : e.Level == 1 ? "• " : "") + e.Kind, FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 3, 0, 0) };
                kind.Bind(TextBlock.ForegroundProperty, kind.GetResourceObservable(LevelBrush(e.Level)));
                AddCell(grid, kind, r, 2);
                AddCell(grid, new SelectableTextBlock { Text = EventText(e), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) }, r, 3);
                r++;
            }
            panel.Children.Add(grid);
            if (shown.Count > 500)
                panel.Children.Add(Muted($"… and {shown.Count - 500} more (the first 500 are listed; Analyse › Copy results lists all)."));
        }
        var hidden = rep.Events.Count - shown.Count;
        if (hidden > 0)
            panel.Children.Add(Muted($"{hidden} harmless event{(hidden == 1 ? "" : "s")} hidden (tick “Show harmless”)."));
        return new Border { Classes = { "card" }, Child = panel };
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

    private Border Filmstrip(GlitchReport rep)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = $"Every frame from {Format.Time(_glStrip[0].Time)} to {Format.Time(_glStrip[^1].Time)} — click one to see it large", Classes = { "header" } });
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4 };
        var fps = rep.Fps > 0 ? rep.Fps : 24;
        foreach (var f in _glStrip)
        {
            var level = rep.Events.Where(e => e.Stream == "video" && f.Time >= e.Time - 0.5 / fps && f.Time <= e.Time + e.Length + 0.5 / fps).Select(e => e.Level).DefaultIfEmpty(-1).Max();
            var img = new Image { Source = TryLoadBitmap(f.Png), Width = 150, Stretch = Stretch.Uniform };
            var cell = new StackPanel { Spacing = 1, Children = { img, new TextBlock { Text = Format.Time(f.Time), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center } } };
            var border = new Border { Child = cell, BorderThickness = new Thickness(2), Padding = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand) };
            if (level >= 0)
                border.Bind(Border.BorderBrushProperty, border.GetResourceObservable(LevelBrush(level)));
            if (Math.Abs(f.Time - _glNearTime) < 0.5 / fps)
                border.Background = new SolidColorBrush(Color.FromArgb(60, 128, 160, 255));
            ToolTip.SetTip(border, Format.Time(f.Time) + (level == 2 ? " · looks damaged" : level == 1 ? " · worth a look" : level == 0 ? " · flash / strobe / edit (harmless)" : ""));
            var frame = f;
            border.PointerPressed += (_, _) => ShowStripFrame(frame);
            wrap.Children.Add(border);
        }
        panel.Children.Add(wrap);
        // the preview controls are reused: take them out of the previous card first
        (_glPreviewCaption.Parent as Panel)?.Children.Remove(_glPreviewCaption);
        (_glPreview.Parent as Panel)?.Children.Remove(_glPreview);
        panel.Children.Add(_glPreviewCaption);
        panel.Children.Add(_glPreview);
        ShowStripFrame(_glStrip.MinBy(f => Math.Abs(f.Time - _glNearTime))!);
        return new Border { Classes = { "card" }, Child = panel };
    }

    private void ShowStripFrame(StripFrame f)
    {
        var old = _glPreview.Source as Bitmap;
        _glPreview.Source = TryLoadBitmap(f.Png);
        if (!ReferenceEquals(old, _glPreview.Source))
            old?.Dispose();
        _glPreviewCaption.Text = $"Frame at {Format.Time(f.Time)}" + (_anItem != null ? $" · {_anItem.Name}" : "");
    }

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
            foreach (var f in rep.Findings.OrderByDescending(f => f.Level))
                sb.AppendLine($"{(f.Level == 2 ? "!!" : f.Level == 1 ? " !" : "  ")} {f.Area}: {f.Text}");
            foreach (var e in rep.Events)
                sb.AppendLine($"{(e.Level == 2 ? "!!" : e.Level == 1 ? " !" : "  ")} {(e.Approximate ? "≈" : " ")}{Format.Time(e.Time)}  {e.Stream}  {e.Kind}: {EventText(e)}");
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
