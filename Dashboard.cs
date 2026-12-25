using System.Globalization;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace PixelDash;

/// <summary>64×54-es képpuffer egyszerű rajzoló műveletekkel és GIF/PNG kimenettel.</summary>
public sealed class FrameBuffer
{
    public const int W = 64, H = 54;
    readonly Rgb24[] _px = new Rgb24[W * H];

    public void Set(int x, int y, Rgb24 c)
    {
        if ((uint)x < W && (uint)y < H) _px[y * W + x] = c;
    }

    public void FillRect(int x, int y, int w, int h, Rgb24 c)
    {
        for (int yy = y; yy < y + h; yy++)
            for (int xx = x; xx < x + w; xx++)
                Set(xx, yy, c);
    }

    Image<Rgb24> ToImage()
    {
        var img = new Image<Rgb24>(W, H);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                img[x, y] = _px[y * W + x];
        return img;
    }

    static readonly GifEncoder Gif = new()
    {
        // kevés, tiszta szín kell – dithering nélkül
        Quantizer = new WuQuantizer(new QuantizerOptions { Dither = null, MaxColors = 64 }),
    };

    /// <summary>Gyors kódolás az animált módokhoz (tized ezredmásodperces nagyságrend); veszteségmentes.</summary>
    public byte[] ToGifFast() => GifWriter.TryEncode(_px, W, H) ?? ToGif();

    public byte[] ToGif()
    {
        using var img = ToImage();
        using var ms = new MemoryStream();
        img.SaveAsGif(ms, Gif);
        return ms.ToArray();
    }

    /// <summary>Felnagyított WinForms bitmap az előnézeti ablakhoz (a pixelek között 1px rés, mint a LED-eken).</summary>
    public System.Drawing.Bitmap ToBitmap(int scale)
    {
        var bmp = new System.Drawing.Bitmap(W * scale, H * scale);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        g.Clear(System.Drawing.Color.FromArgb(12, 12, 12));
        int dot = Math.Max(1, scale - 1);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                var p = _px[y * W + x];
                if (p.R == 0 && p.G == 0 && p.B == 0) continue;
                using var b = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(p.R, p.G, p.B));
                g.FillRectangle(b, x * scale, y * scale, dot, dot);
            }
        return bmp;
    }

    public void SavePreviewPng(string path, int scale = 8)
    {
        using var img = ToImage();
        img.Mutate(c => c.Resize(W * scale, H * scale, KnownResamplers.NearestNeighbor));
        img.SaveAsPng(path);
    }
}

/// <summary>3×5-ös pixelfont – 64×54-en ez olvasható és éles.</summary>
public static class Font3x5
{
    static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['0'] = ["111", "101", "101", "101", "111"], ['1'] = ["010", "110", "010", "010", "111"],
        ['2'] = ["111", "001", "111", "100", "111"], ['3'] = ["111", "001", "111", "001", "111"],
        ['4'] = ["101", "101", "111", "001", "001"], ['5'] = ["111", "100", "111", "001", "111"],
        ['6'] = ["111", "100", "111", "101", "111"], ['7'] = ["111", "001", "010", "010", "010"],
        ['8'] = ["111", "101", "111", "101", "111"], ['9'] = ["111", "101", "111", "001", "111"],
        ['A'] = ["010", "101", "111", "101", "101"], ['B'] = ["110", "101", "110", "101", "110"],
        ['C'] = ["011", "100", "100", "100", "011"], ['D'] = ["110", "101", "101", "101", "110"],
        ['E'] = ["111", "100", "110", "100", "111"], ['F'] = ["111", "100", "110", "100", "100"],
        ['G'] = ["011", "100", "101", "101", "011"], ['H'] = ["101", "101", "111", "101", "101"],
        ['I'] = ["111", "010", "010", "010", "111"], ['J'] = ["001", "001", "001", "101", "010"],
        ['K'] = ["101", "101", "110", "101", "101"], ['L'] = ["100", "100", "100", "100", "111"],
        ['M'] = ["101", "111", "111", "101", "101"], ['N'] = ["110", "101", "101", "101", "101"],
        ['O'] = ["010", "101", "101", "101", "010"], ['P'] = ["110", "101", "110", "100", "100"],
        ['Q'] = ["010", "101", "101", "110", "011"], ['R'] = ["110", "101", "110", "101", "101"],
        ['S'] = ["011", "100", "010", "001", "110"], ['T'] = ["111", "010", "010", "010", "010"],
        ['U'] = ["101", "101", "101", "101", "111"], ['V'] = ["101", "101", "101", "101", "010"],
        ['W'] = ["101", "101", "111", "111", "101"], ['X'] = ["101", "101", "010", "101", "101"],
        ['Y'] = ["101", "101", "010", "010", "010"], ['Z'] = ["111", "001", "010", "100", "111"],
        [':'] = ["0", "1", "0", "1", "0"], ['.'] = ["0", "0", "0", "0", "1"],
        ['-'] = ["000", "000", "111", "000", "000"], ['%'] = ["101", "001", "010", "100", "101"],
        ['/'] = ["001", "001", "010", "100", "100"], [' '] = ["00", "00", "00", "00", "00"],
        ['°'] = ["11", "11", "00", "00", "00"],
        [','] = ["00", "00", "00", "01", "10"], ['\''] = ["1", "1", "0", "0", "0"],
        ['&'] = ["0100", "1010", "0101", "1010", "0101"], ['"'] = ["101", "101", "000", "000", "000"],
        ['!'] = ["1", "1", "1", "0", "1"], ['?'] = ["111", "001", "010", "000", "010"],
        ['('] = ["01", "10", "10", "10", "01"], [')'] = ["10", "01", "01", "01", "10"],
        ['['] = ["11", "10", "10", "10", "11"], [']'] = ["11", "01", "01", "01", "11"],
        ['+'] = ["000", "010", "111", "010", "000"], ['='] = ["000", "111", "000", "111", "000"],
        ['*'] = ["000", "101", "010", "101", "000"], ['#'] = ["101", "111", "101", "111", "101"],
        ['_'] = ["000", "000", "000", "000", "111"], [';'] = ["00", "01", "00", "01", "10"],
    };

    /// <summary>Ennyi pixel kell a betűk fölé az ékezeteknek (1 sor ékezet + 1 üres sor).</summary>
    public const int AccentHeight = 2;

    // Unicode kombináló jel -> a betű fölötti pixelsor; 3 pixelen az Ó / Ö / Ő így különböztethető meg
    static readonly Dictionary<char, string> Accents = new()
    {
        ['\u0301'] = "001", ['\u0300'] = "100", ['\u0308'] = "101", ['\u030B'] = "011",
        ['\u0302'] = "010", ['\u030C'] = "010", ['\u0306'] = "010", ['\u030A'] = "010", ['\u0307'] = "010",
        ['\u0303'] = "110", ['\u0304'] = "111",
    };

    static readonly Dictionary<char, string> Replacements = new()
    {
        ['’'] = "'", ['‘'] = "'", ['`'] = "'", ['´'] = "'", ['“'] = "\"", ['”'] = "\"", ['„'] = "\"", ['«'] = "\"", ['»'] = "\"",
        ['–'] = "-", ['—'] = "-", ['‐'] = "-", ['−'] = "-", ['~'] = "-", ['…'] = "...", ['·'] = "-", ['•'] = "-",
        ['|'] = "/", ['\\'] = "/", ['×'] = "X", ['{'] = "(", ['}'] = ")", ['@'] = "A", ['$'] = "S",
        ['ß'] = "SS", ['ẞ'] = "SS", ['Æ'] = "AE", ['Œ'] = "OE", ['Ø'] = "O", ['Ł'] = "L", ['Đ'] = "D", ['Ð'] = "D", ['Þ'] = "TH", ['ı'] = "I",
    };

    /// <summary>Tetszőleges (pl. médialejátszóból jövő) szöveg a fontban meglévő jelekre alakítva; ami nincs meg, abból ? lesz.</summary>
    public static string Normalize(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (char ch in s.Trim().Normalize(System.Text.NormalizationForm.FormC))
        {
            char c = char.ToUpperInvariant(ch);
            if (char.IsWhiteSpace(c)) sb.Append(' ');
            else if (Replacements.TryGetValue(c, out var r)) sb.Append(r);
            else if (Glyphs.ContainsKey(Split(c).Base)) sb.Append(c);
            else if (!char.IsControl(c) && !char.IsLowSurrogate(c)
                     && char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.NonSpacingMark)) sb.Append('?');
        }
        return sb.ToString();
    }

    /// <summary>Az ékezetes betű szétbontva alapbetűre és a fölé rajzolandó pixelsorra.</summary>
    static (char Base, string? Accent) Split(char c)
    {
        c = char.ToUpperInvariant(c);
        if (c < 128 || Glyphs.ContainsKey(c) || char.IsSurrogate(c)) return (c, null);
        string d = c.ToString().Normalize(System.Text.NormalizationForm.FormD);
        return (d[0], d.Length > 1 ? Accents.GetValueOrDefault(d[1]) : null);
    }

    static string[] Glyph(char c) => Glyphs.TryGetValue(c, out var g) ? g : Glyphs[' '];

    public static int Width(string s, int scale = 1) =>
        s.Sum(c => (Glyph(Split(c).Base)[0].Length + 1) * scale) - scale;

    /// <summary>Az y a betűk teteje; az ékezet e fölé kerül, <see cref="AccentHeight"/> pixellel.</summary>
    public static void Draw(FrameBuffer fb, int x, int y, string s, Rgb24 color, int scale = 1)
    {
        foreach (char c in s)
        {
            var (letter, accent) = Split(c);
            var g = Glyph(letter);
            for (int gx = 0; gx < accent?.Length; gx++)
                if (accent[gx] == '1')
                    fb.FillRect(x + gx * scale, y - AccentHeight * scale, scale, scale, color);
            for (int gy = 0; gy < g.Length; gy++)
                for (int gx = 0; gx < g[gy].Length; gx++)
                    if (g[gy][gx] == '1')
                        fb.FillRect(x + gx * scale, y + gy * scale, scale, scale, color);
            x += (g[0].Length + 1) * scale;
        }
    }
}

/// <summary>A dashboard egy sorában megjeleníthető érték.</summary>
/// <remarks>A Fan a menüből ki van véve (a Steam Machine ventilátora nem olvasható), de a régi beállítások miatt marad.</remarks>
public enum DashMetric { Cpu, Ram, Gpu, CpuTemp, GpuTemp, Fan, Power, Disk, NetDown, NetUp }

/// <summary>A felső (nagy betűs) sor tartalma.</summary>
public enum TopItem
{
    Clock, ClockSeconds, Date, DateClock,
    Cpu, Ram, Gpu, CpuTemp, GpuTemp, Power, Disk, NetDown, NetUp,
}

/// <summary>Egy érték kiolvasása és megjelenítése: felirat, szöveg, sáv kitöltése és színe.</summary>
public static class DashMetrics
{
    public static readonly DashMetric[] Default = [DashMetric.Cpu, DashMetric.Ram, DashMetric.Gpu, DashMetric.NetDown];

    /// <summary>A menüben választható sor-értékek (a ventilátor nélkül).</summary>
    public static readonly DashMetric[] Selectable = Enum.GetValues<DashMetric>().Where(m => m != DashMetric.Fan).ToArray();

    /// <summary>Menüben megjelenő név.</summary>
    public static string MenuName(DashMetric m) => m switch
    {
        DashMetric.Cpu => "CPU load",
        DashMetric.Ram => "RAM usage",
        DashMetric.Gpu => "GPU load",
        DashMetric.CpuTemp => "CPU temperature",
        DashMetric.GpuTemp => "GPU temperature",
        DashMetric.Fan => "Fan (not available)",
        DashMetric.Power => "CPU power",
        DashMetric.Disk => "Disk usage (C:)",
        DashMetric.NetDown => "Network – download",
        DashMetric.NetUp => "Network – upload",
        _ => m.ToString(),
    };

    public static string MenuName(TopItem t) => t switch
    {
        TopItem.Clock => "Clock",
        TopItem.ClockSeconds => "Clock with seconds",
        TopItem.Date => "Date",
        TopItem.DateClock => "Date and clock",
        _ => ToMetric(t) is { } m ? MenuName(m) : t.ToString(),
    };

    /// <summary>A felső sor értékként megjelenített mérőszáma (az óra/dátum változatoknál null).</summary>
    public static DashMetric? ToMetric(TopItem t) =>
        Enum.TryParse<DashMetric>(t.ToString(), out var m) ? m : null;

    public readonly record struct Reading(string Label, string Text, double? Fill, Rgb24 Color);

    static readonly Rgb24 Neutral = new(70, 150, 255);
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture; // tizedespont, nem vessző

    static Rgb24 Level(double v, double warn, double crit) =>
        v < warn ? new Rgb24(40, 200, 80) : v < crit ? new Rgb24(240, 180, 0) : new Rgb24(240, 50, 40);

    public static Reading Read(Metrics m, DashMetric metric)
    {
        switch (metric)
        {
            case DashMetric.Cpu: return Pct("CPU", m.Cpu());
            case DashMetric.Ram: return Pct("RAM", m.Ram());
            case DashMetric.Gpu: return Pct("GPU", m.Gpu());
            case DashMetric.Disk: return Pct("DSK", m.Disk(), warn: 80, crit: 92);
            case DashMetric.CpuTemp: return Temp("CPU°", m.CpuTemp());
            case DashMetric.GpuTemp: return Temp("GPU°", m.GpuTemp());
            case DashMetric.Fan: return Missing("FAN");

            case DashMetric.Power:
            {
                // „CPU” felirat + „W” mértékegység (a terhelésnek nincs mértékegysége, így megkülönböztethető)
                if (m.CpuPower() is not double p) return Missing("CPU");
                return new("CPU", $"{Math.Round(p)}W", p / 100, Level(p, 50, 80));
            }
            case DashMetric.NetDown: return Net("NET", m.NetDownMbps());
            case DashMetric.NetUp: return Net("UP", m.NetUpMbps());
        }
        return Missing("?");
    }

    static Reading Missing(string label) => new(label, "--", null, Neutral);

    static Reading Pct(string label, double? v, double warn = 60, double crit = 85) =>
        v is double x ? new(label, ((int)Math.Round(x)).ToString(), x / 100, Level(x, warn, crit)) : Missing(label);

    static Reading Temp(string label, double? v) =>
        v is double x ? new(label, $"{Math.Round(x)}°", x / 100, Level(x, 70, 85)) : Missing(label);

    static Reading Net(string label, double mbps)
    {
        string t = mbps switch
        {
            < 100 => mbps.ToString("0.0", Inv) + "M",
            < 1000 => (int)mbps + "M",
            _ => (mbps / 1000).ToString("0.0", Inv) + "G",
        };
        // logaritmikus sáv: 1 Mbit/s ≈ 10%, 1 Gbit/s = 100%
        return new(label, t, Math.Log10(1 + mbps) / 3, Neutral);
    }
}

/// <summary>A dashboard elrendezése: felül egy nagy betűs sor (óra/dátum/érték), alatta 4 választható sor.</summary>
public static class Renderer
{
    static readonly Rgb24 Dim = new(40, 40, 40);
    static readonly Rgb24 Label = new(150, 150, 150);
    static readonly Rgb24 Value = new(220, 220, 220);
    static readonly Rgb24 Clock = new(90, 170, 255);

    public static FrameBuffer Render(Metrics m, TopItem top, IReadOnlyList<DashMetric> rows)
    {
        var fb = new FrameBuffer();
        DrawTop(fb, m, top);

        int y = 14;
        foreach (var metric in rows.Take(4))
        {
            DrawRow(fb, y, DashMetrics.Read(m, metric));
            y += 10;
        }
        return fb;
    }

    /// <summary>Egy sor: felirat balra, érték jobbra, köztük a sáv.</summary>
    static void DrawRow(FrameBuffer fb, int y, DashMetrics.Reading r)
    {
        const int W = FrameBuffer.W;
        Font3x5.Draw(fb, 0, y, r.Label, Label);

        int tw = Font3x5.Width(r.Text);
        Font3x5.Draw(fb, W - tw, y, r.Text, Value);

        // a sáv kitölti a felirat és az érték közötti helyet
        int bx = Font3x5.Width(r.Label) + 2, bw = W - tw - 2 - bx;
        if (bw > 2)
        {
            fb.FillRect(bx, y, bw, 5, Dim);
            if (r.Fill is double f)
            {
                int fill = (int)Math.Round(bw * Math.Clamp(f, 0, 1));
                if (fill > 0) fb.FillRect(bx, y, fill, 5, r.Color);
            }
        }
    }

    static void DrawTop(FrameBuffer fb, Metrics m, TopItem top)
    {
        const int W = FrameBuffer.W;
        var now = DateTime.Now;

        void Big(string s, Rgb24 c) => Font3x5.Draw(fb, (W - Font3x5.Width(s, 2)) / 2, 1, s, c, 2);

        switch (top)
        {
            case TopItem.Clock: Big(now.ToString("HH:mm"), Clock); return;
            case TopItem.ClockSeconds: Big(now.ToString("HH:mm:ss"), Clock); return;
            case TopItem.Date: Big(now.ToString("MM.dd", CultureInfo.InvariantCulture), Clock); return;
            case TopItem.DateClock:
            {
                // két kisbetűs sor: dátum felül, óra alatta
                string d = now.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture), t = now.ToString("HH:mm:ss");
                Font3x5.Draw(fb, (W - Font3x5.Width(d)) / 2, 0, d, Label);
                Font3x5.Draw(fb, (W - Font3x5.Width(t)) / 2, 6, t, Clock);
                return;
            }
        }

        // mért érték: ugyanolyan sor, mint alatta a többi, ugyanabban a 10 pixeles rácsban (y = 4, 14, 24…)
        if (DashMetrics.ToMetric(top) is { } metric)
            DrawRow(fb, 4, DashMetrics.Read(m, metric));
    }
}
