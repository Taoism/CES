using Ces.Analysis;

namespace Ces.Tests;

/// <summary>Synthetic frames and sound for the Analyse tests.</summary>
internal static class GlitchFixtures
{
    internal const double Fps = 24000 / 1001.0;

    /// <summary>A textured picture panned by <paramref name="shift"/> pixels, at brightness offset <paramref name="light"/>.</summary>
    internal static byte[] Frame(int shift, int light = 0, double phase = 1)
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
    internal static byte[] Other(int shift) => Frame(shift, 0, 1 + Math.PI);

    internal static byte[] Black()
    {
        var f = new byte[FrameData.FrameBytes];
        Array.Fill(f, (byte)16, 0, FrameData.W * FrameData.H);
        Array.Fill(f, (byte)128, FrameData.W * FrameData.H, FrameData.FrameBytes - FrameData.W * FrameData.H);
        return f;
    }

    /// <summary><paramref name="count"/> frames of a slow pan (1 px a frame), with <paramref name="special"/> frames swapped in.</summary>
    internal static FrameData Build(int count, Func<int, byte[]?> special, double startTime = 600)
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


    internal static AudioWindows Sound(double seconds, Action<short[], int>? fault = null, int channels = 2, double freq = 440)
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
}
