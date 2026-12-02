using Ces.Analysis;
using static Ces.Tests.GlitchFixtures;

namespace Ces.Tests;

/// <summary>The Analyse tools beyond the playback check: synthetic data with known faults and harmless look-alikes.</summary>
public sealed class AnalyseToolTests
{
    private static readonly string[] Surround51 = ["L", "R", "C", "LFE", "Ls", "Rs"];

    // ---------- duped frames ----------

    [Fact]
    public void RegularRepeatsShowTheirPattern()
    {
        var r = ToolDetectors.Dupes(Build(500, i => i % 25 == 0 && i > 0 ? Frame(i - 1) : null), Fps, 600, whole: false);
        var f = Assert.Single(r.Findings, x => x.Area == "Repeat pattern");
        Assert.Contains("every 25", f.Text, StringComparison.Ordinal);
        Assert.Contains("23.0", f.Text, StringComparison.Ordinal);
    }

    private static byte[] Mix(byte[] a, byte[] b)
    {
        var m = new byte[a.Length];
        for (var i = 0; i < a.Length; i++)
            m[i] = (byte)((a[i] + b[i] + 1) / 2);
        return m;
    }

    [Fact]
    public void BlendedConversionIsFound()
    {
        // a fast pan where every other frame is the mix of the two frames around it
        var r = ToolDetectors.Dupes(Build(200, i => i % 2 == 1 ? Mix(Frame(6 * (i - 1)), Frame(6 * (i + 1))) : Frame(6 * i)), Fps, 600, whole: true);
        var f = Assert.Single(r.Findings, x => x.Area == "Blended frames");
        Assert.Equal(1, f.Level);
    }

    [Fact]
    public void FastPanAndFadeAreNotBlends()
    {
        var pan = ToolDetectors.Dupes(Build(200, i => Frame(6 * i)), Fps, 600, whole: true);
        Assert.DoesNotContain(pan.Findings, x => x.Area == "Blended frames");
        // fade to dark and back while panning
        var fade = ToolDetectors.Dupes(Build(200, i => Frame(6 * i, -Math.Min(90, Math.Abs(100 - i) < 50 ? 2 * (50 - Math.Abs(100 - i)) : 0))), Fps, 600, whole: true);
        Assert.DoesNotContain(fade.Findings, x => x.Area == "Blended frames" && x.Level > 0);
    }

    // ---------- picture ----------

    private static PictureSamples Samples(int count, Func<int, string[]> lines)
    {
        var p = new PictureSamples();
        for (var i = 0; i < count; i++)
        {
            p.AddLine($"frame:{i}    pts:{i * 1000}    pts_time:{i}", t => 100 + t);
            foreach (var l in lines(i))
                p.AddLine(l, t => 100 + t);
        }
        return p;
    }

    private static string[] Stats(double ymin = 16, double ylow = 30, double yavg = 100, double yhigh = 200, double ymax = 235, double block = 1.5, double blur = 5, int cropY = 140, int cropH = 800) =>
    [
        $"lavfi.signalstats.YMIN={ymin}", $"lavfi.signalstats.YLOW={ylow}", $"lavfi.signalstats.YAVG={yavg}",
        $"lavfi.signalstats.YHIGH={yhigh}", $"lavfi.signalstats.YMAX={ymax}", "lavfi.signalstats.SATAVG=20",
        $"lavfi.block={block}", $"lavfi.blur={blur}",
        "lavfi.cropdetect.x=0", $"lavfi.cropdetect.y={cropY}", "lavfi.cropdetect.w=1920", $"lavfi.cropdetect.h={cropH}",
        "lavfi.idet.single.current_frame=progressive",
    ];

    [Fact]
    public void MetadataLinesFillSamples()
    {
        var p = Samples(3, _ => Stats(ymin: 12, block: 2.5));
        Assert.Equal(3, p.Count);
        Assert.Equal(102, p.Times[2]);
        Assert.Equal(12, p.YMin[1]);
        Assert.Equal(2.5f, p.Block[0]);
        Assert.Equal((0, 140, 1920, 800), p.Crop[2]);
        Assert.Equal('p', p.Field[0]);
    }

    [Fact]
    public void CleanPictureWithLetterbox()
    {
        var r = ToolDetectors.Picture(Samples(60, _ => Stats()), 1920, 1080, "tv", whole: true);
        Assert.Empty(r.Events);
        Assert.Contains(r.Findings, f => f.Area == "Levels" && f.Level == 0);
        var bars = Assert.Single(r.Findings, f => f.Area == "Black bars");
        Assert.Contains("top 140 px, bottom 140 px", bars.Text, StringComparison.Ordinal);
        Assert.Contains("2.40:1", bars.Text, StringComparison.Ordinal);
        Assert.Equal(2, r.Charts.Count);
    }

    [Fact]
    public void FullRangeInLimitedStream()
    {
        var r = ToolDetectors.Picture(Samples(60, _ => Stats(ymin: 0, ylow: 4, yhigh: 250, ymax: 255)), 1920, 1080, "tv", whole: true);
        var f = Assert.Single(r.Findings, x => x.Area == "Levels");
        Assert.Equal(1, f.Level);
        Assert.Contains("full-range", f.Text, StringComparison.Ordinal);
        // a stream marked full range is fine
        Assert.DoesNotContain(ToolDetectors.Picture(Samples(60, _ => Stats(ymin: 0, ylow: 4, yhigh: 250, ymax: 255)), 1920, 1080, "pc", whole: true).Findings, x => x.Area == "Levels");
    }

    [Fact]
    public void LiftedBlacks()
    {
        var f = Assert.Single(ToolDetectors.Picture(Samples(60, _ => Stats(ymin: 40, ylow: 50)), 1920, 1080, "tv", whole: true).Findings, x => x.Area == "Levels");
        Assert.Equal(1, f.Level);
        Assert.Contains("washed out", f.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void BlockySpikeIsMacroblocking()
    {
        var r = ToolDetectors.Picture(Samples(120, i => Stats(block: i == 70 ? 14 : 1.5)), 1920, 1080, "tv", whole: true);
        var e = Assert.Single(r.Events, x => x.Kind == "Macroblocking");
        Assert.Equal(170, e.Time);
        Assert.Equal(1, e.Level);
    }

    [Fact]
    public void BarsThatChangeForLongAreReportedButFlickerIsNot()
    {
        // 20 s at 1920x1080 (IMAX-style) from sample 40; a 3 s dark-edge blip at sample 100
        var r = ToolDetectors.Picture(Samples(160, i => i is >= 40 and < 60 ? Stats(cropY: 0, cropH: 1080) : i is >= 100 and < 103 ? Stats(cropY: 300, cropH: 480) : Stats()), 1920, 1080, "tv", whole: true);
        var e = Assert.Single(r.Events, x => x.Kind == "Black bars change");
        Assert.Equal(140, e.Time);
        Assert.Equal(0, e.Level);
    }

    [Fact]
    public void UnevenBars()
    {
        var r = ToolDetectors.Picture(Samples(60, _ => Stats(cropY: 120, cropH: 800)), 1920, 1080, "tv", whole: true);
        Assert.Contains(r.Findings, f => f.Area == "Black bars" && f.Level == 1 && f.Text.Contains("not even", StringComparison.Ordinal));
    }

    // ---------- interlacing ----------

    [Fact]
    public void IdetSummaryAndVerdicts()
    {
        var p = new PictureSamples();
        p.AddIdetSummary("Single frame detection: TFF:   600 BFF:     0 Progressive:   400 Undetermined:    20");
        p.AddIdetSummary("Repeated Fields: Neither:  1000 Top:     5 Bottom:     5");
        Assert.Equal(600, p.Tff);
        Assert.Equal(400, p.Progressive);
        Assert.Equal(5, p.RepeatedTop);
        var r = ToolDetectors.Interlace(p, "progressive", Fps);
        Assert.Contains(r.Findings, f => f.Level == 1 && f.Text.Contains("marked progressive", StringComparison.Ordinal));
        Assert.Contains(r.Findings, f => f.Area == "Scan type" && f.Text.Contains("interlaced (top field first", StringComparison.Ordinal));

        var film = new PictureSamples { Progressive = 600, Tff = 400, RepeatedNeither = 800, RepeatedTop = 100, RepeatedBottom = 100 };
        Assert.Contains(ToolDetectors.Interlace(film, "tt", Fps).Findings, f => f.Text.Contains("telecined", StringComparison.Ordinal));

        var wrongOrder = new PictureSamples { Bff = 900, Progressive = 100 };
        Assert.Contains(ToolDetectors.Interlace(wrongOrder, "tt", Fps).Findings, f => f.Area == "Field order" && f.Level == 2);
    }

    [Fact]
    public void CombingRunsInAProgressiveStream()
    {
        var p = Samples(100, i => i is >= 50 and < 55 ? ["lavfi.idet.single.current_frame=tff"] : ["lavfi.idet.single.current_frame=progressive"]);
        p.Progressive = 2300;
        p.Tff = 120;
        var e = Assert.Single(ToolDetectors.Interlace(p, "progressive", Fps).Events);
        Assert.Equal("Combing", e.Kind);
        Assert.Equal(150, e.Time);
        Assert.Equal(1, e.Level);
    }

    [Fact]
    public void CombingInDarkCreditsIsHarmless()
    {
        // scrolling white text on black: idet calls it interlaced, the picture is not
        var p = Samples(100, i => i is >= 50 and < 58 ? ["lavfi.idet.single.current_frame=tff", "lavfi.signalstats.YAVG=22"] : ["lavfi.idet.single.current_frame=progressive", "lavfi.signalstats.YAVG=22"]);
        p.Progressive = 2300;
        p.Tff = 190;
        var e = Assert.Single(ToolDetectors.Interlace(p, "progressive", Fps).Events);
        Assert.Equal(0, e.Level);
        Assert.Contains("credits", e.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void CombingInTheEndCreditsIsHarmless()
    {
        var p = Samples(100, i => i is >= 90 and < 95 ? ["lavfi.idet.single.current_frame=tff", "lavfi.signalstats.YAVG=70"] : ["lavfi.idet.single.current_frame=progressive", "lavfi.signalstats.YAVG=70"]);
        p.Progressive = 2300;
        p.Tff = 120;
        Assert.Equal(1, Assert.Single(ToolDetectors.Interlace(p, "progressive", Fps).Events).Level);
        var e = Assert.Single(ToolDetectors.Interlace(p, "progressive", Fps, titleLength: 200).Events); // starts at 190 s of 200
        Assert.Equal(0, e.Level);
        Assert.Contains("end credits", e.Text, StringComparison.Ordinal);
    }

    // ---------- packets: video stream and bitrate ----------

    private static PacketData Packets(int seconds, Func<int, (int Size, string Flags)>? special = null)
    {
        var pk = new PacketData();
        pk.AddLine("#tb 0: 1/1000", 0);
        for (var i = 0; i < seconds * 24; i++)
        {
            var (size, flags) = special?.Invoke(i) ?? (50_000, i % 48 == 0 ? "" : ", F=0x0");
            var t = (int)Math.Round(i * 1000 / 24.0);
            pk.AddLine($"0, {t,10}, {t,10}, 42, {size,8}, 0x12345678{flags}", 10);
        }
        return pk;
    }

    [Fact]
    public void FramecrcLinesParse()
    {
        var pk = Packets(2);
        Assert.Equal(48, pk.Count);
        Assert.True(pk.Key[0]);
        Assert.False(pk.Key[1]);
        Assert.Equal(10, pk.Pts[0], 6);
        Assert.Equal(10 + 1, pk.Pts[24], 2);
    }

    [Fact]
    public void CleanStreamBitrateAndKeyframes()
    {
        var r = ToolDetectors.Stream(Packets(60), 10, 70, whole: true);
        Assert.Empty(r.Events);
        var kf = Assert.Single(r.Findings, f => f.Area == "Keyframes");
        Assert.Equal(0, kf.Level);
        Assert.Contains("every 2.0 s", kf.Text, StringComparison.Ordinal);
        // a 10.4 s gap (x264's default keyint at 23.976) is normal
        Assert.Empty(ToolDetectors.Stream(Packets(60, i => (50_000, i % 250 == 0 ? "" : ", F=0x0")), 10, 70, whole: true).Events);
        var br = Assert.Single(r.Findings, f => f.Area == "Video bitrate");
        Assert.Contains("average 9.6 Mbps", br.Text, StringComparison.Ordinal);
        Assert.Single(r.Charts);
    }

    [Fact]
    public void CorruptPacketsKeyframeGapsAndCollapses()
    {
        var r = ToolDetectors.Stream(Packets(60, i =>
            i is 300 or 301 ? (50_000, ", F=0x2")                        // corrupt at 22.5 s
            : i is >= 960 and < 984 ? (2_000, ", F=0x0")                  // 40 s: a second with almost no data
            : (50_000, i % 48 == 0 && (i < 480 || i >= 960) ? "" : ", F=0x0")), // no keyframe between 18 s and 42 s
            10, 70, whole: true);
        var c = Assert.Single(r.Events, e => e.Kind == "Corrupt packet");
        Assert.Equal(2, c.Level);
        Assert.Equal(2, c.Count);
        Assert.Equal(22.5, c.Time, 2);
        var gap = Assert.Single(r.Events, e => e.Kind == "Keyframe gap");
        Assert.Equal(24, gap.Length, 1); // last keyframe at 18 s; 40 s is the starved second, so the next is at 42 s
        Assert.Contains(r.Findings, f => f.Area == "Keyframes" && f.Level == 1);
        var dip = Assert.Single(r.Events, e => e.Kind == "Bitrate collapse");
        Assert.Equal(50, dip.Time, 1);
    }

    // ---------- audio channels ----------

    private static AudioWindows Surround(Action<short[], int> fault) => Sound(3, fault, channels: 6);

    private static void Set(short[] s, int ch, int c, Func<int, short> value)
    {
        for (var i = 0; i < s.Length / ch; i++)
            s[i * ch + c] = value(i);
    }

    [Fact]
    public void HealthyChannelsHaveATableOnly()
    {
        var r = ToolDetectors.AudioChannels(Surround((_, _) => { }), "audio 1", Surround51);
        Assert.Empty(r.Findings);
        var t = Assert.Single(r.Tables);
        Assert.Equal(6, t.Rows.Count);
        Assert.Equal("L", t.Rows[0][0]);
    }

    [Fact]
    public void SilentChannels()
    {
        var r = ToolDetectors.AudioChannels(Surround((s, ch) =>
        {
            Set(s, ch, 2, _ => 0);
            Set(s, ch, 3, _ => 0);
        }), "audio 1", Surround51);
        Assert.Contains(r.Findings, f => f.Level == 1 && f.Text.Contains("channel C is silent", StringComparison.Ordinal));
        Assert.Contains(r.Findings, f => f.Level == 0 && f.Text.Contains("LFE", StringComparison.Ordinal));
    }

    [Fact]
    public void InvertedAndIdenticalFronts()
    {
        var inverted = ToolDetectors.AudioChannels(Surround((s, ch) => Set(s, ch, 1, i => (short)-s[i * ch])), "audio 1", Surround51);
        Assert.Contains(inverted.Findings, f => f.Level == 1 && f.Text.Contains("out of phase", StringComparison.Ordinal));
        var mono = ToolDetectors.AudioChannels(Sound(3, (s, ch) => Set(s, ch, 1, i => s[i * ch]), channels: 2), "audio 1", ["L", "R"]);
        Assert.Contains(mono.Findings, f => f.Level == 0 && f.Text.Contains("mono presented as stereo", StringComparison.Ordinal));
    }

    [Fact]
    public void CopiedSurroundsAndDcOffset()
    {
        var r = ToolDetectors.AudioChannels(Surround((s, ch) =>
        {
            Set(s, ch, 4, i => s[i * ch]);
            Set(s, ch, 5, i => s[i * ch + 1]);
            Set(s, ch, 2, i => (short)(s[i * ch + 2] / 2 + 1500));
        }), "audio 1", Surround51);
        Assert.Contains(r.Findings, f => f.Text.Contains("copies of the front channels", StringComparison.Ordinal));
        Assert.Contains(r.Findings, f => f.Level == 1 && f.Text.Contains("channel C has a DC offset", StringComparison.Ordinal));
    }

    // ---------- black & silence ----------

    [Fact]
    public void BlackStretches()
    {
        // starts with 1 s of black; 3 s of black at frame 300, 6 s at frame 600
        var d = Build(1000, i => i < 24 || i is >= 300 and < 372 || i is >= 600 and < 744 ? Black() : null);
        var r = ToolDetectors.BlackAndSilence(d, Fps, [], 600, 600 + 1000 / Fps, whole: true);
        Assert.Contains(r.Findings, f => f.Text.Contains("starts with 1.0 s of black", StringComparison.Ordinal));
        Assert.Equal(2, r.Events.Count);
        Assert.Equal(0, r.Events[0].Level);
        Assert.Equal(1, r.Events[1].Level);
    }

    [Fact]
    public void TrackSilentWhileTheOtherPlays()
    {
        var a = Sound(10, (s, ch) => Set(s, ch, 0, i => i is >= 4 * 48000 and < 7 * 48000 ? (short)0 : s[i * ch]), channels: 1);
        var b = Sound(10, channels: 1);
        var r = ToolDetectors.BlackAndSilence(null, Fps, [("audio 1", a), ("audio 2", b)], 0, 10, whole: true);
        var e = Assert.Single(r.Events);
        Assert.Equal("Silence", e.Kind);
        Assert.Equal("audio 1", e.Stream);
        Assert.Equal(2, e.Level);
        Assert.Equal(4, e.Time, 1);
    }

    // ---------- tools ----------

    [Theory]
    [InlineData("Repeated frame", "video", AnalyseTools.Dupes)]
    [InlineData("Green blocks", "video", AnalyseTools.Picture)]
    [InlineData("Decode error", "video", AnalyseTools.Video)]
    [InlineData("Container", "container", AnalyseTools.Video)]
    [InlineData("Click", "audio 1 (TrueHD 7.1)", AnalyseTools.Audio)]
    [InlineData("Decode error", "audio 2 (DD 5.1)", AnalyseTools.Audio)]
    [InlineData("Silence", "audio 1", AnalyseTools.Black)]
    [InlineData("Combing", "video", AnalyseTools.Interlace)]
    [InlineData("Bitrate collapse", "video", AnalyseTools.Bitrate)]
    public void EventsBelongToTheirTool(string kind, string stream, string tool) =>
        Assert.Equal(tool, AnalyseTools.ToolOf(new GlitchEvent { Kind = kind, Stream = stream }));
}
