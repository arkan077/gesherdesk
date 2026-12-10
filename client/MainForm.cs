using System.Text.Json;
using System.Text.RegularExpressions;

namespace GesherDesk;

sealed class MainForm : Form
{
    static readonly Color Accent = Color.FromArgb(0, 122, 110);     // teal
    static readonly Color Ink = Color.FromArgb(30, 36, 44);
    static readonly Color Muted = Color.FromArgb(105, 115, 125);

    readonly Settings _settings = Settings.Load();
    readonly HostService _host;

    readonly Label _myId = new();
    readonly Label _myPassword = new();
    readonly Label _hostStatus = new();
    readonly LinkLabel _unattendedLink = new();
    readonly TextBox _remoteId = new();
    readonly TextBox _remotePassword = new();
    readonly Button _connect = new();
    readonly Label _controlStatus = new();
    readonly TextBox _serverUrl = new();
    readonly Button _relayToggle = new();
    readonly Label _relayInfo = new();
    EmbeddedRelay? _localRelay;

    public MainForm()
    {
        Text = "GesherDesk";
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(780, 520);
        BackColor = Color.FromArgb(244, 246, 248);

        BuildHeader();
        BuildHostCard();
        BuildControlCard();
        BuildServerRow();

        _host = new HostService(_settings, this);
        _host.Changed += RefreshHost;
        Load += async (_, _) =>
        {
            RefreshHost();
            if (_settings.RunLocalRelay) StartLocalRelay(showErrors: false);
            await _host.StartAsync();
        };
        FormClosing += (_, _) => { _host.Dispose(); _localRelay?.Dispose(); };
    }

    void BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Ink };
        header.Controls.Add(new Label
        {
            Text = "GesherDesk",
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 18f),
            AutoSize = true,
            Location = new Point(24, 12),
        });
        header.Controls.Add(new Label
        {
            Text = "גשר בין מחשבים: עזרה ושליטה מרחוק, רק באישור",
            ForeColor = Color.FromArgb(170, 220, 212),
            AutoSize = true,
            Location = new Point(230, 24),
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
        var card = Card(20, "אפשר שליטה מרחוק", "תן את המזהה והסיסמה למי שאתה רוצה שיעזור לך. תמיד תתבקש לאשר לפני שמישהו מתחבר.");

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
        _hostStatus.Location = new Point(18, 232);
        _hostStatus.Size = new Size(320, 40);

        _unattendedLink.AutoSize = true;
        _unattendedLink.Location = new Point(18, 274);
        _unattendedLink.LinkClicked += (_, _) =>
        {
            using var dlg = new UnattendedForm(_settings);
            dlg.ShowDialog(this);
            UpdateUnattendedLink();
        };
        UpdateUnattendedLink();

        card.Controls.AddRange(new Control[] { _myId, _myPassword, refresh, _hostStatus, _unattendedLink });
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

    void BuildServerRow()
    {
        Controls.Add(new Label { Text = "כתובת שרת:", ForeColor = Muted, AutoSize = true, Location = new Point(20, 412) });
        _serverUrl.Text = _settings.ServerUrl;
        _serverUrl.Location = new Point(110, 408);
        _serverUrl.Size = new Size(470, 28);
        _serverUrl.RightToLeft = RightToLeft.No;
        var save = new Button { Text = "שמור והתחבר מחדש", Location = new Point(590, 406), Size = new Size(170, 30), FlatStyle = FlatStyle.Flat };
        save.Click += async (_, _) =>
        {
            var url = _serverUrl.Text.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "ws" && uri.Scheme != "wss"))
            {
                MessageBox.Show(this, "הכתובת צריכה להתחיל ב-ws:// או wss://", "GesherDesk");
                return;
            }
            _settings.ServerUrl = url;
            _settings.Save();
            await _host.StartAsync();
        };
        Controls.Add(save);

        _relayToggle.Location = new Point(20, 452);
        _relayToggle.Size = new Size(210, 34);
        _relayToggle.FlatStyle = FlatStyle.Flat;
        _relayToggle.Click += async (_, _) =>
        {
            if (_localRelay == null)
            {
                if (!StartLocalRelay(showErrors: true)) return;
            }
            else
            {
                _localRelay.Dispose();
                _localRelay = null;
                _settings.RunLocalRelay = false;
                _settings.ServerUrl = Settings.PublicServer;
                _serverUrl.Text = _settings.ServerUrl;
                _settings.Save();
                UpdateRelayUi();
            }
            await _host.StartAsync();
        };
        _relayInfo.Location = new Point(240, 450);
        _relayInfo.Size = new Size(520, 44);
        _relayInfo.ForeColor = Muted;
        Controls.Add(_relayToggle);
        Controls.Add(_relayInfo);
        UpdateRelayUi();
    }

    /// <summary>Runs the built-in server on this computer and points this app at it.</summary>
    bool StartLocalRelay(bool showErrors)
    {
        try
        {
            var relay = new EmbeddedRelay();
            relay.Start();
            _localRelay = relay;
        }
        catch (Exception ex)
        {
            if (showErrors)
                MessageBox.Show(this, "לא ניתן להפעיל את השרת (אולי פורט 8080 תפוס):\n" + ex.Message, "GesherDesk");
            _settings.RunLocalRelay = false;
            _settings.Save();
            UpdateRelayUi();
            return false;
        }
        _settings.RunLocalRelay = true;
        _settings.ServerUrl = $"ws://127.0.0.1:{EmbeddedRelay.DefaultPort}";
        _settings.Save();
        _serverUrl.Text = _settings.ServerUrl;
        UpdateRelayUi();
        return true;
    }

    void UpdateRelayUi()
    {
        if (_localRelay != null)
        {
            _relayToggle.Text = "עצור את השרת במחשב הזה";
            _relayInfo.Text = $"השרת פועל. במחשב השני הזן בכתובת שרת:  {_localRelay.LanUrl}\n(עובד באותה רשת. אם Windows שואל על חומת אש, אשר גישה.)";
        }
        else
        {
            _relayToggle.Text = "הפעל שרת במחשב הזה";
            _relayInfo.Text = "ברירת המחדל היא השרת הציבורי, שעובד דרך האינטרנט. אפשר גם להפעיל שרת כאן לרשת המקומית בלבד.";
        }
    }

    void UpdateUnattendedLink()
    {
        _unattendedLink.Text = _settings.UnattendedEnabled
            ? "גישה ללא אישור: פעילה (שינוי)"
            : "גישה ללא אישור (למחשב שלך)...";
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
