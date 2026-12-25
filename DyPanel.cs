using System.Buffers.Binary;
using System.IO.Ports;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PixelDash;

/// <summary>
/// JSAUX Pixel Matrix (PM0105) host-oldali protokoll, a JSAUX-PIXEL repo
/// docs/protocols/usb-serial-connection.md leírása alapján.
/// Keret: "DY" | transport(1) | cmd(1) | len(2, BE) | payload | CRC-16/KERMIT(2, BE)
/// </summary>
public sealed partial class DyPanel : IDisposable
{
    static readonly HashSet<int> Vids = [0x1A86, 0x4348];
    static readonly HashSet<int> Pids = [0x7523, 0x5523];
    const int Baud = 1_000_000;
    const int ChunkSize = 498;
    const int TimeoutMs = 1000;
    public const int DefaultInterPacketMs = 12;
    const int PacketRetries = 3;
    const int BrightnessSettleMs = 20;
    /// <summary>A panel fényereje 0–100; e fölött már nem lesz világosabb.</summary>
    public const int MaxBrightness = 100;

    const byte TCtrl = 0x01, TData = 0x02;
    const byte CPower = 0x01, CBrightness = 0x02, CAnimation = 0x21;
    const byte CGifBegin = 0x04, CGifChunk = 0x02, CGifEnd = 0x0B;

    readonly SerialPort _sp;
    public string PortName => _sp.PortName;

    /// <summary>Várakozás a GIF-darabok között (az FPS teszt ezt változtatja).</summary>
    public int InterPacketMs { get; set; } = DefaultInterPacketMs;

    /// <summary>Hányszor kellett csomagot újraküldeni (hiányzó vagy hibás válasz miatt).</summary>
    public int Retries { get; private set; }

    DyPanel(string port)
    {
        _sp = new SerialPort(port, Baud, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            ReadTimeout = TimeoutMs,
            WriteTimeout = TimeoutMs,
            // a pyserial alapból bekapcsolja a DTR/RTS-t, a .NET nem – a hivatalos eszközzel egyezően
            DtrEnable = true,
            RtsEnable = true,
        };
        _sp.Open();
    }

    public static DyPanel Open(string? port = null)
    {
        port ??= FindPort() ?? throw new InvalidOperationException(
            "Panel not found. Check Device Manager (Ports – COM & LPT) " +
            "for a missing CH340 driver, or set it manually: --port COMx");
        return new DyPanel(port);
    }

    /// <summary>A VID/PID alapján megkeresi a panel COM portját (registry + éppen jelen lévő portok).</summary>
    public static string? FindPort()
    {
        var present = SerialPort.GetPortNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (usb is null) return null;

        foreach (var devName in usb.GetSubKeyNames())
        {
            var m = VidPidRegex().Match(devName);
            if (!m.Success) continue;
            int vid = Convert.ToInt32(m.Groups[1].Value, 16);
            int pid = Convert.ToInt32(m.Groups[2].Value, 16);
            if (!Vids.Contains(vid) || !Pids.Contains(pid)) continue;

            using var dev = usb.OpenSubKey(devName);
            if (dev is null) continue;
            foreach (var inst in dev.GetSubKeyNames())
            {
                using var p = dev.OpenSubKey(inst + @"\Device Parameters");
                if (p?.GetValue("PortName") is string portName && present.Contains(portName))
                    return portName;
            }
        }
        return null;
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();

    // ------------------------------------------------------------------ parancsok

    public bool Power(bool on) => Ok(Exchange(TCtrl, CPower, [(byte)(on ? 1 : 0)]));

    /// <summary>
    /// A panel erre a parancsra (mérve) soha nem válaszol, ezért nem várunk nyugtára: az Exchange itt
    /// 3 × 1 mp-re megakasztaná a képet. A rövid szünet után a következő parancs már külön érkezik.
    /// </summary>
    public void Brightness(int level)
    {
        var frame = BuildFrame(TCtrl, CBrightness, [(byte)Math.Clamp(level, 0, MaxBrightness)]);
        _sp.Write(frame, 0, frame.Length);
        Thread.Sleep(BrightnessSettleMs);
    }

    public bool Animation(int id) => Ok(Exchange(TCtrl, CAnimation, [(byte)id]));

    public bool SendGif(byte[] gif)
    {
        var begin = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(begin, (uint)gif.Length);
        BinaryPrimitives.WriteUInt32BigEndian(begin.AsSpan(4), Crc32(gif));
        var pl = Exchange(TCtrl, CGifBegin, begin);
        if (pl is null || pl.Length == 0 || pl[0] == 0x00) return false;

        if (pl[0] != 0x02) // 0x02 = ugyanez a tartalom már a panelen van, a chunkok kihagyhatók
        {
            ushort seq = 0;
            for (int off = 0; off < gif.Length; off += ChunkSize, seq++)
            {
                int len = Math.Min(ChunkSize, gif.Length - off);
                var chunk = new byte[2 + len];
                BinaryPrimitives.WriteUInt16BigEndian(chunk, seq);
                gif.AsSpan(off, len).CopyTo(chunk.AsSpan(2));
                if (!Ok(Exchange(TData, CGifChunk, chunk))) return false;
                if (InterPacketMs > 0) Thread.Sleep(InterPacketMs);
            }
        }
        return Ok(Exchange(TCtrl, CGifEnd, [0x01]));
    }

    static bool Ok(byte[]? payload) => payload is { Length: > 0 } && payload[0] != 0x00;

    // ------------------------------------------------------------------ keretezés

    byte[]? Exchange(byte transport, byte cmd, ReadOnlySpan<byte> payload)
    {
        var frame = BuildFrame(transport, cmd, payload);
        for (int i = 0; i < PacketRetries; i++)
        {
            if (i > 0) Retries++;
            _sp.DiscardInBuffer();
            _sp.Write(frame, 0, frame.Length);

            var head = ReadExact(6);
            if (head.Length < 6) continue;
            int len = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4));
            var rest = ReadExact(len + 2);

            var reply = ParseFrame([.. head, .. rest]);
            if (reply is { } r && r.Transport == transport && r.Cmd == cmd)
                return r.Payload;
        }
        return null;
    }

    byte[] ReadExact(int n)
    {
        var buf = new byte[n];
        int got = 0;
        try
        {
            while (got < n)
            {
                int r = _sp.Read(buf, got, n - got);
                if (r <= 0) break;
                got += r;
            }
        }
        catch (TimeoutException) { }
        return got == n ? buf : buf[..got];
    }

    public static byte[] BuildFrame(byte transport, byte cmd, ReadOnlySpan<byte> payload)
    {
        var f = new byte[8 + payload.Length];
        f[0] = (byte)'D'; f[1] = (byte)'Y'; f[2] = transport; f[3] = cmd;
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(4), (ushort)payload.Length);
        payload.CopyTo(f.AsSpan(6));
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(6 + payload.Length), Crc16Kermit(f.AsSpan(0, 6 + payload.Length)));
        return f;
    }

    public static (byte Transport, byte Cmd, byte[] Payload)? ParseFrame(byte[] raw)
    {
        if (raw.Length < 8 || raw[0] != 'D' || raw[1] != 'Y') return null;
        int len = BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(4));
        if (raw.Length != 8 + len) return null;
        if (Crc16Kermit(raw.AsSpan(0, raw.Length - 2)) != BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(raw.Length - 2)))
            return null;
        return (raw[2], raw[3], raw[6..^2]);
    }

    public static ushort Crc16Kermit(ReadOnlySpan<byte> data)
    {
        ushort crc = 0x0000;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0x8408) : (ushort)(crc >> 1);
        }
        return crc;
    }

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    public void Dispose() => _sp.Dispose();
}
