using SixLabors.ImageSharp.PixelFormats;

namespace PixelDash;

/// <summary>Zene mód: felül előadó, cím, album (a hosszú szöveg görget), alul 16 sávos spektrum.</summary>
public sealed class MusicView
{
    public const int FrameMs = 33;       // ~30 fps; a panel mérve 43-47-et bír
    const int W = FrameBuffer.W, H = FrameBuffer.H;
    const int LineHeight = 8;            // 2 sor ékezet + 5 sor betű + 1 üres
    const int BarMax = H - 3 * LineHeight - 1, BarStep = W / SpectrumAnalyzer.BandCount;

    static readonly Rgb24 ArtistColor = new(90, 170, 255), TitleColor = new(220, 220, 220), AlbumColor = new(150, 150, 150);
    static readonly Rgb24 Low = new(40, 200, 80), Mid = new(240, 180, 0), High = new(240, 50, 40);

    readonly Marquee _artist = new(ArtistColor), _title = new(TitleColor), _album = new(AlbumColor);

    public FrameBuffer Render(MediaInfo? media, AudioLevels audio, long now)
    {
        var fb = new FrameBuffer();
        _artist.Draw(fb, 0, media?.Artist ?? "", now);
        _title.Draw(fb, LineHeight, media?.Title ?? "NO MEDIA", now);
        _album.Draw(fb, 2 * LineHeight, media?.Album ?? "", now);

        for (int i = 0; i < SpectrumAnalyzer.BandCount; i++)
        {
            // csendben is marad egy pixel, hogy látszódjon a sáv helye
            int h = Math.Clamp((int)Math.Round(audio.Bands[i] * BarMax), 1, BarMax);
            int x = i * BarStep, low = Math.Min(h, BarMax * 6 / 10), mid = Math.Min(h, BarMax * 85 / 100);
            fb.FillRect(x, H - low, BarStep - 1, low, Low);
            fb.FillRect(x, H - mid, BarStep - 1, mid - low, Mid);
            fb.FillRect(x, H - h, BarStep - 1, h - mid, High);
        }
        return fb;
    }

    /// <summary>Egy szövegsor: ha kifér, középen áll; ha nem, rövid várakozás után körbe görget.</summary>
    sealed class Marquee(Rgb24 color)
    {
        const int Gap = 16, PixelMs = 2 * FrameMs, PauseMs = 2000;
        string? _raw;
        string _text = "";
        int _width;
        long _start;

        public void Draw(FrameBuffer fb, int top, string raw, long now)
        {
            if (raw != _raw)
            {
                _raw = raw;
                _text = Font3x5.Normalize(raw);
                _width = Font3x5.Width(_text);
                _start = now;
            }
            int y = top + Font3x5.AccentHeight;
            if (_text.Length == 0) return;
            if (_width <= W)
            {
                Font3x5.Draw(fb, (W - _width) / 2, y, _text, color);
                return;
            }
            int loop = _width + Gap;
            long t = (now - _start) % (PauseMs + (long)loop * PixelMs);
            int offset = t < PauseMs ? 0 : (int)((t - PauseMs) / PixelMs);
            Font3x5.Draw(fb, -offset, y, _text, color);
            Font3x5.Draw(fb, loop - offset, y, _text, color);
        }
    }
}
