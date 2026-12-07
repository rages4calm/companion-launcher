namespace Companion.Launcher.Input;

/// <summary>
/// A physical control identified by where it is, never by what is printed on it. Button values equal SDL3's
/// <c>SDL_GamepadButton</c> so runtimes can use them directly: South is Xbox A, Nintendo B, PlayStation Cross.
/// Triggers and stick directions are included so they can drive digital actions.
/// </summary>
public enum PhysicalControl
{
    South = 0, East = 1, West = 2, North = 3,
    Back = 4, Guide = 5, Start = 6,
    LeftStickPress = 7, RightStickPress = 8,
    LeftShoulder = 9, RightShoulder = 10,
    DpadUp = 11, DpadDown = 12, DpadLeft = 13, DpadRight = 14,
    Misc1 = 15,
    RightPaddle1 = 16, LeftPaddle1 = 17, RightPaddle2 = 18, LeftPaddle2 = 19,
    Touchpad = 20,
    LeftTrigger = 100, RightTrigger = 101,
    LeftStickUp = 110, LeftStickDown = 111, LeftStickLeft = 112, LeftStickRight = 113,
    RightStickUp = 114, RightStickDown = 115, RightStickLeft = 116, RightStickRight = 117,
}

public enum AnalogStick { Left, Right }

/// <summary>Which printed labels and symbols the player sees. Independent from gameplay bindings.</summary>
public enum PromptStyle { Auto, Xbox, PlayStation, Nintendo, Snes, Generic }

public static class PhysicalControls
{
    public static readonly PhysicalControl[] FaceButtons = { PhysicalControl.South, PhysicalControl.East, PhysicalControl.West, PhysicalControl.North };
    public static readonly PhysicalControl[] Dpad = { PhysicalControl.DpadUp, PhysicalControl.DpadDown, PhysicalControl.DpadLeft, PhysicalControl.DpadRight };
    public static readonly PhysicalControl[] All = Enum.GetValues<PhysicalControl>();

    public static bool IsButton(PhysicalControl control) => (int)control < 100;
    public static bool IsTrigger(PhysicalControl control) => control is PhysicalControl.LeftTrigger or PhysicalControl.RightTrigger;
    public static bool IsStickDirection(PhysicalControl control) => (int)control >= 110;
    public static AnalogStick? StickOf(PhysicalControl control) => control switch
    {
        PhysicalControl.LeftStickPress or >= PhysicalControl.LeftStickUp and <= PhysicalControl.LeftStickRight => AnalogStick.Left,
        PhysicalControl.RightStickPress or >= PhysicalControl.RightStickUp and <= PhysicalControl.RightStickRight => AnalogStick.Right,
        _ => null,
    };

    /// <summary>Stable lowercase token used in profile JSON and the runtime export.</summary>
    public static string Token(PhysicalControl control) => control switch
    {
        PhysicalControl.LeftStickPress => "left-stick", PhysicalControl.RightStickPress => "right-stick",
        PhysicalControl.LeftShoulder => "left-shoulder", PhysicalControl.RightShoulder => "right-shoulder",
        PhysicalControl.LeftTrigger => "left-trigger", PhysicalControl.RightTrigger => "right-trigger",
        PhysicalControl.DpadUp => "dpad-up", PhysicalControl.DpadDown => "dpad-down", PhysicalControl.DpadLeft => "dpad-left", PhysicalControl.DpadRight => "dpad-right",
        PhysicalControl.LeftStickUp => "left-stick-up", PhysicalControl.LeftStickDown => "left-stick-down", PhysicalControl.LeftStickLeft => "left-stick-left", PhysicalControl.LeftStickRight => "left-stick-right",
        PhysicalControl.RightStickUp => "right-stick-up", PhysicalControl.RightStickDown => "right-stick-down", PhysicalControl.RightStickLeft => "right-stick-left", PhysicalControl.RightStickRight => "right-stick-right",
        PhysicalControl.RightPaddle1 => "right-paddle-1", PhysicalControl.LeftPaddle1 => "left-paddle-1", PhysicalControl.RightPaddle2 => "right-paddle-2", PhysicalControl.LeftPaddle2 => "left-paddle-2",
        _ => control.ToString().ToLowerInvariant(),
    };

    private static readonly Dictionary<string, PhysicalControl> ByToken = All.ToDictionary(Token, value => value, StringComparer.OrdinalIgnoreCase);
    public static bool TryParse(string token, out PhysicalControl control) => ByToken.TryGetValue(token.Trim(), out control);

    /// <summary>Position words that never depend on the controller: used for accessibility names and the generic layout.</summary>
    public static string PositionName(PhysicalControl control) => control switch
    {
        PhysicalControl.South => "Bottom face button", PhysicalControl.East => "Right face button",
        PhysicalControl.West => "Left face button", PhysicalControl.North => "Top face button",
        PhysicalControl.Back => "Left center button", PhysicalControl.Start => "Right center button", PhysicalControl.Guide => "Home button",
        PhysicalControl.LeftStickPress => "Left stick press", PhysicalControl.RightStickPress => "Right stick press",
        PhysicalControl.LeftShoulder => "Left shoulder", PhysicalControl.RightShoulder => "Right shoulder",
        PhysicalControl.LeftTrigger => "Left trigger", PhysicalControl.RightTrigger => "Right trigger",
        PhysicalControl.DpadUp => "D-pad up", PhysicalControl.DpadDown => "D-pad down", PhysicalControl.DpadLeft => "D-pad left", PhysicalControl.DpadRight => "D-pad right",
        PhysicalControl.Misc1 => "Extra center button", PhysicalControl.Touchpad => "Touchpad press",
        PhysicalControl.LeftPaddle1 => "Upper left rear button", PhysicalControl.LeftPaddle2 => "Lower left rear button",
        PhysicalControl.RightPaddle1 => "Upper right rear button", PhysicalControl.RightPaddle2 => "Lower right rear button",
        PhysicalControl.LeftStickUp => "Left stick up", PhysicalControl.LeftStickDown => "Left stick down", PhysicalControl.LeftStickLeft => "Left stick left", PhysicalControl.LeftStickRight => "Left stick right",
        PhysicalControl.RightStickUp => "Right stick up", PhysicalControl.RightStickDown => "Right stick down", PhysicalControl.RightStickLeft => "Right stick left", PhysicalControl.RightStickRight => "Right stick right",
        _ => control.ToString(),
    };
}

/// <summary>What a controller physically has. Unavailable controls are hidden from the diagram and cannot be bound.</summary>
public sealed record ControllerCapabilities(
    bool LeftStick = true, bool RightStick = true, bool AnalogTriggers = true, bool DigitalTriggers = false,
    bool Guide = true, bool Misc1 = false, bool Touchpad = false, bool Paddles = false, bool StickPress = true, bool LowerPaddles = true)
{
    /// <summary>Every control a diagram can draw (used for tests and for custom layouts that show the whole pad).</summary>
    public static ControllerCapabilities Everything { get; } = new(DigitalTriggers: true, Misc1: true, Touchpad: true, Paddles: true);

    public bool Has(PhysicalControl control) => control switch
    {
        PhysicalControl.LeftStickPress => LeftStick && StickPress,
        PhysicalControl.RightStickPress => RightStick && StickPress,
        >= PhysicalControl.LeftStickUp and <= PhysicalControl.LeftStickRight => LeftStick,
        >= PhysicalControl.RightStickUp and <= PhysicalControl.RightStickRight => RightStick,
        PhysicalControl.LeftTrigger or PhysicalControl.RightTrigger => AnalogTriggers || DigitalTriggers,
        PhysicalControl.Guide => Guide,
        PhysicalControl.Misc1 => Misc1,
        PhysicalControl.Touchpad => Touchpad,
        PhysicalControl.LeftPaddle1 or PhysicalControl.RightPaddle1 => Paddles,
        // Pads with two rear buttons (Switch 2 GL/GR, DualSense Edge) have no second pair.
        PhysicalControl.LeftPaddle2 or PhysicalControl.RightPaddle2 => Paddles && LowerPaddles,
        _ => true,
    };
}
