using System.Globalization;

namespace Ces.Analysis;

/// <summary>The tools of Analyse mode: each looks at one kind of trouble, all from the same read of the title.</summary>
public static class AnalyseTools
{
    public const string Overview = "overview";
    public const string Dupes = "dupes";
    public const string Picture = "picture";
    public const string Video = "video";
    public const string Audio = "audio";
    public const string Black = "black";
    public const string Interlace = "interlace";
    public const string Bitrate = "bitrate";

    /// <summary>Id, tab name, one line on what the tool checks.</summary>
    public static readonly IReadOnlyList<(string Id, string Name, string About)> All =
    [
        (Overview, "Overview", "Everything at a glance: the worst places of every tool."),
        (Dupes, "Duped frames", "Repeated, frozen, dropped and blended frames, and the pattern of a frame-rate conversion."),
        (Picture, "Bad picture", "What you see: damaged, odd and green frames, macroblocking, softness, black and white levels, black bars."),
        (Video, "Bad video", "The video stream itself: decoder and container errors, timestamps, keyframes, packets marked corrupt."),
        (Audio, "Bad audio", "Dropouts, gaps, clicks and clipping, and every channel: silent, phase-inverted, fake stereo or surround, DC offset."),
        (Black, "Black & silence", "Black picture and silent sound: stretches in the middle, and at the start and end."),
        (Interlace, "Interlacing", "Progressive, interlaced or telecined, and combing that players will show."),
        (Bitrate, "Bitrate", "Video bitrate second by second: average, peaks and sudden collapses."),
    ];

    public static string NameOf(string tool) => All.FirstOrDefault(t => t.Id == tool).Name ?? tool;

    /// <summary>The tool an event belongs to.</summary>
    public static string ToolOf(GlitchEvent e) => e.Kind switch
    {
        "Repeated frame" or "Frozen picture" or "Missing frames" or "Still picture" or "Blended frames" => Dupes,
        "Odd frame" or "Damaged frame" or "Flash frame" or "Partial flash" or "Flashing light" or "Rapid cutting" or "Green blocks"
            or "Black flash" or "Black flashes" or "Macroblocking" or "Soft picture" or "Black bars change" => Picture,
        "Black stretch" or "Silence" => Black,
        "Combing" => Interlace,
        "Bitrate collapse" => Bitrate,
        _ => e.Stream.StartsWith("audio", StringComparison.Ordinal) ? Audio : Video,
    };
}

/// <summary>A finding of one tool.</summary>
public sealed class ToolFinding
{
    public string Tool { get; set; } = "";
    public string Area { get; set; } = "";
    public int Level { get; set; }
    public string Text { get; set; } = "";

    public static ToolFinding Of(string tool, Finding f) => new() { Tool = tool, Area = f.Area, Level = f.Level, Text = f.Text };
}

/// <summary>A chart of one tool: lines over title time.</summary>
public sealed class AnalyseChart
{
    public string Tool { get; set; } = "";
    public string Title { get; set; } = "";
    public List<AnalyseLine> Lines { get; set; } = [];
}

public sealed class AnalyseLine
{
    public string Name { get; set; } = "";
    public List<double> X { get; set; } = [];
    public List<double> Y { get; set; } = [];
}

/// <summary>A small table of one tool (per-channel levels and the like).</summary>
public sealed class AnalyseTable
{
    public string Tool { get; set; } = "";
    public string Title { get; set; } = "";
    public List<string> Columns { get; set; } = [];
    public List<List<string>> Rows { get; set; } = [];
}

/// <summary>
/// Full-size picture statistics of sampled frames, read from ffmpeg's metadata print (signalstats, cropdetect,
/// blockdetect, blurdetect, idet), plus idet's counts over every frame.
/// </summary>
public sealed class PictureSamples
{
    public List<double> Times { get; } = [];
    public List<float> YMin { get; } = [];
    public List<float> YLow { get; } = [];
    public List<float> YAvg { get; } = [];
    public List<float> YHigh { get; } = [];
    public List<float> YMax { get; } = [];
    public List<float> Sat { get; } = [];
    public List<float> Block { get; } = [];
    public List<float> Blur { get; } = [];

    /// <summary>Picture area found by cropdetect: x, y, width, height (0 when not reported).</summary>
    public List<(int X, int Y, int W, int H)> Crop { get; } = [];

    /// <summary>idet's single-frame verdict for the sample: 'p' progressive, 't' top field first, 'b' bottom, 'u' undetermined.</summary>
    public List<char> Field { get; } = [];

    /// <summary>idet over every frame (not only the samples).</summary>
    public long Progressive { get; set; }
    public long Tff { get; set; }
    public long Bff { get; set; }
    public long Undetermined { get; set; }
    public long RepeatedTop { get; set; }
    public long RepeatedBottom { get; set; }
    public long RepeatedNeither { get; set; }

    public int Count => Times.Count;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Appends the samples of <paramref name="src"/> taken from <paramref name="from"/> up to (not including) <paramref name="to"/> title seconds, and adds its idet counts.</summary>
    public void AppendRange(PictureSamples src, double from, double to)
    {
        for (var i = 0; i < src.Count; i++)
        {
            if (src.Times[i] < from || src.Times[i] >= to)
                continue;
            Times.Add(src.Times[i]);
            YMin.Add(src.YMin[i]);
            YLow.Add(src.YLow[i]);
            YAvg.Add(src.YAvg[i]);
            YHigh.Add(src.YHigh[i]);
            YMax.Add(src.YMax[i]);
            Sat.Add(src.Sat[i]);
            Block.Add(src.Block[i]);
            Blur.Add(src.Blur[i]);
            Crop.Add(src.Crop[i]);
            Field.Add(src.Field[i]);
        }
        Progressive += src.Progressive;
        Tff += src.Tff;
        Bff += src.Bff;
        Undetermined += src.Undetermined;
        RepeatedTop += src.RepeatedTop;
        RepeatedBottom += src.RepeatedBottom;
        RepeatedNeither += src.RepeatedNeither;
    }

    /// <summary>
    /// One line of ffmpeg's metadata print (without the log prefix): "frame:12 pts:… pts_time:4.5" starts a sample,
    /// "lavfi.key=value" fills it. <paramref name="toTitle"/> turns the filter's pts_time into title time.
    /// </summary>
    public void AddLine(string text, Func<double, double> toTitle)
    {
        if (text.StartsWith("frame:", StringComparison.Ordinal))
        {
            var p = text.IndexOf("pts_time:", StringComparison.Ordinal);
            if (p < 0 || !double.TryParse(text.AsSpan(p + 9).Trim(), NumberStyles.Float, Inv, out var t))
                return;
            Times.Add(toTitle(t));
            foreach (var l in new[] { YMin, YLow, YAvg, YHigh, YMax, Sat, Block, Blur })
                l.Add(float.NaN);
            Crop.Add((0, 0, 0, 0));
            Field.Add('u');
            return;
        }
        if (Count == 0 || !text.StartsWith("lavfi.", StringComparison.Ordinal))
            return;
        var eq = text.IndexOf('=');
        if (eq < 0)
            return;
        var key = text[6..eq];
        var value = text[(eq + 1)..].Trim();
        var i = Count - 1;
        if (key == "idet.single.current_frame")
        {
            Field[i] = value switch
            {
                "progressive" => 'p',
                "tff" => 't',
                "bff" => 'b',
                _ => 'u',
            };
            return;
        }
        if (key.StartsWith("idet.", StringComparison.Ordinal))
        {
            // running counts over every frame so far: the last sample's values are the totals
            if (!double.TryParse(value, NumberStyles.Float, Inv, out var count))
                return;
            var n = (long)Math.Round(count);
            switch (key)
            {
                case "idet.single.progressive": Progressive = Math.Max(Progressive, n); break;
                case "idet.single.tff": Tff = Math.Max(Tff, n); break;
                case "idet.single.bff": Bff = Math.Max(Bff, n); break;
                case "idet.single.undetermined": Undetermined = Math.Max(Undetermined, n); break;
                case "idet.repeated.top": RepeatedTop = Math.Max(RepeatedTop, n); break;
                case "idet.repeated.bottom": RepeatedBottom = Math.Max(RepeatedBottom, n); break;
                case "idet.repeated.neither": RepeatedNeither = Math.Max(RepeatedNeither, n); break;
            }
            return;
        }
        if (!float.TryParse(value, NumberStyles.Float, Inv, out var v))
            return;
        switch (key)
        {
            case "signalstats.YMIN": YMin[i] = v; break;
            case "signalstats.YLOW": YLow[i] = v; break;
            case "signalstats.YAVG": YAvg[i] = v; break;
            case "signalstats.YHIGH": YHigh[i] = v; break;
            case "signalstats.YMAX": YMax[i] = v; break;
            case "signalstats.SATAVG": Sat[i] = v; break;
            case "block": Block[i] = v; break;
            case "blur": Blur[i] = v; break;
            case "cropdetect.x": Crop[i] = Crop[i] with { X = (int)v }; break;
            case "cropdetect.y": Crop[i] = Crop[i] with { Y = (int)v }; break;
            case "cropdetect.w": Crop[i] = Crop[i] with { W = (int)v }; break;
            case "cropdetect.h": Crop[i] = Crop[i] with { H = (int)v }; break;
        }
    }

    /// <summary>idet's own summary lines at the end ("Single frame detection: TFF: 0 BFF: 0 Progressive: 1234 Undetermined: 5").</summary>
    public void AddIdetSummary(string text)
    {
        static long Num(string s, string label)
        {
            var p = s.IndexOf(label + ":", StringComparison.Ordinal);
            if (p < 0)
                return 0;
            var rest = s[(p + label.Length + 1)..].TrimStart();
            var end = 0;
            while (end < rest.Length && char.IsDigit(rest[end]))
                end++;
            return end > 0 ? long.Parse(rest[..end], Inv) : 0;
        }
        if (text.StartsWith("Single frame detection:", StringComparison.Ordinal))
        {
            Tff = Math.Max(Tff, Num(text, "TFF"));
            Bff = Math.Max(Bff, Num(text, "BFF"));
            Progressive = Math.Max(Progressive, Num(text, "Progressive"));
            Undetermined = Math.Max(Undetermined, Num(text, "Undetermined"));
        }
        else if (text.StartsWith("Repeated Fields:", StringComparison.Ordinal))
        {
            RepeatedNeither = Math.Max(RepeatedNeither, Num(text, "Neither"));
            RepeatedTop = Math.Max(RepeatedTop, Num(text, "Top"));
            RepeatedBottom = Math.Max(RepeatedBottom, Num(text, "Bottom"));
        }
    }
}

/// <summary>The video stream's packets (ffmpeg's framecrc of a stream copy): timing, size, keyframe and corrupt flags.</summary>
public sealed class PacketData
{
    public List<double> Dts { get; } = [];
    public List<double> Pts { get; } = [];
    public List<int> Size { get; } = [];
    public List<bool> Key { get; } = [];
    public List<bool> Corrupt { get; } = [];
    public int Count => Size.Count;

    /// <summary>
    /// Appends the packets of <paramref name="src"/> decoded from <paramref name="from"/> up to (not including)
    /// <paramref name="to"/> title seconds. Cut by decode time, not presentation time: with B-frames a packet shown just
    /// before the cut can be decoded after one shown just after it, and a presentation-time cut would put the joined
    /// decode timestamps out of order (a false "jumps back" at every seam).
    /// </summary>
    public void AppendRange(PacketData src, double from, double to)
    {
        for (var i = 0; i < src.Count; i++)
        {
            if (src.Dts[i] < from || src.Dts[i] >= to)
                continue;
            Dts.Add(src.Dts[i]);
            Pts.Add(src.Pts[i]);
            Size.Add(src.Size[i]);
            Key.Add(src.Key[i]);
            Corrupt.Add(src.Corrupt[i]);
        }
    }

    private double _tb = 0.001;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// One framecrc line: "#tb 0: 1/1000" sets the time base, "0, dts, pts, duration, size, crc[, F=0x…]" adds a
    /// packet (no F = keyframe; F carries the packet flags: 1 key, 2 corrupt). Times are moved by <paramref name="offset"/>.
    /// </summary>
    public void AddLine(string line, double offset)
    {
        if (line.StartsWith("#tb 0:", StringComparison.Ordinal))
        {
            var parts = line[6..].Trim().Split('/');
            if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, Inv, out var num) && double.TryParse(parts[1], NumberStyles.Float, Inv, out var den) && den > 0)
                _tb = num / den;
            return;
        }
        if (line.Length == 0 || line[0] == '#')
            return;
        var f = line.Split(',');
        if (f.Length < 6 || f[0].Trim() != "0")
            return;
        if (!long.TryParse(f[1].Trim(), NumberStyles.Integer, Inv, out var dts) || !long.TryParse(f[2].Trim(), NumberStyles.Integer, Inv, out var pts)
            || !int.TryParse(f[4].Trim(), NumberStyles.Integer, Inv, out var size))
            return;
        var flags = 1;
        if (f.Length > 6 && f[6].Trim() is var fl && fl.StartsWith("F=0x", StringComparison.Ordinal))
            flags = int.Parse(fl[4..], NumberStyles.HexNumber, Inv);
        Dts.Add(offset + dts * _tb);
        Pts.Add(offset + pts * _tb);
        Size.Add(size);
        Key.Add((flags & 1) != 0);
        Corrupt.Add((flags & 2) != 0);
    }
}
