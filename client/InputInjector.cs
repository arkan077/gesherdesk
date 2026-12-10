using System.Runtime.InteropServices;
using System.Text.Json;
using static GesherDesk.NativeMethods;

namespace GesherDesk;

/// <summary>
/// Replays mouse and keyboard events from the controller on this machine (primary screen).
/// Wire format (JSON): {t:"mm",x,y} move, {t:"md"/"mu",b,x,y} button, {t:"mw",d} wheel,
/// {t:"kd"/"ku",k} key down/up with a Windows virtual-key code. x and y are 0..1.
/// </summary>
static class InputInjector
{
    static readonly HashSet<ushort> ExtendedKeys = new()
    {
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, // PgUp PgDn End Home arrows
        0x2D, 0x2E,                                     // Insert Delete
        0x5B, 0x5C, 0x5D,                               // Win keys, Apps
        0x6F, 0x90,                                     // Numpad divide, NumLock
        0xA3, 0xA5,                                     // Right Ctrl, Right Alt
    };

    static readonly HashSet<ushort> Down = new();
    static long _lastErrorReport;

    /// <summary>Raised (throttled) when Windows refuses injected input, e.g. over an elevated window.</summary>
    public static event Action<string>? Error;

    static void Inject(INPUT input)
    {
        if (SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>()) != 0) return;
        Refused++;
        int err = Marshal.GetLastWin32Error();
        if (Environment.TickCount64 - _lastErrorReport < 3000) return;
        _lastErrorReport = Environment.TickCount64;
        Error?.Invoke(err == 5
            ? "Windows חסם את הקלט: החלון בצד השני רץ כמנהל. הפעל שם את GesherDesk כמנהל (קליק ימני > הפעל כמנהל)."
            : $"Windows חסם את הקלט (שגיאה {err}).");
    }

    // Diagnostics shown on the session bar: what arrived, and what Windows refused.
    public static int Moves, Clicks, KeyPresses, Refused;

    public static void ResetStats() => Moves = Clicks = KeyPresses = Refused = 0;

    public static void Handle(JsonElement m)
    {
        switch (m.Str("t"))
        {
            case "mm": Moves++; break;
            case "md": Clicks++; break;
            case "kd": KeyPresses++; break;
        }
        switch (m.Str("t"))
        {
            case "mm": Move(m.Num("x"), m.Num("y")); break;
            case "md": Move(m.Num("x"), m.Num("y")); Button((int)m.Num("b"), true); break;
            case "mu": Move(m.Num("x"), m.Num("y")); Button((int)m.Num("b"), false); break;
            case "mw": Mouse(MOUSEEVENTF_WHEEL, 0, 0, unchecked((uint)(int)m.Num("d"))); break;
            case "kd": Key((ushort)m.Num("k"), true); break;
            case "ku": Key((ushort)m.Num("k"), false); break;
        }
    }

    /// <summary>Release any keys still held, so a dropped session never leaves a key stuck.</summary>
    public static void ReleaseAll()
    {
        foreach (var vk in Down.ToArray()) Key(vk, false);
        Down.Clear();
    }

    static void Move(double x, double y)
    {
        x = Math.Clamp(x, 0, 1);
        y = Math.Clamp(y, 0, 1);
        Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE, (int)(x * 65535), (int)(y * 65535), 0);
    }

    static void Button(int button, bool down)
    {
        uint flag = button switch
        {
            1 => down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP,
            2 => down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP,
            _ => down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP,
        };
        Mouse(flag, 0, 0, 0);
    }

    static void Mouse(uint flags, int dx, int dy, uint data)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } },
        };
        Inject(input);
    }

    static void Key(ushort vk, bool down)
    {
        if (vk == 0 || vk > 0xFE) return;
        if (down) Down.Add(vk); else Down.Remove(vk);

        uint flags = down ? 0 : KEYEVENTF_KEYUP;
        if (ExtendedKeys.Contains(vk)) flags |= KEYEVENTF_EXTENDEDKEY;
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKey(vk, 0), dwFlags = flags } },
        };
        Inject(input);
    }
}
