using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Companion.Launcher.Core;

namespace Companion.Launcher.Avalonia;

/// <summary>
/// The press-a-key control for an <see cref="OptionKind.Key"/> option (0.12.0). Click it, press Enter or Space, or press South
/// on a controller, and it reads "Press a key…"; the next key (or chord, for hotkeys) is the new binding. Escape cancels.
/// When it is not listening, Delete or Backspace clears the binding to "None". <see cref="Bound"/> reports the new value.
/// </summary>
public sealed class KeyCaptureButton : Button
{
    KeyCapture? capture;

    public KeyCaptureButton(string value, bool chords)
    {
        Chords = chords;
        Value = KeyNames.Normalize(value, chords) ?? value;
        HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch;
        HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Center;
        FontWeight = FontWeight.SemiBold;
        // Tunnel: the window's Tab and arrow navigation, and this button's own Enter/Space click, never see a key meant for binding.
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUpTunnel, RoutingStrategies.Tunnel);
        Click += (_, _) => { if (!Capturing) Begin(); };
        Show();
    }

    protected override Type StyleKeyOverride => typeof(Button);

    public bool Chords { get; }
    public string Value { get; private set; }
    public bool Capturing => capture is not null;

    /// <summary>Another Key option on the page uses the same key: the edge turns the error colour.</summary>
    public IBrush? ClashBrush { get; set; }
    bool clashes;
    public bool Clashes { get => clashes; set { clashes = value; Show(); } }

    /// <summary>Raised with the new SDL key name ("None" when cleared).</summary>
    public event Action<string>? Bound;

    /// <summary>Plays the moment's interface sound (set by the view).</summary>
    public Action<UiSound>? Sound { get; set; }

    public void Begin()
    {
        if (!IsEffectivelyEnabled) return;
        capture = new KeyCapture(Chords);
        Focus();
        Sound?.Invoke(UiSound.Accept);
        Show();
    }

    public void Cancel()
    {
        if (capture is null) return;
        capture = null;
        Sound?.Invoke(UiSound.Back);
        Show();
    }

    public void Clear() => Commit(KeyNames.None);

    void Commit(string value)
    {
        capture = null;
        Show();
        if (value == Value) return;
        Value = value;
        Show();
        Bound?.Invoke(value);
    }

    void Show()
    {
        Content = Capturing ? Tr("Press a key…") : KeyNames.Display(Value);
        FontStyle = Capturing || Value == KeyNames.None ? FontStyle.Italic : FontStyle.Normal;
        BorderBrush = clashes && !Capturing ? ClashBrush : null;
        BorderThickness = clashes && !Capturing ? new global::Avalonia.Thickness(2) : default;
        global::Avalonia.Automation.AutomationProperties.SetName(this, Capturing ? Tr("Press a key") : KeyNames.Display(Value));
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        capture = null;
        Show();
        base.OnLostFocus(e);
    }

    void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (capture is null)
        {
            if (e.Key is Key.Delete or Key.Back) { Clear(); e.Handled = true; }
            return;   // Enter and Space reach the button and start listening
        }
        e.Handled = true;
        if ((NumpadName(e.PhysicalKey) ?? SdlName(e.Key)) is not { } name) return;
        var modifiers = e.KeyModifiers;
        Finish(capture.Down(name,
            modifiers.HasFlag(KeyModifiers.Control) && !name.EndsWith("Ctrl", StringComparison.Ordinal),
            modifiers.HasFlag(KeyModifiers.Shift) && !name.EndsWith("Shift", StringComparison.Ordinal),
            modifiers.HasFlag(KeyModifiers.Alt) && !name.EndsWith("Alt", StringComparison.Ordinal)));
    }

    void OnKeyUpTunnel(object? sender, KeyEventArgs e)
    {
        if (capture is null) return;
        e.Handled = true;
        if ((NumpadName(e.PhysicalKey) ?? SdlName(e.Key)) is { } name) Finish(capture.Up(name));
    }

    void Finish(KeyCaptureResult result)
    {
        if (result.Outcome == KeyCaptureOutcome.Cancelled) Cancel();
        else if (result.Outcome == KeyCaptureOutcome.Bound) { Commit(result.Value!); Sound?.Invoke(UiSound.Accept); }
    }

    /// <summary>
    /// The numpad's name for a key, by where it sits on the keyboard, or null for any other key. Its Enter always, and the rest
    /// while Num Lock is off, arrive as the <see cref="Key"/> of the keys beside the numpad.
    /// </summary>
    static string? NumpadName(PhysicalKey key) => key switch
    {
        PhysicalKey.NumPadEnter => "Keypad Enter",
        PhysicalKey.NumPadDecimal => "Keypad .",
        PhysicalKey.NumPadEqual => "Keypad =",
        PhysicalKey.NumPad0 => "Keypad 0",
        PhysicalKey.NumPad1 => "Keypad 1",
        PhysicalKey.NumPad2 => "Keypad 2",
        PhysicalKey.NumPad3 => "Keypad 3",
        PhysicalKey.NumPad4 => "Keypad 4",
        PhysicalKey.NumPad5 => "Keypad 5",
        PhysicalKey.NumPad6 => "Keypad 6",
        PhysicalKey.NumPad7 => "Keypad 7",
        PhysicalKey.NumPad8 => "Keypad 8",
        PhysicalKey.NumPad9 => "Keypad 9",
        _ => null
    };

    /// <summary>The SDL key name for an Avalonia key, or null for one SDL has no stable name for.</summary>
    public static string? SdlName(Key key)
    {
        switch (key)
        {
            case >= Key.A and <= Key.Z: return ((char)('A' + (key - Key.A))).ToString();
            case >= Key.D0 and <= Key.D9: return ((char)('0' + (key - Key.D0))).ToString();
            case >= Key.F1 and <= Key.F24: return "F" + (key - Key.F1 + 1);
            case >= Key.NumPad0 and <= Key.NumPad9: return "Keypad " + (key - Key.NumPad0);
        }
        return key switch
        {
            Key.Enter => "Return",
            Key.Escape => "Escape",
            Key.Back => "Backspace",
            Key.Tab => "Tab",
            Key.Space => "Space",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            Key.CapsLock => "CapsLock",
            Key.NumLock => "Numlock",
            Key.Scroll => "ScrollLock",
            Key.PrintScreen => "PrintScreen",
            Key.Pause => "Pause",
            Key.Apps => "Application",
            Key.Multiply => "Keypad *",
            Key.Add => "Keypad +",
            Key.Subtract => "Keypad -",
            Key.Divide => "Keypad /",
            Key.Decimal => "Keypad .",
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemPipe => "\\",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemTilde => "`",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.LeftShift => "Left Shift",
            Key.RightShift => "Right Shift",
            Key.LeftCtrl => "Left Ctrl",
            Key.RightCtrl => "Right Ctrl",
            Key.LeftAlt => "Left Alt",
            Key.RightAlt => "Right Alt",
            Key.LWin => "Left GUI",
            Key.RWin => "Right GUI",
            _ => null
        };
    }
}
