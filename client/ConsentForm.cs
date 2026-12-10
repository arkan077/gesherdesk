namespace GesherDesk;

/// <summary>
/// Asks the person at this computer whether to allow a remote session.
/// Declines automatically when nobody answers within 30 seconds.
/// </summary>
sealed class ConsentForm : Form
{
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    readonly Button _decline;
    int _secondsLeft = 30;

    public ConsentForm(string controllerName)
    {
        Text = "GesherDesk: בקשת חיבור";
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = false;
        TopMost = true;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(460, 190);
        Font = new Font("Segoe UI", 10f);

        var message = new Label
        {
            Text = $"\"{controllerName}\" מבקש לצפות במסך שלך ולשלוט בעכבר ובמקלדת.\n\nלאשר את החיבור?",
            Location = new Point(20, 20),
            Size = new Size(420, 90),
        };
        var accept = new Button { Text = "אשר", DialogResult = DialogResult.Yes, Location = new Point(20, 130), Size = new Size(120, 36) };
        _decline = new Button { Text = "דחה (30)", DialogResult = DialogResult.No, Location = new Point(160, 130), Size = new Size(120, 36) };

        Controls.AddRange(new Control[] { message, accept, _decline });
        AcceptButton = _decline;   // Enter must not accept by accident
        CancelButton = _decline;

        _timer.Tick += (_, _) =>
        {
            if (--_secondsLeft <= 0)
            {
                DialogResult = DialogResult.No;
                Close();
            }
            else _decline.Text = $"דחה ({_secondsLeft})";
        };
        Shown += (_, _) => { Activate(); _timer.Start(); System.Media.SystemSounds.Exclamation.Play(); };
        FormClosed += (_, _) => _timer.Stop();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
