using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ces.Cache;
using Ces.Model;
using Ces.Tools;

namespace Ces.Analysis;

public sealed class GlitchScanOptions
{
    /// <summary>Check around this title time only (null = the whole title).</summary>
    public double? At { get; set; }

    /// <summary>Seconds before and after <see cref="At"/>.</summary>
    public double Span { get; set; } = 10;

    /// <summary>Audio tracks to check (indexes among the title's audio streams); null = all, empty = none.</summary>
    public List<int>? Tracks { get; set; }

    /// <summary>
    /// Decode the video on the GPU (about twice as fast for a whole title). GPU decoders hide damaged picture data
    /// without reporting it, so decoder errors are not seen; damage that shows in the picture still is.
    /// </summary>
    public bool Gpu { get; set; }
}

/// <summary>What a glitch scan found in one title (or in a stretch of it).</summary>
public sealed class GlitchReport
{
    public double Start { get; set; }
    public double End { get; set; }
    public bool Whole { get; set; }

    /// <summary>The video was decoded on the GPU: decoder errors were not checked.</summary>
    public bool Gpu { get; set; }

    public double Fps { get; set; }
    public int Frames { get; set; }
    public List<string> Streams { get; set; } = [];
    public List<GlitchEvent> Events { get; set; } = [];
    public List<ToolFinding> Findings { get; set; } = [];
    public List<AnalyseChart> Charts { get; set; } = [];
    public List<AnalyseTable> Tables { get; set; } = [];

    /// <summary>Frames sampled at full size for the picture and interlacing tools.</summary>
    public int PictureSamples { get; set; }

    /// <summary>Largest frame-to-frame change per second of the scanned part (for the overview chart).</summary>
    public List<float> ChangePerSecond { get; set; } = [];

    /// <summary>Per frame (check around a time only): title time, brightness, change against the frame before.</summary>
    public List<double[]> FramePoints { get; set; } = [];

    public double Seconds { get; set; }
    public bool FromCache { get; set; }

    /// <summary>A copy for reports and saved comparisons: findings, events and tables, without the chart data.</summary>
    public GlitchReport ForReport() => new()
    {
        Start = Start,
        End = End,
        Whole = Whole,
        Gpu = Gpu,
        Fps = Fps,
        Frames = Frames,
        Streams = [.. Streams],
        Events = [.. Events],
        Findings = [.. Findings],
        Tables = [.. Tables],
        PictureSamples = PictureSamples,
        Seconds = Seconds,
        FromCache = FromCache,
    };

    public int Suspicious => Events.Count(e => e.Level >= 2) + Findings.Count(f => f.Level >= 2 && f.Tool != AnalyseTools.Overview);
    public int Notable => Events.Count(e => e.Level == 1) + Findings.Count(f => f.Level == 1 && f.Tool != AnalyseTools.Overview);

    /// <summary>Worst level of a tool's events and findings (-1 = nothing at all).</summary>
    public int WorstOf(string tool) =>
        Events.Where(e => e.Tool == tool).Select(e => e.Level).Concat(Findings.Where(f => f.Tool == tool).Select(f => f.Level)).DefaultIfEmpty(-1).Max();

    /// <summary>One line for status bars and cards.</summary>
    public string Verdict =>
        Suspicious > 0 ? $"{Suspicious} place{(Suspicious == 1 ? " that looks" : "s that look")} like damage" + (Notable > 0 ? $", {Notable} to look at" : "")
        : Notable > 0 ? $"no damage found; {Notable} place{(Notable == 1 ? "" : "s")} to look at"
        : "no damage found";
}

/// <summary>A frame of a filmstrip around a checked time.</summary>
public sealed record StripFrame(double Time, string Png);

/// <summary>
/// Reads a title once with ffmpeg and looks for what makes playback glitch: decoder and container errors, timestamp
/// gaps, repeated / frozen / odd / partly damaged frames, green blocks, black flashes (video at 64×36 through stdout)
/// and dropouts, gaps and clicks in every audio track (16-bit PCM, each track on its own local TCP connection, so the
/// file is read only once).
/// </summary>
public sealed partial class GlitchScanner(FfTools tools, string tempDir)
{
    private const string CacheKind = "glitch";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// A whole-title result of <paramref name="title"/> (all audio tracks) already in the results cache, read without
    /// running anything: the full check first, else the GPU one. Null when there is none.
    /// </summary>
    public static GlitchReport? Cached(MediaTitle title)
    {
        if (title.Info is not { } info)
            return null;
        var tracks = Enumerable.Range(0, info.Audio.Count()).ToList();
        foreach (var gpu in new[] { false, true })
        {
            if (CacheKey(title, tracks, gpu) is { } key && ResultsCache.Shared.Get(CacheKind, key, GlitchJson.Default.GlitchReport) is { } hit)
            {
                hit.FromCache = true;
                return hit;
            }
        }
        return null;
    }

    public async Task<GlitchReport> ScanAsync(MediaTitle title, GlitchScanOptions opt, IProgress<string>? progress, CancellationToken ct)
    {
        var info = title.Info ?? throw new InvalidOperationException("The title has not been read yet.");
        var audio = info.Audio.ToList();
        var tracks = (opt.Tracks ?? Enumerable.Range(0, audio.Count).ToList()).Where(t => t >= 0 && t < audio.Count).Distinct().Order().ToList();
        var whole = opt.At == null;
        var start = whole ? 0 : Math.Max(0, opt.At!.Value - opt.Span);
        var end = whole ? title.Duration : Math.Min(title.Duration > 0 ? title.Duration : double.MaxValue, opt.At!.Value + opt.Span);
        double? length = whole ? null : end - start;

        var key = whole ? CacheKey(title, tracks, opt.Gpu) : null;
        if (key != null && ResultsCache.Shared.Get(CacheKind, key, GlitchJson.Default.GlitchReport) is { } hit)
        {
            hit.FromCache = true;
            return hit;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var fps = InputBuilder.FrameRate(title);
        var hasVideo = info.Video != null && !title.IsStill;
        if (!hasVideo && tracks.Count == 0)
            throw new InvalidOperationException("Nothing to check: no video and no audio tracks picked.");
        var gpu = opt.Gpu && hasVideo;
        var parts = Parts(whole && hasVideo, start, end, gpu);
        var span = Math.Max(1, end - start);
        var label = whole ? "whole title" : $"{Format.Time(start, false)}–{Format.Time(end, false)}";
        var checkedSoFar = new double[parts.Count];
        var gate = new Lock();
        var lastReport = 0L;
        void Report(int k, double t)
        {
            if (progress == null)
                return;
            lock (gate)
            {
                checkedSoFar[k] = Math.Clamp(t - parts[k].From, 0, parts[k].To - parts[k].From);
                var ms = Environment.TickCount64;
                if (ms - lastReport <= 400)
                    return;
                lastReport = ms;
                var share = Math.Clamp(checkedSoFar.Sum() / span, 0, 1);
                progress.Report(parts.Count == 1
                    ? $"Checking {label}: {share:P0} ({Format.Time(t, false)})"
                    : $"Checking {label}: {share:P0} ({parts.Count} parts at once{(gpu ? ", GPU" : "")})");
            }
        }

        using var partsStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task<PartRead> RunPart(int k)
        {
            try
            {
                var plan = new PartPlan(title, tracks, fps, hasVideo, whole, gpu, parts[k].From, parts[k].To, k, parts.Count);
                return await ReadPartAsync(plan, t => Report(k, t), partsStop.Token).ConfigureAwait(false);
            }
            catch
            {
                // one part failed: stop the others
                await partsStop.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }
        var reads = await Task.WhenAll(Enumerable.Range(0, parts.Count).Select(RunPart)).ConfigureAwait(false);

        // join the parts at their cut points
        var frames = new FrameData();
        var samples = new PictureSamples();
        var packets = new PacketData();
        var raw = new List<GlitchEvent>();
        foreach (var r in reads)
        {
            var i0 = 0;
            while (i0 < r.Frames.Count && r.Frames.Times[i0] < r.KeepFrom)
                i0++;
            var i1 = i0;
            while (i1 < r.Frames.Count && r.Frames.Times[i1] < r.KeepTo)
                i1++;
            frames.AppendRange(r.Frames, i0, i1);
            samples.AppendRange(r.Samples, r.KeepFrom, r.KeepTo);
            packets.AppendRange(r.Packets, r.KeepFrom, r.KeepTo);
            raw.AddRange(r.Raw.Where(e => e.Time >= r.KeepFrom && e.Time < r.KeepTo));
        }
        var audioRead = new List<(int Track, AudioWindows W)>();
        foreach (var t in tracks)
        {
            var w = reads[0].Audio.First(x => x.Track == t).W;
            foreach (var r in reads.Skip(1))
                w.Append(r.Audio.First(x => x.Track == t).W);
            audioRead.Add((t, w));
        }
        var failed = reads.Select(r => r.Result).FirstOrDefault(r => !r.Ok);
        if (hasVideo && frames.Count == 0)
            throw new InvalidOperationException("ffmpeg read no frames:" + Environment.NewLine + Tail((failed ?? reads[0].Result).StdErr));

        var rep = new GlitchReport { Start = start, End = end, Whole = whole, Gpu = gpu, Fps = fps, Frames = frames.Count, PictureSamples = samples.Count };
        var results = new ToolResult();
        if (gpu)
            results.Findings.Add(new ToolFinding { Tool = AnalyseTools.Video, Area = "GPU decoding", Level = 0, Text = "fast check — the video was decoded on the GPU. GPU decoders hide damaged picture data without reporting it, so decoder errors are not listed; damage that shows in the picture (green blocks, odd, frozen or missing frames) is still found. Check again without GPU to be sure." });
        if (hasVideo)
        {
            rep.Streams.Add("video: " + (info.Video!.CodecDisplay.Length > 0 ? info.Video.CodecDisplay : info.Video.Codec));
            var segStarts = title.Segments.Skip(1).Select(s => s.TitleStart).ToList();
            var (ev, fi) = GlitchDetector.Video(frames, fps, segStarts, title.Duration);
            results.Events.AddRange(ev);
            results.Findings.AddRange(fi.Select(f => ToolFinding.Of(f.Area == "Repeated frames" ? AnalyseTools.Dupes : AnalyseTools.Picture, f)));
            Overview(frames, rep, whole);
            var videoEnd = frames.Times.Count > 0 ? frames.Times[^1] + 1 / Math.Max(1, fps) : start + frames.Count / Math.Max(1, fps);
            if (end - videoEnd > 2)
                results.Findings.Add(new ToolFinding { Tool = AnalyseTools.Video, Area = "Video", Level = 2, Text = $"the video stops at {Format.Time(videoEnd)}, {end - videoEnd:0.0} s before the end of the scanned part." });
            results.Add(ToolDetectors.Dupes(frames, fps, start, whole));
            results.Add(ToolDetectors.Picture(samples, info.Video!.Width, info.Video.Height, info.Video.ColorRange, whole));
            results.Add(ToolDetectors.Interlace(samples, info.Video.FieldOrder, fps, title.Duration));
            results.Add(ToolDetectors.Stream(packets, start, end, whole, frames));
        }
        var tracksRead = new List<(string Stream, AudioWindows A)>();
        foreach (var (t, w) in audioRead)
        {
            var name = AudioName(audio, t);
            rep.Streams.Add(name);
            tracksRead.Add((name, w));
            var names = ChannelNames(audio[t]);
            var (ev, fi) = GlitchDetector.Audio(w, name, names, end - start);
            results.Events.AddRange(ev);
            results.Findings.AddRange(fi.Select(f => ToolFinding.Of(AnalyseTools.Audio, f)));
            results.Add(ToolDetectors.AudioChannels(w, name, names));
        }
        if (tracksRead.Count > 0)
            results.Charts.Add(ToolDetectors.AudioLevels(tracksRead));
        results.Add(ToolDetectors.BlackAndSilence(hasVideo ? frames : null, fps, tracksRead, start, end, whole));
        results.Events.AddRange(GlitchDetector.MergeMessages(raw).Select(Describe));
        rep.Events = GlitchDetector.Reconcile(results.Events);
        foreach (var e in rep.Events)
            e.Tool = AnalyseTools.ToolOf(e);
        rep.Events.Sort((a, b) => a.Time.CompareTo(b.Time));
        rep.Findings.AddRange(results.Findings);
        rep.Charts.AddRange(results.Charts);
        rep.Tables.AddRange(results.Tables);
        if (failed != null && !ct.IsCancellationRequested)
            rep.Findings.Add(new ToolFinding { Tool = AnalyseTools.Video, Area = "ffmpeg", Level = 2, Text = $"ffmpeg stopped with an error (exit code {failed.ExitCode}): {Tail(failed.StdErr, 3)}" });
        rep.Findings.Insert(0, Summary(rep));
        rep.Seconds = sw.Elapsed.TotalSeconds;
        if (key != null && failed == null)
            ResultsCache.Shared.Put(CacheKind, key, rep, GlitchJson.Default.GlitchReport);
        return rep;
    }

    /// <summary>Seconds each part reads past its cut point (both ways), so frames at the cut have their real neighbours.</summary>
    private const double PartOverlap = 1;

    /// <summary>Whole titles sample a full-size frame for the picture tools every this many seconds.</summary>
    private const double WholeSampleSeconds = 2;

    /// <summary>Whole titles at least this long are read in parts at the same time.</summary>
    private const double MinSplitSeconds = 600;

    private static string GpuDecoder => InputBuilder.HardwareDecode ?? (OperatingSystem.IsWindows() ? "d3d11va" : "auto");

    /// <summary>
    /// The stretches read at the same time: a whole title of 10 minutes or more in 2 parts — 3 with GPU decoding, which
    /// leaves the CPU to the filters — and anything else in one.
    /// </summary>
    internal static List<(double From, double To)> Parts(bool split, double start, double end, bool gpu)
    {
        var n = split && end - start >= MinSplitSeconds ? (gpu ? 3 : 2) : 1;
        var list = new List<(double From, double To)>(n);
        for (var k = 0; k < n; k++)
        {
            var from = k == 0 ? start : Math.Round(start + (end - start) * k / n);
            var to = k == n - 1 ? end : Math.Round(start + (end - start) * (k + 1) / n);
            list.Add((from, to));
        }
        return list;
    }

    private sealed record PartPlan(MediaTitle Title, List<int> Tracks, double Fps, bool HasVideo, bool Whole, bool Gpu, double From, double To, int Index, int Count);

    /// <summary>What one ffmpeg run read; only <see cref="KeepFrom"/> … <see cref="KeepTo"/> belongs to this part.</summary>
    private sealed class PartRead
    {
        public FrameData Frames { get; } = new();
        public PictureSamples Samples { get; } = new();
        public PacketData Packets { get; } = new();
        public List<GlitchEvent> Raw { get; } = [];
        public List<(int Track, AudioWindows W)> Audio { get; } = [];
        public ProcessResult Result { get; set; } = new(0, [], "");
        public double KeepFrom { get; init; } = double.NegativeInfinity;
        public double KeepTo { get; init; } = double.PositiveInfinity;
    }

    /// <summary>
    /// One ffmpeg run over a part: every frame at 64×36 on stdout, sampled frames at full size through the picture
    /// filters, the packets as stored, and each audio track over its own local TCP connection (the file is read once).
    /// </summary>
    private async Task<PartRead> ReadPartAsync(PartPlan p, Action<double> report, CancellationToken ct)
    {
        var title = p.Title;
        var info = title.Info!;
        var audio = info.Audio.ToList();
        var split = p.Count > 1;
        var first = p.Index == 0;
        var last = p.Index == p.Count - 1;
        // video overlaps the next part a little and is cut by time afterwards; audio is cut exactly here
        var readFrom = split && !first ? Math.Max(0, p.From - PartOverlap) : p.From;
        double? readLength = split ? (last ? null : p.To + PartOverlap - readFrom) : (p.Whole ? null : p.To - p.From);
        var input = InputBuilder.Input(title, readFrom, readLength, tempDir);
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "level+info", "-nostats", "-err_detect", "crccheck+bitstream" };
        if (p.Gpu)
            args.AddRange(["-hwaccel", GpuDecoder]);
        args.AddRange(InputBuilder.WithoutHwaccel(input.Args));

        var part = new PartRead { KeepFrom = split && !first ? p.From : double.NegativeInfinity, KeepTo = split && !last ? p.To : double.PositiveInfinity };
        Directory.CreateDirectory(tempDir);
        var packetFile = Path.Combine(tempDir, "packets-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        await using var videoSink = new FrameSink(part.Frames);
        if (p.HasVideo)
        {
            // one decode, two branches: every frame at 64x36 (playback check, duped frames, black) and sampled frames at
            // full size (picture: levels, blocking, blur, bars); idet sees every frame for interlacing
            var every = p.Whole ? Math.Max(1, (int)Math.Round(p.Fps * WholeSampleSeconds)) : 1;
            var graph = $"[0:v:0]{input.TrimFilter}split=2[g][p];"
                + $"[g]{InputBuilder.IvtcPrefix(title)}scale={FrameData.W}:{FrameData.H}:flags=area,format=yuv420p,showinfo[gout];"
                + $"[p]idet,select='not(mod(n\\,{every}))',signalstats,cropdetect=limit=24:round=2:reset=1:skip=0,blockdetect,scale=960:-2,blurdetect,metadata=mode=print[pout]";
            args.AddRange(["-filter_complex", graph,
                "-map", "[gout]", "-fps_mode", "passthrough", "-f", "rawvideo", "pipe:1",
                "-map", "[pout]", "-fps_mode", "passthrough", "-f", "null", "-",
                // the packets as stored (no decode): sizes, keyframes, corrupt flags, timestamps
                "-map", "0:v:0", "-c:v", "copy", "-f", "framecrc", packetFile]);
        }

        // one listener per audio track; ffmpeg connects to each when it opens its outputs
        var listeners = new List<(int Track, TcpListener Listener, AudioWindows Windows)>();
        foreach (var t in p.Tracks)
        {
            var s = audio[t];
            var ch = s.Channels > 0 ? s.Channels : 2;
            var rate = s.SampleRate > 0 ? s.SampleRate : 48000;
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            listeners.Add((t, l, new AudioWindows { Channels = ch, Rate = rate, Start = p.From }));
            var cut = split ? $"atrim=start={InputBuilder.S(p.From - readFrom)}" + (last ? "" : $":end={InputBuilder.S(p.To - readFrom)}") + ",asetpts=PTS-STARTPTS," : "";
            args.AddRange(["-map", $"0:a:{t}", "-vn", "-sn", "-dn",
                "-af", input.ATrimFilter + cut + "aresample=async=1:min_hard_comp=0.05:first_pts=0",
                "-ac", ch.ToString(Inv), "-ar", rate.ToString(Inv),
                "-c:a", "pcm_s16le", "-f", "s16le", $"tcp://127.0.0.1:{port}"]);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var readers = listeners.Select(x => ReadAudioAsync(x.Listener, x.Windows, stop.Token)).ToList();

        var times = new List<double>();
        var now = readFrom;
        double ToTitle(double pts) => readFrom - input.Skip + pts - (input.VideoTrimStart - input.Skip);
        void OnLine(string line)
        {
            if (line.StartsWith("[Parsed_metadata", StringComparison.Ordinal) || line.StartsWith("[Parsed_idet", StringComparison.Ordinal))
            {
                var lm = LogRegex().Match(line);
                if (lm.Success)
                {
                    if (lm.Groups["mod"].Value.StartsWith("Parsed_metadata", StringComparison.Ordinal))
                        part.Samples.AddLine(lm.Groups["msg"].Value.Trim(), ToTitle);
                    else
                        part.Samples.AddIdetSummary(lm.Groups["msg"].Value.Trim());
                }
                return;
            }
            if (line.Contains("[Parsed_showinfo", StringComparison.Ordinal))
            {
                var m = PtsRegex().Match(line);
                if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, Inv, out var pts))
                {
                    var t = ToTitle(pts);
                    times.Add(t);
                    now = t;
                    report(t);
                }
                return;
            }
            if (Message(line, info, now) is { } e)
                part.Raw.Add(e);
        }

        try
        {
            part.Result = await ProcessRunner.RunAsync(tools.FFmpeg, args, ct, OnLine, null, p.HasVideo ? videoSink : Stream.Null).ConfigureAwait(false);
        }
        finally
        {
            // ffmpeg has gone: readers end at EOF; listeners that were never connected stop waiting
            await stop.CancelAsync().ConfigureAwait(false);
            foreach (var x in listeners)
                x.Listener.Stop();
        }
        await Task.WhenAll(readers).ConfigureAwait(false);
        part.Frames.Finish();
        foreach (var x in listeners)
        {
            x.Windows.Finish();
            part.Audio.Add((x.Track, x.Windows));
        }
        // frame times from the log; if lines were lost, estimated from the frame rate
        var exact = times.Count >= part.Frames.Count;
        for (var i = 0; i < part.Frames.Count; i++)
            part.Frames.Times.Add(exact ? times[i] : readFrom + i / Math.Max(1, p.Fps));

        if (p.HasVideo && File.Exists(packetFile))
        {
            try
            {
                // the stream copy starts where the input was cut: its time 0 is the cut point
                foreach (var pl in await File.ReadAllLinesAsync(packetFile, CancellationToken.None).ConfigureAwait(false))
                    part.Packets.AddLine(pl, readFrom - input.Skip);
            }
            finally
            {
                File.Delete(packetFile);
            }
        }
        return part;
    }

    /// <summary>Every frame from <paramref name="from"/> to <paramref name="to"/> (title seconds) as PNGs <paramref name="width"/> wide.</summary>
    public async Task<List<StripFrame>> FilmstripAsync(MediaTitle title, double from, double to, int width, CancellationToken ct)
    {
        from = Math.Max(0, from);
        var dir = Path.Combine(tempDir, "strip-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var input = InputBuilder.Input(title, from, to - from, tempDir);
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "level+info", "-nostats" };
        args.AddRange(InputBuilder.WithoutHwaccel(input.Args));
        args.AddRange(["-map", "0:v:0", "-an", "-sn", "-dn",
            "-vf", InputBuilder.IvtcPrefix(title) + input.TrimFilter + $"scale='trunc(iw*sar/2)*2':ih,setsar=1,scale={width}:-2,showinfo",
            "-fps_mode", "passthrough", "-f", "image2", Path.Combine(dir, "f-%04d.png")]);
        var times = new List<double>();
        var res = await ProcessRunner.RunAsync(tools.FFmpeg, args, ct, line =>
        {
            if (!line.Contains("[Parsed_showinfo", StringComparison.Ordinal))
                return;
            var m = PtsRegex().Match(line);
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, Inv, out var pts))
                times.Add(from - input.Skip + pts - (input.VideoTrimStart - input.Skip));
        }).ConfigureAwait(false);
        var files = Directory.GetFiles(dir, "f-*.png").Order(StringComparer.Ordinal).ToList();
        if (files.Count == 0)
            throw new InvalidOperationException("No frames:" + Environment.NewLine + Tail(res.StdErr));
        var fps = Math.Max(1, InputBuilder.FrameRate(title));
        return files.Select((f, i) => new StripFrame(i < times.Count ? times[i] : from + i / fps, f)).ToList();
    }

    private static async Task ReadAudioAsync(TcpListener listener, AudioWindows windows, CancellationToken ct)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            await using var s = client.GetStream();
            var buf = new byte[1 << 16];
            int n;
            // ffmpeg closes the connection at the end: read to EOF even after the process has been seen to exit
            while ((n = await s.ReadAsync(buf, CancellationToken.None).ConfigureAwait(false)) > 0)
                windows.Add(buf.AsSpan(0, n));
        }
        catch (OperationCanceledException)
        {
            // never connected (ffmpeg failed before opening this output)
        }
        catch (SocketException)
        {
            // listener stopped
        }
        catch (ObjectDisposedException)
        {
            // listener stopped
        }
    }

    private static void Overview(FrameData d, GlitchReport rep, bool whole)
    {
        var fps = rep.Fps > 0 ? rep.Fps : 24;
        if (whole)
        {
            var per = Math.Max(1, (int)Math.Round(fps));
            for (var i = 0; i < d.Count; i += per)
            {
                var max = 0f;
                for (var k = i; k < Math.Min(d.Count, i + per); k++)
                    max = Math.Max(max, d.Diff[k]);
                rep.ChangePerSecond.Add(max);
            }
            return;
        }
        for (var i = 0; i < d.Count; i++)
        {
            var t = i < d.Times.Count ? d.Times[i] : rep.Start + i / fps;
            rep.FramePoints.Add([t, d.Mean[i], d.Diff[i]]);
        }
    }

    private static ToolFinding Summary(GlitchReport rep)
    {
        var parts = new List<string> { $"{rep.Frames} frames" };
        var errors = rep.Events.Where(e => e.Kind == "Decode error").Sum(e => e.Count);
        parts.Add(rep.Gpu && errors == 0 ? "decode errors not checked (GPU)" : errors == 0 ? "no decode errors" : $"{errors} decode error{(errors == 1 ? "" : "s")}");
        var explained = rep.Events.Count(e => e.Level == 0);
        if (explained > 0)
            parts.Add($"{explained} harmless (flashes, strobe)");
        return new ToolFinding { Tool = AnalyseTools.Overview, Area = "Result", Level = rep.Suspicious > 0 ? 2 : rep.Notable > 0 ? 1 : 0, Text = char.ToUpperInvariant(rep.Verdict[0]) + rep.Verdict[1..] + " · " + string.Join(", ", parts) + "." };
    }

    // ---------- decoder / demuxer messages ----------

    /// <summary>An error or warning line of ffmpeg's log as a raw event at the time being read, or null.</summary>
    internal static GlitchEvent? Message(string line, MediaInfoSummary info, double now)
    {
        var m = LogRegex().Match(line);
        if (!m.Success)
            return null;
        var module = m.Groups["mod"].Value;
        var level = m.Groups["lvl"].Value;
        var text = m.Groups["msg"].Value.Trim();
        if (level is not ("error" or "warning" or "fatal") || text.Length == 0 || Benign(module, text))
            return null;
        var stream = StreamOf(module, info);
        if (stream == null)
            return null;
        var isError = level != "warning";
        return new GlitchEvent
        {
            Time = now,
            Stream = stream,
            Kind = stream == "container" ? "Container" : isError ? "Decode error" : "Decoder warning",
            Level = isError ? 2 : 1,
            Text = text,
            Approximate = true,
        };
    }

    private static bool Benign(string module, string text) =>
        module.StartsWith("out#", StringComparison.Ordinal) || module.StartsWith("vost#", StringComparison.Ordinal) || module.StartsWith("aost#", StringComparison.Ordinal)
        || module.StartsWith("tcp", StringComparison.Ordinal) || module.StartsWith("Parsed_", StringComparison.Ordinal) || module.StartsWith("swscaler", StringComparison.Ordinal)
        || module.StartsWith("graph", StringComparison.Ordinal) || module.StartsWith("fc#", StringComparison.Ordinal) || module.StartsWith("vf#", StringComparison.Ordinal) || module.StartsWith("af#", StringComparison.Ordinal)
        || text.StartsWith("Guessed Channel Layout", StringComparison.Ordinal)
        || text.Contains("deprecated pixel format", StringComparison.Ordinal)
        || text.Contains("No accelerated colorspace", StringComparison.Ordinal)
        || text.Contains("Past duration", StringComparison.Ordinal)
        || text.Contains("non monotonically increasing dts to muxer", StringComparison.Ordinal)
        || text.Contains("Starting new cluster", StringComparison.Ordinal)
        || text.Contains("Could not find codec parameters", StringComparison.Ordinal);

    private static string? StreamOf(string module, MediaInfoSummary info)
    {
        if (module.StartsWith("in#", StringComparison.Ordinal) || module is "matroska,webm" or "mov,mp4,m4a,3gp,3g2,mj2" or "mpegts" or "mpeg" or "concat" or "avi")
            return "container";
        // ffmpeg 6+/7: "vist#0:0/h264", "aist#0:1/truehd" (global stream index)
        var sm = StreamModuleRegex().Match(module);
        if (sm.Success)
        {
            var idx = int.Parse(sm.Groups[2].Value, Inv);
            if (sm.Groups[1].Value == "v")
                return "video";
            var audio = info.Audio.ToList();
            var k = audio.FindIndex(a => a.Index == idx);
            return k >= 0 ? AudioName(audio, k) : "audio";
        }
        var codec = module.Split(' ')[0];
        if (info.Video is { } v && string.Equals(v.Codec, codec, StringComparison.OrdinalIgnoreCase))
            return "video";
        var list = info.Audio.ToList();
        var a = list.FindIndex(x => string.Equals(x.Codec, codec, StringComparison.OrdinalIgnoreCase) || (codec == "mlp" && x.Codec == "truehd"));
        if (a >= 0)
            return AudioName(list, a);
        return codec is "h264" or "hevc" or "mpeg2video" or "vc1" or "av1" or "vp9" ? "video" : codec is "subfile" or "http" or "file" ? "container" : null;
    }

    private static GlitchEvent Describe(GlitchEvent e)
    {
        var t = e.Text;
        if (t.Contains("keyframes not correctly marked", StringComparison.Ordinal))
        {
            e.Kind = "Container";
            e.Level = 1;
            e.Text = "the file marks its TrueHD/audio keyframes wrongly (a muxing quirk). Playing straight through is fine, but some players lose the sound for a moment or crackle after seeking or skipping a chapter.";
            return e;
        }
        if (t.Contains("concealing", StringComparison.Ordinal) || t.Contains("error while decoding MB", StringComparison.Ordinal))
            e.Text = "damaged picture data, hidden by the decoder (" + t + "): shows as blocks or smears until the next keyframe";
        else if (t.Contains("Invalid data found", StringComparison.Ordinal) || t.Contains("corrupt", StringComparison.OrdinalIgnoreCase))
            e.Text = "unreadable data (" + t + ")";
        if (e.Count > 1)
            e.Text += $" — {e.Count} messages";
        return e;
    }

    /// <summary>"audio 1 (TrueHD Atmos 7.1)": short enough for a list column.</summary>
    public static string AudioName(List<StreamInfo> audio, int k)
    {
        var s = audio[k];
        var codec = s.Codec.ToLowerInvariant() switch
        {
            "truehd" or "mlp" => s.CommercialName.Contains("Atmos", StringComparison.OrdinalIgnoreCase) || s.Label.Contains("Atmos", StringComparison.OrdinalIgnoreCase) ? "TrueHD Atmos" : "TrueHD",
            "ac3" => "DD",
            "eac3" => s.Label.Contains("Atmos", StringComparison.OrdinalIgnoreCase) ? "DD+ Atmos" : "DD+",
            "dts" => s.Profile.Contains("MA", StringComparison.Ordinal) ? "DTS-HD MA" : s.Profile.Contains('X') ? "DTS:X" : "DTS",
            var c when c.StartsWith("pcm", StringComparison.Ordinal) => "PCM",
            var c => c.ToUpperInvariant(),
        };
        var layout = s.Channels switch
        {
            1 => "1.0",
            2 => "2.0",
            6 => "5.1",
            8 => "7.1",
            var n => n + " ch",
        };
        var lang = s.Language.Length > 0 && s.Language != "und" ? s.Language + " " : "";
        return $"audio {k + 1} ({lang}{codec} {layout})";
    }

    private static List<string> ChannelNames(StreamInfo s)
    {
        var layout = s.ChannelLayout.ToLowerInvariant();
        string[] names = layout switch
        {
            "mono" => ["C"],
            "stereo" => ["L", "R"],
            var l when l.StartsWith("5.1", StringComparison.Ordinal) => ["L", "R", "C", "LFE", "Ls", "Rs"],
            var l when l.StartsWith("7.1", StringComparison.Ordinal) => ["L", "R", "C", "LFE", "Lb", "Rb", "Ls", "Rs"],
            _ => [],
        };
        return names.Length == s.Channels ? [.. names] : [];
    }

    private static string Tail(string text, int lines = 8) =>
        string.Join(Environment.NewLine, text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0 && !l.Contains("[Parsed_showinfo", StringComparison.Ordinal)).TakeLast(lines));

    private static string? CacheKey(MediaTitle title, List<int> tracks, bool gpu)
    {
        if (!ResultsCache.Shared.Enabled || title.Segments.Count == 0)
            return null;
        var parts = new List<string> { CacheKind, "3", ResultsCache.BuildOf(typeof(GlitchScanner)), title.Name, title.Ivtc ? "ivtc" : "", InputBuilder.S(title.Duration), string.Join(",", tracks), gpu ? "gpu" : "" };
        foreach (var seg in title.Segments)
        {
            if (ResultsCache.TryFileIdentity(seg.Url) is not { } id)
                return null;
            parts.Add(id + "|" + InputBuilder.S(seg.InPoint ?? -1) + "|" + InputBuilder.S(seg.OutPoint ?? -1));
        }
        return ResultsCache.Key([.. parts]);
    }

    [GeneratedRegex(@"pts_time:\s*(-?[\d.]+)")]
    private static partial Regex PtsRegex();

    [GeneratedRegex(@"^\[(?<mod>[^\]@]+?)(?: @ [0-9a-fA-Fx]+)?\] \[(?<lvl>[a-z]+)\] (?<msg>.*)$")]
    private static partial Regex LogRegex();

    [GeneratedRegex(@"^([va])ist#\d+:(\d+)")]
    private static partial Regex StreamModuleRegex();

    /// <summary>Feeds ffmpeg's raw 64×36 frames into <see cref="FrameData"/> as they arrive.</summary>
    private sealed class FrameSink(FrameData data) : Stream
    {
        private readonly byte[] _frame = new byte[FrameData.FrameBytes];
        private int _fill;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                var k = Math.Min(buffer.Length, _frame.Length - _fill);
                buffer[..k].CopyTo(_frame.AsSpan(_fill));
                _fill += k;
                buffer = buffer[k..];
                if (_fill == _frame.Length)
                {
                    data.Add(_frame);
                    _fill = 0;
                }
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

[JsonSerializable(typeof(GlitchReport))]
internal sealed partial class GlitchJson : JsonSerializerContext;
