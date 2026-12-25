using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PixelDash;

[Flags]
public enum AudioUser { None = 0, Panel = 1, Leds = 2 }

/// <summary>
/// Az alapértelmezett kimenet hangjának figyelése (WASAPI loopback) saját szálon. A panel és a LED-sáv közösen
/// használja; csak addig tart nyitva hangfolyamot, amíg valamelyiknek kell, mert a nyitott folyam ébren tarthatja a gépet.
/// </summary>
public sealed unsafe class AudioMonitor : IDisposable
{
    const int PollMs = 10, AnalyzeMs = 15, DeviceCheckMs = 1000, SilenceMs = 60;

    readonly Thread _thread;
    readonly AutoResetEvent _wake = new(false);
    volatile bool _stop;
    int _users;
    volatile AudioLevels _levels = AudioLevels.Silent;
    volatile string? _error;

    public AudioLevels Levels => _levels;

    /// <summary>Null, ha a hang figyelése rendben megy (vagy éppen nem kell).</summary>
    public string? Error => _error;

    public AudioMonitor()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "PixelDash audio" };
        _thread.Start();
    }

    /// <summary>Jelzi, hogy az adott résznek kell-e a hang; ismételten is hívható.</summary>
    public void Use(AudioUser user, bool on)
    {
        int before = on ? Interlocked.Or(ref _users, (int)user) : Interlocked.And(ref _users, ~(int)user);
        if (on != ((before & (int)user) != 0)) _wake.Set();
    }

    void Run()
    {
        while (!_stop)
        {
            if (Volatile.Read(ref _users) == 0)
            {
                _levels = AudioLevels.Silent;
                _error = null;
                _wake.WaitOne();
                continue;
            }
            try
            {
                Capture();
            }
            catch (Exception ex)
            {
                // nincs kimenet, kihúzták, kizárólagos módban foglalt… -> kicsit később újra
                if (_error != ex.Message) Log.Write("Audio capture: " + ex.Message);
                _error = ex.Message;
                _levels = AudioLevels.Silent;
                _wake.WaitOne(DeviceCheckMs);
            }
        }
    }

    /// <summary>Addig fut, amíg kell a hang és ugyanaz az alapértelmezett kimenet.</summary>
    void Capture()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        bool started = false;
        try
        {
            device = DefaultDevice(enumerator);
            string id = device.GetId();
            client = (IAudioClient)device.Activate(typeof(IAudioClient).GUID, ClsctxAll, 0);

            // a rögzített formátumra (48 kHz, sztereó, float) a Windows alakít át, bármi is az eszközé
            var format = new WaveFormat
            {
                Tag = 3, Channels = 2, SampleRate = SpectrumAnalyzer.SampleRate,
                AvgBytesPerSec = SpectrumAnalyzer.SampleRate * 8, BlockAlign = 8, BitsPerSample = 32,
            };
            client.Initialize(0, StreamLoopback | StreamAutoConvert | StreamSrcQuality, 200 * 10_000, 0, &format, null);
            capture = (IAudioCaptureClient)client.GetService(typeof(IAudioCaptureClient).GUID);
            client.Start();
            started = true;
            if (_error is not null) Log.Write("Audio capture: working again");
            _error = null;

            var analyzer = new SpectrumAnalyzer();
            var sw = Stopwatch.StartNew();
            long lastData = 0, lastAnalysis = 0, nextCheck = DeviceCheckMs;
            while (!_stop && Volatile.Read(ref _users) != 0)
            {
                bool got = Drain(capture, analyzer);
                long now = sw.ElapsedMilliseconds;
                if (got) lastData = now;

                if (now - lastAnalysis >= AnalyzeMs)
                {
                    // ha semmi sem szól, a loopback nem ad adatot: azt csendnek vesszük
                    if (now - lastData > SilenceMs)
                        for (long i = (now - lastAnalysis) * SpectrumAnalyzer.SampleRate / 1000; i > 0; i--) analyzer.Add(0, 0);
                    _levels = analyzer.Analyze((now - lastAnalysis) / 1000.0);
                    lastAnalysis = now;
                }

                if (now >= nextCheck)
                {
                    nextCheck = now + DeviceCheckMs;
                    var current = DefaultDevice(enumerator);
                    bool same = current.GetId() == id;
                    Marshal.ReleaseComObject(current);
                    if (!same) return; // másik kimenetre váltottak
                }
                _wake.WaitOne(PollMs);
            }
        }
        finally
        {
            if (started) try { client!.Stop(); } catch (COMException) { }
            foreach (object? o in new object?[] { capture, client, device, enumerator })
                if (o is not null) Marshal.ReleaseComObject(o);
        }
    }

    static bool Drain(IAudioCaptureClient capture, SpectrumAnalyzer analyzer)
    {
        bool got = false;
        while (capture.GetNextPacketSize() > 0)
        {
            capture.GetBuffer(out float* data, out uint frames, out uint flags, null, null);
            bool silent = (flags & BufferSilent) != 0;
            for (uint i = 0; i < frames; i++)
                analyzer.Add(silent ? 0 : data[i * 2], silent ? 0 : data[i * 2 + 1]);
            capture.ReleaseBuffer(frames);
            got = true;
        }
        return got;
    }

    static IMMDevice DefaultDevice(IMMDeviceEnumerator e) => e.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */);

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(2000);
    }

    // ------------------------------------------------------------------ WASAPI

    const int ClsctxAll = 23;
    const uint StreamLoopback = 0x00020000, StreamAutoConvert = 0x80000000, StreamSrcQuality = 0x08000000;
    const uint BufferSilent = 2;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SampleRate, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, ExtraSize;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator;

    // a nem használt metódusok csak a vtable sorrendje miatt szerepelnek

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints();
        IMMDevice GetDefaultAudioEndpoint(int dataFlow, int role);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object Activate(in Guid iid, int clsCtx, nint activationParams);
        void OpenPropertyStore();
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetId();
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        void Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, WaveFormat* format, Guid* session);
        void GetBufferSize();
        void GetStreamLatency();
        void GetCurrentPadding();
        void IsFormatSupported();
        void GetMixFormat();
        void GetDevicePeriod();
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle();
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetService(in Guid iid);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        void GetBuffer(out float* data, out uint frames, out uint flags, ulong* devicePosition, ulong* qpcPosition);
        void ReleaseBuffer(uint frames);
        uint GetNextPacketSize();
    }
}
