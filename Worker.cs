using System.Collections.Concurrent;
using System.Diagnostics;

namespace PixelDash;

public enum Mode { Dashboard, Snake, Music }

/// <summary>
/// Háttérszál: ez birtokolja a panel-kapcsolatot és a méréseket, ez rajzol és küld.
/// A UI csak beállításokat (mód, fényerő) és billentyűket ad át neki.
/// </summary>
public sealed class Worker : IDisposable
{
    readonly string? _port;
    readonly int _intervalMs;
    readonly bool _useGpu;
    readonly AudioMonitor _audio;
    readonly Thread _thread;
    readonly CancellationTokenSource _cts = new();
    readonly AutoResetEvent _wake = new(false);
    readonly ConcurrentQueue<Keys> _keys = new();

    volatile Mode _mode;
    volatile int _brightness;
    volatile bool _brightnessDirty = true;
    volatile bool _sleepRequested;
    readonly ManualResetEventSlim _asleep = new(false);
    string _status = "Starting…";

    /// <summary>A háttérszálról hívódik.</summary>
    public event Action<string>? StatusChanged;
    /// <summary>Minden új képkockánál, a háttérszálról hívódik.</summary>
    public event Action<FrameBuffer>? FrameRendered;

    volatile DashMetric[] _rows;
    volatile int _top;
    volatile bool _rowsChanged;

    public Worker(string? port, double intervalSec, int brightness, bool useGpu, Mode mode, TopItem top, DashMetric[] rows, AudioMonitor audio)
    {
        _audio = audio;
        _rows = rows;
        _top = (int)top;
        _port = port;
        _intervalMs = (int)(intervalSec * 1000);
        _brightness = Math.Clamp(brightness, 0, DyPanel.MaxBrightness); // régi beállításban 255-ig mehetett
        _useGpu = useGpu;
        _mode = mode;
        _thread = new Thread(Run) { IsBackground = true, Name = "PixelDash worker" };
    }

    public void Start() => _thread.Start();

    public string Status => _status;

    public Mode Mode
    {
        get => _mode;
        set { _mode = value; _wake.Set(); }
    }

    public int Brightness
    {
        get => _brightness;
        set { _brightness = Math.Clamp(value, 0, DyPanel.MaxBrightness); _brightnessDirty = true; _wake.Set(); }
    }

    /// <summary>A dashboard 4 sora (azonnal újrarajzol).</summary>
    public DashMetric[] Rows
    {
        get => _rows;
        set { _rows = value; _rowsChanged = true; _wake.Set(); }
    }

    /// <summary>A felső, nagy betűs sor (azonnal újrarajzol).</summary>
    public TopItem Top
    {
        get => (TopItem)_top;
        set { _top = (int)value; _rowsChanged = true; _wake.Set(); }
    }

    public void Key(Keys k)
    {
        _keys.Enqueue(k);
        _wake.Set();
    }

    /// <summary>
    /// Alvás / kikapcsolt kijelző: a panelt letörli és kikapcsolja, és megvárja, míg ez megtörténik
    /// (legfeljebb 2,5 mp), hogy a gép elalvása előtt végezzen.
    /// </summary>
    public void Sleep()
    {
        if (!_thread.IsAlive) return;
        _asleep.Reset();
        _sleepRequested = true;
        _wake.Set();
        _asleep.Wait(2500);
    }

    /// <summary>Ébredés: újranyitja a panelt és újrarajzol.</summary>
    public void WakeUp()
    {
        _sleepRequested = false;
        _wake.Set();
    }

    /// <summary>Fekete kép, majd kikapcsolás; hibát nem dob (a panel lehet, hogy már nem elérhető).</summary>
    static void Blank(DyPanel panel)
    {
        try
        {
            panel.SendGif(new FrameBuffer().ToGif());
            panel.Power(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidOperationException or TimeoutException) { }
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
        var sw = Stopwatch.StartNew();
        Metrics? metrics = null; // csak akkor indul, ha kell (a GPU-mérő megnyitása lassú)

        DyPanel? panel = null;
        byte[] last = [];
        long retryAt = 0;

        Mode? current = null;
        SnakeGame? snake = null;
        long nextDash = 0;
        bool forceRedraw = false;

        MusicView? music = null;
        MediaWatcher? media = null;
        TimerResolution? timer = null;
        long nextMusic = 0;

        void ReleaseMusic()
        {
            _audio.Use(AudioUser.Panel, false);
            media?.Dispose();
            media = null;
            timer?.Dispose();
            timer = null;
        }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // ---- alvás: panel le, és várunk az ébredésig
                if (_sleepRequested)
                {
                    ReleaseMusic();
                    if (panel is not null)
                    {
                        Blank(panel);
                        panel.Dispose();
                        panel = null;
                        Log.Write("Panel cleared and powered off (sleep)");
                    }
                    SetStatus("Sleeping – panel off");
                    _asleep.Set();
                    WaitHandle.WaitAny([_wake, ct.WaitHandle]);
                    if (!_sleepRequested)
                    {
                        // ébredés: a panelt újranyitjuk (az USB is újraindulhatott), és mindent újrarajzolunk
                        Log.Write("Panel: resume, reopening");
                        retryAt = 0;
                        last = [];
                        nextDash = 0;
                        forceRedraw = true;
                    }
                    continue;
                }

                long now = sw.ElapsedMilliseconds;
                FrameBuffer? fb = null;

                var mode = _mode;
                bool switched = mode != current;
                if (switched)
                {
                    current = mode;
                    snake = mode == Mode.Snake ? new SnakeGame() : null;
                    music = mode == Mode.Music ? new MusicView() : null;
                    if (music is null) ReleaseMusic();
                    _keys.Clear();
                    nextDash = Math.Max(nextDash, now);
                }

                if (snake is not null)
                {
                    bool changed = switched || forceRedraw;
                    forceRedraw = false;
                    while (_keys.TryDequeue(out var k)) changed |= snake.HandleKey(k, now);
                    changed |= snake.Update(now);
                    if (changed) fb = snake.Render();
                }
                else if (music is not null)
                {
                    _keys.Clear();
                    _audio.Use(AudioUser.Panel, true);
                    media ??= new MediaWatcher();
                    timer ??= new TimerResolution();
                    if (now >= nextMusic)
                    {
                        fb = music.Render(media.Current, _audio.Levels, now);
                        nextMusic = Math.Max(nextMusic + MusicView.FrameMs, now);
                    }
                }
                else
                {
                    _keys.Clear();
                    if (metrics is null)
                    {
                        metrics = new Metrics(_useGpu);
                        // a CPU/hálózat mérésnek kell egy kis idő az első értékhez
                        nextDash = sw.ElapsedMilliseconds + 500;
                        continue;
                    }
                    if (_rowsChanged)
                    {
                        _rowsChanged = false;
                        nextDash = now;
                    }
                    if (now >= nextDash)
                    {
                        fb = Renderer.Render(metrics, (TopItem)_top, _rows);
                        nextDash = now + _intervalMs;
                    }
                }

                if (fb is not null) FrameRendered?.Invoke(fb);

                // ---- panel
                if ((fb is not null || _brightnessDirty) && now >= retryAt)
                {
                    try
                    {
                        if (panel is null)
                        {
                            panel = DyPanel.Open(_port);
                            panel.Power(true);
                            _brightnessDirty = true;
                            last = [];
                            SetStatus($"Panel: {panel.PortName}");
                        }
                        if (_brightnessDirty)
                        {
                            _brightnessDirty = false;
                            panel.Brightness(_brightness);
                        }
                        if (fb is not null)
                        {
                            var gif = music is not null ? fb.ToGifFast() : fb.ToGif();
                            // zene módban várakozás nélkül küldünk (--fpstest: így is hibátlan), különben nem lenne meg a 30 fps
                            panel.InterPacketMs = music is not null ? 0 : DyPanel.DefaultInterPacketMs;
                            if (!gif.AsSpan().SequenceEqual(last) && panel.SendGif(gif)) last = gif;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                                   or InvalidOperationException or TimeoutException)
                    {
                        // kihúzták / alvó mód / másik program fogja a portot -> később újra próbáljuk
                        SetStatus("No panel – " + ex.Message);
                        panel?.Dispose();
                        panel = null;
                        retryAt = now + 3000;
                    }
                }

                int wait = snake is not null ? 5
                    : music is not null ? (int)Math.Clamp(nextMusic - sw.ElapsedMilliseconds, 1, MusicView.FrameMs)
                    : (int)Math.Clamp(nextDash - sw.ElapsedMilliseconds, 1, 1000);
                WaitHandle.WaitAny([_wake, ct.WaitHandle], wait);
            }
        }
        finally
        {
            ReleaseMusic();
            // kilépéskor töröljük a panelt és kikapcsoljuk
            if (panel is not null) Blank(panel);
            panel?.Dispose();
            _asleep.Set();
            metrics?.Dispose();
        }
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
