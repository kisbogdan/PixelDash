namespace PixelDash;

/// <summary>Tray ikon + popup menü; a munkát a <see cref="Worker"/> végzi a háttérben.</summary>
public sealed class TrayApp : ApplicationContext
{
    static readonly int[] BrightnessLevels = [10, 30, 60, 100, 160, 255];

    readonly Worker _worker;
    readonly LedBarWorker _leds;
    readonly Settings _settings;
    readonly ToolStripMenuItem _rowsMenu;
    readonly SynchronizationContext _ui;
    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _status, _dashboard, _snake, _music, _brightness, _preview, _ledStatus, _ledMenu, _autostart;
    readonly Icon _icon;
    readonly PowerWatcher _power;
    PreviewForm? _form;

    public TrayApp(Worker worker, LedBarWorker leds, Settings settings)
    {
        _worker = worker;
        _leds = leds;
        _settings = settings;
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("No UI synchronization context");

        _status = new ToolStripMenuItem(worker.Status) { Enabled = false };
        _dashboard = new ToolStripMenuItem("Dashboard", null, (_, _) => SetMode(Mode.Dashboard));
        _snake = new ToolStripMenuItem("Snake", null, (_, _) => SetMode(Mode.Snake));
        _music = new ToolStripMenuItem("Music", null, (_, _) => SetMode(Mode.Music));
        _preview = new ToolStripMenuItem("Preview window", null, (_, _) => ShowPreview());
        _brightness = new ToolStripMenuItem("Brightness");
        foreach (int level in BrightnessLevels)
        {
            var item = new ToolStripMenuItem($"{Math.Round(level / 2.55)}%", null, (_, _) => { _worker.Brightness = level; _settings.Brightness = level; _settings.Save(); })
            { Tag = level };
            _brightness.DropDownItems.Add(item);
        }

        _ledStatus = new ToolStripMenuItem(leds.Status) { Enabled = false };
        _ledMenu = new ToolStripMenuItem("LED bar");
        foreach (var (effect, text) in new[]
        {
            (LedEffect.Thermal, "GPU temperature"),
            (LedEffect.Rainbow, "Rainbow"),
            (LedEffect.Scanner, "Scanner (temperature color)"),
            (LedEffect.Music, "Music (left/right level)"),
            (LedEffect.Off, "Off"),
        })
            _ledMenu.DropDownItems.Add(new ToolStripMenuItem(text, null, (_, _) => { _leds.Effect = effect; _settings.LedEffect = effect; _settings.Save(); }) { Tag = effect });
        var ledItems = new List<ToolStripItem> { new ToolStripSeparator(), _ledStatus, _ledMenu };
        if (SteamLedBar.IsSteamMachine() && !SteamLedBar.IsAdmin)
            ledItems.Add(new ToolStripMenuItem("Restart as administrator", null, (_, _) => RestartAsAdmin()));

        _autostart = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleAutostart())
        { Checked = Autostart.IsEnabled() };

        // a dashboard 4 sora, soronként választható érték
        _rowsMenu = new ToolStripMenuItem("Display rows");
        var topItem = new ToolStripMenuItem { Tag = "top" };
        foreach (var t in Enum.GetValues<TopItem>())
        {
            if (t == TopItem.Cpu) topItem.DropDownItems.Add(new ToolStripSeparator());
            topItem.DropDownItems.Add(new ToolStripMenuItem(DashMetrics.MenuName(t), null, (_, _) => SetTop(t)) { Tag = t });
        }
        _rowsMenu.DropDownItems.Add(topItem);
        _rowsMenu.DropDownItems.Add(new ToolStripSeparator());
        for (int row = 0; row < 4; row++)
        {
            var rowItem = new ToolStripMenuItem { Tag = row };
            foreach (var metric in DashMetrics.Selectable)
            {
                int r = row;
                rowItem.DropDownItems.Add(new ToolStripMenuItem(DashMetrics.MenuName(metric), null,
                    (_, _) => SetRow(r, metric)) { Tag = metric });
            }
            _rowsMenu.DropDownItems.Add(rowItem);
        }
        _rowsMenu.DropDownItems.Add(new ToolStripSeparator());
        _rowsMenu.DropDownItems.Add(new ToolStripMenuItem("Defaults", null, (_, _) =>
        {
            SetTop(TopItem.Clock);
            for (int i = 0; i < 4; i++) SetRow(i, DashMetrics.Default[i]);
        }));

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(
        [
            _status,
            new ToolStripSeparator(),
            _dashboard, _music, _snake,
            new ToolStripSeparator(),
            _rowsMenu,
            _brightness, _preview,
            .. ledItems,
            new ToolStripSeparator(),
            _autostart,
            new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()),
        ]);
        menu.Opening += (_, _) => RefreshMenu();

        _icon = MakeIcon();
        _tray = new NotifyIcon
        {
            Icon = _icon,
            Text = "PixelDash",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowPreview(); };

        // kijelentkezéskor / leállításkor is takarítsunk (panel és LED-sáv le)
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;

        // kikapcsolt kijelző / alvás: panel és LED-sáv le, ébredéskor vissza
        _power = new PowerWatcher();
        _power.DisplayChanged += on =>
        {
            if (on) { _worker.WakeUp(); _leds.WakeUp(); }
            else Task.WaitAll(Task.Run(_worker.Sleep), Task.Run(_leds.Sleep));
        };

        _worker.StatusChanged += s => _ui.Post(_ => OnStatus(s), null);
        _worker.FrameRendered += OnFrame;
        _leds.StatusChanged += s => _ui.Post(_ => _ledStatus.Text = s, null);
        _leds.FollowMusic = _worker.Mode == Mode.Music;
        RefreshMenu();
        _worker.Start();
        _leds.Start();

        if (_worker.Mode == Mode.Snake) ShowPreview();
    }

    void SetMode(Mode mode)
    {
        _worker.Mode = mode;
        _leds.FollowMusic = mode == Mode.Music;
        RefreshMenu();
        if (mode == Mode.Snake) ShowPreview();
        _form?.SetMode(mode);
    }

    void SetTop(TopItem top)
    {
        _worker.Top = top;
        _settings.Top = top;
        _settings.Save();
        RefreshMenu();
    }

    void SetRow(int row, DashMetric metric)
    {
        var rows = (DashMetric[])_worker.Rows.Clone();
        rows[row] = metric;
        _worker.Rows = rows;
        _settings.Rows = rows;
        _settings.Save();
        RefreshMenu();
    }

    void RefreshMenu()
    {
        var rows = _worker.Rows;
        foreach (var topMenu in _rowsMenu.DropDownItems.OfType<ToolStripMenuItem>().Where(i => "top".Equals(i.Tag)))
        {
            topMenu.Text = $"Top row: {DashMetrics.MenuName(_worker.Top)}";
            foreach (var item in topMenu.DropDownItems.OfType<ToolStripMenuItem>())
                item.Checked = (TopItem)item.Tag! == _worker.Top;
        }
        foreach (var rowItem in _rowsMenu.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Tag is int))
        {
            int r = (int)rowItem.Tag!;
            rowItem.Text = $"Row {r + 1}: {DashMetrics.MenuName(rows[r])}";
            foreach (ToolStripMenuItem item in rowItem.DropDownItems)
                item.Checked = (DashMetric)item.Tag! == rows[r];
        }
        _dashboard.Checked = _worker.Mode == Mode.Dashboard;
        _snake.Checked = _worker.Mode == Mode.Snake;
        _music.Checked = _worker.Mode == Mode.Music;
        foreach (ToolStripMenuItem item in _ledMenu.DropDownItems)
            item.Checked = (LedEffect)item.Tag! == _leds.Effect;
        foreach (ToolStripMenuItem item in _brightness.DropDownItems)
            item.Checked = (int)item.Tag! == _worker.Brightness;
    }

    void OnStatus(string s)
    {
        _status.Text = s;
        // a NotifyIcon szövege legfeljebb 127 karakter
        string tip = $"PixelDash – {s}";
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    void ShowPreview()
    {
        if (_form is null || _form.IsDisposed)
        {
            _form = new PreviewForm(_worker.Mode, _icon);
            _form.KeyPressed += _worker.Key;
            _form.FormClosed += (_, _) =>
            {
                _form = null;
                // a játék ablaka nélkül nem lehet irányítani -> vissza a dashboardra
                if (_worker.Mode == Mode.Snake) SetMode(Mode.Dashboard);
            };
        }
        _form.Show();
        _form.Activate();
    }

    // háttérszálról jön: a bitmapet ott készítjük el, a UI csak kicseréli
    void OnFrame(FrameBuffer fb)
    {
        if (_form is null) return;
        var bmp = fb.ToBitmap(PreviewForm.PixelScale);
        _ui.Post(_ =>
        {
            if (_form is { IsDisposed: false } f) f.SetFrame(bmp);
            else bmp.Dispose();
        }, null);
    }

    void RestartAsAdmin()
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = "runas",
        };
        foreach (var a in Program.Args.Append("--wait-instance")) psi.ArgumentList.Add(a);
        try
        {
            System.Diagnostics.Process.Start(psi);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // a UAC ablakban a Nem-et választották
        }
        ExitThread();
    }

    void ToggleAutostart()
    {
        bool want = !_autostart.Checked;
        bool ok = want ? Autostart.Enable(Program.Args) : Autostart.Disable();
        _autostart.Checked = Autostart.IsEnabled();
        if (!ok)
            MessageBox.Show(want ? "Could not enable starting with Windows."
                                 : "Could not disable starting with Windows.",
                "PixelDash", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e) => _ui.Send(_ => ExitThread(), null);

    /// <summary>Kis monitor ikon, a képernyőn a dashboard színes sávjaival (32×32, a Windows kicsinyíti).</summary>
    public static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            using var frame = new SolidBrush(Color.FromArgb(190, 195, 205));
            using var screen = new SolidBrush(Color.FromArgb(18, 22, 30));
            using var stand = new SolidBrush(Color.FromArgb(150, 155, 165));

            g.FillRectangle(frame, 1, 3, 30, 21);   // káva
            g.FillRectangle(screen, 3, 5, 26, 17);  // kijelző
            g.FillRectangle(stand, 13, 24, 6, 3);   // nyak
            g.FillRectangle(stand, 8, 27, 16, 2);   // talp

            // terhelés-oszlopok, mint a dashboardon
            (int H, Color C)[] bars =
            [
                (6, Color.FromArgb(40, 200, 80)),
                (10, Color.FromArgb(40, 200, 80)),
                (8, Color.FromArgb(40, 200, 80)),
                (12, Color.FromArgb(240, 180, 0)),
                (14, Color.FromArgb(240, 50, 40)),
            ];
            for (int i = 0; i < bars.Length; i++)
            {
                using var b = new SolidBrush(bars[i].C);
                g.FillRectangle(b, 5 + i * 5, 20 - bars[i].H, 3, bars[i].H);
            }
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    bool _exiting;

    protected override void ExitThreadCore()
    {
        if (_exiting) return;
        _exiting = true;
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
        _power.Dispose();
        _tray.Visible = false;
        _form?.Close();
        // mindkettő a saját szálán takarít (panel törlése, LED-sáv le) – párhuzamosan, hogy gyors legyen
        Task.WaitAll(Task.Run(_worker.Dispose), Task.Run(_leds.Dispose));
        _tray.Dispose();
        _icon.Dispose();
        base.ExitThreadCore();
    }
}

/// <summary>A panel tartalmának élő előnézete; Snake módban innen jönnek a billentyűk.</summary>
public sealed class PreviewForm : Form
{
    public const int PixelScale = 8;
    Bitmap? _frame;
    readonly Label _help;

    public event Action<Keys>? KeyPressed;

    public PreviewForm(Mode mode, Icon icon)
    {
        Text = "PixelDash";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(12, 12, 12);
        DoubleBuffered = true;

        _help = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 24,
            ForeColor = Color.Gray,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        Controls.Add(_help);
        ClientSize = new Size(FrameBuffer.W * PixelScale, FrameBuffer.H * PixelScale + _help.Height);
        SetMode(mode);
    }

    public void SetMode(Mode mode) => _help.Text = mode switch
    {
        Mode.Snake => "Arrows/WASD: steer · P: pause · Space: new game · Esc: back to dashboard",
        Mode.Music => "Music preview",
        _ => "Dashboard preview",
    };

    public void SetFrame(Bitmap bmp)
    {
        var old = _frame;
        _frame = bmp;
        old?.Dispose();
        Invalidate(new Rectangle(0, 0, bmp.Width, bmp.Height));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_frame is not null) e.Graphics.DrawImageUnscaled(_frame, 0, 0);
    }

    // a nyilakat a WinForms a fókuszváltáshoz használná – itt elkapjuk őket
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.Modifiers) != 0) return base.ProcessCmdKey(ref msg, keyData); // pl. Alt+F4
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Escape) { Close(); return true; }
        KeyPressed?.Invoke(key);
        return true;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _frame?.Dispose();
        base.OnFormClosed(e);
    }
}
