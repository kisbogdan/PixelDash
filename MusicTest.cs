using System.Globalization;
using SixLabors.ImageSharp.PixelFormats;

namespace PixelDash;

/// <summary>A zene mód részeinek ellenőrzése: --musictest (élő médiaadatok és hang) és a --selftest zenés része.</summary>
public static class MusicTest
{
    /// <summary>Kiírja a médialejátszókat, az aktuális számot és 3 mp-ig a hangszinteket (konzolra és a naplóba).</summary>
    public static bool Run()
    {
        Print($"administrator: {SteamLedBar.IsAdmin}");
        bool ok = true;
        try
        {
            var manager = MediaWatcher.RequestManager().GetAwaiter().GetResult();
            foreach (var s in manager.GetSessions())
                Print($"player: {s.SourceAppUserModelId} ({s.GetPlaybackInfo()?.PlaybackStatus})");
            var m = MediaWatcher.Read(manager).GetAwaiter().GetResult();
            Print(m is null ? "no media player is active" : $"artist: {m.Artist} | title: {m.Title} | album: {m.Album}");
        }
        catch (Exception ex)
        {
            ok = false;
            Print($"media info failed: {ex.GetType().Name} (0x{ex.HResult:X8}) {ex.Message}");
        }

        using var audio = new AudioMonitor();
        audio.Use(AudioUser.Panel, true);
        for (int i = 0; i < 6; i++)
        {
            Thread.Sleep(500);
            var l = audio.Levels;
            Print(string.Create(CultureInfo.InvariantCulture, $"left {l.Left:0.00} right {l.Right:0.00} | ")
                  + string.Join(' ', l.Bands.Select(b => ((int)(b * 99)).ToString("00"))));
        }
        if (audio.Error is { } error)
        {
            ok = false;
            Print("audio capture failed: " + error);
        }
        return ok;
    }

    static void Print(string s)
    {
        Console.WriteLine(s);
        Log.Write("Music test: " + s);
    }

    /// <summary>Egy kép az éppen szóló zenéből (--preview --music).</summary>
    public static FrameBuffer RenderLive()
    {
        using var audio = new AudioMonitor();
        using var media = new MediaWatcher();
        audio.Use(AudioUser.Panel, true);
        Thread.Sleep(1500);
        return new MusicView().Render(media.Current, audio.Levels, 0);
    }

    public static bool SelfTest()
    {
        bool ok = true;
        void Expect(string name, bool pass)
        {
            ok &= pass;
            Console.WriteLine($"{(pass ? "OK  " : "FAIL")} {name}");
        }

        // GIF: visszafejtve pixelre ugyanaz, 1-től 256 színig, rendezett és zajos képen is
        var rng = new Random(1);
        bool gifOk = true;
        for (int n = 1; n <= 256; n++)
            foreach (bool noise in new[] { true, false })
            {
                var px = new Rgb24[FrameBuffer.W * FrameBuffer.H];
                for (int i = 0; i < px.Length; i++)
                {
                    int c = noise ? rng.Next(n) : i / 40 % n;
                    px[i] = new Rgb24((byte)c, (byte)(c * 7), (byte)(255 - c));
                }
                gifOk &= GifWriter.TryEncode(px, FrameBuffer.W, FrameBuffer.H) is { } gif && Decodes(gif, px);
            }
        Expect("GIF round-trip", gifOk);

        // hang: 1 kHz-es szinusz csak a bal csatornán
        var analyzer = new SpectrumAnalyzer();
        for (int i = 0; i < 4096; i++) analyzer.Add(0.5f * MathF.Sin(2 * MathF.PI * 1000 * i / SpectrumAnalyzer.SampleRate), 0);
        var l = analyzer.Analyze(0.015);
        int loudest = Array.IndexOf(l.Bands, l.Bands.Max());
        int want = (int)(Math.Log(1000 / 40.0) / Math.Log(16000 / 40.0) * SpectrumAnalyzer.BandCount);
        Expect($"left channel only: {l.Left:0.00} / {l.Right:0.00}", l.Left > 0.95 && l.Right == 0);
        Expect($"1 kHz in band {loudest} (expected: {want})", loudest == want);

        for (int i = 0; i < 4096; i++) analyzer.Add(0, 0);
        l = analyzer.Analyze(1);
        Expect("silence", l.Left == 0 && l.Bands.All(b => b == 0));

        var leds = new (byte R, byte G, byte B)[SteamLedBar.LedCount];
        LedBarWorker.Levels(leds, 1, 0);
        Expect("LED bar, left only", leds[..9].All(c => c != default) && leds[9..].All(c => c == default));

        Expect("font", Font3x5.Normalize("Őrült “Űr” – Rock’n’Roll & Más, …") == "ŐRÜLT \"ŰR\" - ROCK'N'ROLL & MÁS, ...");
        return ok;
    }

    static bool Decodes(byte[] gif, Rgb24[] want)
    {
        using var img = SixLabors.ImageSharp.Image.Load<Rgb24>(gif);
        var got = new Rgb24[want.Length];
        img.CopyPixelDataTo(got);
        return got.AsSpan().SequenceEqual(want);
    }
}
