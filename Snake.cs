using SixLabors.ImageSharp.PixelFormats;

namespace PixelDash;

/// <summary>
/// Egyszerű snake: csak a játéklogika és a kirajzolás, I/O nélkül.
/// Felül 5 sor a pontszám, alatta 2×2 pixeles cellákból álló 32×24-es pálya.
/// </summary>
public sealed class SnakeGame
{
    const int Cell = 2, Cols = FrameBuffer.W / Cell, Top = 6;
    const int Rows = (FrameBuffer.H - Top) / Cell;
    const int StartTickMs = 200, MinTickMs = 80, SpeedUpMs = 6;

    static readonly Rgb24 HeadColor = new(120, 255, 120);
    static readonly Rgb24 BodyColor = new(30, 160, 60);
    static readonly Rgb24 FoodColor = new(255, 50, 40);
    static readonly Rgb24 Line = new(40, 40, 40);
    static readonly Rgb24 Title = new(120, 120, 120);
    static readonly Rgb24 Text = new(220, 220, 220);
    static readonly Rgb24 Over = new(255, 80, 60);

    public enum GameState { Playing, Paused, GameOver }

    readonly LinkedList<(int X, int Y)> _body = new();
    readonly HashSet<(int X, int Y)> _occupied = [];
    readonly Queue<(int X, int Y)> _turns = new();
    readonly Random _rng = new();
    (int X, int Y) _dir = (1, 0);
    (int X, int Y) _food;
    long _nextTick;
    long _blink = -1;

    public int Score { get; private set; }
    public GameState State { get; private set; }

    public SnakeGame() => Reset(0);

    void Reset(long now)
    {
        _body.Clear(); _occupied.Clear(); _turns.Clear();
        _dir = (1, 0);
        Score = 0;
        State = GameState.Playing;
        for (int i = 0; i < 3; i++) Add((Cols / 2 - 2 + i, Rows / 2));
        PlaceFood();
        _nextTick = now;
    }

    void Add((int, int) c) { _body.AddFirst(c); _occupied.Add(c); }

    void PlaceFood()
    {
        if (_occupied.Count >= Cols * Rows) { State = GameState.GameOver; return; }
        do _food = (_rng.Next(Cols), _rng.Next(Rows)); while (_occupied.Contains(_food));
    }

    void Turn((int X, int Y) d)
    {
        // több gyors gombnyomás is számít, de 180°-os fordulás nem
        var last = _turns.Count > 0 ? _turns.Last() : _dir;
        if (_turns.Count < 3 && d != last && d != (-last.X, -last.Y)) _turns.Enqueue(d);
    }

    /// <summary>Billentyű feldolgozása. Igaz, ha a kép megváltozott.</summary>
    public bool HandleKey(Keys key, long now)
    {
        switch (key)
        {
            case Keys.Up or Keys.W: Turn((0, -1)); return false;
            case Keys.Down or Keys.S: Turn((0, 1)); return false;
            case Keys.Left or Keys.A: Turn((-1, 0)); return false;
            case Keys.Right or Keys.D: Turn((1, 0)); return false;
            case Keys.P when State != GameState.GameOver:
                State = State == GameState.Paused ? GameState.Playing : GameState.Paused;
                _nextTick = now;
                return true;
            case Keys.Space or Keys.Enter when State == GameState.GameOver:
                Reset(now);
                return true;
        }
        return false;
    }

    /// <summary>Időléptetés (ms). Igaz, ha a kép megváltozott.</summary>
    public bool Update(long now)
    {
        if (State == GameState.Playing)
        {
            if (now < _nextTick) return false;
            Step();
            _nextTick = now + Math.Max(MinTickMs, StartTickMs - Score * SpeedUpMs);
            return true;
        }
        // szünetben / játék végén villog a felirat
        long b = now / 500;
        if (b == _blink) return false;
        _blink = b;
        return true;
    }

    void Step()
    {
        if (_turns.TryDequeue(out var d)) _dir = d;
        var h = _body.First!.Value;
        var next = (h.X + _dir.X, h.Y + _dir.Y);
        bool eats = next == _food;

        // a farok ebben a lépésben elmozdul, oda szabad lépni
        var tail = _body.Last!.Value;
        if (!eats) { _body.RemoveLast(); _occupied.Remove(tail); }

        if (next.Item1 is < 0 or >= Cols || next.Item2 is < 0 or >= Rows || _occupied.Contains(next))
        {
            if (!eats) { _body.AddLast(tail); _occupied.Add(tail); }
            State = GameState.GameOver;
            return;
        }

        Add(next);
        if (eats) { Score++; PlaceFood(); }
    }

    public FrameBuffer Render()
    {
        var fb = new FrameBuffer();
        const int W = FrameBuffer.W;

        Font3x5.Draw(fb, 0, 0, "SNAKE", Title);
        string score = Score.ToString();
        Font3x5.Draw(fb, W - Font3x5.Width(score), 0, score, Text);
        fb.FillRect(0, Top - 1, W, 1, Line);

        void Px((int X, int Y) c, Rgb24 col) => fb.FillRect(c.X * Cell, Top + c.Y * Cell, Cell, Cell, col);

        Px(_food, FoodColor);
        foreach (var c in _body) Px(c, BodyColor);
        Px(_body.First!.Value, State == GameState.GameOver ? Over : HeadColor);

        if (State != GameState.Playing && _blink % 2 == 0)
        {
            string[] lines = State == GameState.Paused ? ["PAUSE"] : ["GAME", "OVER"];
            int y = Top + (Rows * Cell - lines.Length * 14 + 4) / 2;
            foreach (var l in lines)
            {
                int x = (W - Font3x5.Width(l, 2)) / 2;
                fb.FillRect(x - 1, y - 1, Font3x5.Width(l, 2) + 2, 12, default);
                Font3x5.Draw(fb, x, y, l, State == GameState.Paused ? Text : Over, 2);
                y += 14;
            }
        }
        return fb;
    }
}
