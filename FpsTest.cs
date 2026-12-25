using System.Diagnostics;
using System.Globalization;
using SixLabors.ImageSharp.PixelFormats;

namespace PixelDash;

/// <summary>
/// A panel valós képfrissítésének mérése (--fpstest): spektrumszerű, mozgó képeket küld a lehető
/// leggyorsabban, többféle csomagközi várakozással, és kiírja az elért fps-t.
/// A képek előre elkészülnek, így ez csak a panel és a soros vonal sebessége; a GIF-kódolás ideje külön sor.
/// A mért érték a panel által nyugtázott képek száma; hogy tényleg mindet ki is rajzolja-e,
/// azt a képen futó számláló mutatja meg (pl. lassított videón).
/// </summary>
public static class FpsTest
{
    const int StageMs = 5000, MaxFailuresInRow = 3, FrameCount = 250;

    readonly record struct Stage(string Name, int DelayMs, bool FineTimer);

    // A Windows alap időzítője kb. 15,6 ms-os, ezért a Sleep(12) a valóságban ennél hosszabb;
    // az 1 ms-os időzítővel látszik, mennyi a tényleges tartalék.
    static readonly Stage[] Stages =
    [
        new("12 ms (current)", DyPanel.DefaultInterPacketMs, false),
        new("12 ms, 1 ms timer", DyPanel.DefaultInterPacketMs, true),
        new("5 ms, 1 ms timer", 5, true),
        new("no delay", 0, true),
    ];

    readonly record struct Result(Stage Stage, int Frames, int Failed, int Retries, double Fps,
        double MedianMs, double P95Ms, double MaxMs, double AvgBytes);

    public static bool Run(string? port, int brightness)
    {
        bool cancel = false;
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cancel = true; };
        Console.CancelKeyPress += onCancel;
        DyPanel? panel = null;
        try
        {
            panel = DyPanel.Open(port);
            Print($"Panel: {panel.PortName}, {Stages.Length + 1} x {StageMs / 1000} s, Ctrl+C to stop");
            panel.Power(true);
            panel.Brightness(brightness);

            // a számláló miatt minden kép más: a panel az azonos tartalmat átugraná
            var gifs = new byte[FrameCount][];
            Parallel.For(0, gifs.Length, i => gifs[i] = Render(i).ToGifFast());
            Print(string.Create(CultureInfo.InvariantCulture, $"GIF encoding: {EncodeMs(fb => fb.ToGifFast()):0.00} ms per frame (ImageSharp: {EncodeMs(fb => fb.ToGif()):0.0} ms), not included below"));

            // bemelegítés: a JIT és az első feltöltés ne torzítsa a mérést
            int next = 0;
            for (int i = 0; i < 5; i++) panel.SendGif(gifs[next++]);

            var results = new List<Result>();
            foreach (var stage in Stages)
            {
                if (cancel) break;
                var r = Measure(panel, stage, gifs, ref next, () => cancel);
                results.Add(r);
                Print(Format(r));
            }

            // a valódi zene mód képei: hosszú, görgetett szövegek és 16 sáv, több adattal
            if (!cancel)
            {
                var view = new MusicView();
                for (int i = 0; i < gifs.Length; i++) gifs[i] = RenderMusic(view, i).ToGifFast();
                var r = Measure(panel, new("music, no delay", 0, true), gifs, ref next, () => cancel);
                results.Add(r);
                Print(Format(r));
            }

            var clean = results.Where(r => r is { Frames: > 0, Failed: 0, Retries: 0 }).ToList();
            if (clean.Count > 0)
            {
                var best = clean.MaxBy(r => r.Fps);
                Print(string.Create(CultureInfo.InvariantCulture, $"Fastest without errors: {best.Fps:0.0} fps ({best.Stage.Name})"));
            }
            else Print("No stage finished without errors.");
            return clean.Count > 0;
        }
        catch (Exception ex) when (IsPanelError(ex))
        {
            Print("Error: " + ex.Message);
            return false;
        }
        finally
        {
            if (panel is not null)
            {
                // a végén fekete kép és kikapcsolás, mint a program kilépésekor
                try
                {
                    panel.InterPacketMs = DyPanel.DefaultInterPacketMs;
                    panel.SendGif(new FrameBuffer().ToGif());
                    panel.Power(false);
                }
                catch (Exception ex) when (IsPanelError(ex)) { }
                panel.Dispose();
            }
            Console.CancelKeyPress -= onCancel;
        }
    }

    static Result Measure(DyPanel panel, Stage stage, byte[][] gifs, ref int next, Func<bool> cancelled)
    {
        var times = new List<double>();
        long bytes = 0;
        int failed = 0, failedInRow = 0, tried = 0, retriesBefore = panel.Retries;
        panel.InterPacketMs = stage.DelayMs;

        using var timer = stage.FineTimer ? new TimerResolution() : null;
        var total = Stopwatch.StartNew();
        while (total.ElapsedMilliseconds < StageMs && failedInRow < MaxFailuresInRow && !cancelled())
        {
            var sw = Stopwatch.StartNew();
            var gif = gifs[next++ % gifs.Length];
            bytes += gif.Length;
            tried++;

            if (panel.SendGif(gif))
            {
                times.Add(sw.Elapsed.TotalMilliseconds);
                failedInRow = 0;
            }
            else
            {
                failed++;
                failedInRow++;
            }
        }

        double seconds = total.Elapsed.TotalSeconds;
        times.Sort();
        double At(double q) => times.Count == 0 ? 0 : times[(int)(q * (times.Count - 1))];
        return new(stage, times.Count, failed, panel.Retries - retriesBefore, times.Count / seconds,
            At(0.5), At(0.95), At(1), (double)bytes / Math.Max(1, tried));
    }

    /// <summary>Egy kép GIF-kódolásának átlagos ideje, egy szálon.</summary>
    internal static double EncodeMs(Func<FrameBuffer, byte[]> encode)
    {
        const int N = 20;
        var frames = Enumerable.Range(0, N).Select(Render).ToArray();
        foreach (var fb in frames) encode(fb); // bemelegítés
        var sw = Stopwatch.StartNew();
        foreach (var fb in frames) encode(fb);
        return sw.Elapsed.TotalMilliseconds / N;
    }

    static string Format(Result r) => string.Create(CultureInfo.InvariantCulture,
        $"{r.Stage.Name,-18} {r.Fps,5:0.0} fps | frame {r.MedianMs:0} ms (95%: {r.P95Ms:0}, max: {r.MaxMs:0}) | " +
        $"{r.AvgBytes:0} bytes | frames {r.Frames}, retries {r.Retries}, failed {r.Failed}");

    /// <summary>A tervezett zene módhoz hasonló kép: két szövegsor, képszámláló és 16 sáv.</summary>
    internal static FrameBuffer Render(int n)
    {
        const int W = FrameBuffer.W, H = FrameBuffer.H, Bars = 16, BarMax = 32;
        var fb = new FrameBuffer();
        Font3x5.Draw(fb, 0, 0, "PIXELDASH", new Rgb24(220, 220, 220));
        Font3x5.Draw(fb, 0, 7, "FPS TEST", new Rgb24(90, 170, 255));
        string count = (n % 10000).ToString("0000", CultureInfo.InvariantCulture);
        Font3x5.Draw(fb, W - Font3x5.Width(count), 14, count, new Rgb24(150, 150, 150));

        for (int i = 0; i < Bars; i++)
        {
            // két eltérő ütemű hullám: szomszédos sávok is külön mozognak
            double v = 0.5 + 0.3 * Math.Sin(n * 0.35 + i * 0.9) + 0.2 * Math.Sin(n * 0.83 + i * 2.3);
            int h = Math.Clamp((int)Math.Round(v * BarMax), 1, BarMax);
            for (int y = 0; y < h; y++)
            {
                var c = y < 18 ? new Rgb24(40, 200, 80) : y < 26 ? new Rgb24(240, 180, 0) : new Rgb24(240, 50, 40);
                fb.FillRect(i * 4, H - 1 - y, 3, 1, c);
            }
        }
        return fb;
    }

    /// <summary>A zene mód képe kitalált adatokkal.</summary>
    internal static FrameBuffer RenderMusic(MusicView view, int n)
    {
        var media = new MediaInfo("Kispál és a Borz & Vendégei", "Őszi űrutazás, ‘Rock’n’Roll’ öröm", "Ágy, asztal, tévé (Live)");
        var bands = new float[SpectrumAnalyzer.BandCount];
        for (int i = 0; i < bands.Length; i++)
            bands[i] = (float)(0.5 + 0.3 * Math.Sin(n * 0.35 + i * 0.9) + 0.2 * Math.Sin(n * 0.83 + i * 2.3));
        return view.Render(media, new AudioLevels(bands, 0, 0), (long)n * MusicView.FrameMs);
    }

    static bool IsPanelError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException;

    /// <summary>Konzolra és a naplóba is.</summary>
    static void Print(string s)
    {
        Console.WriteLine(s);
        Log.Write("FPS test: " + s);
    }
}
