using System.Buffers;
using System.Buffers.Binary;
using SixLabors.ImageSharp.PixelFormats;

namespace PixelDash;

/// <summary>
/// Gyors, veszteségmentes GIF-kódoló egyetlen kis képhez. A paletta a képen ténylegesen használt színekből áll,
/// nincs színredukció (a WuQuantizer ideje nagyrészt erre megy el). A fájl szerkezete ugyanaz, mint amit az
/// ImageSharp küld a panelnek: GIF89a, globális színtábla, egy vezérlőblokk, egy kép.
/// </summary>
public static class GifWriter
{
    /// <summary>Null, ha a képen 256-nál több szín van, vagy túl nagy az egyszeri LZW-szótárhoz.</summary>
    public static byte[]? TryEncode(ReadOnlySpan<Rgb24> pixels, int width, int height)
    {
        // pixelenként legfeljebb egy új szótárbejegyzés készül: ennyi pixelnél a 4096-os szótár nem telhet be,
        // ezért a kódolónak nem kell menet közben szótárat törölnie
        if (pixels.Length != width * height || pixels.Length == 0 || pixels.Length > 4096 - 258) return null;

        var indices = new byte[pixels.Length];
        var palette = new List<Rgb24>(16);
        var lookup = new Dictionary<Rgb24, byte>(16);
        Rgb24 prev = default;
        int prevIndex = -1;
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            if (prevIndex < 0 || c != prev)
            {
                if (!lookup.TryGetValue(c, out byte idx))
                {
                    if (palette.Count == 256) return null;
                    idx = (byte)palette.Count;
                    palette.Add(c);
                    lookup[c] = idx;
                }
                prev = c;
                prevIndex = idx;
            }
            indices[i] = (byte)prevIndex;
        }

        int bits = 1;
        while (1 << bits < palette.Count) bits++;

        var o = new List<byte>(1024);
        o.AddRange("GIF89a"u8);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(size, (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(size[2..], (ushort)height);
        o.AddRange(size);
        o.AddRange([(byte)(0x80 | (bits - 1) << 4 | (bits - 1)), 0, 0]);
        for (int i = 0; i < 1 << bits; i++)
        {
            var c = i < palette.Count ? palette[i] : default;
            o.AddRange([c.R, c.G, c.B]);
        }
        o.AddRange([0x21, 0xF9, 4, 0, 0, 0, 0, 0]);   // vezérlőblokk: nincs átlátszó szín, nincs késleltetés
        o.AddRange([0x2C, 0, 0, 0, 0]);
        o.AddRange(size);
        o.Add(0);

        WriteLzw(o, indices, Math.Max(2, bits));
        o.Add(0x3B);
        return [.. o];
    }

    static void WriteLzw(List<byte> o, byte[] indices, int minBits)
    {
        o.Add((byte)minBits);

        int clear = 1 << minBits, next = clear + 2, codeBits = minBits + 1;
        int blockStart = o.Count, acc = 0, accBits = 0;
        o.Add(0); // az első adatblokk hossza, utólag írjuk be

        void PutByte(byte b)
        {
            if (o.Count - blockStart - 1 == 255)
            {
                o[blockStart] = 255;
                blockStart = o.Count;
                o.Add(0);
            }
            o.Add(b);
        }

        void Put(int code)
        {
            acc |= code << accBits;
            accBits += codeBits;
            for (; accBits >= 8; accBits -= 8, acc >>= 8) PutByte((byte)acc);
        }

        // szótár: [kód << minBits | következő szín] -> kód (0 = nincs; a 0 mindig egy szín kódja, új kód nem lehet)
        int tableSize = 4096 << minBits;
        var table = ArrayPool<ushort>.Shared.Rent(tableSize);
        try
        {
            Array.Clear(table, 0, tableSize);
            Put(clear);
            int cur = indices[0];
            for (int i = 1; i < indices.Length; i++)
            {
                int key = cur << minBits | indices[i];
                if (table[key] is var known && known != 0)
                {
                    cur = known;
                    continue;
                }
                Put(cur);
                // a dekóder egy bejegyzéssel le van maradva, ezért csak itt nő a kódhossz
                if (next == 1 << codeBits) codeBits++;
                table[key] = (ushort)next++;
                cur = indices[i];
            }
            Put(cur);
            if (next == 1 << codeBits && codeBits < 12) codeBits++;
            Put(clear + 1);
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(table);
        }

        if (accBits > 0) PutByte((byte)acc);
        o[blockStart] = (byte)(o.Count - blockStart - 1);
        o.Add(0);
    }
}
