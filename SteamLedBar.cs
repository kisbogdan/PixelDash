using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace PixelDash;

/// <summary>
/// A Steam Machine elülső LED-sávja (17 LED) a PawnIO driveren és a LedsValve.bin modulon át –
/// ugyanaz a hívássor, mint az OpenRGB Windows-os ValveSteamMachineController-ében.
/// Rendszergazdai jog kell hozzá (a PawnIO csak így nyitható meg).
/// </summary>
public sealed unsafe class SteamLedBar : IDisposable
{
    public const int LedCount = 17;
    const int EffectManual = 7; // patrol, breath, factory, normal, off, rainbow, demo, manual

    static readonly string[] PawnIoLibPaths =
    [
        @"C:\Program Files\PawnIO\PawnIOLib.dll",
        "PawnIOLib.dll",
    ];

    static string[] ModulePaths =>
    [
        Path.Combine(AppContext.BaseDirectory, "LedsValve.bin"),
        @"C:\Program Files\OpenRGB\LedsValve.bin",
    ];

    readonly nint _lib;
    readonly nint _handle;
    readonly delegate* unmanaged[Stdcall]<nint, byte*, ulong*, nuint, ulong*, nuint, nuint*, int> _execute;
    readonly delegate* unmanaged[Stdcall]<nint, int> _close;
    readonly (byte R, byte G, byte B)?[] _sent = new (byte, byte, byte)?[LedCount];

    SteamLedBar(nint lib, nint handle)
    {
        _lib = lib;
        _handle = handle;
        _execute = (delegate* unmanaged[Stdcall]<nint, byte*, ulong*, nuint, ulong*, nuint, nuint*, int>)
            NativeLibrary.GetExport(lib, "pawnio_execute");
        _close = (delegate* unmanaged[Stdcall]<nint, int>)NativeLibrary.GetExport(lib, "pawnio_close");
    }

    public static bool IsAdmin =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>Ugyanaz a DMI-ellenőrzés, mint a Linuxos leds-valve driverben.</summary>
    public static bool IsSteamMachine()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        var vendor = bios?.GetValue("SystemManufacturer") as string;
        var product = bios?.GetValue("SystemProductName") as string;
        return (vendor, product) is ("Valve", "Fremont") or ("OEM", "F7F");
    }

    /// <summary>Megnyitja a sávot; hiba esetén kivételt dob, olvasható üzenettel.</summary>
    public static SteamLedBar Open()
    {
        if (!IsSteamMachine()) throw new InvalidOperationException("ez nem Steam Machine");
        if (!IsAdmin) throw new UnauthorizedAccessException("rendszergazdai jog kell");

        var module = ModulePaths.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("nem találom a LedsValve.bin-t");

        nint lib = 0;
        foreach (var p in PawnIoLibPaths)
            if (NativeLibrary.TryLoad(p, out lib)) break;
        if (lib == 0) throw new DllNotFoundException("nincs telepítve a PawnIO (pawnio.eu)");

        var open = (delegate* unmanaged[Stdcall]<nint*, int>)NativeLibrary.GetExport(lib, "pawnio_open");
        var load = (delegate* unmanaged[Stdcall]<nint, byte*, nuint, int>)NativeLibrary.GetExport(lib, "pawnio_load");

        nint handle;
        int hr = open(&handle);
        if (hr < 0) throw new IOException($"a PawnIO nem nyitható meg (0x{hr:X8})");

        var blob = File.ReadAllBytes(module);
        fixed (byte* b = blob) hr = load(handle, b, (nuint)blob.Length);

        var bar = new SteamLedBar(lib, handle);
        if (hr < 0)
        {
            bar.Dispose();
            throw new IOException($"a LedsValve.bin nem tölthető be (0x{hr:X8})");
        }

        bar.Exec("ioctl_init");
        bar.Exec("ioctl_set_enabled", 1);
        bar.Exec("ioctl_set_effect", EffectManual);
        return bar;
    }

    void Exec(string name, params ulong[] args)
    {
        var nameBytes = new byte[name.Length + 1];
        for (int i = 0; i < name.Length; i++) nameBytes[i] = (byte)name[i];

        nuint returned = 0;
        ulong dummy = 0;
        int hr;
        fixed (byte* n = nameBytes)
        fixed (ulong* inp = args.Length > 0 ? args : [0])
            hr = _execute(_handle, n, inp, (nuint)args.Length, &dummy, 0, &returned);
        if (hr < 0) throw new IOException($"{name} hiba (0x{hr:X8})");
    }

    public void SetBrightness(int level) => Exec("ioctl_set_brightness_scale", (ulong)Math.Clamp(level, 0, 255));

    public void SetEnabled(bool on)
    {
        Exec("ioctl_set_enabled", on ? 1UL : 0UL);
        if (on) Exec("ioctl_set_effect", EffectManual);
        Array.Clear(_sent);
    }

    /// <summary>
    /// LED-ek színe; a 0. index az OpenRGB-vel egyezően a sáv „eleje” (a hardveres sorrend fordított).
    /// Csak a megváltozott LED-eket küldi ki.
    /// </summary>
    public void SetColors(ReadOnlySpan<(byte R, byte G, byte B)> colors)
    {
        for (int i = 0; i < LedCount && i < colors.Length; i++)
        {
            if (_sent[i] == colors[i]) continue;
            var c = colors[i];
            Exec("ioctl_set_led_color", (ulong)(LedCount - 1 - i), c.R, c.G, c.B);
            _sent[i] = c;
        }
    }

    public void Dispose()
    {
        if (_handle != 0) _close(_handle);
        NativeLibrary.Free(_lib);
    }
}

public enum LedEffect { Thermal, Rainbow, Scanner, Off }

/// <summary>
/// Háttérszál a LED-sávhoz. Effektek:
/// <list type="bullet">
/// <item>Thermal: GPU hőfok (OpenRGB „thermal” profil: színátmenet 30→90 °C, a sáv a hőfokkal arányosan telik)</item>
/// <item>Rainbow: mozgó szivárvány</item>
/// <item>Scanner: oda-vissza pásztázó fény, a GPU hőfok színével</item>
/// </list>
/// </summary>
public sealed class LedBarWorker : IDisposable
{
    // OpenRGB Hardware Sync profil színpontjai (°C → szín)
    static readonly (double T, (byte R, byte G, byte B) C)[] Stops =
    [
        (30, (0, 0, 255)),     // kék
        (50, (0, 255, 0)),     // zöld
        (70, (255, 255, 0)),   // sárga
        (80, (255, 165, 0)),   // narancs
        (90, (255, 0, 0)),     // piros
    ];

    const int AnimFrameMs = 40; // ~25 fps az animált effekteknél

    readonly Thread _thread;
    readonly CancellationTokenSource _cts = new();
    readonly AutoResetEvent _wake = new(false);
    volatile LedEffect _effect;
    volatile bool _sleepRequested;
    readonly ManualResetEventSlim _asleep = new(false);
    string _status = "LED sáv: indulás…";

    public event Action<string>? StatusChanged;
    public string Status => _status;

    public LedBarWorker(LedEffect effect)
    {
        _effect = effect;
        _thread = new Thread(Run) { IsBackground = true, Name = "PixelDash LED bar" };
    }

    public void Start() => _thread.Start();

    public LedEffect Effect
    {
        get => _effect;
        set { _effect = value; _wake.Set(); }
    }

    /// <summary>Alvás / kikapcsolt kijelző: lekapcsolja a sávot, és megvárja (legfeljebb 2,5 mp).</summary>
    public void Sleep()
    {
        if (!_thread.IsAlive) return;
        _asleep.Reset();
        _sleepRequested = true;
        _wake.Set();
        _asleep.Wait(2500);
    }

    public void WakeUp()
    {
        _sleepRequested = false;
        _wake.Set();
    }

    void SetStatus(string s)
    {
        if (s == _status) return;
        _status = s;
        StatusChanged?.Invoke(s);
    }

    void Run()
    {
        var ct = _cts.Token;
        if (!SteamLedBar.IsSteamMachine())
        {
            SetStatus("LED sáv: nem Steam Machine");
            return;
        }

        var sw = Stopwatch.StartNew();
        Metrics? metrics = null;
        SteamLedBar? bar = null;
        bool shownOn = false, openRgb = false;
        long nextTemp = 0, nextOpenRgbCheck = 0;
        double? temp = null;
        var colors = new (byte R, byte G, byte B)[SteamLedBar.LedCount];

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_sleepRequested)
                {
                    try { if (bar is not null && shownOn) bar.SetEnabled(false); } catch { }
                    shownOn = false; // ébredéskor újra bekapcsoljuk és minden LED-et újraküldünk
                    SetStatus("LED sáv: alvó mód");
                    _asleep.Set();
                    WaitHandle.WaitAny([_wake, ct.WaitHandle]);
                    continue;
                }

                int wait = 1000;
                long now = sw.ElapsedMilliseconds;
                try
                {
                    var effect = _effect;

                    if (now >= nextOpenRgbCheck)
                    {
                        openRgb = Process.GetProcessesByName("OpenRGB").Length > 0;
                        nextOpenRgbCheck = now + 5000;
                    }

                    if (effect == LedEffect.Off)
                    {
                        if (bar is not null && shownOn) bar.SetEnabled(false);
                        shownOn = false;
                        SetStatus("LED sáv: kikapcsolva");
                    }
                    else if (openRgb)
                    {
                        // ne vesszünk össze vele a sávon
                        SetStatus("LED sáv: az OpenRGB kezeli (fut)");
                        shownOn = false;
                        wait = 5000;
                    }
                    else
                    {
                        if (bar is null)
                        {
                            bar = SteamLedBar.Open();
                            bar.SetBrightness(255);
                            shownOn = true;
                        }
                        else if (!shownOn)
                        {
                            bar.SetEnabled(true);
                            shownOn = true;
                        }

                        if (effect != LedEffect.Rainbow && now >= nextTemp)
                        {
                            metrics ??= new Metrics(useGpu: true);
                            temp = metrics.GpuTemp();
                            nextTemp = sw.ElapsedMilliseconds + 1000;
                        }

                        string tempText = temp is double tt ? $"GPU {tt:0} °C" : "nincs GPU hőmérséklet";
                        switch (effect)
                        {
                            case LedEffect.Thermal:
                                if (temp is double t) Fill(colors, t);
                                SetStatus($"LED sáv: {tempText}");
                                wait = (int)Math.Clamp(nextTemp - sw.ElapsedMilliseconds, 1, 1000);
                                break;
                            case LedEffect.Rainbow:
                                Rainbow(colors, now);
                                SetStatus("LED sáv: szivárvány");
                                wait = AnimFrameMs;
                                break;
                            case LedEffect.Scanner:
                                Scanner(colors, now, temp is double ts ? ColorAt(ts) : Stops[^1].C);
                                SetStatus($"LED sáv: pásztázó, {tempText}");
                                wait = AnimFrameMs;
                                break;
                        }
                        bar.SetColors(colors);
                    }
                }
                catch (Exception ex)
                {
                    SetStatus("LED sáv: " + ex.Message);
                    bar?.Dispose();
                    bar = null;
                    shownOn = false;
                    wait = 10000;
                }

                WaitHandle.WaitAny([_wake, ct.WaitHandle], wait);
            }
        }
        finally
        {
            // kilépéskor lekapcsoljuk a sávot
            try { if (bar is not null && shownOn) bar.SetEnabled(false); } catch { }
            bar?.Dispose();
            metrics?.Dispose();
            _asleep.Set();
        }
    }

    static void Fill(Span<(byte R, byte G, byte B)> leds, double t)
    {
        var c = ColorAt(t);
        double frac = Math.Clamp((t - Stops[0].T) / (Stops[^1].T - Stops[0].T), 0, 1);
        int lit = Math.Max(1, (int)Math.Round(frac * leds.Length));
        for (int i = 0; i < leds.Length; i++) leds[i] = i < lit ? c : default;
    }

    /// <summary>A sávon végigfutó szivárvány; kb. 4 mp alatt fordul körbe.</summary>
    static void Rainbow(Span<(byte R, byte G, byte B)> leds, long ms)
    {
        double shift = ms * 360.0 / 4000;
        for (int i = 0; i < leds.Length; i++)
            leds[i] = Hue((i * 360.0 / leds.Length + shift) % 360);
    }

    /// <summary>Oda-vissza pásztázó fénypont elhalványuló csóvával (kb. 1,6 mp egy oda-vissza út).</summary>
    static void Scanner(Span<(byte R, byte G, byte B)> leds, long ms, (byte R, byte G, byte B) c)
    {
        const double PeriodMs = 1600, Width = 2.5;
        double phase = ms % PeriodMs / PeriodMs;                  // 0..1
        double tri = phase < 0.5 ? phase * 2 : 2 - phase * 2;     // 0..1..0
        double pos = tri * (leds.Length - 1);
        for (int i = 0; i < leds.Length; i++)
        {
            double k = Math.Max(0, 1 - Math.Abs(i - pos) / Width);
            k *= k;
            leds[i] = ((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
        }
    }

    static (byte R, byte G, byte B) Hue(double h)
    {
        double x = 1 - Math.Abs(h / 60 % 2 - 1);
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (1.0, x, 0.0),
            1 => (x, 1.0, 0.0),
            2 => (0.0, 1.0, x),
            3 => (0.0, x, 1.0),
            4 => (x, 0.0, 1.0),
            _ => (1.0, 0.0, x),
        };
        return ((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    static (byte R, byte G, byte B) ColorAt(double t)
    {
        if (t <= Stops[0].T) return Stops[0].C;
        for (int i = 1; i < Stops.Length; i++)
        {
            if (t > Stops[i].T) continue;
            var (t0, a) = Stops[i - 1];
            var (t1, b) = Stops[i];
            double k = (t - t0) / (t1 - t0);
            static byte L(byte x, byte y, double k) => (byte)Math.Round(x + (y - x) * k);
            return (L(a.R, b.R, k), L(a.G, b.G, k), L(a.B, b.B, k));
        }
        return Stops[^1].C;
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_thread.IsAlive) _thread.Join(3000);
        _cts.Dispose();
        _wake.Dispose();
        _asleep.Dispose();
    }
}
