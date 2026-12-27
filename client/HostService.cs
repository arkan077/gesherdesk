using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GesherDesk;

/// <summary>
/// The "allow remote control" side. Keeps a connection to the relay, checks the password of
/// incoming requests, asks the person at this computer for consent, and while a session is
/// active streams the screen and replays the controller's input. A session is always visible
/// through <see cref="SessionIndicatorForm"/>, and can be ended from it at any moment.
/// </summary>
sealed class HostService : IDisposable
{
    const int MaxFailedAttempts = 5;
    static readonly TimeSpan LockoutTime = TimeSpan.FromMinutes(5);
    const string PasswordChars = "abcdefghjkmnpqrstuvwxyz23456789";

    readonly Settings _settings;
    readonly Control _ui;                  // used to marshal onto the UI thread
    RelayConnection? _relay;
    CancellationTokenSource? _captureCts;
    SessionIndicatorForm? _indicator;
    volatile bool _sessionActive;
    int _failedAttempts;
    DateTime _lockedUntil = DateTime.MinValue;
    bool _disposed;

    public string Password { get; private set; }
    public string? Id { get; private set; }

    public event Action? Changed;            // Id, Password or status changed (UI thread)
    public string Status { get; private set; } = "לא מחובר";

    public HostService(Settings settings, Control ui)
    {
        _settings = settings;
        _ui = ui;
        if (string.IsNullOrEmpty(settings.HostPassword))
        {
            settings.HostPassword = NewPassword();
            settings.Save();
        }
        Password = settings.HostPassword;
    }

    public static string NewPassword() =>
        string.Create(8, 0, (span, _) =>
        {
            for (int i = 0; i < span.Length; i++) span[i] = PasswordChars[RandomNumberGenerator.GetInt32(PasswordChars.Length)];
        });

    public void RegeneratePassword()
    {
        Password = _settings.HostPassword = NewPassword();
        _settings.Save();
        _failedAttempts = 0;
        RaiseChanged();
    }

    public async Task StartAsync()
    {
        StopRelay();
        SetStatus("מתחבר לשרת...");
        var relay = new RelayConnection();
        relay.TextMessage += OnText;
        relay.Closed += OnClosed;
        _relay = relay;
        try
        {
            await relay.ConnectAsync(_settings.ServerUrl);
            await relay.SendJsonAsync(new { type = "register", id = _settings.HostId, token = _settings.HostToken });
        }
        catch (Exception ex)
        {
            SetStatus("מתחבר לשרת... (בפעם הראשונה זה יכול לקחת עד דקה)");
            ScheduleReconnect(relay);
        }
    }

    void OnText(JsonElement m)
    {
        var type = m.Str("type");
        if (type == null)
        {
            if (m.Str("t") == "ack") { OnFrameAck(); return; }
            if (_sessionActive && _receiver != null && _receiver.Handle(m)) return;
            // Input from the controller: only honoured while a consented session is active.
            if (_sessionActive) InputInjector.Handle(m);
            return;
        }

        switch (type)
        {
            case "registered":
                _settings.HostId = Id = m.Str("id");
                _settings.HostToken = m.Str("token");
                _settings.Save();
                SetStatus("מוכן לקבל חיבור");
                break;

            case "request":
                OnUi(() => HandleRequest(m.Str("password") ?? "", m.Str("name") ?? "לא ידוע"));
                break;

            case "ended":
                OnUi(() => EndSession(notifyRelay: false));
                break;
        }
    }

    async void HandleRequest(string password, string name)
    {
        if (_relay == null) return;

        if (_sessionActive)
        {
            await _relay.SendJsonAsync(new { type = "reject", reason = "busy" });
            return;
        }
        if (DateTime.UtcNow < _lockedUntil)
        {
            await _relay.SendJsonAsync(new { type = "reject", reason = "locked" });
            return;
        }
        bool ok = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(Password));
        if (!ok)
        {
            if (++_failedAttempts >= MaxFailedAttempts)
            {
                _lockedUntil = DateTime.UtcNow + LockoutTime;
                _failedAttempts = 0;
                SetStatus("יותר מדי ניסיונות עם סיסמה שגויה. חיבורים חסומים ל-5 דקות.");
            }
            await _relay.SendJsonAsync(new { type = "reject", reason = "bad_password" });
            return;
        }
        _failedAttempts = 0;

        // A correct ID and password still require a local approval click before any screen or input is shared.
        var answer = MessageBox.Show(
            _ui,
            $"נציג התמיכה {name} מבקש לצפות במסך ולשלוט בעכבר ובמקלדת. לאשר את החיבור?",
            AppInfo.Brand,
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
        {
            SetStatus("בקשת חיבור נדחתה.");
            if (_relay != null) await _relay.SendJsonAsync(new { type = "reject", reason = "declined" });
            return;
        }

        if (_relay == null) return;
        await _relay.SendJsonAsync(new { type = "accept" });
        StartSession(name);
    }

    void StartSession(string name)
    {
        _sessionActive = true;
        InputInjector.ResetStats();
        _indicator = new SessionIndicatorForm(name);
        _indicator.DisconnectClicked += () => EndSession(notifyRelay: true);
        _indicator.SendFileClicked += SendFilesFromHere;
        _indicator.Show();

        // Files the controller sends land on this computer's desktop; the bar says so.
        _receiver = new FileReceiver();
        _receiver.Progress += (name, pct) => OnUi(() => _indicator?.ShowMessage($"מקבל {name}: {pct}%"));
        _receiver.Completed += (name, _) => OnUi(() => _indicator?.ShowMessage($"התקבל: {name} (בתיקייה \"קבצים שהתקבלו\" בשולחן העבודה)"));
        _receiver.Failed += (name, why) => OnUi(() => _indicator?.ShowMessage($"קבלת {name} נכשלה: {why}"));
        SetStatus($"בשליטה מרחוק על ידי {name}");

        _captureCts = new CancellationTokenSource();
        var token = _captureCts.Token;
        var relay = _relay!;
        _inputError = msg => _ = relay.SendJsonAsync(new { t = "status", msg });
        InputInjector.Error += _inputError;
        _ = Task.Run(() => CaptureLoop(relay, token));
    }

    // Flow control: at most this many frames on their way to the controller. The controller
    // acknowledges each frame it shows, so a slow connection lowers the frame rate instead of
    // building up a queue that makes the remote screen lag seconds behind.
    const int MaxFramesInFlight = 2;
    int _framesInFlight;
    Action<string>? _inputError;
    FileReceiver? _receiver;

    /// <summary>The person at this computer sends files to the controller (UI thread).</summary>
    async void SendFilesFromHere()
    {
        var relay = _relay;
        if (!_sessionActive || relay == null) return;
        using var dlg = new OpenFileDialog { Multiselect = true, Title = "בחר קבצים לשליחה" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        foreach (var path in dlg.FileNames)
        {
            var name = Path.GetFileName(path);
            try
            {
                await Task.Run(() => FileTransfer.SendAsync(relay, path,
                    pct => OnUi(() => _indicator?.ShowMessage($"שולח {name}: {pct}%"))));
                _indicator?.ShowMessage($"נשלח: {name}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _indicator?.ShowMessage($"שליחת {name} נכשלה: {ex.Message}");
            }
        }
    }

    async Task CaptureLoop(RelayConnection relay, CancellationToken ct)
    {
        const int frameMs = 66;                 // up to ~15 frames per second
        const int ackTimeoutMs = 3000;          // a frame dropped on the way must not stall us
        const int refreshMs = 2000;             // resend an unchanged screen this often
        using var capturer = new ScreenCapturer();
        Volatile.Write(ref _framesInFlight, 0);
        byte[]? lastHash = null;
        var sinceSend = Stopwatch.StartNew();
        long lastErrorReport = 0;

        while (!ct.IsCancellationRequested && relay.IsOpen)
        {
            try
            {
                if (Volatile.Read(ref _framesInFlight) >= MaxFramesInFlight)
                {
                    if (sinceSend.ElapsedMilliseconds < ackTimeoutMs) { await Task.Delay(10, ct); continue; }
                    Volatile.Write(ref _framesInFlight, 0);
                }

                var sw = Stopwatch.StartNew();
                byte[] jpeg;
                try { jpeg = capturer.CaptureJpeg(); }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                {
                    // Happens on the secure desktop (UAC prompt, lock screen): try again shortly,
                    // and tell the controller why the picture is not updating.
                    if (lastErrorReport == 0 || Environment.TickCount64 - lastErrorReport > 5000)
                    {
                        lastErrorReport = Environment.TickCount64;
                        var msg = ex is System.ComponentModel.Win32Exception
                            ? "אין מסך זמין במחשב המרוחק: הוא נעול, או שחיבור RDP אליו נותק או פעיל. " +
                              "אם נכנסת אליו ב-RDP, לחץ שם על \"סגור את ה-RDP והשאר את המחשב זמין\"."
                            : $"לכידת המסך נכשלה: {ex.GetType().Name}: {ex.Message}";
                        await relay.SendJsonAsync(new { t = "status", msg });
                    }
                    await Task.Delay(500, ct);
                    continue;
                }

                var hash = SHA1.HashData(jpeg);
                bool unchanged = lastHash != null && hash.AsSpan().SequenceEqual(lastHash);
                if (!unchanged || sinceSend.ElapsedMilliseconds >= refreshMs)
                {
                    Interlocked.Increment(ref _framesInFlight);
                    await relay.SendAsync(jpeg, WebSocketMessageType.Binary);
                    lastHash = hash;
                    sinceSend.Restart();
                }

                var wait = frameMs - (int)sw.ElapsedMilliseconds;
                if (wait > 0) await Task.Delay(wait, ct);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    void OnFrameAck()
    {
        if (Interlocked.Decrement(ref _framesInFlight) < 0) Volatile.Write(ref _framesInFlight, 0);
    }

    /// <summary>Ends the current session (UI thread).</summary>
    public void EndSession(bool notifyRelay)
    {
        if (!_sessionActive) return;
        _sessionActive = false;
        _captureCts?.Cancel();
        _captureCts = null;
        if (_inputError != null) { InputInjector.Error -= _inputError; _inputError = null; }
        InputInjector.ReleaseAll();
        _receiver?.Dispose();
        _receiver = null;
        if (notifyRelay && _relay != null) _ = _relay.SendJsonAsync(new { type = "end" });
        _indicator?.CloseForGood();
        _indicator = null;
        SetStatus("הסשן הסתיים. מוכן לקבל חיבור.");
    }

    void OnClosed(string reason)
    {
        var relay = _relay;
        OnUi(() =>
        {
            EndSession(notifyRelay: false);
            SetStatus("החיבור לשרת נותק. מנסה שוב...");
        });
        if (relay != null) ScheduleReconnect(relay);
    }

    void ScheduleReconnect(RelayConnection failed)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(5000);
            if (!_disposed && ReferenceEquals(_relay, failed))
                OnUi(async () => await StartAsync());
        });
    }

    void StopRelay()
    {
        if (_relay == null) return;
        _relay.TextMessage -= OnText;
        _relay.Closed -= OnClosed;
        _relay.Dispose();
        _relay = null;
    }

    void SetStatus(string status)
    {
        Status = status;
        RaiseChanged();
    }

    void RaiseChanged()
    {
        if (_ui.IsDisposed) return;
        if (_ui.InvokeRequired) OnUi(() => Changed?.Invoke());
        else Changed?.Invoke();
    }

    void OnUi(Action action)
    {
        if (_ui.IsDisposed || !_ui.IsHandleCreated) return;
        try { _ui.BeginInvoke(action); } catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        _disposed = true;
        if (_sessionActive) EndSession(notifyRelay: true);
        StopRelay();
    }
}
