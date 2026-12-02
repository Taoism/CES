using System.Globalization;
using Ces.Model;

namespace Ces.Analysis;

/// <summary>What one tool found: events, findings, charts and tables (no I/O: unit-testable).</summary>
public sealed class ToolResult
{
    public List<GlitchEvent> Events { get; } = [];
    public List<ToolFinding> Findings { get; } = [];
    public List<AnalyseChart> Charts { get; } = [];
    public List<AnalyseTable> Tables { get; } = [];

    public void Add(ToolResult other)
    {
        Events.AddRange(other.Events);
        Findings.AddRange(other.Findings);
        Charts.AddRange(other.Charts);
        Tables.AddRange(other.Tables);
    }
}

/// <summary>The checks behind the Analyse tools beyond the playback check of <see cref="GlitchDetector"/>.</summary>
public static class ToolDetectors
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] SurroundNames = ["Ls", "Rs", "Lb", "Rb"];

    /// <summary>Seconds between keyframes worth telling: encoders commonly allow 10 s (x264: 250 frames).</summary>
    private const double LongKeyframeGap = 20;

    private static ToolFinding F(string tool, string area, int level, string text) => new() { Tool = tool, Area = area, Level = level, Text = text };

    private static double TimeOf(FrameData d, int i, double fps, double start) =>
        i < d.Times.Count ? d.Times[i] : start + i / Math.Max(1, fps);

    // ================= duped frames =================

    /// <summary>Repeat pattern (frame-rate conversion by repeating), blended frames, repeats per minute.</summary>
    public static ToolResult Dupes(FrameData d, double fps, double start, bool whole)
    {
        var r = new ToolResult();
        var n = d.Count;
        if (n < 10)
            return r;
        if (fps <= 0)
            fps = 24000 / 1001.0;

        // every single repeat in motion (the playback check lists the irregular ones)
        var repeats = new List<int>();
        for (var i = 1; i < n - 1; i++)
        {
            if (d.Diff[i] <= 0.01f && d.Diff[i - 1] >= 1f && d.Diff[i + 1] >= 1f && d.Std[i] >= 4)
                repeats.Add(i);
        }
        if (repeats.Count >= 10)
        {
            var gaps = repeats.Zip(repeats.Skip(1), (a, b) => b - a).ToList();
            var common = gaps.GroupBy(g => g).OrderByDescending(g => g.Count()).First();
            if (common.Key >= 2 && common.Count() >= 0.6 * gaps.Count)
            {
                var every = common.Key;
                var source = fps * (every - 1) / every;
                r.Findings.Add(F(AnalyseTools.Dupes, "Repeat pattern", 1,
                    $"one frame in every {every} is a repeat ({repeats.Count} in all): the video was made from about {source.ToString("0.###", Inv)} fps by repeating frames, which judders in smooth motion."));
            }
        }
        if (whole && n > fps * 120)
        {
            // repeats per minute for the chart
            var perMin = new SortedDictionary<int, int>();
            foreach (var i in repeats)
            {
                var m = (int)(TimeOf(d, i, fps, start) / 60);
                perMin[m] = perMin.GetValueOrDefault(m) + 1;
            }
            var minutes = (int)(TimeOf(d, n - 1, fps, start) / 60) + 1;
            var line = new AnalyseLine { Name = "repeated frames per minute" };
            for (var m = (int)(start / 60); m < minutes; m++)
            {
                line.X.Add(m * 60 + 30);
                line.Y.Add(perMin.GetValueOrDefault(m));
            }
            r.Charts.Add(new AnalyseChart { Tool = AnalyseTools.Dupes, Title = "Repeated frames per minute", Lines = [line] });
        }

        // blended frames: a frame that is the average of two clearly different neighbours, not inside a dissolve or a fade
        var cand = new bool[n];
        var motion = 0;
        for (var i = 1; i < n - 1; i++)
        {
            var s = d.Skip[i];
            if (float.IsNaN(s) || s < 12 || d.Std[i] < 4)
                continue;
            motion++;
            var fade = Math.Abs(d.Mean[i + 1] - d.Mean[i - 1]) > 0.5 * s;
            if (!fade && d.Blend[i] < 0.12 * s && d.Blend[i] < 2.5)
                cand[i] = true;
        }
        var isolated = new List<int>();
        for (var i = 1; i < n - 1; i++)
        {
            if (!cand[i])
                continue;
            // three or more blends in a row are a dissolve between shots
            var run = 1;
            for (var k = i - 1; k >= 0 && cand[k]; k--)
                run++;
            for (var k = i + 1; k < n && cand[k]; k++)
                run++;
            if (run <= 2)
                isolated.Add(i);
        }
        if (isolated.Count >= 24 && motion > 0 && isolated.Count >= 0.15 * motion)
        {
            r.Findings.Add(F(AnalyseTools.Dupes, "Blended frames", 1,
                $"{isolated.Count} frames ({isolated.Count * 100.0 / motion:0} % of the frames in fast motion) are blends of the frames around them: a frame-rate conversion that mixes frames (e.g. PAL ↔ NTSC), which shows as ghosting and double images in motion."));
            r.Events.Add(new GlitchEvent
            {
                Time = TimeOf(d, isolated[0], fps, start),
                Length = TimeOf(d, isolated[^1], fps, start) - TimeOf(d, isolated[0], fps, start),
                Stream = "video",
                Kind = "Blended frames",
                Level = 1,
                Count = isolated.Count,
                Text = "frames mixed from their neighbours (ghosting): first here, then all through the part checked",
            });
        }
        else if (isolated.Count > 0 && !whole)
        {
            r.Findings.Add(F(AnalyseTools.Dupes, "Blended frames", 0, $"{isolated.Count} frame{(isolated.Count == 1 ? " looks" : "s look")} like a blend of the frames around it (can be motion blur or a fast fade)."));
        }
        return r;
    }

    // ================= picture =================

    /// <summary>Levels, macroblocking, softness and black bars from the sampled full-size frames.</summary>
    public static ToolResult Picture(PictureSamples p, int width, int height, string colorRange, bool whole)
    {
        var r = new ToolResult();
        var n = p.Count;
        if (n == 0)
            return r;
        const string T = AnalyseTools.Picture;
        // samples with picture in them (dark scenes tell nothing about levels, bars or blocking)
        var lit = Enumerable.Range(0, n).Where(i => p.YAvg[i] > 35 && !float.IsNaN(p.YHigh[i])).ToList();

        // ---- levels ----
        var full = colorRange.Equals("pc", StringComparison.OrdinalIgnoreCase) || colorRange.Equals("full", StringComparison.OrdinalIgnoreCase);
        if (!full && lit.Count >= 10)
        {
            var below = lit.Count(i => p.YLow[i] < 12) / (double)lit.Count;
            var above = lit.Count(i => p.YHigh[i] > 243) / (double)lit.Count;
            var mins = lit.Select(i => p.YMin[i]).Order().ToList();
            var darkest = mins[mins.Count / 10];
            if (below > 0.2 || above > 0.2)
            {
                r.Findings.Add(F(T, "Levels", 1,
                    $"a lot of the picture lies outside video black/white (16–235): {below:P0} of samples have dark parts below black, {above:P0} bright parts above white. " +
                    "Looks like full-range (0–255) picture in a stream marked limited: players clip shadow and highlight detail and the picture looks too contrasty."));
            }
            else if (darkest > 30)
            {
                r.Findings.Add(F(T, "Levels", 1,
                    $"the darkest parts of the picture hardly go below {darkest:0} (video black is 16): blacks look grey and washed out — often a limited → full range conversion done twice."));
            }
            else
            {
                r.Findings.Add(F(T, "Levels", 0, "black and white levels look right (16–235)."));
            }
        }

        // ---- macroblocking (blockdetect: about 1 for a clean picture, higher with visible 8×8 / 16×16 edges) ----
        var blocks = lit.Where(i => !float.IsNaN(p.Block[i])).ToList();
        if (blocks.Count >= 5)
        {
            var vals = blocks.Select(i => p.Block[i]).Order().ToList();
            var median = vals[vals.Count / 2];
            r.Findings.Add(F(T, "Blocking", median > 6 ? 1 : 0, $"typical blockiness {median.ToString("0.0", Inv)} ({(median < 3 ? "clean" : median < 6 ? "slight" : median < 10 ? "visible" : "heavy")} — blockdetect, ~1 is none)."));
            var minGap = whole ? 30.0 : 1.0;
            var last = double.MinValue;
            for (var k = 0; k < blocks.Count; k++)
            {
                var i = blocks[k];
                var local = Median(blocks, k, 15, j => p.Block[j]);
                if (p.Block[i] > Math.Max(2.2 * local, local + 4) && p.Block[i] > 6 && p.Times[i] - last > minGap)
                {
                    last = p.Times[i];
                    r.Events.Add(new GlitchEvent
                    {
                        Time = p.Times[i],
                        Stream = "video",
                        Kind = "Macroblocking",
                        Level = 1,
                        Text = $"the picture is much blockier here ({p.Block[i].ToString("0.0", Inv)}, around it {local.ToString("0.0", Inv)}): starved encoding or damaged picture data",
                    });
                }
            }
        }

        // ---- softness ----
        var blurs = lit.Where(i => !float.IsNaN(p.Blur[i])).Select(i => p.Blur[i]).Order().ToList();
        if (blurs.Count >= 5)
            r.Findings.Add(F(T, "Sharpness", 0, $"typical blur {blurs[blurs.Count / 2].ToString("0.0", Inv)} (blurdetect at 960 px wide: lower is sharper; compare releases rather than read it alone)."));

        // ---- black bars ----
        var crops = lit.Where(i => p.Crop[i].W > 0 && p.Crop[i].H > 0).ToList();
        if (crops.Count >= 5 && width > 0 && height > 0)
        {
            static (int W, int H) Snap((int X, int Y, int W, int H) c) => ((c.W + 8) / 16 * 16, (c.H + 8) / 16 * 16);
            var main = crops.GroupBy(i => Snap(p.Crop[i])).OrderByDescending(g => g.Count()).First();
            var (mw, mh) = main.Key;
            var at = main.Select(i => p.Crop[i]).ToList();
            var top = (int)at.Select(c => c.Y).Order().ElementAt(at.Count / 2);
            var bottom = height - top - (int)at.Select(c => c.H).Order().ElementAt(at.Count / 2);
            var left = (int)at.Select(c => c.X).Order().ElementAt(at.Count / 2);
            var right = width - left - (int)at.Select(c => c.W).Order().ElementAt(at.Count / 2);
            var pw = Math.Min(width, mw);
            var ph = Math.Min(height, mh);
            var aspect = (double)pw / Math.Max(1, ph);
            var bars = new List<string>();
            if (top + bottom > 8)
                bars.Add($"top {top} px, bottom {bottom} px");
            if (left + right > 8)
                bars.Add($"left {left} px, right {right} px");
            r.Findings.Add(F(T, "Black bars", 0, bars.Count == 0
                ? $"the picture fills the frame ({width}×{height})."
                : $"picture area about {pw}×{ph} ({aspect.ToString("0.00", Inv)}:1); black bars {string.Join(", ", bars)}."));
            if (Math.Abs(top - bottom) > 10 && top + bottom > 8)
                r.Findings.Add(F(T, "Black bars", 1, $"the black bars are not even (top {top} px, bottom {bottom} px): the picture sits off-centre."));

            // another picture height held for a while, with bars that stay centred (dark edges of a stage or a night
            // scene come and go within seconds and are seldom even top and bottom)
            var changes = 0;
            bool Centred((int X, int Y, int W, int H) c) => Math.Abs(c.Y - (height - c.Y - c.H)) <= 16 && Math.Abs(c.X - (width - c.X - c.W)) <= 16;
            for (var k = 0; k < crops.Count; k++)
            {
                var c = Snap(p.Crop[crops[k]]);
                if (Math.Abs(c.H - mh) < height * 0.05 || !Centred(p.Crop[crops[k]]))
                    continue;
                var e = k;
                while (e + 1 < crops.Count && Math.Abs(Snap(p.Crop[crops[e + 1]]).H - c.H) < height * 0.03 && Centred(p.Crop[crops[e + 1]]))
                    e++;
                if (e - k >= 2 && p.Times[crops[e]] - p.Times[crops[k]] >= 10)
                {
                    changes++;
                    if (changes <= 50)
                    {
                        r.Events.Add(new GlitchEvent
                        {
                            Time = p.Times[crops[k]],
                            Length = p.Times[crops[e]] - p.Times[crops[k]],
                            Stream = "video",
                            Kind = "Black bars change",
                            Level = 0,
                            Text = $"the picture is {Math.Min(width, c.W)}×{Math.Min(height, c.H)} here instead of {pw}×{ph}: a shot in another aspect ratio (IMAX-style, archive footage) or bars that move",
                        });
                    }
                }
                k = e;
            }
        }

        // ---- charts ----
        if (n >= 3)
        {
            var x = p.Times.ToList();
            r.Charts.Add(new AnalyseChart
            {
                Tool = T,
                Title = "Blockiness (1) and blur (2) of the sampled frames — click to look at a moment",
                Lines =
                [
                    new AnalyseLine { Name = "blockiness", X = x, Y = p.Block.Select(v => float.IsNaN(v) ? 0 : (double)v).ToList() },
                    new AnalyseLine { Name = "blur", X = x, Y = p.Blur.Select(v => float.IsNaN(v) ? 0 : (double)v).ToList() },
                ],
            });
            r.Charts.Add(new AnalyseChart
            {
                Tool = T,
                Title = "Darkest (1), average (2) and brightest (3) luma of the sampled frames (video black 16, white 235)",
                Lines =
                [
                    new AnalyseLine { Name = "min", X = x, Y = p.YMin.Select(v => (double)v).ToList() },
                    new AnalyseLine { Name = "avg", X = x, Y = p.YAvg.Select(v => (double)v).ToList() },
                    new AnalyseLine { Name = "max", X = x, Y = p.YMax.Select(v => (double)v).ToList() },
                ],
            });
        }
        return r;
    }

    private static float Median(List<int> idx, int k, int half, Func<int, float> value)
    {
        var vals = new List<float>();
        for (var j = Math.Max(0, k - half); j <= Math.Min(idx.Count - 1, k + half); j++)
        {
            if (j != k)
                vals.Add(value(idx[j]));
        }
        if (vals.Count == 0)
            return value(idx[k]);
        vals.Sort();
        return vals[vals.Count / 2];
    }

    // ================= video stream / bitrate =================

    /// <summary>Corrupt packets, keyframe spacing and packet timing (video tool); bitrate per second (bitrate tool).</summary>
    public static ToolResult Stream(PacketData pk, double start, double end, bool whole, FrameData? frames = null)
    {
        var r = new ToolResult();
        var idx = Enumerable.Range(0, pk.Count).Where(i => pk.Pts[i] >= start - 0.5 && pk.Pts[i] <= end + 0.5).ToList();
        if (idx.Count < 2)
            return r;
        const string V = AnalyseTools.Video;
        const string B = AnalyseTools.Bitrate;

        // corrupt packets
        var corrupt = idx.Where(i => pk.Corrupt[i]).ToList();
        for (var k = 0; k < corrupt.Count;)
        {
            var e = k;
            while (e + 1 < corrupt.Count && pk.Pts[corrupt[e + 1]] - pk.Pts[corrupt[e]] < 2)
                e++;
            r.Events.Add(new GlitchEvent
            {
                Time = pk.Pts[corrupt[k]],
                Length = pk.Pts[corrupt[e]] - pk.Pts[corrupt[k]],
                Stream = "video",
                Kind = "Corrupt packet",
                Level = 2,
                Count = e - k + 1,
                Text = $"{e - k + 1} video packet{(e == k ? " is" : "s are")} marked corrupt by the container/demuxer: damaged data (a bad rip, a transmission error or a broken download)",
            });
            k = e + 1;
        }

        // decode-order timestamps that go back
        var back = 0;
        for (var k = 1; k < idx.Count; k++)
        {
            if (pk.Dts[idx[k]] < pk.Dts[idx[k - 1]] - 1e-6)
            {
                back++;
                if (back <= 20)
                {
                    r.Events.Add(new GlitchEvent
                    {
                        Time = pk.Pts[idx[k]],
                        Stream = "video",
                        Kind = "Packet timing",
                        Level = 2,
                        Text = $"the decode timestamp jumps back by {(pk.Dts[idx[k - 1]] - pk.Dts[idx[k]]) * 1000:0} ms: players may stutter or skip here",
                    });
                }
            }
        }

        // keyframes
        var keys = idx.Where(i => pk.Key[i]).Select(i => pk.Pts[i]).Order().ToList();
        if (keys.Count >= 2)
        {
            var gaps = keys.Zip(keys.Skip(1), (a, b) => b - a).ToList();
            var avg = gaps.Average();
            var max = gaps.Max();
            r.Findings.Add(F(V, "Keyframes", max > LongKeyframeGap ? 1 : 0,
                $"{keys.Count} keyframes, one every {avg.ToString("0.0#", Inv)} s on average, at most {max.ToString("0.0", Inv)} s apart" +
                (max > LongKeyframeGap ? ": seeking and chapter skips land late and can show damaged-looking picture until the next keyframe." : " (normal for an encode).")));
            var listed = 0;
            for (var k = 0; k < gaps.Count; k++)
            {
                if (gaps[k] > LongKeyframeGap && listed++ < 50)
                {
                    r.Events.Add(new GlitchEvent
                    {
                        Time = keys[k],
                        Length = gaps[k],
                        Stream = "video",
                        Kind = "Keyframe gap",
                        Level = 1,
                        Text = $"no keyframe for {gaps[k]:0.0} s: a seek into this part waits for the next one",
                    });
                }
            }
        }
        else if (whole)
        {
            r.Findings.Add(F(V, "Keyframes", 1, keys.Count == 0 ? "no keyframe found in the video stream." : "only one keyframe in the video stream: seeking is slow or broken."));
        }

        // bitrate per second (pts order)
        var from = Math.Floor(start);
        var seconds = Math.Max(1, (int)Math.Ceiling(end - from));
        var bytes = new double[seconds];
        foreach (var i in idx)
        {
            var s = (int)Math.Floor(pk.Pts[i] - from);
            if (s >= 0 && s < seconds)
                bytes[s] += pk.Size[i];
        }
        var mbps = bytes.Select(b => b * 8 / 1e6).ToList();
        // the first and last second are usually partial
        var body = mbps.Count > 4 ? mbps.Skip(1).Take(mbps.Count - 2).ToList() : mbps;
        if (body.Count > 0)
        {
            var avg = body.Average();
            var peak = body.Max();
            var moving = Enumerable.Range(0, mbps.Count).Where(s => s > 0 && s < mbps.Count - 1 && Moving(frames, from + s, from + s + 1)).Select(s => mbps[s]).ToList();
            var lowText = moving.Count > 0 ? $", lowest {moving.Min().ToString("0.0", Inv)} Mbps while the picture moves" : "";
            r.Findings.Add(F(B, "Video bitrate", 0, $"average {avg.ToString("0.0", Inv)} Mbps, peak {peak.ToString("0.0", Inv)} Mbps (1 s){lowText}."));
            if (peak > 40)
                r.Findings.Add(F(B, "Video bitrate", 0, $"peaks reach {peak.ToString("0.0", Inv)} Mbps, above Blu-ray's 40 Mbps video limit: fine for files, but slow USB sticks, network shares and some players may stutter there."));
            // collapses: a second far below the seconds around it while the picture keeps moving
            var lastAt = double.MinValue;
            for (var s = 1; s < mbps.Count - 1; s++)
            {
                var around = new List<double>();
                for (var k = Math.Max(1, s - 10); k <= Math.Min(mbps.Count - 2, s + 10); k++)
                {
                    if (Math.Abs(k - s) > 1)
                        around.Add(mbps[k]);
                }
                if (around.Count < 4)
                    continue;
                around.Sort();
                var med = around[around.Count / 2];
                var t = from + s;
                if (med > 2 && mbps[s] < 0.15 * med && Moving(frames, t, t + 1) && t - lastAt > 5)
                {
                    lastAt = t;
                    r.Events.Add(new GlitchEvent
                    {
                        Time = t,
                        Length = 1,
                        Stream = "video",
                        Kind = "Bitrate collapse",
                        Level = 1,
                        Text = $"the bitrate falls to {mbps[s].ToString("0.0", Inv)} Mbps for a second (around it {med.ToString("0.0", Inv)} Mbps) while the picture moves: starved encoding or missing data — look for smearing or blocks",
                    });
                }
            }
        }
        var line = new AnalyseLine { Name = "Mbps" };
        for (var s = 0; s < mbps.Count; s++)
        {
            line.X.Add(from + s + 0.5);
            line.Y.Add(mbps[s]);
        }
        r.Charts.Add(new AnalyseChart { Tool = B, Title = "Video bitrate per second (Mbps) — click to look at a moment", Lines = [line] });
        return r;
    }

    private static bool Moving(FrameData? d, double from, double to)
    {
        if (d == null || d.Times.Count == 0)
            return true;
        double sum = 0;
        var n = 0;
        for (var i = 0; i < d.Times.Count && i < d.Count; i++)
        {
            if (d.Times[i] >= from && d.Times[i] < to)
            {
                sum += d.Diff[i];
                n++;
            }
        }
        return n > 0 && sum / n > 1.5;
    }

    // ================= audio channels =================

    /// <summary>Per-channel table and channel findings of one track: silent, inverted, identical, copied surrounds, DC offset.</summary>
    public static ToolResult AudioChannels(AudioWindows a, string stream, IReadOnlyList<string>? names)
    {
        var r = new ToolResult();
        var ch = a.Channels;
        if (a.Samples == 0 || ch == 0)
            return r;
        const string T = AnalyseTools.Audio;
        string Name(int c) => names != null && c < names.Count ? names[c] : (c + 1).ToString(Inv);
        int Find(string n) => names == null ? -1 : names.ToList().IndexOf(n);
        var db = Enumerable.Range(0, ch).Select(a.ChannelDb).ToArray();
        var loudest = db.Max();
        var table = new AnalyseTable { Tool = T, Title = stream + ": channels", Columns = ["Channel", "Level (RMS)", "Peak", "DC offset", ""] };
        for (var c = 0; c < ch; c++)
        {
            var peak = a.ChannelPeak[c] > 0 ? 20 * Math.Log10(a.ChannelPeak[c] / 32768.0) : -200;
            var dc = a.ChannelSum[c] / a.Samples / 32768;
            var note = "";
            if (db[c] < -80 && loudest > -50)
            {
                var lfe = Name(c) == "LFE";
                note = "silent";
                r.Findings.Add(F(T, stream, lfe ? 0 : 1, lfe
                    ? "the LFE (subwoofer) channel carries nothing here — common, and harmless."
                    : $"channel {Name(c)} is silent all through the part checked while the others play: a dead channel (or stereo/mono put into a multichannel track)."));
            }
            if (Math.Abs(dc) > 0.01 && db[c] > -80)
            {
                note = (note.Length > 0 ? note + ", " : "") + "DC offset";
                r.Findings.Add(F(T, stream, 1, $"channel {Name(c)} has a DC offset of {dc:P1} (the waveform is not centred on zero): a recording or mastering fault that can thump at edits and steals headroom."));
            }
            table.Rows.Add([Name(c), db[c] < -150 ? "silence" : $"{db[c].ToString("0.0", Inv)} dBFS", peak < -150 ? "—" : $"{peak.ToString("0.0", Inv)} dBFS", $"{dc:P2}", note]);
        }
        r.Tables.Add(table);

        var l = Find("L");
        var rr = Find("R");
        if (l < 0 && ch == 2)
            (l, rr) = (0, 1);
        if (l >= 0 && rr >= 0 && db[l] > -60 && db[rr] > -60)
        {
            var corr = a.Correlation(l, rr);
            if (corr < -0.3)
                r.Findings.Add(F(T, stream, 1, $"L and R are out of phase (correlation {corr.ToString("0.00", Inv)}): one channel is inverted, so the sound is hollow and voices can vanish when mixed down to mono."));
            else if (corr > 0.995 && Math.Abs(db[l] - db[rr]) < 1)
                r.Findings.Add(F(T, stream, 0, "L and R are the same: mono presented as stereo (normal for old mono films and recordings)."));
        }
        // surrounds that are copies of the fronts, or silent
        var surr = SurroundNames.Select(Find).Where(i => i >= 0).ToList();
        if (surr.Count > 0 && l >= 0 && rr >= 0 && db[l] > -60)
        {
            if (surr.All(s => db[s] < -80))
            {
                r.Findings.Add(F(T, stream, 1, "the surround channels are silent all through the part checked: stereo (or mono) placed in a surround track."));
            }
            else
            {
                var copies = surr.Where(s => db[s] > -70 && Math.Max(a.Correlation(s, l), a.Correlation(s, rr)) > 0.98).ToList();
                if (copies.Count == surr.Count)
                    r.Findings.Add(F(T, stream, 1, "the surround channels are copies of the front channels: an upmix from stereo, not real surround."));
            }
        }
        var c0 = Find("C");
        if (c0 >= 0 && l >= 0 && rr >= 0 && db[c0] > -70 && db[l] > -70 && db[rr] > -70 && a.Correlation(l, rr) > 0.995 && a.Correlation(c0, l) > 0.995)
            r.Findings.Add(F(T, stream, 1, "L, C and R carry the same sound: a mono source spread over the front channels."));
        return r;
    }

    /// <summary>Sound level per second of each checked track (chart of the audio tool).</summary>
    public static AnalyseChart AudioLevels(IReadOnlyList<(string Stream, AudioWindows A)> tracks)
    {
        var chart = new AnalyseChart { Tool = AnalyseTools.Audio, Title = "Sound level per second (dBFS) — click to look at a moment" };
        foreach (var (stream, a) in tracks)
        {
            var mix = Mix(a);
            var per = (int)Math.Round(1 / AudioWindows.WindowSeconds);
            var line = new AnalyseLine { Name = stream };
            for (var i = 0; i < mix.Length; i += per)
            {
                double p = 0;
                var k = i;
                for (; k < Math.Min(mix.Length, i + per); k++)
                    p += Math.Pow(10, mix[k] / 10);
                line.X.Add(a.TimeOf(i) + 0.5);
                line.Y.Add(Math.Max(-90, 10 * Math.Log10(p / Math.Max(1, k - i) + 1e-20)));
            }
            chart.Lines.Add(line);
        }
        return chart;
    }

    private static double[] Mix(AudioWindows a)
    {
        var w = a.Windows;
        var ch = a.Channels;
        var mix = new double[w];
        for (var i = 0; i < w; i++)
        {
            double p = 0;
            for (var c = 0; c < ch; c++)
                p += Math.Pow(10, a.RmsDb[i * ch + c] / 10);
            mix[i] = 10 * Math.Log10(p / Math.Max(1, ch) + 1e-20);
        }
        return mix;
    }

    // ================= black & silence =================

    /// <summary>Black stretches of the picture and silent stretches of each track.</summary>
    public static ToolResult BlackAndSilence(FrameData? d, double fps, IReadOnlyList<(string Stream, AudioWindows A)> tracks, double start, double end, bool whole)
    {
        var r = new ToolResult();
        const string T = AnalyseTools.Black;
        if (fps <= 0)
            fps = 24000 / 1001.0;
        var blackRuns = new List<(double From, double To)>();
        if (d != null && d.Count > 0)
        {
            var n = d.Count;
            for (var i = 0; i < n; i++)
            {
                if (!(d.Mean[i] < 20 && d.Std[i] < 3))
                    continue;
                var k = i;
                while (k < n && d.Mean[k] < 20 && d.Std[k] < 3)
                    k++;
                var from = TimeOf(d, i, fps, start);
                var to = TimeOf(d, k - 1, fps, start) + 1 / fps;
                if (to - from >= 0.5)
                    blackRuns.Add((from, to));
                i = k;
            }
            foreach (var (from, to) in blackRuns)
            {
                var len = to - from;
                var atStart = whole && from - start < 1;
                var atEnd = whole && end - to < 1;
                if (atStart)
                    r.Findings.Add(F(T, "Black", 0, $"the picture starts with {len:0.0} s of black."));
                else if (atEnd)
                    r.Findings.Add(F(T, "Black", 0, $"the picture ends with {len:0.0} s of black."));
                else
                {
                    r.Events.Add(new GlitchEvent
                    {
                        Time = from,
                        Length = len,
                        Stream = "video",
                        Kind = "Black stretch",
                        Level = len >= 5 ? 1 : 0,
                        Text = len >= 5 ? $"{len:0.0} s of black picture: long for a fade — check nothing is missing here" : $"{len:0.0} s of black picture (a fade or a pause between parts)",
                    });
                }
            }
            if (blackRuns.Count == 0)
                r.Findings.Add(F(T, "Black", 0, "no black stretches of half a second or longer."));
        }

        var mixes = tracks.Select(t => (t.Stream, t.A, Mix: Mix(t.A))).ToList();
        foreach (var (stream, a, mix) in mixes)
        {
            var w = mix.Length;
            var minWin = (int)Math.Round(2 / AudioWindows.WindowSeconds);
            var silent = 0;
            for (var i = 0; i < w; i++)
            {
                if (mix[i] > -60)
                    continue;
                var k = i;
                while (k < w && mix[k] <= -60)
                    k++;
                if (k - i >= minWin)
                {
                    silent++;
                    var from = a.TimeOf(i);
                    var to = a.TimeOf(k);
                    var len = to - from;
                    if (whole && i == 0)
                    {
                        r.Findings.Add(F(T, stream, 0, $"starts with {len:0.0} s of silence."));
                    }
                    else if (whole && k >= w - 1)
                    {
                        r.Findings.Add(F(T, stream, 0, $"ends with {len:0.0} s of silence."));
                    }
                    else
                    {
                        // another track playing at the same time: this one has lost its sound
                        var others = mixes.Where(o => o.Stream != stream && Loud(o.A, o.Mix, from, to)).Select(o => o.Stream).ToList();
                        var black = blackRuns.Any(b => b.From < to && b.To > from);
                        r.Events.Add(new GlitchEvent
                        {
                            Time = from,
                            Length = len,
                            Stream = stream,
                            Kind = "Silence",
                            Level = others.Count > 0 ? 2 : len >= 3 && !black ? 1 : 0,
                            Text = others.Count > 0
                                ? $"{len:0.0} s of silence while {string.Join(", ", others)} plays: sound missing from this track"
                                : black ? $"{len:0.0} s of silence with a black picture (a pause between parts)" : $"{len:0.0} s of silence while the picture runs (quiet scene, or sound missing)",
                        });
                    }
                }
                i = k;
            }
            if (silent == 0)
                r.Findings.Add(F(T, stream, 0, "no silent stretches of 2 s or longer."));
        }
        return r;
    }

    private static bool Loud(AudioWindows a, double[] mix, double from, double to)
    {
        var i0 = Math.Max(0, (int)((from - a.Start) / AudioWindows.WindowSeconds));
        var i1 = Math.Min(mix.Length, (int)((to - a.Start) / AudioWindows.WindowSeconds));
        if (i1 <= i0)
            return false;
        double p = 0;
        for (var i = i0; i < i1; i++)
            p += Math.Pow(10, mix[i] / 10);
        return 10 * Math.Log10(p / (i1 - i0) + 1e-20) > -40;
    }

    // ================= interlacing =================

    /// <summary>Progressive / interlaced / telecined verdict from idet, and combing in a stream marked progressive.</summary>
    /// <param name="titleLength">Length of the title (0 = unknown): runs in its last tenth are taken for end credits.</param>
    public static ToolResult Interlace(PictureSamples p, string fieldOrder, double fps, double titleLength = 0)
    {
        var r = new ToolResult();
        const string T = AnalyseTools.Interlace;
        var all = p.Progressive + p.Tff + p.Bff;
        if (all == 0)
            return r;
        var inter = (double)(p.Tff + p.Bff) / all;
        var rep = p.RepeatedNeither + p.RepeatedTop + p.RepeatedBottom;
        var repeated = rep > 0 ? (double)(p.RepeatedTop + p.RepeatedBottom) / rep : 0;
        var order = p.Tff >= p.Bff ? "top field first" : "bottom field first";
        var flagged = fieldOrder.ToLowerInvariant() switch
        {
            "progressive" => "progressive",
            "tt" or "tb" => "interlaced, top field first",
            "bb" or "bt" => "interlaced, bottom field first",
            _ => "",
        };
        string verdict;
        if (repeated > 0.12 && inter < 0.7)
            verdict = $"telecined: film with 3:2 pulldown ({repeated:P0} repeated fields) — players or an IVTC filter can restore the film frames";
        else if (inter < 0.05)
            verdict = "progressive";
        else if (inter > 0.6)
            verdict = $"interlaced ({order}, {inter:P0} of frames)";
        else
            verdict = $"mixed: {inter:P0} of frames interlaced ({order}), the rest progressive";
        r.Findings.Add(F(T, "Scan type", 0, $"the picture is {verdict}" + (flagged.Length > 0 ? $"; the stream is marked {flagged}." : ".")));
        if (flagged == "progressive" && inter > 0.2)
            r.Findings.Add(F(T, "Scan type", 1, $"{inter:P0} of the frames are interlaced but the stream is marked progressive: players will not deinterlace, so moving edges show comb-like lines."));
        if (flagged.StartsWith("interlaced", StringComparison.Ordinal) && inter < 0.05 && repeated < 0.05)
            r.Findings.Add(F(T, "Scan type", 0, "the stream is marked interlaced but the picture is progressive: players may deinterlace needlessly and soften it a little."));
        if (flagged.StartsWith("interlaced", StringComparison.Ordinal) && inter > 0.2 && p.Tff + p.Bff > 0
            && ((flagged.EndsWith("top field first", StringComparison.Ordinal) && p.Bff > 3 * p.Tff) || (flagged.EndsWith("bottom field first", StringComparison.Ordinal) && p.Tff > 3 * p.Bff)))
            r.Findings.Add(F(T, "Field order", 2, $"the stream is marked {flagged} but the picture is {order}: deinterlaced the wrong way round, motion judders back and forth."));

        // combing in a mostly progressive picture: runs of interlaced samples
        if (inter < 0.5 && p.Count > 0)
        {
            var shown = 0;
            for (var i = 0; i < p.Count; i++)
            {
                if (p.Field[i] is not ('t' or 'b'))
                    continue;
                var k = i;
                while (k + 1 < p.Count && p.Field[k + 1] is 't' or 'b')
                    k++;
                if (k - i >= 2 && shown++ < 50)
                {
                    var avgs = Enumerable.Range(i, k - i + 1).Select(j => p.YAvg[j]).Where(v => !float.IsNaN(v)).Order().ToList();
                    var credits = titleLength > 0 && p.Times[i] >= titleLength * 0.9 && p.Times[k] - p.Times[i] < 60;
                    var dark = credits || (avgs.Count > 0 && avgs[avgs.Count / 2] < 40);
                    r.Events.Add(new GlitchEvent
                    {
                        Time = p.Times[i],
                        Length = p.Times[k] - p.Times[i],
                        Stream = "video",
                        Kind = "Combing",
                        Level = flagged == "progressive" && !dark ? 1 : 0,
                        Text = dark
                            ? $"frames that look interlaced to the detector ({k - i + 1} samples in a row) {(credits ? "in the end credits" : "in a dark picture")}: usually sharp scrolling text (credits) or fine lines, not real interlacing — look at the frames to be sure"
                            : $"interlaced frames in a mostly progressive picture ({k - i + 1} samples in a row): comb-like lines on moving edges unless the player deinterlaces",
                    });
                }
                i = k;
            }
        }
        return r;
    }
}
