// PixelDash – Windows-os rendszer-dashboard a JSAUX Pixel Matrix (PM0105) faceplate-re.
// Tray alkalmazás: a jobb klikkes menüből választható a Dashboard / Snake mód és a fényerő.
//
//   PixelDash.exe                      automatikus port-keresés
//   PixelDash.exe --port COM5          kézi port
//   PixelDash.exe --snakes             Snake módban indul
//   PixelDash.exe --preview            panel nélkül: preview.png-be rajzol (--snakes-szel a játékot)
//   PixelDash.exe --selftest           CRC-k és keretezés ellenőrzése
//
// Kapcsolók: --interval <mp> (1)  --brightness <0-255> (alapból a mentett)  --no-gpu
//            --no-ledbar  (Steam Machine LED-sáv kikapcsolva indul)
//
// Steam Machine LED-sáv: PawnIO driver kell (pawnio.eu) + rendszergazdai futtatás, és a
// LedsValve.bin modul (az exe mellől vagy az OpenRGB mappájából). Amíg az OpenRGB fut, nem nyúl hozzá.

using System.Globalization;
using System.Runtime.InteropServices;

namespace PixelDash;

static partial class Program
{
    /// <summary>Az indítási kapcsolók (a rendszergazdaként újraindításhoz).</summary>
    public static string[] Args { get; private set; } = [];

    [STAThread]
    static int Main(string[] args)
    {
        Args = args.Where(a => a != "--wait-instance").ToArray();
        string? port = null;
        double interval = 1.0;
        int? brightness = null; // ha nincs megadva, a mentett beállítás
        bool preview = false, selftest = false, useGpu = true, snakes = false, ledBar = true, waitInstance = false;
        var settings = Settings.Load();

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port": port = args[++i]; break;
                case "--interval": interval = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--brightness": brightness = int.Parse(args[++i]); break;
                case "--preview": preview = true; break;
                case "--selftest": selftest = true; break;
                case "--no-gpu": useGpu = false; break;
                case "--snakes": snakes = true; break;
                case "--no-ledbar": ledBar = false; break;
                case "--wait-instance": waitInstance = true; break;
                default:
                    MessageBox.Show($"Unknown option: {args[i]}", "PixelDash", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
            }
        }

        // parancssori módok: a WinExe-nek nincs saját konzolja, a hívóéhoz csatlakozunk
        if (selftest || preview)
        {
            AttachConsole(-1);
            Console.WriteLine();
            if (selftest) return SelfTest() ? 0 : 1;

            FrameBuffer fb;
            if (snakes) fb = new SnakeGame().Render();
            else
            {
                using var metrics = new Metrics(useGpu);
                Thread.Sleep(500); // a CPU/hálózat mérésnek kell egy kis idő az első értékhez
                fb = Renderer.Render(metrics, settings.Top, settings.Rows);
            }
            fb.SavePreviewPng("preview.png");
            Console.WriteLine("preview.png written");
            return 0;
        }

        // egyszerre csak egy példány foghatja a soros portot
        // (rendszergazdaként újraindításkor megvárjuk, míg az előző példány kilép)
        using var mutex = new Mutex(false, @"Local\PixelDash");
        bool first;
        try { first = mutex.WaitOne(waitInstance ? 10000 : 0); }
        catch (AbandonedMutexException) { first = true; }
        if (!first)
        {
            MessageBox.Show("PixelDash is already running (see the notification area of the taskbar).", "PixelDash",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        Log.Write($"Starting: {Environment.ProcessPath} {string.Join(" ", args)} (administrator: {SteamLedBar.IsAdmin})");
        ApplicationConfiguration.Initialize();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        var worker = new Worker(port, interval, brightness ?? settings.Brightness, useGpu,
            snakes ? Mode.Snake : Mode.Dashboard, settings.Top, settings.Rows);
        var leds = new LedBarWorker(ledBar ? settings.LedEffect : LedEffect.Off);
        Application.Run(new TrayApp(worker, leds, settings));
        mutex.ReleaseMutex();
        return 0;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    static bool SelfTest()
    {
        var check = "123456789"u8.ToArray();
        bool ok = true;

        void Expect(string name, uint got, uint want)
        {
            bool pass = got == want;
            ok &= pass;
            Console.WriteLine($"{(pass ? "OK  " : "FAIL")} {name}: 0x{got:X} (expected: 0x{want:X})");
        }

        Expect("CRC-16/KERMIT", DyPanel.Crc16Kermit(check), 0x2189);
        Expect("CRC-32", DyPanel.Crc32(check), 0xCBF43926);

        var frame = DyPanel.BuildFrame(0x01, 0x02, [0x80]);
        var parsed = DyPanel.ParseFrame(frame);
        bool roundTrip = parsed is { Transport: 0x01, Cmd: 0x02 } p && p.Payload is [0x80];
        ok &= roundTrip;
        Console.WriteLine($"{(roundTrip ? "OK  " : "FAIL")} frame round-trip: {Convert.ToHexString(frame)}");
        return ok;
    }
}
