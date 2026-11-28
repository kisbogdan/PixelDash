using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace PixelDash;

/// <summary>
/// Rendszeradatok Windowsról: CPU, RAM, lemez, hálózat, és (LibreHardwareMonitorral) GPU, hőmérsékletek,
/// ventilátor, fogyasztás. A CPU-hőmérséklethez és -fogyasztáshoz rendszergazdai jog kell (PawnIO).
/// </summary>
public sealed partial class Metrics : IDisposable
{
    long _idle, _kernel, _user;
    long _netRx, _netTx;
    DateTime _netTime;
    double _rxMbps, _txMbps;
    readonly Computer? _lhm;
    DateTime _lhmUpdated;

    public Metrics(bool useGpu)
    {
        GetSystemTimes(out _idle, out _kernel, out _user);
        (_netRx, _netTx) = NetBytes();
        _netTime = DateTime.UtcNow;

        if (useGpu)
        {
            try
            {
                _lhm = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true };
                _lhm.Open();
                LogSensorsOnce();
            }
            catch
            {
                _lhm = null; // LHM nélkül is megy tovább
            }
        }
    }

    // ------------------------------------------------------------------ Windows API-ból

    /// <summary>CPU terhelés % az előző hívás óta.</summary>
    public double Cpu()
    {
        GetSystemTimes(out long idle, out long kernel, out long user);
        long dIdle = idle - _idle, dTotal = (kernel - _kernel) + (user - _user); // a kernel idő tartalmazza az idle-t
        (_idle, _kernel, _user) = (idle, kernel, user);
        return dTotal <= 0 ? 0 : Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }

    public double Ram()
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref m) || m.TotalPhys == 0) return 0;
        return 100.0 * (m.TotalPhys - m.AvailPhys) / m.TotalPhys;
    }

    public double Disk(string drive = "C")
    {
        var d = new DriveInfo(drive);
        return d.IsReady && d.TotalSize > 0 ? 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize : 0;
    }

    /// <summary>Letöltési sebesség Mbit/s-ban.</summary>
    public double NetDownMbps() { SampleNet(); return _rxMbps; }

    /// <summary>Feltöltési sebesség Mbit/s-ban.</summary>
    public double NetUpMbps() { SampleNet(); return _txMbps; }

    // a le- és feltöltés egy mintavételből jön; 200 ms-on belüli ismételt hívás a korábbit adja
    void SampleNet()
    {
        var t = DateTime.UtcNow;
        double dt = (t - _netTime).TotalSeconds;
        if (dt < 0.2) return;
        var (rx, tx) = NetBytes();
        _rxMbps = Math.Max(0, rx - _netRx) * 8 / dt / 1e6;
        _txMbps = Math.Max(0, tx - _netTx) * 8 / dt / 1e6;
        (_netRx, _netTx, _netTime) = (rx, tx, t);
    }

    static (long Rx, long Tx) NetBytes()
    {
        long rx = 0, tx = 0;
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                var s = ni.GetIPStatistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }
            catch { }
        }
        return (rx, tx);
    }

    // ------------------------------------------------------------------ LibreHardwareMonitorból

    /// <summary>GPU Core terhelés %, vagy null.</summary>
    public double? Gpu() => Find(Gpus, SensorType.Load, "GPU Core");

    /// <summary>GPU Core hőmérséklet °C, vagy null.</summary>
    public double? GpuTemp() => Find(Gpus, SensorType.Temperature, "GPU Core");

    /// <summary>CPU hőmérséklet °C, vagy null (rendszergazdai jog nélkül általában nem elérhető).</summary>
    public double? CpuTemp() =>
        Find(Cpus, SensorType.Temperature, "Core (Tctl/Tdie)", "CPU Package", "Core (Tctl)", "Tdie");

    /// <summary>Ventilátor fordulatszám (RPM): az alaplapi/EC ventilátorok közül a leggyorsabb, különben a GPU-é.</summary>
    public double? Fan()
    {
        Refresh();
        var board = AllSensors(Boards).Where(s => s.SensorType == SensorType.Fan && s.Value is > 0)
            .Select(s => (double?)s.Value).Max();
        return board ?? Find(Gpus, SensorType.Fan);
    }

    /// <summary>CPU csomag fogyasztás (W), vagy null (rendszergazdai jog kell). A Steam Machine GPU-ja nem ad fogyasztásadatot.</summary>
    public double? CpuPower() => Find(Cpus, SensorType.Power, "Package");

    IEnumerable<IHardware> Gpus => Hw(HardwareType.GpuNvidia, HardwareType.GpuAmd, HardwareType.GpuIntel)
        .OrderBy(h => h.HardwareType == HardwareType.GpuIntel ? 1 : 0); // a dedikált GPU előre
    IEnumerable<IHardware> Cpus => Hw(HardwareType.Cpu);
    IEnumerable<IHardware> Boards => Hw(HardwareType.Motherboard, HardwareType.SuperIO, HardwareType.EmbeddedController);

    IEnumerable<IHardware> Hw(params HardwareType[] types)
    {
        if (_lhm is null) return [];
        Refresh();
        return Flatten(_lhm.Hardware).Where(h => types.Contains(h.HardwareType));
    }

    static IEnumerable<IHardware> Flatten(IEnumerable<IHardware> hws) =>
        hws.SelectMany(h => Flatten(h.SubHardware).Prepend(h));

    static IEnumerable<ISensor> AllSensors(IEnumerable<IHardware> hws) => hws.SelectMany(h => h.Sensors);

    /// <summary>Az első név szerinti találat (a nevek sorrendjében), különben az első adott típusú szenzor.
    /// Hőmérsékletnél és fogyasztásnál a 0 értéket nem elérhetőnek vesszük (jog nélkül ezek 0-t adnak).</summary>
    static double? Find(IEnumerable<IHardware> hws, SensorType type, params string[] names)
    {
        bool zeroIsMissing = type is SensorType.Temperature or SensorType.Power;
        var sensors = AllSensors(hws).Where(s => s.SensorType == type && s.Value is not null
                                                 && !(zeroIsMissing && s.Value == 0)).ToList();
        foreach (var n in names)
            if (sensors.FirstOrDefault(s => s.Name == n) is { } hit) return hit.Value;
        return names.Length == 0 || type == SensorType.Fan ? sensors.FirstOrDefault()?.Value : null;
    }

    /// <summary>Egy frissítés 500 ms-onként, akárhány szenzort olvasunk.</summary>
    void Refresh()
    {
        if (_lhm is null || DateTime.UtcNow - _lhmUpdated < TimeSpan.FromMilliseconds(500)) return;
        _lhmUpdated = DateTime.UtcNow;
        try
        {
            foreach (var h in Flatten(_lhm.Hardware)) h.Update();
        }
        catch { }
    }

    static int _sensorsLogged;

    void LogSensorsOnce()
    {
        if (_lhm is null || Interlocked.Exchange(ref _sensorsLogged, 1) == 1) return;
        try
        {
            foreach (var h in Flatten(_lhm.Hardware)) h.Update();
            var lines = Flatten(_lhm.Hardware).SelectMany(h => h.Sensors
                .Where(s => s.SensorType is SensorType.Temperature or SensorType.Fan or SensorType.Power)
                .Select(s => $"  [{h.HardwareType}] {s.SensorType} '{s.Name}' = {s.Value}"));
            Log.Write($"Szenzorok (rendszergazda: {SteamLedBar.IsAdmin}):{Environment.NewLine}{string.Join(Environment.NewLine, lines)}");
        }
        catch { }
    }

    public void Dispose() => _lhm?.Close();

    // ------------------------------------------------------------------ Win32

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
