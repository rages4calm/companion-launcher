using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Companion.Launcher.Core;

namespace Companion.Launcher.Windows;

/// <summary>
/// The press-a-key control for an <see cref="OptionKind.Key"/> option (0.12.0). Click it, press Enter or Space, or press South
/// on a controller, and it reads "Press a key…"; the next key (or chord, for hotkeys) is the new binding. Escape cancels.
/// When it is not listening, Delete or Backspace clears the binding to "None". <see cref="Bound"/> reports the new value.
/// </summary>
public sealed class KeyCaptureBox : Control
{
    private readonly LauncherPalette palette;
    private KeyCapture? capture;
    private bool swallowUp;

    internal KeyCaptureBox(LauncherPalette palette, string value, bool chords)
    {
        this.palette = palette;
        Chords = chords;
        Value = KeyNames.Normalize(value, chords) ?? value;
        SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = true;
        Height = Px(34);
        Font = LauncherPalette.Font(11, FontStyle.Bold);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
    }

    public bool Chords { get; }
    public string Value { get; private set; }
    public bool Capturing => capture is not null;

    /// <summary>Another Key option on the page uses the same key: the box is edged in the error colour.</summary>
    public bool Clashes { get => clashes; set { clashes = value; Invalidate(); } }
    private bool clashes;

    /// <summary>Raised with the new SDL key name ("None" when cleared).</summary>
    public event Action<string>? Bound;

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => Capturing ? Tr("Press a key…") : KeyNames.Display(Value); set { } }

    public void Begin()
    {
        if (!Enabled) return;
        capture = new KeyCapture(Chords);
        if (!Focused) Focus();
        palette.Sound?.Invoke(UiSound.Accept);
        AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        Invalidate();
    }

    public void Cancel()
    {
        if (capture is null) return;
        capture = null;
        palette.Sound?.Invoke(UiSound.Back);
        Invalidate();
    }

    public void Clear() => Commit(KeyNames.None);

    private void Commit(string value)
    {
        capture = null;
        Invalidate();
        if (value == Value) return;
        Value = value;
        AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        Bound?.Invoke(value);
    }

    protected override bool IsInputKey(Keys keyData) => Capturing || base.IsInputKey(keyData);

    // While listening, no shortcut of the window (or its parents) may take the key first: it goes to OnKeyDown.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => !Capturing && base.ProcessCmdKey(ref msg, keyData);

    /// <summary>The numpad's name for the key message being handled, or null when it came from another key.</summary>
    private string? numpad;

    protected override bool ProcessKeyEventArgs(ref Message m)
    {
        numpad = NumpadName((Keys)(int)m.WParam, extended: ((long)m.LParam & 1 << 24) != 0);
        try { return base.ProcessKeyEventArgs(ref m); }
        finally { numpad = null; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.Handled = e.SuppressKeyPress = true;
        if (capture is null)
        {
            if (e.KeyCode is Keys.Enter or Keys.Space && !e.Alt && !e.Control) { Begin(); swallowUp = true; }
            else if (e.KeyCode is Keys.Delete or Keys.Back) Clear();
            else e.Handled = e.SuppressKeyPress = false;
            base.OnKeyDown(e);
            return;
        }
        swallowUp = false;
        if ((numpad ?? SdlName(e.KeyCode)) is not { } name) return;   // a key SDL has no stable name for: keep listening
        var result = capture.Down(name, e.Control && !name.EndsWith("Ctrl", StringComparison.Ordinal),
            e.Shift && !name.EndsWith("Shift", StringComparison.Ordinal), e.Alt && !name.EndsWith("Alt", StringComparison.Ordinal));
        Finish(result);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        e.Handled = true;
        if (swallowUp) { swallowUp = false; return; }
        if (capture is not null && SdlName(e.KeyCode, released: true) is { } name) Finish(capture.Up(name));
        base.OnKeyUp(e);
    }

    private void Finish(KeyCaptureResult result)
    {
        if (result.Outcome == KeyCaptureOutcome.Cancelled) Cancel();
        else if (result.Outcome == KeyCaptureOutcome.Bound) { Commit(result.Value!); palette.Sound?.Invoke(UiSound.Accept); }
    }

    protected override void OnClick(EventArgs e) { base.OnClick(e); if (!Capturing) Begin(); }
    protected override void OnLostFocus(EventArgs e) { capture = null; Invalidate(); base.OnLostFocus(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? palette.Surface);
        var box = new Rectangle(1, 1, Width - 3, Height - 3);
        using (var path = LauncherPalette.Rounded(box, Px(6)))
        {
            using var fill = new SolidBrush(Capturing ? Mix(palette.Background, palette.Rule, .18f) : palette.Background);
            g.FillPath(fill, path);
            var edge = Capturing || Focused ? palette.Rule : Clashes ? palette.Error : palette.Line;
            using var pen = new Pen(edge, Capturing || Focused || Clashes ? 2f : 1f);
            g.DrawPath(pen, path);
        }
        var none = !Capturing && Value == KeyNames.None;
        var colour = !Enabled ? palette.Muted : Capturing ? palette.Rule : none ? palette.Muted : palette.Text;
        using var font = Capturing || none ? LauncherPalette.Font(11, FontStyle.Italic) : null;
        TextRenderer.DrawText(g, Text, font ?? Font, box, colour,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private static Color Mix(Color a, Color b, float amount) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * amount), (int)(a.G + (b.G - a.G) * amount), (int)(a.B + (b.B - a.B) * amount));

    [DllImport("user32.dll")] private static extern short GetKeyState(int virtualKey);
    private static bool Down(Keys key) => (GetKeyState((int)key) & 0x8000) != 0;

    /// <summary>
    /// Windows sends the numpad's Enter, and its other keys while Num Lock is off, with the codes of the keys beside it. Only
    /// the message's "extended" bit tells them apart: set for the numpad's Enter, and clear for the rest of the numpad.
    /// </summary>
    private static string? NumpadName(Keys key, bool extended) => (key, extended) switch
    {
        (Keys.Return, true) => "Keypad Enter",
        (Keys.Insert, false) => "Keypad 0",
        (Keys.End, false) => "Keypad 1",
        (Keys.Down, false) => "Keypad 2",
        (Keys.PageDown, false) => "Keypad 3",
        (Keys.Left, false) => "Keypad 4",
        (Keys.Clear, false) => "Keypad 5",
        (Keys.Right, false) => "Keypad 6",
        (Keys.Home, false) => "Keypad 7",
        (Keys.Up, false) => "Keypad 8",
        (Keys.PageUp, false) => "Keypad 9",
        (Keys.Delete, false) => "Keypad .",
        _ => null
    };

    /// <summary>The SDL key name for a WinForms key, or null for one SDL has no stable name for.</summary>
    public static string? SdlName(Keys key, bool released = false)
    {
        switch (key)
        {
            case >= Keys.A and <= Keys.Z: return ((char)key).ToString();
            case >= Keys.D0 and <= Keys.D9: return ((char)key).ToString();
            case >= Keys.F1 and <= Keys.F24: return "F" + (key - Keys.F1 + 1);
            case >= Keys.NumPad0 and <= Keys.NumPad9: return "Keypad " + (key - Keys.NumPad0);
        }
        return key switch
        {
            Keys.Return => "Return",
            Keys.Escape => "Escape",
            Keys.Back => "Backspace",
            Keys.Tab => "Tab",
            Keys.Space => "Space",
            Keys.Delete => "Delete",
            Keys.Insert => "Insert",
            Keys.Home => "Home",
            Keys.End => "End",
            Keys.PageUp => "PageUp",
            Keys.PageDown => "PageDown",
            Keys.Up => "Up",
            Keys.Down => "Down",
            Keys.Left => "Left",
            Keys.Right => "Right",
            Keys.CapsLock => "CapsLock",
            Keys.NumLock => "Numlock",
            Keys.Scroll => "ScrollLock",
            Keys.PrintScreen => "PrintScreen",
            Keys.Pause => "Pause",
            Keys.Apps => "Application",
            Keys.Multiply => "Keypad *",
            Keys.Add => "Keypad +",
            Keys.Subtract => "Keypad -",
            Keys.Divide => "Keypad /",
            Keys.Decimal => "Keypad .",
            Keys.OemMinus => "-",
            Keys.Oemplus => "=",
            Keys.OemOpenBrackets => "[",
            Keys.OemCloseBrackets => "]",
            Keys.OemPipe => "\\",
            Keys.OemSemicolon => ";",
            Keys.OemQuotes => "'",
            Keys.Oemtilde => "`",
            Keys.Oemcomma => ",",
            Keys.OemPeriod => ".",
            Keys.OemQuestion => "/",
            Keys.LShiftKey => "Left Shift",
            Keys.RShiftKey => "Right Shift",
            Keys.LControlKey => "Left Ctrl",
            Keys.RControlKey => "Right Ctrl",
            Keys.LMenu => "Left Alt",
            Keys.RMenu => "Right Alt",
            Keys.LWin => "Left GUI",
            Keys.RWin => "Right GUI",
            // KeyDown reports the shared code; the side comes from the keyboard state (on release, either side will do).
            Keys.ShiftKey => !released && Down(Keys.RShiftKey) ? "Right Shift" : "Left Shift",
            Keys.ControlKey => !released && Down(Keys.RControlKey) ? "Right Ctrl" : "Left Ctrl",
            Keys.Menu => !released && Down(Keys.RMenu) ? "Right Alt" : "Left Alt",
            _ => null
        };
    }
}
