using Ces.Analysis;
using Xunit;
using static Ces.Tests.GlitchFixtures;

namespace Ces.Tests;

/// <summary>Whole titles are read as parts at the same time and joined: the join must equal one read.</summary>
public class AnalysePartsTests
{
    [Fact]
    public void PartsSplitLongWholeTitlesOnly()
    {
        Assert.Single(GlitchScanner.Parts(split: true, 0, 300, gpu: false));    // short title: one part
        Assert.Single(GlitchScanner.Parts(split: false, 0, 8560, gpu: true));   // around a time: one part
        var cpu = GlitchScanner.Parts(split: true, 0, 8560, gpu: false);
        Assert.Equal([(0.0, 4280.0), (4280.0, 8560.0)], cpu);
        var gpu = GlitchScanner.Parts(split: true, 0, 8559.4, gpu: true);
        Assert.Equal(3, gpu.Count);
        Assert.Equal(0, gpu[0].From);
        Assert.Equal(8559.4, gpu[^1].To);
        for (var k = 1; k < gpu.Count; k++)
        {
            Assert.Equal(gpu[k - 1].To, gpu[k].From); // no gap, no overlap
            Assert.Equal(Math.Round(gpu[k].From), gpu[k].From); // cuts on whole seconds (whole audio windows)
        }
    }

    [Fact]
    public void OverlappingFramePartsJoinLikeOneRead()
    {
        // frames 0..299 in one read, against 0..169 and 130..299 read separately and cut at frame 150
        byte[]? Special(int i) => i == 150 ? Other(i) : i is 151 or 152 ? Frame(151) : null; // events right at the cut
        var one = Build(300, Special);
        var a = Build(170, Special);
        var b = new FrameData();
        for (var i = 130; i < 300; i++)
        {
            b.Add(Special(i) ?? Frame(i));
            b.Times.Add(600 + i / Fps);
        }
        b.Finish();
        var joined = new FrameData();
        joined.AppendRange(a, 0, 150);
        joined.AppendRange(b, 20, b.Count);
        Assert.Equal(one.Count, joined.Count);
        Assert.Equal(one.Times, joined.Times);
        Assert.Equal(one.Mean, joined.Mean);
        Assert.Equal(one.Diff, joined.Diff);
        Assert.Equal(one.Skip, joined.Skip);
        Assert.Equal(one.Blend, joined.Blend);
        Assert.Equal(one.BandDiff, joined.BandDiff);
        Assert.Equal(one.BandSkip, joined.BandSkip);
        Assert.Equal(one.Green, joined.Green);
        var (e1, _) = GlitchDetector.Video(one, Fps);
        var (e2, _) = GlitchDetector.Video(joined, Fps);
        Assert.Equal(e1.Select(e => (e.Kind, e.Time)), e2.Select(e => (e.Kind, e.Time)));
    }

    [Fact]
    public void AudioPartsJoinLikeOneRead()
    {
        var one = Sound(4, channels: 6);
        var a = Sound(2, channels: 6);
        var b = Sound(2, channels: 6); // same tone: continues where a stops only in level terms, which is what the sums need
        a.Append(b);
        Assert.Equal(one.Windows, a.Windows);
        Assert.Equal(one.Samples, a.Samples);
        for (var c = 0; c < 6; c++)
            Assert.Equal(one.ChannelDb(c), a.ChannelDb(c), 3);
        Assert.Equal(one.Correlation(0, 1), a.Correlation(0, 1), 3);
        Assert.Throws<ArgumentException>(() => a.Append(Sound(1, channels: 2)));
    }

    [Fact]
    public void SamplesAndPacketsAreCutByTime()
    {
        var p = new PictureSamples();
        for (var i = 0; i < 10; i++)
        {
            p.AddLine($"frame:{i} pts:{i} pts_time:{i}", t => 100 + t);
            p.AddLine("lavfi.signalstats.YAVG=50", t => t);
        }
        p.Progressive = 7;
        var joined = new PictureSamples();
        joined.AppendRange(p, double.NegativeInfinity, 105);
        joined.AppendRange(p, 105, double.PositiveInfinity);
        Assert.Equal(p.Times, joined.Times);
        Assert.Equal(14, joined.Progressive); // counts add up (each part counts its own frames)

        var pk = new PacketData();
        pk.AddLine("#tb 0: 1/1000", 0);
        for (var i = 0; i < 48; i++)
            pk.AddLine($"0, {i * 42}, {i * 42}, 42, 1000, 0x1{(i % 24 == 0 ? "" : ", F=0x0")}", 10);
        var cut = new PacketData();
        cut.AppendRange(pk, 11, double.PositiveInfinity);
        Assert.All(cut.Pts, t => Assert.True(t >= 11));
        Assert.Equal(pk.Pts.Count(t => t >= 11), cut.Count);
    }

    [Fact]
    public void PacketJoin_WithBFrames_KeepsDecodeOrder()
    {
        // decode order I0 P3 B1 B2 P6 B4 B5 …, 40 ms frames, decode time one frame ahead of the first shown frame
        int[] group = [3, 1, 2];
        var pk = new PacketData();
        pk.AddLine("#tb 0: 1/1000", 0);
        for (var i = 0; i < 61; i++)
        {
            var pts = i == 0 ? 0 : (i - 1) / 3 * 3 + group[(i - 1) % 3];
            pk.AddLine($"0, {(i - 1) * 40}, {pts * 40}, 40, 1000, 0x1{(i == 0 ? "" : ", F=0x0")}", 0);
        }
        // two parts that both read the packets around the cut, joined there (cut falls between P9 and B7/B8)
        var joined = new PacketData();
        joined.AppendRange(pk, double.NegativeInfinity, 0.3);
        joined.AppendRange(pk, 0.3, double.PositiveInfinity);
        Assert.Equal(pk.Count, joined.Count);
        for (var i = 1; i < joined.Count; i++)
            Assert.True(joined.Dts[i] > joined.Dts[i - 1], $"decode time goes back at packet {i}");
    }
}
