using System.Text.Json;
using System.Text.RegularExpressions;

namespace GesherDesk;

sealed class MainForm : Form
{
    static readonly Color Accent = Color.FromArgb(0, 108, 245);     // Big Computers logo blue
    static readonly Color Ink = Color.FromArgb(30, 36, 44);
    static readonly Color Muted = Color.FromArgb(105, 115, 125);

    readonly Settings _settings = Settings.Load();
    readonly HostService _host;

    readonly Label _myId = new();
    readonly Label _myPassword = new();
    readonly Label _hostStatus = new();
    readonly TextBox _remoteId = new();
    readonly TextBox _remotePassword = new();
    readonly Button _connect = new();
    readonly Label _controlStatus = new();

    public MainForm()
    {
        Text = $"{AppInfo.Brand} · גרסה {AppInfo.Version}";
        Icon = AppInfo.Icon;
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(780, 404);
        BackColor = Color.FromArgb(244, 246, 248);

        BuildHeader();
        BuildHostCard();
        BuildControlCard();

        _host = new HostService(_settings, this);
        _host.Changed += RefreshHost;
        Load += async (_, _) =>
        {
            RefreshHost();
            await _host.StartAsync();
        };
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        FormClosing += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
            _host.Dispose();
        };
    }

    void BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Ink };
        header.Controls.Add(new PictureBox
        {
            Image = AppInfo.Logo,
            SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(44, 44),
            Location = new Point(20, 10),
        });
        header.Controls.Add(new Label
        {
            Text = AppInfo.Brand,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 17f),
            AutoSize = true,
            Location = new Point(74, 14),
        });
        header.Controls.Add(new Label
        {
            Text = $"גרסה {AppInfo.Version}",
            ForeColor = Color.FromArgb(160, 175, 190),
            AutoSize = true,
            Location = new Point(660, 24),
        });
        Controls.Add(header);
    }

    static Panel Card(int x, string title, string subtitle)
    {
        var card = new Panel { Location = new Point(x, 84), Size = new Size(358, 300), BackColor = Color.White };
        card.Controls.Add(new Label { Text = title, Font = new Font("Segoe UI Semibold", 13f), ForeColor = Ink, AutoSize = true, Location = new Point(18, 16) });
        card.Controls.Add(new Label { Text = subtitle, ForeColor = Muted, Size = new Size(320, 40), Location = new Point(18, 46) });
        return card;
    }

    void BuildHostCard()
    {
        var card = Card(20, "אפשר שליטה מרחוק", "לאחר בקשת חיבור תוכל לאשר או לדחות אותה. בזמן חיבור יופיע פס אדום עם כפתור ניתוק.");

        card.Controls.Add(new Label { Text = "המזהה שלך", ForeColor = Muted, AutoSize = true, Location = new Point(18, 96) });
        _myId.Font = new Font("Consolas", 22f, FontStyle.Bold);
        _myId.ForeColor = Ink;
        _myId.AutoSize = true;
        _myId.Location = new Point(14, 116);
        _myId.RightToLeft = RightToLeft.No;

        card.Controls.Add(new Label { Text = "סיסמה", ForeColor = Muted, AutoSize = true, Location = new Point(18, 170) });
        _myPassword.Font = new Font("Consolas", 18f, FontStyle.Bold);
        _myPassword.ForeColor = Accent;
        _myPassword.AutoSize = true;
        _myPassword.Location = new Point(14, 190);
        _myPassword.RightToLeft = RightToLeft.No;

        var refresh = new Button { Text = "סיסמה חדשה", Location = new Point(200, 192), Size = new Size(130, 32), FlatStyle = FlatStyle.Flat };
        refresh.Click += (_, _) => _host.RegeneratePassword();

        _hostStatus.ForeColor = Muted;
        _hostStatus.Location = new Point(18, 236);
        _hostStatus.Size = new Size(320, 56);

        card.Controls.AddRange(new Control[] { _myId, _myPassword, refresh, _hostStatus });

        // Running inside a Remote Desktop (RDP) session: once RDP disconnects, Windows has no
        // screen for this session, so nothing can be captured or clicked. Offer to hand the
        // session back to the computer's own screen instead of just disconnecting.
        if (SystemInformation.TerminalServerSession && !AppInfo.IsElevated)
        {
            _hostStatus.Size = new Size(320, 24);
            var toConsole = new Button
            {
                Text = "סגור את ה-RDP והשאר את המחשב זמין",
                Location = new Point(18, 262),
                Size = new Size(320, 32),
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(200, 110, 0),
            };
            toConsole.Click += (_, _) => ReturnSessionToConsole();
            card.Controls.Add(toConsole);
        }
        Controls.Add(card);
    }

    void BuildControlCard()
    {
        var card = Card(400, "שליטה במחשב מרוחק", "הזן את המזהה והסיסמה שקיבלת מהצד השני.");

        card.Controls.Add(new Label { Text = "מזהה המחשב המרוחק", ForeColor = Muted, AutoSize = true, Location = new Point(18, 96) });
        _remoteId.Location = new Point(18, 118);
        _remoteId.Size = new Size(320, 32);
        _remoteId.Font = new Font("Consolas", 14f);
        _remoteId.RightToLeft = RightToLeft.No;

        card.Controls.Add(new Label { Text = "סיסמה", ForeColor = Muted, AutoSize = true, Location = new Point(18, 160) });
        _remotePassword.Location = new Point(18, 182);
        _remotePassword.Size = new Size(320, 32);
        _remotePassword.Font = new Font("Consolas", 14f);
        _remotePassword.RightToLeft = RightToLeft.No;
        _remotePassword.UseSystemPasswordChar = true;

        _connect.Text = "התחבר";
        _connect.Location = new Point(18, 228);
        _connect.Size = new Size(320, 38);
        _connect.FlatStyle = FlatStyle.Flat;
        _connect.BackColor = Accent;
        _connect.ForeColor = Color.White;
        _connect.Font = new Font("Segoe UI Semibold", 11f);
        _connect.Click += async (_, _) => await ConnectAsync();
        AcceptButton = _connect;

        _controlStatus.ForeColor = Muted;
        _controlStatus.Location = new Point(18, 272);
        _controlStatus.Size = new Size(320, 24);

        card.Controls.AddRange(new Control[] { _remoteId, _remotePassword, _connect, _controlStatus });
        Controls.Add(card);
    }

    void ReturnSessionToConsole()
    {
        var ask = MessageBox.Show(this,
            "חיבור ה-RDP ייסגר, והמחשב יישאר מחובר ופתוח כדי ש-GesherDesk יוכל להציג אותו ולשלוט בו.\n" +
            "Windows יבקש הרשאת מנהל. להמשיך?",
            AppInfo.Brand, MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
        if (ask == DialogResult.OK) AppInfo.MoveSessionToConsole();
    }

    /// <summary>
    /// When the RDP window is closed, Windows leaves this session without a screen. If we run
    /// as administrator, move the session to the computer's own screen right away so it can
    /// still be seen and controlled. Without administrator rights the orange button does it.
    /// </summary>
    void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.RemoteDisconnect && AppInfo.IsElevated)
            AppInfo.MoveSessionToConsole();
    }

    void RefreshHost()
    {
        _myId.Text = _host.Id is { Length: 9 } id ? $"{id[..3]} {id[3..6]} {id[6..]}" : "--- --- ---";
        _myPassword.Text = _host.Password;
        _hostStatus.Text = _host.Status;
    }

    async Task ConnectAsync()
    {
        var id = Regex.Replace(_remoteId.Text, @"\D", "");
        if (id.Length != 9)
        {
            _controlStatus.Text = "המזהה צריך להכיל 9 ספרות.";
            return;
        }
        if (id == _host.Id)
        {
            _controlStatus.Text = "זה המזהה של המחשב הזה.";
            return;
        }

        _connect.Enabled = false;
        _controlStatus.Text = "מתחבר...";
        var relay = new RelayConnection();
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnText(JsonElement m)
        {
            if (m.Str("type") is "accepted" or "rejected" or "error") reply.TrySetResult(m);
        }
        void OnClosed(string reason) => reply.TrySetException(new Exception(reason));
        relay.TextMessage += OnText;
        relay.Closed += OnClosed;

        try
        {
            await relay.ConnectAsync(_settings.ServerUrl);
            await relay.SendJsonAsync(new
            {
                type = "connect",
                id,
                password = _remotePassword.Text.Trim(),
                name = $"{Environment.UserName}@{Environment.MachineName}",
            });
            _controlStatus.Text = "ממתין לאישור מהצד השני...";

            var m = await reply.Task.WaitAsync(TimeSpan.FromSeconds(45));
            relay.TextMessage -= OnText;
            relay.Closed -= OnClosed;

            if (m.Str("type") == "accepted")
            {
                _controlStatus.Text = "";
                _remotePassword.Clear();
                new ViewerForm(relay, $"{id[..3]} {id[3..6]} {id[6..]}").Show();
                return;
            }

            relay.Dispose();
            _controlStatus.Text = (m.Str("reason") ?? m.Str("code")) switch
            {
                "bad_password" => "סיסמה שגויה.",
                "declined" => "הצד השני דחה את הבקשה.",
                "locked" => "יותר מדי ניסיונות שגויים. נסה שוב בעוד כמה דקות.",
                "busy" => "המחשב המרוחק כבר בסשן אחר.",
                "not_found" => "המזהה לא נמצא, או שהמחשב לא מחובר.",
                "rate_limited" => "יותר מדי ניסיונות. המתן דקה.",
                "host_offline" => "המחשב המרוחק התנתק.",
                var other => "החיבור נכשל: " + other,
            };
        }
        catch (TimeoutException)
        {
            relay.Dispose();
            _controlStatus.Text = "לא התקבלה תשובה מהצד השני.";
        }
        catch (Exception ex)
        {
            relay.Dispose();
            _controlStatus.Text = "החיבור נכשל: " + ex.Message;
        }
        finally
        {
            _connect.Enabled = true;
        }
    }
}
