using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PixelDash;

/// <summary>
/// Figyeli a kijelző ki/bekapcsolását és az alvást/ébredést, a Windows energiaellátási callbackjeivel
/// (nem ablaküzenettel: Modern Standby alatt az asztali appok üzenetsora gyorsan befagy, és az
/// üzenet csak ébredéskor érkezne meg). A callback egy rendszer-háttérszálon fut, és blokkolhat,
/// amíg a takarítás lefut – ez az alvást is ennyivel késlelteti.
/// </summary>
public sealed unsafe partial class PowerWatcher : IDisposable
{
    const uint DEVICE_NOTIFY_CALLBACK = 2;
    const uint PBT_APMSUSPEND = 0x0004;
    const uint PBT_APMRESUMESUSPEND = 0x0007;
    const uint PBT_APMRESUMEAUTOMATIC = 0x0012;
    const uint PBT_POWERSETTINGCHANGE = 0x8013;
    static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    static PowerWatcher? _instance;
    nint _suspendHandle, _displayHandle;
    // a regisztráció alatt végig érvényesnek kell maradnia -> natív memóriában tartjuk
    readonly DeviceNotifySubscribeParameters* _params;

    /// <summary>Hamis: a kijelző kikapcsolt / a gép elalszik. Igaz: újra bekapcsolt / felébredt.
    /// Rendszer-háttérszálon hívódik.</summary>
    public event Action<bool>? DisplayChanged;

    public PowerWatcher()
    {
        _instance = this;
        _params = (DeviceNotifySubscribeParameters*)NativeMemory.AllocZeroed((nuint)sizeof(DeviceNotifySubscribeParameters));
        _params->Callback = &Callback;

        uint r1 = PowerRegisterSuspendResumeNotification(DEVICE_NOTIFY_CALLBACK, _params, out _suspendHandle);
        var guid = GUID_CONSOLE_DISPLAY_STATE;
        uint r2 = PowerSettingRegisterNotification(ref guid, DEVICE_NOTIFY_CALLBACK, _params, out _displayHandle);
        Log.Write($"PowerWatcher: suspend/resume regisztráció={r1}, kijelző-állapot regisztráció={r2}");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static uint Callback(nint context, uint type, nint setting)
    {
        try
        {
            var w = _instance;
            if (w is null) return 0;
            switch (type)
            {
                case PBT_POWERSETTINGCHANGE when setting != 0:
                    var s = (PowerBroadcastSetting*)setting;
                    if (s->PowerSetting == GUID_CONSOLE_DISPLAY_STATE)
                    {
                        uint state = s->Data; // 0 = ki, 1 = be, 2 = elsötétítve (azt bekapcsoltnak vesszük)
                        Log.Write($"Kijelző állapot: {state}");
                        w.Raise(state != 0);
                    }
                    break;
                case PBT_APMSUSPEND:
                    Log.Write("Alvás (PBT_APMSUSPEND)");
                    w.Raise(false);
                    break;
                case PBT_APMRESUMESUSPEND or PBT_APMRESUMEAUTOMATIC:
                    Log.Write($"Ébredés (0x{type:X})");
                    w.Raise(true);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Write("PowerWatcher hiba: " + ex);
        }
        return 0;
    }

    void Raise(bool on)
    {
        DisplayChanged?.Invoke(on);
        Log.Write(on ? "  -> ébresztés elküldve" : "  -> takarítás kész");
    }

    public void Dispose()
    {
        if (_suspendHandle != 0) PowerUnregisterSuspendResumeNotification(_suspendHandle);
        if (_displayHandle != 0) PowerSettingUnregisterNotification(_displayHandle);
        _suspendHandle = _displayHandle = 0;
        _instance = null;
        NativeMemory.Free(_params);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DeviceNotifySubscribeParameters
    {
        public delegate* unmanaged[Stdcall]<nint, uint, nint, uint> Callback;
        public nint Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PowerBroadcastSetting
    {
        public Guid PowerSetting;
        public uint DataLength;
        public uint Data; // a kijelző-állapotnál egy DWORD
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerRegisterSuspendResumeNotification(uint flags, DeviceNotifySubscribeParameters* recipient, out nint handle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerUnregisterSuspendResumeNotification(nint handle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingRegisterNotification(ref Guid settingGuid, uint flags, DeviceNotifySubscribeParameters* recipient, out nint handle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingUnregisterNotification(nint handle);
}
