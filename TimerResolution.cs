using System.Runtime.InteropServices;

namespace PixelDash;

/// <summary>
/// 1 ms-os időzítő, amíg él. A Windows alapból kb. 15,6 ms-os lépésekben ébreszt, és Windows 11-en a látható ablak
/// nélküli programoknál (ilyen a tray app) a finomabb időzítőt figyelmen kívül is hagyhatja; ezt itt letiltjuk.
/// </summary>
public sealed unsafe partial class TimerResolution : IDisposable
{
    static TimerResolution()
    {
        // Version = 1, ControlMask = IGNORE_TIMER_RESOLUTION (4), StateMask = 0: ne hagyja figyelmen kívül
        uint* state = stackalloc uint[] { 1, 4, 0 };
        SetProcessInformation(-1, 4 /* ProcessPowerThrottling */, state, 3 * sizeof(uint)); // Windows 10-en hibát ad, ott nem is kell
    }

    public TimerResolution() => timeBeginPeriod(1);
    public void Dispose() => timeEndPeriod(1);

    [LibraryImport("kernel32.dll")]
    private static partial int SetProcessInformation(nint process, int infoClass, void* info, int size);

    [LibraryImport("winmm.dll")]
    private static partial uint timeBeginPeriod(uint ms);

    [LibraryImport("winmm.dll")]
    private static partial uint timeEndPeriod(uint ms);
}
