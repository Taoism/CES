using Ces.Analysis;
using Ces.Model;

namespace Ces.Tests;

/// <summary>Playback check (Analyse tab): synthetic pictures and sound with known faults, and harmless look-alikes.</summary>
public sealed class GlitchTests
{
    private const double Fps = 24000 / 1001.0;

    /// <summary>A textured picture panned by <paramref name="shift"/> pixels, at brightness offset <paramref name="light"/>.</summary>
    private static byte[] Frame(int shift, int light = 0, double phase = 1)
    {
        var f = new byte[FrameData.FrameBytes];
        for (var y = 0; y < FrameData.H; y++)
        {
            for (var x = 0; x < FrameData.W; x++)
            {
                var v = 110 + 50 * Math.Sin((x + shift) * 0.35 + phase) * Math.Cos(y * 0.3 + 0.5);
                f[y * FrameData.W + x] = (byte)Math.Clamp(v + light, 16, 235);
            }
        }
        for (var i = FrameData.W * FrameData.H; i < f.Length; i++)
            f[i] = 128;
        return f;
    }

    /// <summary>The same texture in opposite phase: another picture with the same brightness.</summary>
    private static byte[] Other(int shift) => Frame(shift, 0, 1 + Math.PI);

    private static byte[] Black()
    {
        var f = new byte[FrameData.FrameBytes];
        Array.Fill(f, (byte)16, 0, FrameData.W * FrameData.H);
        Array.Fill(f, (byte)128, FrameData.W * FrameData.H, FrameData.FrameBytes - FrameData.W * FrameData.H);
        return f;
    }

    /// <summary><paramref name="count"/> frames of a slow pan (1 px a frame), with <paramref name="special"/> frames swapped in.</summary>
    private static FrameData Build(int count, Func<int, byte[]?> special, double startTime = 600)
    {
        var d = new FrameData();
        for (var i = 0; i < count; i++)
        {
            d.Add(special(i) ?? Frame(i));
            d.Times.Add(startTime + i / Fps);
        }
        d.Finish();
        return d;
    }

    private static List<GlitchEvent> Events(FrameData d) => GlitchDetector.Video(d, Fps, null, 7200).Events;

    [Fact]
    public void CleanPanHasNoEvents()
    {
        var (events, findings) = GlitchDetector.Video(Build(200, _ => null), Fps, null, 7200);
        Assert.Empty(events);
        Assert.Empty(findings);
    }

    [Fact]
    public void ForeignFrameIsWorthALook()
    {
        var e = Assert.Single(Events(Build(200, i => i == 100 ? Other(i) : null)));
        Assert.Equal("Odd frame", e.Kind);
        Assert.Equal(1, e.Level);
        Assert.Equal(600 + 100 / Fps, e.Time, 3);
    }

    [Fact]
    public void BackAndForthCutsAreAnEditingEffect()
    {
        var e = Assert.Single(Events(Build(200, i => i is 100 or 102 or 104 ? Other(i) : null)));
        Assert.Equal("Rapid cutting", e.Kind);
        Assert.Equal(0, e.Level);
    }

    [Fact]
    public void StrobeIsHarmless()
    {
        // eight frames alternating dark / bright while the picture keeps moving
        var e = Assert.Single(Events(Build(200, i => i is >= 100 and < 108 ? Frame(i, i % 2 == 0 ? -90 : 90) : null)));
        Assert.Equal("Flashing light", e.Kind);
        Assert.Equal(0, e.Level);
    }

    [Fact]
    public void SingleFlashIsHarmless()
    {
        var e = Assert.Single(Events(Build(200, i => i == 120 ? Frame(i, 100) : null)));
        Assert.Equal("Flash frame", e.Kind);
        Assert.Equal(0, e.Level);
    }

    [Fact]
    public void RepeatedAndFrozenFramesInMotion()
    {
        // frame 50 repeats 49; frames 120..124 repeat 119
        var events = Events(Build(200, i => i == 50 ? Frame(49) : i is >= 120 and <= 124 ? Frame(119) : null));
        Assert.Equal(2, events.Count);
        Assert.Equal("Repeated frame", events[0].Kind);
        Assert.Equal(1, events[0].Level);
        Assert.Equal("Frozen picture", events[1].Kind);
        Assert.Equal(2, events[1].Level);
        Assert.Equal(5, events[1].Count);
    }

    [Fact]
    public void StillBetweenTwoCutsIsHarmless()
    {
        // shot A, then 30 frames of one still picture, then shot B
        var events = Events(Build(200, i => i is >= 100 and < 130 ? Other(1000) : i >= 130 ? Frame(i, 60) : null));
        var e = Assert.Single(events);
        Assert.Equal("Still picture", e.Kind);
        Assert.Equal(0, e.Level);
        Assert.Equal(30, e.Count);
    }

    [Fact]
    public void HeldDarkGreyBetweenFadesIsNotFrozen()
    {
        // a fade to a flat dark grey (just above black), held 2 s, then a fade back in
        static byte[] Grey(int level)
        {
            var f = new byte[FrameData.FrameBytes];
            Array.Fill(f, (byte)level, 0, FrameData.W * FrameData.H);
            Array.Fill(f, (byte)128, FrameData.W * FrameData.H, FrameData.FrameBytes - FrameData.W * FrameData.H);
            return f;
        }
        var events = Events(Build(300, i => i is >= 100 and < 150 ? Grey(21) : null));
        Assert.DoesNotContain(events, e => e.Kind is "Frozen picture" or "Repeated frame");
    }

    [Fact]
    public void RegularRepeatsAreOneFinding()
    {
        // every 25th frame repeated: a 24 → 25 style conversion
        var (events, findings) = GlitchDetector.Video(Build(500, i => i % 25 == 0 && i > 0 ? Frame(i - 1) : null), Fps, null, 7200);
        Assert.Empty(events);
        Assert.Contains(findings, f => f.Area == "Repeated frames" && f.Text.Contains("frame-rate conversion", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingFramesFromTimestamps()
    {
        var d = new FrameData();
        for (var i = 0; i < 100; i++)
        {
            d.Add(Frame(i < 60 ? i : i + 6));
            // six frames missing after frame 59
            d.Times.Add(600 + (i < 60 ? i : i + 6) / Fps);
        }
        d.Finish();
        var e = Assert.Single(Events(d), x => x.Kind == "Missing frames");
        Assert.Equal(6, e.Count);
        Assert.Equal(2, e.Level);
    }

    [Fact]
    public void GreenBlocks()
    {
        static byte[] Green(int i)
        {
            var f = Frame(i);
            // bottom half: zeroed picture data (Y = U = V = 0)
            for (var y = FrameData.H / 2; y < FrameData.H; y++)
                Array.Clear(f, y * FrameData.W, FrameData.W);
            var ys = FrameData.W * FrameData.H;
            for (var y = FrameData.H / 4; y < FrameData.H / 2; y++)
            {
                Array.Clear(f, ys + y * (FrameData.W / 2), FrameData.W / 2);
                Array.Clear(f, ys + ys / 4 + y * (FrameData.W / 2), FrameData.W / 2);
            }
            return f;
        }
        var g = Assert.Single(Events(Build(200, i => i is 60 or 61 ? Green(i) : null)), e => e.Kind == "Green blocks");
        Assert.Equal(2, g.Count);
        Assert.Equal(2, g.Level);
    }

    [Fact]
    public void LoneBlackFrameIsWorthALookButBlinkingIsAnEffect()
    {
        var lone = Assert.Single(Events(Build(200, i => i == 150 ? Black() : null)));
        Assert.Equal("Black flash", lone.Kind);
        Assert.Equal(1, lone.Level);
        Assert.Equal(600 + 150 / Fps, lone.Time, 3);

        // black every 4th frame for a second, the picture still moving in between
        var blink = Assert.Single(Events(Build(200, i => i is >= 100 and < 124 && i % 4 == 0 ? Black() : null)));
        Assert.Equal("Black flashes", blink.Kind);
        Assert.Equal(0, blink.Level);
        Assert.Equal(6, blink.Count);
    }

    // ---------- audio ----------

    private static AudioWindows Sound(double seconds, Action<short[], int>? fault = null, int channels = 2, double freq = 440)
    {
        const int rate = 48000;
        var n = (int)(seconds * rate);
        var s = new short[n * channels];
        for (var i = 0; i < n; i++)
        {
            for (var c = 0; c < channels; c++)
                s[i * channels + c] = (short)(8000 * Math.Sin(2 * Math.PI * freq * i / rate + c));
        }
        fault?.Invoke(s, channels);
        var a = new AudioWindows { Channels = channels, Rate = rate };
        var bytes = new byte[s.Length * 2];
        Buffer.BlockCopy(s, 0, bytes, 0, bytes.Length);
        // odd chunk sizes: frames split across writes must carry over
        for (var p = 0; p < bytes.Length; p += 4093)
            a.Add(bytes.AsSpan(p, Math.Min(4093, bytes.Length - p)));
        a.Finish();
        return a;
    }

    [Fact]
    public void CleanToneHasNoAudioEvents()
    {
        var (events, _) = GlitchDetector.Audio(Sound(5), "audio 1");
        Assert.Empty(events);
    }

    [Fact]
    public void DropoutToSilence()
    {
        // 60 ms of exact zeros in both channels at 2.0 s
        var a = Sound(5, (s, ch) => Array.Clear(s, 96000 * ch, 2880 * ch));
        var (events, _) = GlitchDetector.Audio(a, "audio 1");
        var e = Assert.Single(events);
        Assert.Equal("Audio dropout", e.Kind);
        Assert.Equal(2, e.Level);
        Assert.InRange(e.Time, 1.97, 2.03);
        Assert.Contains("all channels", e.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ClickInOneChannel()
    {
        // a low hum with one full-scale spike in channel 2
        var a = Sound(4, (s, ch) => s[100000 * ch + 1] = 30000, freq: 60);
        var (events, _) = GlitchDetector.Audio(a, "audio 1", ["L", "R"]);
        var e = Assert.Single(events);
        Assert.Equal("Click", e.Kind);
        Assert.Contains("channel R", e.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ClicksOnABeatInEveryTrackAreMusic()
    {
        var events = new List<GlitchEvent>();
        foreach (var track in new[] { "audio 1 (TrueHD 7.1)", "audio 2 (DD 5.1)" })
        {
            for (var k = 0; k < 10; k++)
                events.Add(new GlitchEvent { Time = 100 + k * 0.54 + (k % 3 == 0 ? 0.02 : 0), Stream = track, Kind = "Click", Level = 1, Text = "click" });
        }
        // one click that only one track has, far from the beat
        events.Add(new GlitchEvent { Time = 300, Stream = "audio 2 (DD 5.1)", Kind = "Click", Level = 1, Text = "click" });
        var r = GlitchDetector.Reconcile(events);
        Assert.Equal(3, r.Count);
        Assert.All(r.Where(e => e.Time < 200), e =>
        {
            Assert.Equal(0, e.Level);
            Assert.Contains("steady beat", e.Text, StringComparison.Ordinal);
        });
        Assert.Equal(1, r.Single(e => e.Time >= 200).Level);
    }

    [Fact]
    public void SameDropoutInEveryTrackIsInTheRecording()
    {
        var events = new List<GlitchEvent>
        {
            new() { Time = 50.00, Length = 0.04, Stream = "audio 1", Kind = "Audio dropout", Level = 2, Text = "x" },
            new() { Time = 50.02, Length = 0.04, Stream = "audio 2", Kind = "Audio dropout", Level = 2, Text = "x" },
            new() { Time = 80.00, Length = 0.04, Stream = "audio 1", Kind = "Audio dropout", Level = 2, Text = "x" },
        };
        var r = GlitchDetector.Reconcile(events);
        Assert.Equal(0, r[0].Level);
        Assert.Equal(0, r[1].Level);
        Assert.Equal(2, r[2].Level);
    }

    // ---------- ffmpeg messages ----------

    private static MediaInfoSummary Info()
    {
        var m = new MediaInfoSummary();
        m.Streams.Add(new StreamInfo { Index = 0, Kind = StreamKind.Video, Codec = "h264" });
        m.Streams.Add(new StreamInfo { Index = 1, Kind = StreamKind.Audio, Codec = "truehd", Channels = 8 });
        m.Streams.Add(new StreamInfo { Index = 2, Kind = StreamKind.Audio, Codec = "ac3", Channels = 6 });
        return m;
    }

    [Theory]
    [InlineData("[h264 @ 000001c0de] [error] error while decoding MB 45 30, bytestream -5", "video", "Decode error")]
    [InlineData("[aist#0:2/ac3 @ 000001c0de] [error] Error submitting packet to decoder: Invalid data found when processing input", "audio 2 (DD 5.1)", "Decode error")]
    [InlineData("[in#0/matroska,webm @ 0000024] [warning] File is broken, keyframes not correctly marked!", "container", "Container")]
    [InlineData("[truehd @ 0000024] [error] restart header checksum mismatch", "audio 1 (TrueHD 7.1)", "Decode error")]
    public void DecoderMessages(string line, string stream, string kind)
    {
        var e = GlitchScanner.Message(line, Info(), 12.5);
        Assert.NotNull(e);
        Assert.Equal(stream, e.Stream);
        Assert.Equal(kind, e.Kind);
        Assert.True(e.Approximate);
        Assert.Equal(12.5, e.Time);
    }

    [Theory]
    [InlineData("[Parsed_showinfo_2 @ 0000] [info] n:   0 pts:      0 pts_time:0")]
    [InlineData("[out#0/rawvideo @ 0000] [warning] Application provided invalid, non monotonically increasing dts to muxer")]
    [InlineData("[h264 @ 0000] [info] something harmless")]
    [InlineData("[aist#0:1/truehd @ 0000] [warning] Guessed Channel Layout: 7.1")]
    public void IgnoredMessages(string line) => Assert.Null(GlitchScanner.Message(line, Info(), 0));

    [Fact]
    public void RepeatedMessagesMerge()
    {
        var raw = Enumerable.Range(0, 5).Select(i => new GlitchEvent { Time = 10 + i * 0.1, Stream = "video", Kind = "Decode error", Level = 2, Text = $"error while decoding MB {i} 30, bytestream -{i + 1}" })
            .Append(new GlitchEvent { Time = 40, Stream = "video", Kind = "Decode error", Level = 2, Text = "error while decoding MB 1 2, bytestream -3" });
        var m = GlitchDetector.MergeMessages(raw);
        Assert.Equal(2, m.Count);
        Assert.Equal(5, m[0].Count);
        Assert.Equal(1, m[1].Count);
    }
}
