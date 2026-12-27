namespace Companion.Launcher.Input;

/// <summary>What a controller asks the launcher to do. Each shell maps these onto its own focus system.</summary>
public enum UiCommand { Up, Down, Left, Right, Accept, Back, PreviousPage, NextPage, Play }

/// <summary>
/// Turns controller state into launcher commands, the way a console menu behaves: a press acts once, a held
/// direction repeats after a pause, the left stick works like the D-pad, and any connected controller can drive.
/// Positional: South confirms and East goes back on every controller (Xbox A/B, PlayStation ✕/○, Nintendo B/A), as
/// SDL3 and Steam Input map them; the footer shows the label printed on the button so the player is never guessing.
/// GUI-free and clock-driven so it is tested without hardware.
/// </summary>
public sealed class PadNavigator
{
    public static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(380);
    public static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(95);
    /// <summary>How long East must be held to leave a page that uses the buttons itself (the Controller page).</summary>
    public static readonly TimeSpan HoldToLeave = TimeSpan.FromMilliseconds(900);

    /// <summary>A plain joystick's axis held this long rests there (a pedal, a throttle): it stops moving the focus (0.24.0).</summary>
    public static readonly TimeSpan RestingAxis = TimeSpan.FromSeconds(4);

    private const double StickOn = 0.6, StickOff = 0.4;
    private readonly HashSet<UiCommand> held = new();
    private readonly Dictionary<UiCommand, TimeSpan> nextRepeat = new();
    private readonly HashSet<UiCommand> stickHeld = new();
    private readonly Dictionary<(string Device, UiCommand Command), TimeSpan> axisSince = new();
    private TimeSpan? backSince;
    private bool backFired;
    private bool primed;

    /// <summary>The controller that last pressed something: its labels go in the footer.</summary>
    public ControllerDeviceInfo? LastDevice { get; private set; }

    /// <summary>When true (a page that tests the buttons), only a long hold of East does anything.</summary>
    public bool ButtonsInUse { get; set; }

    /// <summary>0 to 1 while East is held on such a page, for a hold indicator.</summary>
    public double HoldProgress { get; private set; }

    /// <summary>
    /// Feeds one poll of every connected controller and returns the commands to act on, in order.
    /// Buttons already down at the first poll (or when the window regains focus, see <see cref="Reset"/>) are ignored
    /// until released, so the press that launched or focused the launcher does not also act inside it.
    /// </summary>
    public IReadOnlyList<UiCommand> Update(IReadOnlyList<(ControllerDeviceInfo Device, ControllerState State)> pads, TimeSpan now)
    {
        var down = new HashSet<UiCommand>();
        ControllerDeviceInfo? source = null;
        foreach (var (device, state) in pads)
        {
            var before = down.Count;
            void If(bool pressed, UiCommand command) { if (pressed) down.Add(command); }
            If(state.Buttons[(int)PhysicalControl.DpadUp], UiCommand.Up);
            If(state.Buttons[(int)PhysicalControl.DpadDown], UiCommand.Down);
            If(state.Buttons[(int)PhysicalControl.DpadLeft], UiCommand.Left);
            If(state.Buttons[(int)PhysicalControl.DpadRight], UiCommand.Right);
            If(state.Buttons[(int)PhysicalControl.South], UiCommand.Accept);
            If(state.Buttons[(int)PhysicalControl.East], UiCommand.Back);
            If(state.Buttons[(int)PhysicalControl.LeftShoulder], UiCommand.PreviousPage);
            If(state.Buttons[(int)PhysicalControl.RightShoulder], UiCommand.NextPage);
            If(state.Buttons[(int)PhysicalControl.Start], UiCommand.Play);
            double Live(double value, int sign, UiCommand command) => device.IsRawJoystick && Resting(device.InstanceId, value * sign, command, now) ? 0 : value;
            Stick(Live(state.LeftY, -1, UiCommand.Up), -1, UiCommand.Up, down); Stick(Live(state.LeftY, 1, UiCommand.Down), 1, UiCommand.Down, down);
            Stick(Live(state.LeftX, -1, UiCommand.Left), -1, UiCommand.Left, down); Stick(Live(state.LeftX, 1, UiCommand.Right), 1, UiCommand.Right, down);
            if (down.Count > before) source ??= device;
        }

        var commands = new List<UiCommand>();
        if (!primed) { primed = true; held.UnionWith(down); return commands; }
        if (source is not null) LastDevice = source;
        else if (LastDevice is not null && pads.All(pad => pad.Device.InstanceId != LastDevice.InstanceId)) LastDevice = pads.Count > 0 ? pads[0].Device : null;
        if (LastDevice is null && pads.Count > 0) LastDevice = pads[0].Device;

        if (ButtonsInUse)
        {
            // Only "hold East to leave": every other press belongs to the page.
            if (down.Contains(UiCommand.Back) && !held.Contains(UiCommand.Back))
            {
                backSince ??= now;
                HoldProgress = Math.Clamp((now - backSince.Value) / HoldToLeave, 0, 1);
                if (HoldProgress >= 1 && !backFired) { backFired = true; commands.Add(UiCommand.Back); }
            }
            else { backSince = null; backFired = false; HoldProgress = 0; }
            held.IntersectWith(down);
            return commands;
        }
        backSince = null; backFired = false; HoldProgress = 0;

        foreach (var command in Enum.GetValues<UiCommand>())
        {
            var isDown = down.Contains(command);
            if (!isDown) { held.Remove(command); nextRepeat.Remove(command); continue; }
            if (held.Add(command))
            {
                commands.Add(command);
                if (IsDirection(command)) nextRepeat[command] = now + RepeatDelay;
            }
            else if (IsDirection(command) && nextRepeat.TryGetValue(command, out var due) && now >= due)
            {
                commands.Add(command);
                nextRepeat[command] = now + RepeatInterval;
            }
        }
        return commands;
    }

    /// <summary>Forget held buttons (call when the window regains focus or a game exits): they must be released first.</summary>
    public void Reset() { primed = false; held.Clear(); nextRepeat.Clear(); stickHeld.Clear(); backSince = null; backFired = false; HoldProgress = 0; }

    private bool Resting(string device, double amount, UiCommand command, TimeSpan now)
    {
        if (amount <= StickOff) { axisSince.Remove((device, command)); return false; }
        if (!axisSince.TryGetValue((device, command), out var since)) axisSince[(device, command)] = since = now;
        return now - since >= RestingAxis;
    }

    private void Stick(double value, int sign, UiCommand command, HashSet<UiCommand> down)
    {
        var amount = value * sign;
        var on = stickHeld.Contains(command) ? amount > StickOff : amount > StickOn; // hysteresis: no flicker at the edge
        if (on) { stickHeld.Add(command); down.Add(command); }
        else stickHeld.Remove(command);
    }

    private static bool IsDirection(UiCommand command) => command is UiCommand.Up or UiCommand.Down or UiCommand.Left or UiCommand.Right;
}

/// <summary>One entry in the controller prompt footer: the button as printed on this controller, and what it does.</summary>
public sealed record ControllerPrompt(PhysicalControl Control, string Glyph, string Action, PromptStyle Style)
{
    /// <summary>
    /// The button's own colour on controllers that print one (Xbox face letters, PlayStation symbols), as #RRGGBB, or
    /// null for a plain glyph. Shells draw the glyph in it on a dark key.
    /// </summary>
    public string? Colour => (Style, Control) switch
    {
        (PromptStyle.Xbox, PhysicalControl.South) => "#6CC04A", (PromptStyle.Xbox, PhysicalControl.East) => "#E5483B",
        (PromptStyle.Xbox, PhysicalControl.West) => "#3E8EDE", (PromptStyle.Xbox, PhysicalControl.North) => "#F2C230",
        (PromptStyle.PlayStation, PhysicalControl.South) => "#7DA7F2", (PromptStyle.PlayStation, PhysicalControl.East) => "#F06A6A",
        (PromptStyle.PlayStation, PhysicalControl.West) => "#E58AD0", (PromptStyle.PlayStation, PhysicalControl.North) => "#3FD0B4",
        (PromptStyle.Snes, PhysicalControl.South) => "#E8C230", (PromptStyle.Snes, PhysicalControl.East) => "#D8473B",
        (PromptStyle.Snes, PhysicalControl.West) => "#3BA55C", (PromptStyle.Snes, PhysicalControl.North) => "#3D63C8",
        _ => null,
    };

    /// <summary>What is written on each key, one line per key, where that is not simply <see cref="Glyph"/>.</summary>
    internal string? KeyText { get; init; }

    /// <summary>
    /// The keys to draw, one label each: two for "Pages". A label may hold a space, so a shell draws these and never
    /// splits <see cref="Glyph"/> (0.24.1). A plain joystick's "Button 9" is the key "9".
    /// </summary>
    public IReadOnlyList<string> Keys => (KeyText ?? Glyph).Split('\n');

    /// <summary>True for round face buttons with a label that fits the circle; everything else is drawn as a wider key.</summary>
    public bool Round => PhysicalControls.FaceButtons.Contains(Control) && Keys.All(key => key.Length <= 2);
}

/// <summary>What the footer shows for a controller, in the labels printed on it.</summary>
public static class ControllerPrompts
{
    /// <summary>The printed-label style for a device (what <see cref="ControllerIdentifier"/> recognises), Generic when unknown.</summary>
    /// <remarks>
    /// A controller the catalogue does not recognise falls back to the family RecompLauncher reports for its player
    /// (<c>RECOMPLAUNCHER_PAD</c>), so a launcher started from RecompLauncher matches its prompts; otherwise to generic numbers.
    /// </remarks>
    public static PromptStyle StyleFor(ControllerDeviceInfo? device, string? savedLayoutId = null, Func<string, string?>? environment = null)
    {
        var hinted = Companion.Launcher.Core.RecompLauncherEnvironment.PadFamily(environment) switch
        {
            "playstation" => PromptStyle.PlayStation, "xbox" => PromptStyle.Xbox, _ => (PromptStyle?)null,
        };
        if (device is null) return hinted ?? PromptStyle.Xbox;
        var style = ControllerIdentifier.Identify(device, savedLayoutId).Layout.Prompts;
        return style is PromptStyle.Auto or PromptStyle.Generic ? hinted ?? PromptStyle.Generic : style;
    }

    /// <summary>
    /// The footer for the current page. <paramref name="canPlay"/> adds Start → Play;
    /// <paramref name="buttonsInUse"/> (the Controller page) shows only "hold to go back".
    /// </summary>
    public static IReadOnlyList<ControllerPrompt> Footer(ControllerDeviceInfo? device, bool canPlay, bool buttonsInUse, bool onFirstPage, string? savedLayoutId = null,
        Func<string, string?>? environment = null)
    {
        var style = StyleFor(device, savedLayoutId, environment);
        var layout = device is null ? ControllerLayouts.Get("xbox") : ControllerIdentifier.Identify(device, savedLayoutId).Layout;
        string Key(PhysicalControl control)
        {
            var label = Glyph(layout, style, control);
            return layout.Id == ControllerLayouts.RawJoystick && label.StartsWith(ControllerLayouts.RawButtonLabel, StringComparison.Ordinal) ? label[ControllerLayouts.RawButtonLabel.Length..] : label;
        }
        ControllerPrompt P(PhysicalControl control, string action) => new(control, Glyph(layout, style, control), action, style) { KeyText = Key(control) };
        if (buttonsInUse) return new[] { P(PhysicalControl.East, Tr("Hold to leave")) };
        var prompts = new List<ControllerPrompt> { P(PhysicalControl.South, Tr("Select", "action")) };
        if (!onFirstPage) prompts.Add(P(PhysicalControl.East, Tr("Back", "action")));
        prompts.Add(new(PhysicalControl.LeftShoulder, Glyph(layout, style, PhysicalControl.LeftShoulder) + " " + Glyph(layout, style, PhysicalControl.RightShoulder), Tr("Pages"), style)
            { KeyText = Key(PhysicalControl.LeftShoulder) + "\n" + Key(PhysicalControl.RightShoulder) });
        if (canPlay) prompts.Add(P(PhysicalControl.Start, Tr("Play")));
        return prompts;
    }

    private static string Glyph(ControllerLayout layout, PromptStyle style, PhysicalControl control)
    {
        var label = layout.Prompts == style ? layout.Label(control) : PromptSets.Label(style, control);
        return string.IsNullOrWhiteSpace(label) ? PhysicalControls.Token(control) : label;
    }
}
