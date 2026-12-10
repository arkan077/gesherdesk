namespace GesherDesk;

/// <summary>
/// A bar that stays on top of every window while someone controls this computer,
/// with a button that ends the session immediately. It cannot be hidden or closed
/// any other way while the session lasts.
/// </summary>
sealed class SessionIndicatorForm : Form
{
    bool _allowClose;
    public event Action? DisconnectClicked;
    public event Action? SendFileClicked;
    string? _message;
    DateTime _messageAt;

    /// <summary>Shows a short note (file transfers) on the bar's second line for a while.</summary>
    public void ShowMessage(string text)
    {
        _message = text;
        _messageAt = DateTime.UtcNow;
    }

    public SessionIndicatorForm(string controllerName)
    {
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = true;
        Text = $"{AppInfo.Brand}: שליטה מרחוק פעילה";
        Icon = AppInfo.Icon;
        BackColor = Color.FromArgb(200, 30, 45);
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(640, 60);
        StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top);

        var label = new Label
        {
            Text = $"● {controllerName} שולט במחשב הזה",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleRight,
            Dock = DockStyle.Fill,
            Padding = new Padding(0, 0, 12, 0),
        };
        var disconnect = new Button
        {
            Text = "נתק עכשיו",
            Dock = DockStyle.Left,
            Width = 120,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = Color.FromArgb(200, 30, 45),
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
        };
        disconnect.Click += (_, _) => DisconnectClicked?.Invoke();
        var sendFile = new Button
        {
            Text = "שלח קובץ",
            Dock = DockStyle.Left,
            Width = 100,
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(160, 20, 35),
            Font = new Font("Segoe UI", 9.5f),
        };
        sendFile.Click += (_, _) => SendFileClicked?.Invoke();

        var stats = new Label
        {
            ForeColor = Color.FromArgb(255, 220, 220),
            Font = new Font("Segoe UI", 8.5f),
            Dock = DockStyle.Bottom,
            Height = 18,
            TextAlign = ContentAlignment.MiddleRight,
            Padding = new Padding(0, 0, 12, 0),
        };

        Controls.Add(label);
        Controls.Add(stats);
        Controls.Add(sendFile);
        Controls.Add(disconnect);

        // Blink gently so the session is hard to miss.
        var blink = new System.Windows.Forms.Timer { Interval = 800 };
        bool dim = false;
        blink.Tick += (_, _) =>
        {
            dim = !dim;
            label.ForeColor = dim ? Color.FromArgb(255, 210, 210) : Color.White;
            stats.Text = _message != null && (DateTime.UtcNow - _messageAt).TotalSeconds < 8 ? _message : $"התקבלו: {InputInjector.Moves} תנועות · {InputInjector.Clicks} לחיצות · {InputInjector.KeyPresses} מקשים · נחסמו: {InputInjector.Refused}";
        };
        blink.Start();
        FormClosed += (_, _) => blink.Dispose();
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            // Closing the bar means "end the session".
            e.Cancel = true;
            BeginInvoke(new Action(() => DisconnectClicked?.Invoke()));
            return;
        }
        base.OnFormClosing(e);
    }

    public void CloseForGood()
    {
        _allowClose = true;
        Close();
    }
}
