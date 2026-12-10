using Microsoft.Win32;

namespace GesherDesk;

/// <summary>
/// Lets the owner of THIS computer turn on unattended access: connecting with a permanent
/// password skips the accept prompt. It can only be set here, at this computer, never by the
/// side that connects. The red session bar is still shown during every session.
/// </summary>
sealed class UnattendedForm : Form
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValue = "GesherDesk";

    readonly Settings _settings;
    readonly CheckBox _enabled = new();
    readonly TextBox _password = new();
    readonly TextBox _confirm = new();
    readonly CheckBox _autostart = new();
    readonly Label _error = new();

    public UnattendedForm(Settings settings)
    {
        _settings = settings;
        Text = "גישה ללא אישור";
        Font = new Font("Segoe UI", 10f);
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(470, 400);

        var info = new Label
        {
            Text = "מתאים למחשב שלך, כשאתה רוצה להתחבר אליו כשאף אחד לא יושב לידו.\n" +
                   "מי שמתחבר עם הסיסמה הקבועה לא יצטרך אישור. הפס האדום \"מישהו שולט במחשב\" עדיין יופיע, עם כפתור ניתוק.\n" +
                   "בחר סיסמה חזקה ואל תמסור אותה למי שלא צריך.",
            Location = new Point(16, 12),
            Size = new Size(438, 100),
        };

        _enabled.Text = "אפשר גישה ללא אישור למחשב הזה";
        _enabled.AutoSize = true;
        _enabled.Location = new Point(16, 120);
        _enabled.Checked = settings.UnattendedEnabled;
        _enabled.CheckedChanged += (_, _) => UpdateEnabled();

        var pwLabel = new Label { Text = "סיסמה קבועה (לפחות 8 תווים):", AutoSize = true, Location = new Point(16, 156) };
        _password.Location = new Point(16, 180);
        _password.Size = new Size(438, 28);
        _password.UseSystemPasswordChar = true;
        _password.RightToLeft = RightToLeft.No;
        _password.PlaceholderText = settings.UnattendedHash != null ? "השאר ריק כדי לשמור את הסיסמה הקיימת" : "";

        var confirmLabel = new Label { Text = "הקלד שוב:", AutoSize = true, Location = new Point(16, 216) };
        _confirm.Location = new Point(16, 240);
        _confirm.Size = new Size(438, 28);
        _confirm.UseSystemPasswordChar = true;
        _confirm.RightToLeft = RightToLeft.No;

        _autostart.Text = "הפעל את GesherDesk אוטומטית כשנכנסים ל-Windows";
        _autostart.AutoSize = true;
        _autostart.Location = new Point(16, 282);
        _autostart.Checked = IsAutostart();

        _error.ForeColor = Color.Firebrick;
        _error.Location = new Point(16, 312);
        _error.Size = new Size(438, 24);

        var save = new Button { Text = "שמור", Location = new Point(16, 350), Size = new Size(120, 34) };
        var cancel = new Button { Text = "ביטול", DialogResult = DialogResult.Cancel, Location = new Point(146, 350), Size = new Size(120, 34) };
        save.Click += (_, _) => Save();
        AcceptButton = save;
        CancelButton = cancel;

        Controls.AddRange(new Control[] { info, _enabled, pwLabel, _password, confirmLabel, _confirm, _autostart, _error, save, cancel });
        UpdateEnabled();
    }

    void UpdateEnabled()
    {
        _password.Enabled = _confirm.Enabled = _enabled.Checked;
    }

    void Save()
    {
        if (_enabled.Checked)
        {
            bool keepExisting = _password.Text.Length == 0 && _confirm.Text.Length == 0 && _settings.UnattendedHash != null;
            if (!keepExisting)
            {
                if (_password.Text.Length < 8) { _error.Text = "הסיסמה צריכה להכיל לפחות 8 תווים."; return; }
                if (_password.Text != _confirm.Text) { _error.Text = "הסיסמאות לא זהות."; return; }
                _settings.SetUnattendedPassword(_password.Text);
            }
            _settings.UnattendedEnabled = true;
        }
        else
        {
            _settings.UnattendedEnabled = false;
            _settings.UnattendedHash = _settings.UnattendedSalt = null;
        }
        _settings.Save();
        SetAutostart(_autostart.Checked);
        DialogResult = DialogResult.OK;
        Close();
    }

    static bool IsAutostart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) != null;
    }

    static void SetAutostart(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
    }
}
