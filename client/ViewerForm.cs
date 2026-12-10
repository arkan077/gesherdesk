using System.Text.Json;
using System.Threading.Channels;

namespace GesherDesk;

/// <summary>The controller's window: shows the remote screen and sends mouse and keyboard input.</summary>
sealed class ViewerForm : Form
{
    readonly RelayConnection _relay;
    readonly RemoteScreen _screen = new() { Dock = DockStyle.Fill };
    readonly Channel<object> _outgoing = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
    readonly Label _status;
    bool _ended;

    public ViewerForm(RelayConnection relay, string remoteId)
    {
        _relay = relay;
        Text = $"{AppInfo.Brand}: {remoteId}";
        Icon = AppInfo.Icon;
        Size = new Size(1280, 800);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.Black;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, BackColor = Color.FromArgb(28, 32, 40), Padding = new Padding(6, 4, 6, 4) };
        var disconnect = new Button { Text = "נתק", Width = 90, Height = 28, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(200, 30, 45) };
        disconnect.Click += (_, _) => Close();
        var win = new Button { Text = "מקש Windows", Width = 120, Height = 28, FlatStyle = FlatStyle.Flat, ForeColor = Color.White };
        win.Click += (_, _) => { Send(new { t = "kd", k = 0x5B }); Send(new { t = "ku", k = 0x5B }); _screen.Focus(); };
        _status = new Label { ForeColor = Color.Gainsboro, AutoSize = true, Padding = new Padding(10, 6, 0, 0), Text = "ממתין לתמונה..." };
        var sendFile = new Button { Text = "שלח קובץ", Width = 100, Height = 28, FlatStyle = FlatStyle.Flat, ForeColor = Color.White };
        sendFile.Click += (_, _) => PickAndSendFiles();
        var openFolder = new Button { Text = "קבצים שהתקבלו", Width = 130, Height = 28, FlatStyle = FlatStyle.Flat, ForeColor = Color.White };
        openFolder.Click += (_, _) =>
        {
            Directory.CreateDirectory(FileTransfer.ReceivedFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FileTransfer.ReceivedFolder) { UseShellExecute = true });
        };
        bar.Controls.AddRange(new Control[] { disconnect, win, sendFile, openFolder, _status });

        // Drop files on the remote screen to send them.
        AllowDrop = _screen.AllowDrop = true;
        _screen.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        _screen.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths) SendFiles(paths.Where(File.Exists).ToArray());
        };

        _receiver.Progress += (name, pct) => OnUi(() => Note($"מקבל {name}: {pct}%"));
        _receiver.Completed += (name, _) => OnUi(() => Note($"התקבל: {name} (לחץ \"קבצים שהתקבלו\")"));
        _receiver.Failed += (name, why) => OnUi(() => Note($"קבלת {name} נכשלה: {why}"));

        Controls.Add(_screen);
        Controls.Add(bar);

        _screen.Input += Send;
        _relay.BinaryMessage += OnFrame;
        _relay.TextMessage += OnText;
        _relay.Closed += _ => OnUi(() => RemoteEnded("החיבור לשרת נותק"));

        Shown += (_, _) => _screen.Focus();
        _statsTimer.Tick += (_, _) => UpdateStats();
        _statsTimer.Start();
        _ = Task.Run(SendLoop);
    }

    void Send(object message) => _outgoing.Writer.TryWrite(message);

    readonly FileReceiver _receiver = new();
    bool _sending;

    void Note(string text)
    {
        _remoteStatus = text;
        _remoteStatusAt = DateTime.UtcNow;
        _status.Text = text;
    }

    void PickAndSendFiles()
    {
        using var dlg = new OpenFileDialog { Multiselect = true, Title = "בחר קבצים לשליחה למחשב המרוחק" };
        if (dlg.ShowDialog(this) == DialogResult.OK) SendFiles(dlg.FileNames);
        _screen.Focus();
    }

    async void SendFiles(string[] paths)
    {
        if (paths.Length == 0) return;
        if (_sending) { Note("כבר נשלחים קבצים, המתן לסיום."); return; }
        _sending = true;
        try
        {
            foreach (var path in paths)
            {
                var name = Path.GetFileName(path);
                try
                {
                    await Task.Run(() => FileTransfer.SendAsync(_relay, path, pct => OnUi(() => Note($"שולח {name}: {pct}%"))));
                    Note($"נשלח: {name} (נשמר בשולחן העבודה של המחשב המרוחק, בתיקייה \"קבצים שהתקבלו\")");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Note($"שליחת {name} נכשלה: {ex.Message}");
                }
            }
        }
        finally { _sending = false; }
    }

    async Task SendLoop()
    {
        await foreach (var message in _outgoing.Reader.ReadAllAsync())
            await _relay.SendJsonAsync(message);
    }

    int _frames;
    DateTime _lastFrame = DateTime.MinValue;
    string _size = "";
    string? _remoteStatus;
    DateTime _remoteStatusAt = DateTime.MinValue;
    readonly System.Windows.Forms.Timer _statsTimer = new() { Interval = 1000 };

    void UpdateStats()
    {
        int fps = _frames;
        _frames = 0;
        if (_remoteStatus != null && (DateTime.UtcNow - _remoteStatusAt).TotalSeconds < 10) _status.Text = _remoteStatus;
        else if (_lastFrame == DateTime.MinValue) _status.Text = "ממתין לתמונה...";
        else if ((DateTime.UtcNow - _lastFrame).TotalSeconds > 4) _status.Text = "המסך לא מתעדכן: החיבור איטי או שהצד השני במסך מוגן (UAC/נעילה)";
        else _status.Text = $"מחובר · {_size} · {fps} תמונות/שנייה";
    }
    void OnFrame(byte[] jpeg)
    {
        Bitmap bmp;
        try
        {
            using var ms = new MemoryStream(jpeg);
            using var img = Image.FromStream(ms);
            bmp = new Bitmap(img);
        }
        catch (ArgumentException) { Send(new { t = "ack" }); return; }
        OnUi(() =>
        {
            _screen.SetFrame(bmp);
            _frames++;
            _lastFrame = DateTime.UtcNow;
            _size = $"{bmp.Width}×{bmp.Height}";
            Send(new { t = "ack" });   // lets the other side send the next frame
        });
    }

    void OnText(JsonElement m)
    {
        if (_receiver.Handle(m)) return;
        if (m.Str("t") == "status")
        {
            var text = m.Str("msg");
            OnUi(() => { _remoteStatus = text; _remoteStatusAt = DateTime.UtcNow; UpdateStats(); });
            return;
        }
        if (m.Str("type") == "ended") OnUi(() => RemoteEnded("הצד השני סיים את הסשן"));
    }

    void RemoteEnded(string reason)
    {
        if (_ended) return;
        _ended = true;
        MessageBox.Show(this, reason, AppInfo.Brand, MessageBoxButtons.OK, MessageBoxIcon.Information);
        Close();
    }

    void OnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); } catch (InvalidOperationException) { }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _statsTimer.Dispose();
        _receiver.Dispose();
        _screen.ReleaseKeys();
        _outgoing.Writer.TryComplete();
        if (!_ended && _relay.IsOpen)
        {
            // Best effort: tell the other side, then drop the connection.
            try { Task.Run(() => _relay.SendJsonAsync(new { type = "end" })).Wait(1000); } catch { }
        }
        _relay.Dispose();
        base.OnFormClosed(e);
    }
}

/// <summary>Draws the remote screen scaled to fit and turns local input into remote input messages.</summary>
sealed class RemoteScreen : Control
{
    Bitmap? _frame;
    readonly HashSet<int> _keysDown = new();
    DateTime _lastMove = DateTime.MinValue;

    public event Action<object>? Input;

    public RemoteScreen()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Color.Black;
    }

    public void SetFrame(Bitmap bmp)
    {
        var old = _frame;
        _frame = bmp;
        old?.Dispose();
        Invalidate();
    }

    Rectangle ImageRect()
    {
        if (_frame == null) return Rectangle.Empty;
        double scale = Math.Min((double)Width / _frame.Width, (double)Height / _frame.Height);
        int w = (int)(_frame.Width * scale), h = (int)(_frame.Height * scale);
        return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.Black);
        if (_frame == null) return;
        e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
        e.Graphics.DrawImage(_frame, ImageRect());
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

    bool ToRemote(Point p, out double x, out double y)
    {
        var r = ImageRect();
        x = y = 0;
        if (r.Width == 0 || r.Height == 0) return false;
        x = Math.Clamp((p.X - r.X) / (double)r.Width, 0, 1);
        y = Math.Clamp((p.Y - r.Y) / (double)r.Height, 0, 1);
        return true;
    }

    static int ButtonCode(MouseButtons b) => b switch { MouseButtons.Right => 1, MouseButtons.Middle => 2, _ => 0 };

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if ((DateTime.UtcNow - _lastMove).TotalMilliseconds < 15) return;   // ~60 moves/s is plenty
        _lastMove = DateTime.UtcNow;
        if (ToRemote(e.Location, out var x, out var y)) Input?.Invoke(new { t = "mm", x, y });
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (ToRemote(e.Location, out var x, out var y)) Input?.Invoke(new { t = "md", b = ButtonCode(e.Button), x, y });
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (ToRemote(e.Location, out var x, out var y)) Input?.Invoke(new { t = "mu", b = ButtonCode(e.Button), x, y });
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Input?.Invoke(new { t = "mw", d = e.Delta });
    }

    // Send every key to the remote side, including Tab, arrows and Alt combinations.
    protected override bool IsInputKey(Keys keyData) => true;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => false;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int vk = (int)e.KeyCode;
        _keysDown.Add(vk);
        Input?.Invoke(new { t = "kd", k = vk });
        e.Handled = e.SuppressKeyPress = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        int vk = (int)e.KeyCode;
        _keysDown.Remove(vk);
        Input?.Invoke(new { t = "ku", k = vk });
        e.Handled = true;
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        ReleaseKeys();
    }

    /// <summary>Lift every key we pressed, so nothing stays stuck on the remote side.</summary>
    public void ReleaseKeys()
    {
        foreach (var vk in _keysDown) Input?.Invoke(new { t = "ku", k = vk });
        _keysDown.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _frame?.Dispose();
        base.Dispose(disposing);
    }
}
