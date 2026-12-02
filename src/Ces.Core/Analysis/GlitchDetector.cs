using System.Globalization;

namespace Ces.Analysis;

/// <summary>One place in a title where playback may look or sound wrong.</summary>
public sealed class GlitchEvent
{
    /// <summary>Title seconds.</summary>
    public double Time { get; set; }

    /// <summary>Seconds the event lasts (0 = a single frame or moment).</summary>
    public double Length { get; set; }

    /// <summary>"video", "audio 1 (…)", "container" …</summary>
    public string Stream { get; set; } = "";

    /// <summary>Short name of the kind of event ("Decode error", "Strobe light" …).</summary>
    public string Kind { get; set; } = "";

    /// <summary>0 = explained / harmless, 1 = notable, 2 = likely damage.</summary>
    public int Level { get; set; }

    public string Text { get; set; } = "";

    /// <summary>How many raw occurrences were merged into this event.</summary>
    public int Count { get; set; } = 1;

    /// <summary>The Analyse tool the event belongs to (<see cref="AnalyseTools"/>); set by the scanner.</summary>
    public string Tool { get; set; } = "";

    /// <summary>The time is only known roughly (a decoder message, placed at the frame being read at that moment).</summary>
    public bool Approximate { get; set; }

    public override string ToString() => $"{Ces.Model.Format.Time(Time)} {Kind}: {Text}";
}

/// <summary>
/// Per-frame numbers of a 64×36 YUV 4:2:0 copy of every frame: brightness, change against the frame before, change
/// across the frame (previous → next), the same per horizontal band, and the share of "all zero" picture (green blocks).
/// </summary>
public sealed class FrameData
{
    public const int W = 64;
    public const int H = 36;
    public const int Bands = 6;
    public const int FrameBytes = W * H * 3 / 2;

    /// <summary>Title time of each frame (from the decoder's timestamps); may be shorter than the stats when the log was cut.</summary>
    public List<double> Times { get; } = [];
    public List<float> Mean { get; } = [];
    public List<float> Std { get; } = [];

    /// <summary>Mean absolute luma difference to the previous frame (0 for the first).</summary>
    public List<float> Diff { get; } = [];

    /// <summary>Mean absolute luma difference between the previous and the next frame (NaN at the ends).</summary>
    public List<float> Skip { get; } = [];

    /// <summary>Share of chroma cells where Y, U and V are all near zero: missing picture data shows as green.</summary>
    public List<float> Green { get; } = [];

    /// <summary><see cref="Bands"/> values per frame.</summary>
    public List<float> BandDiff { get; } = [];
    public List<float> BandSkip { get; } = [];
    public List<float> BandMean { get; } = [];

    /// <summary>
    /// How far a frame is from the average of its two neighbours (NaN at the ends): near 0 while the neighbours differ
    /// means the frame is a blend of them (frame-rate conversion by blending, or a fade).
    /// </summary>
    public List<float> Blend { get; } = [];

    public int Count => Mean.Count;

    private byte[]? _prev2;
    private byte[]? _prev;

    /// <summary>Adds one 64×36 yuv420p frame.</summary>
    public void Add(ReadOnlySpan<byte> frame)
    {
        const int ys = W * H;
        var y = frame[..ys].ToArray();
        double sum = 0, sq = 0;
        foreach (var v in y)
        {
            sum += v;
            sq += v * (double)v;
        }
        var mean = sum / ys;
        Mean.Add((float)mean);
        Std.Add((float)Math.Sqrt(Math.Max(0, sq / ys - mean * mean)));
        var bandMeans = new float[Bands];
        const int rows = H / Bands;
        for (var b = 0; b < Bands; b++)
        {
            double s = 0;
            for (var i = b * rows * W; i < (b + 1) * rows * W; i++)
                s += y[i];
            bandMeans[b] = (float)(s / (rows * W));
        }
        BandMean.AddRange(bandMeans);

        // green: decoders fill missing macroblocks with zeros, which is bright green in RGB; real pictures stay >= 16
        var u = frame.Slice(ys, ys / 4);
        var vv = frame.Slice(ys + ys / 4, ys / 4);
        var green = 0;
        for (var r = 0; r < H / 2; r++)
        {
            for (var c = 0; c < W / 2; c++)
            {
                var k = r * (W / 2) + c;
                var yy = (y[2 * r * W + 2 * c] + y[2 * r * W + 2 * c + 1] + y[(2 * r + 1) * W + 2 * c] + y[(2 * r + 1) * W + 2 * c + 1]) / 4;
                if (yy < 8 && u[k] < 8 && vv[k] < 8)
                    green++;
            }
        }
        Green.Add((float)green / (ys / 4));

        if (_prev == null)
        {
            Diff.Add(0);
            BandDiff.AddRange(new float[Bands]);
        }
        else
        {
            Diff.Add(Mad(_prev, y, 0, ys));
            for (var b = 0; b < Bands; b++)
                BandDiff.Add(Mad(_prev, y, b * rows * W, (b + 1) * rows * W));
        }
        // the frame before this one now has both neighbours
        if (_prev2 != null)
        {
            long bl = 0;
            for (var i = 0; i < ys; i++)
                bl += Math.Abs(2 * _prev![i] - _prev2[i] - y[i]);
            Blend.Add(bl / (2f * ys));
            Skip.Add(Mad(_prev2, y, 0, ys));
            for (var b = 0; b < Bands; b++)
                BandSkip.Add(Mad(_prev2, y, b * rows * W, (b + 1) * rows * W));
        }
        else if (_prev != null)
        {
            Blend.Add(float.NaN);
            Skip.Add(float.NaN);
            BandSkip.AddRange(Enumerable.Repeat(float.NaN, Bands));
        }
        _prev2 = _prev;
        _prev = y;
    }

    /// <summary>
    /// Appends frames <paramref name="from"/> … <paramref name="to"/> (exclusive) of <paramref name="src"/>, whose stats
    /// were computed with their real neighbours (a part read with some overlap and cut here).
    /// </summary>
    public void AppendRange(FrameData src, int from, int to)
    {
        var n = to - from;
        if (n <= 0)
            return;
        if (src.Times.Count >= to)
            Times.AddRange(src.Times.GetRange(from, n));
        Mean.AddRange(src.Mean.GetRange(from, n));
        Std.AddRange(src.Std.GetRange(from, n));
        Diff.AddRange(src.Diff.GetRange(from, n));
        Skip.AddRange(src.Skip.GetRange(from, n));
        Green.AddRange(src.Green.GetRange(from, n));
        Blend.AddRange(src.Blend.GetRange(from, n));
        BandDiff.AddRange(src.BandDiff.GetRange(from * Bands, n * Bands));
        BandSkip.AddRange(src.BandSkip.GetRange(from * Bands, n * Bands));
        BandMean.AddRange(src.BandMean.GetRange(from * Bands, n * Bands));
    }

    /// <summary>Closes the stats: the last frame has no next frame.</summary>
    public void Finish()
    {
        while (Skip.Count < Count)
        {
            Blend.Add(float.NaN);
            Skip.Add(float.NaN);
            BandSkip.AddRange(Enumerable.Repeat(float.NaN, Bands));
        }
    }

    private static float Mad(byte[] a, byte[] b, int from, int to)
    {
        long d = 0;
        for (var i = from; i < to; i++)
            d += Math.Abs(a[i] - b[i]);
        return (float)d / (to - from);
    }
}

/// <summary>
/// Per-channel numbers of 20 ms windows of decoded audio: level, the largest sample-to-sample jump, the typical
/// jump, and whether the window is exact digital silence.
/// </summary>
public sealed class AudioWindows
{
    public const double WindowSeconds = 0.02;

    public required int Channels { get; init; }
    public required int Rate { get; init; }

    /// <summary>Title time of the first sample.</summary>
    public double Start { get; init; }

    /// <summary>Window values, channel-interleaved: [window × Channels + channel].</summary>
    public List<float> RmsDb { get; } = [];
    public List<float> MaxJump { get; } = [];
    public List<float> JumpRms { get; } = [];
    public List<bool> Zero { get; } = [];

    public long Samples { get; private set; }

    /// <summary>Runs of at least three full-scale samples in a row.</summary>
    public long ClipRuns { get; private set; }

    /// <summary>Whole-track sums per channel: Σx (DC offset), Σx² (level) and the largest |x|.</summary>
    public double[] ChannelSum { get; private set; } = [];
    public double[] ChannelSq { get; private set; } = [];
    public int[] ChannelPeak { get; private set; } = [];

    /// <summary>Σ x_a·x_b over the whole track, [a × Channels + b] (a &lt; b): how alike two channels are.</summary>
    public double[] Cross { get; private set; } = [];

    /// <summary>Correlation of channels <paramref name="a"/> and <paramref name="b"/> over the whole track (-1 … 1; 0 when either is silent).</summary>
    public double Correlation(int a, int b)
    {
        if (a == b || Samples == 0 || a >= Channels || b >= Channels)
            return a == b ? 1 : 0;
        if (a > b)
            (a, b) = (b, a);
        var n = (double)Samples;
        var ma = ChannelSum[a] / n;
        var mb = ChannelSum[b] / n;
        var va = ChannelSq[a] / n - ma * ma;
        var vb = ChannelSq[b] / n - mb * mb;
        if (va <= 1e-9 || vb <= 1e-9)
            return 0;
        return (Cross[a * Channels + b] / n - ma * mb) / Math.Sqrt(va * vb);
    }

    /// <summary>Whole-track RMS level of a channel in dBFS (-200 for digital silence).</summary>
    public double ChannelDb(int c)
    {
        if (Samples == 0)
            return -200;
        var rms = Math.Sqrt(ChannelSq[c] / Samples) / 32768;
        return rms > 0 ? 20 * Math.Log10(rms) : -200;
    }

    private short[]? _cur;

    public int Windows => Channels == 0 ? 0 : RmsDb.Count / Channels;

    private int WindowSamples => Math.Max(1, (int)Math.Round(Rate * WindowSeconds));

    private double[]? _sq;
    private double[]? _dsq;
    private float[]? _maxJump;
    private bool[]? _zero;
    private short[]? _last;
    private int[]? _clip;
    private int _inWindow;
    private readonly List<byte> _carry = [];

    /// <summary>Adds interleaved signed 16-bit little-endian samples (any length; partial frames are carried over).</summary>
    public void Add(ReadOnlySpan<byte> data)
    {
        _sq ??= new double[Channels];
        _dsq ??= new double[Channels];
        _maxJump ??= new float[Channels];
        _zero ??= Enumerable.Repeat(true, Channels).ToArray();
        _clip ??= new int[Channels];
        if (ChannelSum.Length != Channels)
        {
            ChannelSum = new double[Channels];
            ChannelSq = new double[Channels];
            ChannelPeak = new int[Channels];
            Cross = new double[Channels * Channels];
        }
        _cur ??= new short[Channels];
        var frameBytes = 2 * Channels;
        ReadOnlySpan<byte> span = data;
        byte[]? joined = null;
        if (_carry.Count > 0)
        {
            joined = [.. _carry, .. data];
            _carry.Clear();
            span = joined;
        }
        var whole = span.Length / frameBytes * frameBytes;
        for (var p = 0; p < whole; p += frameBytes)
        {
            for (var c = 0; c < Channels; c++)
            {
                var s = (short)(span[p + 2 * c] | (span[p + 2 * c + 1] << 8));
                _cur[c] = s;
                _sq[c] += s * (double)s;
                ChannelSum[c] += s;
                ChannelSq[c] += s * (double)s;
                var abs = Math.Abs((int)s);
                if (abs > ChannelPeak[c])
                    ChannelPeak[c] = abs;
                if (s != 0)
                    _zero[c] = false;
                if (s is >= 32766 or <= -32767)
                {
                    if (++_clip[c] == 3)
                        ClipRuns++;
                }
                else
                {
                    _clip[c] = 0;
                }
                if (_last != null)
                {
                    var j = Math.Abs(s - _last[c]);
                    _dsq[c] += j * (double)j;
                    if (j > _maxJump[c])
                        _maxJump[c] = j;
                    _last[c] = s;
                }
            }
            for (var a = 0; a < Channels - 1; a++)
            {
                double xa = _cur[a];
                for (var b = a + 1; b < Channels; b++)
                    Cross[a * Channels + b] += xa * _cur[b];
            }
            _last ??= ReadFrame(span, p);
            Samples++;
            if (++_inWindow == WindowSamples)
                Flush();
        }
        for (var p = whole; p < span.Length; p++)
            _carry.Add(span[p]);
    }

    private short[] ReadFrame(ReadOnlySpan<byte> span, int p)
    {
        var f = new short[Channels];
        for (var c = 0; c < Channels; c++)
            f[c] = (short)(span[p + 2 * c] | (span[p + 2 * c + 1] << 8));
        return f;
    }

    /// <summary>Closes the last, partial window.</summary>
    public void Finish()
    {
        if (_inWindow > 0)
            Flush();
    }

    /// <summary>Adds the windows and whole-track sums of <paramref name="next"/>, the stretch right after this one (both finished).</summary>
    public void Append(AudioWindows next)
    {
        if (next.Channels != Channels)
            throw new ArgumentException("Different channel count.", nameof(next));
        RmsDb.AddRange(next.RmsDb);
        MaxJump.AddRange(next.MaxJump);
        JumpRms.AddRange(next.JumpRms);
        Zero.AddRange(next.Zero);
        if (next.ChannelSum.Length == Channels)
        {
            if (ChannelSum.Length != Channels)
            {
                ChannelSum = new double[Channels];
                ChannelSq = new double[Channels];
                ChannelPeak = new int[Channels];
                Cross = new double[Channels * Channels];
            }
            for (var c = 0; c < Channels; c++)
            {
                ChannelSum[c] += next.ChannelSum[c];
                ChannelSq[c] += next.ChannelSq[c];
                ChannelPeak[c] = Math.Max(ChannelPeak[c], next.ChannelPeak[c]);
            }
            for (var i = 0; i < Cross.Length; i++)
                Cross[i] += next.Cross[i];
        }
        Samples += next.Samples;
        ClipRuns += next.ClipRuns;
    }

    private void Flush()
    {
        for (var c = 0; c < Channels; c++)
        {
            var rms = Math.Sqrt(_sq![c] / _inWindow) / 32768;
            RmsDb.Add((float)(rms > 0 ? 20 * Math.Log10(rms) : -200));
            MaxJump.Add(_maxJump![c] / 32768f);
            JumpRms.Add((float)(Math.Sqrt(_dsq![c] / _inWindow) / 32768));
            Zero.Add(_zero![c]);
            _sq[c] = 0;
            _dsq[c] = 0;
            _maxJump[c] = 0;
            _zero[c] = true;
        }
        _inWindow = 0;
    }

    /// <summary>Title time of window <paramref name="w"/>.</summary>
    public double TimeOf(int w) => Start + w * WindowSeconds;
}

/// <summary>Turns frame and audio statistics into <see cref="GlitchEvent"/>s (no I/O: unit-testable).</summary>
public static class GlitchDetector
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Video events plus summary findings (regular repeats from pulldown and the like).</summary>
    public static (List<GlitchEvent> Events, List<Finding> Findings) Video(FrameData d, double fps, IReadOnlyList<double>? segmentStarts = null, double? titleEnd = null)
    {
        var events = new List<GlitchEvent>();
        var findings = new List<Finding>();
        var n = d.Count;
        if (n < 3)
            return (events, findings);
        if (fps <= 0)
            fps = 24000 / 1001.0;
        double T(int i) => i < d.Times.Count ? d.Times[i] : (d.Times.Count > 0 ? d.Times[^1] + (i - d.Times.Count + 1) / fps : i / fps);

        Timestamps(d, fps, segmentStarts ?? [], events);

        // ---- frames that stand out from both neighbours (single odd frames, flashes, strobe) ----
        var odd = new bool[n];
        var partial = new bool[n];
        var partialRows = new string[n];
        var flashLike = new bool[n];
        for (var i = 1; i < n - 1; i++)
        {
            var a = d.Diff[i];
            var b = d.Diff[i + 1];
            var s = d.Skip[i];
            // black frames are told about by the black-flash check
            if (float.IsNaN(s) || IsBlack(d, i))
                continue;
            var t1 = Math.Max(10, 3 * LocalMedian(d.Diff, i, 24));
            var lo = Math.Min(a, b);
            if (lo > t1 && s < 0.4 * lo)
            {
                odd[i] = true;
                var dm = Math.Abs(d.Mean[i] - (d.Mean[i - 1] + d.Mean[i + 1]) / 2);
                flashLike[i] = dm > 0.6 * lo;
                continue;
            }
            // part of the picture only
            var oddBands = new List<int>();
            var calm = 0;
            var bandFlash = true;
            for (var k = 0; k < FrameData.Bands; k++)
            {
                var ba = d.BandDiff[i * FrameData.Bands + k];
                var bb = d.BandDiff[(i + 1) * FrameData.Bands + k];
                var bs = d.BandSkip[i * FrameData.Bands + k];
                var blo = Math.Min(ba, bb);
                if (blo > Math.Max(14, t1) && bs < 0.4 * blo)
                {
                    oddBands.Add(k);
                    var bm = Math.Abs(d.BandMean[i * FrameData.Bands + k] - (d.BandMean[(i - 1) * FrameData.Bands + k] + d.BandMean[(i + 1) * FrameData.Bands + k]) / 2);
                    if (bm <= 0.6 * blo)
                        bandFlash = false;
                }
                else if (Math.Max(ba, bb) < Math.Max(4, 0.25 * t1))
                {
                    calm++;
                }
            }
            if (oddBands.Count > 0 && calm >= 2)
            {
                partial[i] = true;
                flashLike[i] = bandFlash;
                partialRows[i] = BandText(oddBands);
            }
        }

        // strobe: several odd frames close together
        var used = new bool[n];
        for (var i = 0; i < n; i++)
        {
            if (!(odd[i] || partial[i]) || used[i])
                continue;
            var members = new List<int> { i };
            var j = i;
            for (var k = i + 1; k < n && k <= j + 6; k++)
            {
                if (odd[k] || partial[k])
                {
                    members.Add(k);
                    j = k;
                }
            }
            if (members.Count >= 2)
            {
                foreach (var m in members)
                    used[m] = true;
                var halves = members.Count(m => partial[m]);
                var len = T(members[^1]) - T(members[0]) + 1 / fps;
                // mostly brightness swings = light; otherwise the edit cuts back and forth between pictures
                var light = members.Count(m => flashLike[m]) * 2 >= members.Count;
                events.Add(new GlitchEvent
                {
                    Time = T(members[0]),
                    Length = len,
                    Stream = "video",
                    Kind = light ? "Flashing light" : "Rapid cutting",
                    Level = 0,
                    Count = members.Count,
                    Text = (light
                        ? $"the picture flickers bright/dark over {members.Count} frames ({len.ToString("0.0#", Inv)} s): a strobe on stage or camera flashes, recorded that way"
                          + (halves > 0 ? $"; {halves} frame{(halves == 1 ? " is" : "s are")} lit only in part (the camera's rolling shutter caught the flash half-way)" : "")
                        : $"the picture jumps back and forth between different pictures over {members.Count} frames ({len.ToString("0.0#", Inv)} s): one-frame flash cuts or graphics in the edit")
                        + ". Not damage.",
                });
            }
        }
        for (var i = 0; i < n; i++)
        {
            if (used[i] || !(odd[i] || partial[i]))
                continue;
            if (odd[i])
            {
                events.Add(flashLike[i]
                    ? new GlitchEvent { Time = T(i), Stream = "video", Kind = "Flash frame", Level = 0, Text = $"one frame is much {(d.Mean[i] > d.Mean[i - 1] ? "brighter" : "darker")} than the frames around it (a flash or a lighting cue)" }
                    : new GlitchEvent { Time = T(i), Stream = "video", Kind = "Odd frame", Level = 1, Text = "one frame shows a different picture between two frames of the same shot: a one-frame flash cut in the edit, or a frame out of place" });
            }
            else
            {
                events.Add(flashLike[i]
                    ? new GlitchEvent { Time = T(i), Stream = "video", Kind = "Partial flash", Level = 0, Text = $"for one frame the {partialRows[i]} of the picture is lit differently (a flash caught by a rolling shutter, or a lighting cue)" }
                    : new GlitchEvent { Time = T(i), Stream = "video", Kind = "Damaged frame", Level = 2, Text = $"for one frame the {partialRows[i]} of the picture does not match the frames around it while the rest carries on: damage or a mixed-up frame" });
            }
        }

        // ---- repeated / frozen frames inside motion ----
        var repeats = new List<(int Start, int Len)>();
        for (var i = 1; i < n; i++)
        {
            if (d.Diff[i] > 0.01f || d.Diff[i - 1] < 1f || IsFlat(d, i))
                continue;
            var k = i;
            while (k < n && d.Diff[k] <= 0.01f)
                k++;
            if (k < n && d.Diff[k] >= 1f)
                repeats.Add((i, k - i));
            i = k;
        }
        // a picture held between two cuts is a still in the edit (photo, title card, freeze-frame), as is one at the very start or end
        var stills = repeats.Where(r =>
        {
            var cut = Math.Max(15, 4 * LocalMedian(d.Diff, r.Start, 48));
            var into = d.Diff[r.Start - 1];
            var outOf = r.Start + r.Len < n ? d.Diff[r.Start + r.Len] : float.MaxValue;
            var opening = r.Len + 1 >= fps && (T(r.Start) < 10 || (titleEnd is { } te && T(r.Start + r.Len) > te - 10));
            return (into > cut && outOf > cut) || opening;
        }).ToList();
        foreach (var r in stills)
        {
            events.Add(new GlitchEvent
            {
                Time = T(r.Start - 1),
                Length = (r.Len + 1) / fps,
                Stream = "video",
                Kind = "Still picture",
                Level = 0,
                Count = r.Len + 1,
                Text = $"one picture is held for {(r.Len + 1) / fps:0.0#} s between two cuts: a still, title card or freeze-frame in the edit. Not damage.",
            });
        }
        repeats = repeats.Except(stills).ToList();
        var repeatedFrames = repeats.Sum(r => r.Len);
        if (repeats.Count > 0 && repeats.Count > n * 0.005 && repeats.Count(r => r.Len == 1) > repeats.Count * 0.8)
        {
            findings.Add(new Finding { Area = "Repeated frames", Level = 1, Text = $"{repeats.Count} single repeated frames spread through the video ({repeats.Count * 100.0 / n:0.0} % of frames): a regular pattern from a frame-rate conversion (e.g. 25 → 23.976 or pulldown left in), seen as slight judder." });
            foreach (var r in repeats.Where(r => r.Len >= 3))
                events.Add(Frozen(r, T, fps));
        }
        else
        {
            foreach (var r in repeats)
            {
                events.Add(r.Len == 1
                    ? new GlitchEvent { Time = T(r.Start), Stream = "video", Kind = "Repeated frame", Level = 1, Text = "the same picture is shown twice in the middle of movement: a short stutter (a dropped frame was replaced by a copy)" }
                    : Frozen(r, T, fps));
            }
        }

        // ---- black frames between normal pictures (several close together: a strobe-style edit) ----
        var blacks = new List<(int Start, int Len)>();
        for (var i = 1; i < n - 1; i++)
        {
            if (!IsBlack(d, i) || IsBlack(d, i - 1))
                continue;
            var k = i;
            while (k < n && IsBlack(d, k))
                k++;
            if (k < n && k - i <= 3 && d.Mean[i - 1] > 30 && d.Mean[k] > 30)
                blacks.Add((i, k - i));
            i = k;
        }
        for (var b = 0; b < blacks.Count;)
        {
            var e = b + 1;
            while (e < blacks.Count && blacks[e].Start - (blacks[e - 1].Start + blacks[e - 1].Len) <= 24)
                e++;
            if (e - b >= 3)
            {
                var first = blacks[b];
                var last = blacks[e - 1];
                var span = T(last.Start + last.Len - 1) - T(first.Start) + 1 / fps;
                events.Add(new GlitchEvent { Time = T(first.Start), Length = span, Stream = "video", Kind = "Black flashes", Level = 0, Count = e - b, Text = $"the picture blinks to black {e - b} times in {span:0.0#} s: a strobe-style edit or lighting. Not damage." });
            }
            else
            {
                for (var m = b; m < e; m++)
                    events.Add(new GlitchEvent { Time = T(blacks[m].Start), Length = blacks[m].Len / fps, Stream = "video", Kind = "Black flash", Level = 1, Count = blacks[m].Len, Text = $"{blacks[m].Len} black frame{(blacks[m].Len == 1 ? "" : "s")} between two normal pictures (a fast cut through black, or a lost picture)" });
            }
            b = e;
        }

        // ---- green (zeroed) picture data ----
        for (var i = 0; i < n; i++)
        {
            if (d.Green[i] < 0.02f)
                continue;
            var k = i;
            var max = 0f;
            while (k < n && d.Green[k] >= 0.02f)
                max = Math.Max(max, d.Green[k++]);
            events.Add(new GlitchEvent
            {
                Time = T(i),
                Length = (k - i) / fps,
                Stream = "video",
                Kind = "Green blocks",
                Level = 2,
                Count = k - i,
                Text = $"{max:P0} of the picture is flat green over {k - i} frame{(k - i == 1 ? "" : "s")}: picture data is missing (damaged stream or a decoder that lost its reference)",
            });
            i = k;
        }

        if (repeatedFrames > 0 && findings.Count == 0)
            findings.Add(new Finding { Area = "Repeated frames", Level = 0, Text = $"{repeats.Count} place{(repeats.Count == 1 ? "" : "s")} with a repeated picture in the middle of movement." });
        return (events, findings);
    }

    private static GlitchEvent Frozen((int Start, int Len) r, Func<int, double> t, double fps) => new()
    {
        Time = t(r.Start),
        Length = r.Len / fps,
        Stream = "video",
        Kind = "Frozen picture",
        Level = r.Len >= 3 ? 2 : 1,
        Count = r.Len,
        Text = $"the picture stands still for {r.Len + 1} frames ({(r.Len + 1) / fps:0.00} s) in the middle of movement, then carries on",
    };

    private static bool IsBlack(FrameData d, int i) => d.Mean[i] < 20 && d.Std[i] < 3;

    /// <summary>An empty picture (black, dark grey or any flat colour, e.g. between fades): holding it is not a frozen picture.</summary>
    private static bool IsFlat(FrameData d, int i) => d.Std[i] < 4;

    private static string BandText(List<int> bands)
    {
        var from = bands.Min();
        var to = bands.Max();
        if (from == 0 && to < FrameData.Bands - 1)
            return to <= 1 ? "top third" : "top half";
        if (to == FrameData.Bands - 1 && from > 0)
            return from >= 4 ? "bottom third" : "bottom half";
        return "middle part";
    }

    /// <summary>Median of <paramref name="x"/> over ±<paramref name="half"/> around <paramref name="i"/>, leaving out i and its neighbours.</summary>
    internal static float LocalMedian(List<float> x, int i, int half)
    {
        var vals = new List<float>(2 * half);
        for (var k = Math.Max(1, i - half); k <= Math.Min(x.Count - 1, i + half); k++)
        {
            if (Math.Abs(k - i) > 1)
                vals.Add(x[k]);
        }
        if (vals.Count == 0)
            return 0;
        vals.Sort();
        return vals[vals.Count / 2];
    }

    private static void Timestamps(FrameData d, double fps, IReadOnlyList<double> segmentStarts, List<GlitchEvent> events)
    {
        var dt = 1 / fps;
        for (var i = 1; i < d.Times.Count; i++)
        {
            var delta = d.Times[i] - d.Times[i - 1];
            var atJoin = segmentStarts.Any(s => Math.Abs(s - d.Times[i]) < 0.5);
            if (delta > 1.6 * dt)
            {
                var missing = (int)Math.Round(delta * fps) - 1;
                events.Add(new GlitchEvent
                {
                    Time = d.Times[i - 1] + dt,
                    Length = delta - dt,
                    Stream = "video",
                    Kind = "Missing frames",
                    Level = atJoin ? 1 : 2,
                    Count = missing,
                    Text = $"the timestamps jump by {delta * 1000:0} ms: about {missing} frame{(missing == 1 ? "" : "s")} missing" + (atJoin ? " (where two files of the title join)" : "") + "; players hold the last picture there",
                });
            }
            else if (delta < 0.25 * dt)
            {
                events.Add(new GlitchEvent
                {
                    Time = d.Times[i],
                    Stream = "video",
                    Kind = "Timestamps",
                    Level = atJoin ? 1 : 2,
                    Text = delta <= 0 ? $"the frame's timestamp goes back by {-delta * 1000:0} ms: players may skip or stutter here" : $"two frames only {delta * 1000:0.#} ms apart",
                });
            }
        }
    }

    /// <summary>Audio events of one track (dropouts to digital silence, sudden drops, clicks).</summary>
    public static (List<GlitchEvent> Events, List<Finding> Findings) Audio(AudioWindows a, string stream, IReadOnlyList<string>? channelNames = null, double? expectedSeconds = null)
    {
        var events = new List<GlitchEvent>();
        var findings = new List<Finding>();
        var w = a.Windows;
        var ch = a.Channels;
        string Name(int c) => channelNames != null && c < channelNames.Count ? channelNames[c] : (c + 1).ToString(Inv);
        var ctx = (int)Math.Round(0.2 / AudioWindows.WindowSeconds);

        // dropouts: exact digital silence in a channel that is playing on both sides
        var drop = new bool[w * ch];
        for (var c = 0; c < ch; c++)
        {
            for (var i = 0; i < w; i++)
            {
                if (!a.Zero[i * ch + c])
                    continue;
                var k = i;
                while (k < w && a.Zero[k * ch + c])
                    k++;
                if (k - i <= 25 && Loud(a, c, i - ctx, i - 1) && Loud(a, c, k, k + ctx - 1))
                {
                    for (var m = i; m < k; m++)
                        drop[m * ch + c] = true;
                }
                i = k;
            }
        }
        for (var i = 0; i < w; i++)
        {
            if (!Enumerable.Range(0, ch).Any(c => drop[i * ch + c]))
                continue;
            var k = i;
            var chans = new HashSet<int>();
            while (k < w && Enumerable.Range(0, ch).Any(c => drop[k * ch + c]))
            {
                for (var c = 0; c < ch; c++)
                {
                    if (drop[k * ch + c])
                        chans.Add(c);
                }
                k++;
            }
            var ms = (k - i) * AudioWindows.WindowSeconds * 1000;
            events.Add(new GlitchEvent
            {
                Time = a.TimeOf(i),
                Length = (k - i) * AudioWindows.WindowSeconds,
                Stream = stream,
                Kind = "Audio dropout",
                Level = 2,
                Text = $"the sound cuts to digital silence for about {ms:0} ms in {(chans.Count == ch ? "all channels" : "channel" + (chans.Count == 1 ? " " : "s ") + string.Join(", ", chans.Order().Select(Name)))} while it plays on both sides: lost audio data",
            });
            i = k;
        }

        // sudden drops of the whole mix (not to exact silence)
        var mix = new double[w];
        for (var i = 0; i < w; i++)
        {
            double p = 0;
            for (var c = 0; c < ch; c++)
                p += Math.Pow(10, a.RmsDb[i * ch + c] / 10);
            mix[i] = 10 * Math.Log10(p / Math.Max(1, ch) + 1e-20);
        }
        for (var i = ctx; i < w - ctx; i++)
        {
            if (Enumerable.Range(0, ch).Any(c => drop[i * ch + c]))
                continue;
            var before = Avg(mix, i - ctx, i - 1);
            if (before < -45 || mix[i] > before - 35)
                continue;
            var k = i;
            while (k < w && mix[k] < before - 35 && k - i <= 20)
                k++;
            if (k - i > 20 || k + ctx > w)
            {
                i = k;
                continue;
            }
            var after = Avg(mix, k, k + ctx - 1);
            if (after > -45 && mix.Skip(i).Take(k - i).Max() < after - 35)
            {
                events.Add(new GlitchEvent
                {
                    Time = a.TimeOf(i),
                    Length = (k - i) * AudioWindows.WindowSeconds,
                    Stream = stream,
                    Kind = "Sound gap",
                    Level = 1,
                    Text = $"the sound drops by more than 35 dB for {(k - i) * AudioWindows.WindowSeconds * 1000:0} ms and comes straight back",
                });
            }
            i = k;
        }

        // clicks: one sample-to-sample jump far above the typical movement of the signal around it
        for (var i = 1; i < w - 1; i++)
        {
            var chans = new List<int>();
            var worst = 0f;
            for (var c = 0; c < ch; c++)
            {
                var j = a.MaxJump[i * ch + c];
                var typical = Math.Max(a.JumpRms[(i - 1) * ch + c], a.JumpRms[(i + 1) * ch + c]);
                // a lone spike also stands out from its own window (music's sharp attacks do not: they ring on)
                var own = a.JumpRms[i * ch + c];
                if (j > 0.1f && j > 12 * Math.Max(typical, 1e-4f) && j > 15 * Math.Max(own, 1e-4f) && !drop[i * ch + c])
                {
                    chans.Add(c);
                    worst = Math.Max(worst, j);
                }
            }
            if (chans.Count == 0)
                continue;
            events.Add(new GlitchEvent
            {
                Time = a.TimeOf(i),
                Stream = stream,
                Kind = "Click",
                Level = 1,
                Text = $"a sudden jump in the waveform ({20 * Math.Log10(worst):0} dBFS step) in {(chans.Count == ch ? "all channels" : "channel" + (chans.Count == 1 ? " " : "s ") + string.Join(", ", chans.Select(Name)))}: an audible click or pop",
            });
        }

        if (a.ClipRuns > 0)
            findings.Add(new Finding { Area = stream, Level = a.ClipRuns > 100 ? 1 : 0, Text = $"{a.ClipRuns} clipped peak{(a.ClipRuns == 1 ? "" : "s")} (three or more full-scale samples in a row)." });
        if (expectedSeconds is > 0 and var exp && a.Rate > 0)
        {
            var got = (double)a.Samples / a.Rate;
            if (got < exp - 1)
                findings.Add(new Finding { Area = stream, Level = got < exp - 5 ? 2 : 1, Text = $"the audio ends {exp - got:0.0} s before the end of the scanned part." });
        }
        return (events, findings);
    }

    private static bool Loud(AudioWindows a, int c, int from, int to)
    {
        from = Math.Max(0, from);
        to = Math.Min(a.Windows - 1, to);
        if (to < from)
            return false;
        double p = 0;
        for (var i = from; i <= to; i++)
            p += Math.Pow(10, a.RmsDb[i * a.Channels + c] / 10);
        return 10 * Math.Log10(p / (to - from + 1) + 1e-20) > -50;
    }

    private static double Avg(double[] db, int from, int to)
    {
        double p = 0;
        for (var i = from; i <= to; i++)
            p += Math.Pow(10, db[i] / 10);
        return 10 * Math.Log10(p / (to - from + 1) + 1e-20);
    }

    /// <summary>
    /// Audio events seen against the other tracks and against each other: what every track of the same programme
    /// has at the same moment is in the recording (not a fault of one track), and runs of clicks at a steady beat are
    /// percussion. Returns the new event list.
    /// </summary>
    public static List<GlitchEvent> Reconcile(List<GlitchEvent> events)
    {
        // runs of clicks first: one event each
        var result = events.Where(e => e.Kind != "Click").ToList();
        foreach (var group in events.Where(e => e.Kind == "Click").GroupBy(e => e.Stream))
        {
            var clicks = group.OrderBy(e => e.Time).ToList();
            var i = 0;
            while (i < clicks.Count)
            {
                var k = i + 1;
                while (k < clicks.Count && clicks[k].Time - clicks[k - 1].Time <= 2)
                    k++;
                var run = clicks.GetRange(i, k - i);
                i = k;
                if (run.Count < 3)
                {
                    result.AddRange(run);
                    continue;
                }
                // hits in neighbouring windows are one hit
                var hits = new List<double>();
                foreach (var e in run)
                {
                    if (hits.Count == 0 || e.Time - hits[^1] > 0.1)
                        hits.Add(e.Time);
                }
                var gaps = hits.Zip(hits.Skip(1), (a, b) => b - a).Order().ToList();
                // a beat: most gaps are (multiples of) one interval
                var beat = gaps.Count > 0 ? gaps[gaps.Count / 4] : 0;
                var onBeat = beat > 0.15 ? gaps.Count(g => Math.Abs(g / beat - Math.Round(g / beat)) < 0.15) : 0;
                var steady = gaps.Count >= 2 && onBeat >= 0.75 * gaps.Count;
                var span = run[^1].Time - run[0].Time;
                result.Add(new GlitchEvent
                {
                    Time = run[0].Time,
                    Length = span,
                    Stream = run[0].Stream,
                    Kind = "Click",
                    Level = steady ? 0 : 1,
                    Count = run.Count,
                    Text = steady
                        ? $"{hits.Count} sharp clicks over {span:0.0} s on a steady beat ({60 / beat:0} per minute): percussion in the music, not damage"
                        : $"{hits.Count} clicks or pops over {span:0.0} s",
                });
            }
        }

        // then each audio event against the other tracks
        static bool IsAudio(GlitchEvent e) => e.Kind is "Click" or "Sound gap" or "Audio dropout";
        var audio = result.Where(IsAudio).ToList();
        var streams = audio.Select(e => e.Stream).Distinct().ToList();
        if (streams.Count > 1)
        {
            foreach (var e in audio)
            {
                var others = streams.Where(s => s != e.Stream).ToList();
                var alsoIn = others.Count(s => audio.Any(o => o.Stream == s && o.Time - 0.06 <= e.Time + e.Length && e.Time - 0.06 <= o.Time + o.Length));
                if (alsoIn == others.Count)
                {
                    e.Level = 0;
                    e.Text += $" — at the same moment in {(others.Count == 1 ? ShortStream(others[0]) : "every other audio track")} too, so it is in the recording itself (the music or the master), not a fault of this track";
                }
            }
        }
        result.Sort((a, b) => a.Time.CompareTo(b.Time));
        return result;
    }

    private static string ShortStream(string stream)
    {
        var p = stream.IndexOf(" (", StringComparison.Ordinal);
        return p > 0 ? stream[..p] : stream;
    }

    /// <summary>
    /// Groups decoder / demuxer messages: the same message from the same stream within <paramref name="window"/>
    /// seconds becomes one event with a count.
    /// </summary>
    public static List<GlitchEvent> MergeMessages(IEnumerable<GlitchEvent> raw, double window = 2)
    {
        var merged = new List<GlitchEvent>();
        var open = new Dictionary<string, GlitchEvent>();
        foreach (var e in raw.OrderBy(e => e.Time))
        {
            var key = e.Stream + "|" + e.Kind + "|" + NormalizeMessage(e.Text);
            if (open.TryGetValue(key, out var cur) && e.Time - (cur.Time + cur.Length) <= window)
            {
                cur.Count += e.Count;
                cur.Length = Math.Max(cur.Length, e.Time - cur.Time);
                cur.Level = Math.Max(cur.Level, e.Level);
                continue;
            }
            var copy = new GlitchEvent { Time = e.Time, Length = e.Length, Stream = e.Stream, Kind = e.Kind, Level = e.Level, Text = e.Text, Count = e.Count, Approximate = e.Approximate };
            open[key] = copy;
            merged.Add(copy);
        }
        return merged;
    }

    /// <summary>A message with its numbers and addresses blanked, for grouping.</summary>
    internal static string NormalizeMessage(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        var lastDigit = false;
        foreach (var c in text)
        {
            var digit = char.IsAsciiDigit(c) || (lastDigit && char.IsAsciiHexDigit(c));
            if (digit)
            {
                if (!lastDigit)
                    sb.Append('#');
            }
            else
            {
                sb.Append(c);
            }
            lastDigit = digit;
        }
        return sb.ToString();
    }
}
