namespace Companion.Launcher.Input;

/// <summary>A visual layout: diagram, printed labels and what the hardware has. Choosing one never changes bindings.</summary>
public sealed record ControllerLayout(
    string Id, string Title, PromptStyle Prompts, string DiagramId, ControllerCapabilities Capabilities,
    string? FallbackNote = null, IReadOnlyDictionary<PhysicalControl, string>? LabelOverrides = null)
{
    public bool IsFallback => FallbackNote is not null;
    public string Label(PhysicalControl control) =>
        LabelOverrides is not null && LabelOverrides.TryGetValue(control, out var label) ? label : PromptSets.Label(Prompts, control);

    /// <summary>Words for controls that are not where <see cref="PhysicalControls.PositionName"/> says (0.20.0).</summary>
    public IReadOnlyDictionary<PhysicalControl, string>? PositionOverrides { get; init; }
    public string PositionName(PhysicalControl control) =>
        PositionOverrides is not null && PositionOverrides.TryGetValue(control, out var name) ? Tr(name) : PhysicalControls.PositionName(control);

    /// <summary>
    /// This layout plus buttons the device has and the layout does not draw (0.20.0). They are named after what the
    /// system calls them, with no claim about where they sit. A layout with rear buttons of its own is unchanged.
    /// </summary>
    internal ControllerLayout WithExtraButtons(IReadOnlyDictionary<PhysicalControl, string>? extra)
    {
        if (extra is not { Count: > 0 } || Capabilities.Paddles) return this;
        var labels = new Dictionary<PhysicalControl, string>(LabelOverrides ?? new Dictionary<PhysicalControl, string>());
        var positions = new Dictionary<PhysicalControl, string>(PositionOverrides ?? new Dictionary<PhysicalControl, string>());
        foreach (var (control, label) in extra) { labels[control] = label; positions[control] = TrF($"Extra button {label}"); }
        return this with { Capabilities = Capabilities with { Paddles = true, LowerPaddles = false }, LabelOverrides = labels, PositionOverrides = positions };
    }
}

public static class PromptSets
{
    private static readonly Dictionary<PromptStyle, Dictionary<PhysicalControl, string>> Sets = new()
    {
        [PromptStyle.Xbox] = new() { [PhysicalControl.South] = "A", [PhysicalControl.East] = "B", [PhysicalControl.West] = "X", [PhysicalControl.North] = "Y",
            [PhysicalControl.Back] = "View", [PhysicalControl.Start] = "Menu", [PhysicalControl.Guide] = "Xbox", [PhysicalControl.Misc1] = "Share",
            [PhysicalControl.LeftShoulder] = "LB", [PhysicalControl.RightShoulder] = "RB", [PhysicalControl.LeftTrigger] = "LT", [PhysicalControl.RightTrigger] = "RT",
            [PhysicalControl.LeftStickPress] = "LS", [PhysicalControl.RightStickPress] = "RS" },
        [PromptStyle.PlayStation] = new() { [PhysicalControl.South] = "✕", [PhysicalControl.East] = "○", [PhysicalControl.West] = "□", [PhysicalControl.North] = "△",
            [PhysicalControl.Back] = "Create", [PhysicalControl.Start] = "Options", [PhysicalControl.Guide] = "PS", [PhysicalControl.Misc1] = "Mute", [PhysicalControl.Touchpad] = "Touchpad",
            [PhysicalControl.LeftShoulder] = "L1", [PhysicalControl.RightShoulder] = "R1", [PhysicalControl.LeftTrigger] = "L2", [PhysicalControl.RightTrigger] = "R2",
            [PhysicalControl.LeftStickPress] = "L3", [PhysicalControl.RightStickPress] = "R3" },
        [PromptStyle.Nintendo] = new() { [PhysicalControl.South] = "B", [PhysicalControl.East] = "A", [PhysicalControl.West] = "Y", [PhysicalControl.North] = "X",
            [PhysicalControl.Back] = "−", [PhysicalControl.Start] = "+", [PhysicalControl.Guide] = "Home", [PhysicalControl.Misc1] = "Capture",
            [PhysicalControl.LeftShoulder] = "L", [PhysicalControl.RightShoulder] = "R", [PhysicalControl.LeftTrigger] = "ZL", [PhysicalControl.RightTrigger] = "ZR",
            [PhysicalControl.LeftStickPress] = "LS", [PhysicalControl.RightStickPress] = "RS" },
        [PromptStyle.Snes] = new() { [PhysicalControl.South] = "B", [PhysicalControl.East] = "A", [PhysicalControl.West] = "Y", [PhysicalControl.North] = "X",
            [PhysicalControl.Back] = "SELECT", [PhysicalControl.Start] = "START", [PhysicalControl.Guide] = "Home", [PhysicalControl.Misc1] = "Star",
            [PhysicalControl.LeftShoulder] = "L", [PhysicalControl.RightShoulder] = "R", [PhysicalControl.LeftTrigger] = "L2", [PhysicalControl.RightTrigger] = "R2",
            [PhysicalControl.LeftStickPress] = "L3", [PhysicalControl.RightStickPress] = "R3" },
        [PromptStyle.Generic] = new() { [PhysicalControl.South] = "1", [PhysicalControl.East] = "2", [PhysicalControl.West] = "3", [PhysicalControl.North] = "4",
            [PhysicalControl.Back] = "Select", [PhysicalControl.Start] = "Start", [PhysicalControl.Guide] = "Home", [PhysicalControl.Misc1] = "Extra",
            [PhysicalControl.LeftShoulder] = "L1", [PhysicalControl.RightShoulder] = "R1", [PhysicalControl.LeftTrigger] = "L2", [PhysicalControl.RightTrigger] = "R2",
            [PhysicalControl.LeftStickPress] = "L3", [PhysicalControl.RightStickPress] = "R3" },
    };

    public static string Label(PromptStyle style, PhysicalControl control)
    {
        if (style == PromptStyle.Auto) style = PromptStyle.Generic;
        if (Sets[style].TryGetValue(control, out var label)) return label;
        var stick = style == PromptStyle.Xbox || style == PromptStyle.Nintendo ? ("LS", "RS") : style == PromptStyle.PlayStation ? ("L", "R") : ("L", "R");
        return control switch
        {
            PhysicalControl.DpadUp => "↑", PhysicalControl.DpadDown => "↓", PhysicalControl.DpadLeft => "←", PhysicalControl.DpadRight => "→",
            PhysicalControl.LeftStickUp => stick.Item1 + "↑", PhysicalControl.LeftStickDown => stick.Item1 + "↓", PhysicalControl.LeftStickLeft => stick.Item1 + "←", PhysicalControl.LeftStickRight => stick.Item1 + "→",
            PhysicalControl.RightStickUp => stick.Item2 + "↑", PhysicalControl.RightStickDown => stick.Item2 + "↓", PhysicalControl.RightStickLeft => stick.Item2 + "←", PhysicalControl.RightStickRight => stick.Item2 + "→",
            PhysicalControl.LeftPaddle1 => "P3", PhysicalControl.LeftPaddle2 => "P4", PhysicalControl.RightPaddle1 => "P1", PhysicalControl.RightPaddle2 => "P2",
            PhysicalControl.Touchpad => "Pad",
            _ => control.ToString(),
        };
    }

    /// <summary>A label screen readers can pronounce (PlayStation symbols become words).</summary>
    public static string Spoken(string label) => label switch { "✕" => Tr("Cross"), "○" => Tr("Circle"), "□" => Tr("Square"), "△" => Tr("Triangle"), "−" => Tr("Minus"), "+" => Tr("Plus"), "↑" => Tr("Up"), "↓" => Tr("Down"), "←" => Tr("Left"), "→" => Tr("Right"), _ => label };
}

public static class ControllerLayouts
{
    public const string Automatic = "auto";
    private static readonly ControllerCapabilities Pad = new();
    private static readonly ControllerCapabilities NintendoPad = new(AnalogTriggers: false, DigitalTriggers: true, Misc1: true);
    private static readonly ControllerCapabilities Retro = new(LeftStick: false, RightStick: false, AnalogTriggers: false, DigitalTriggers: false, Guide: false, StickPress: false);

    public static readonly IReadOnlyList<ControllerLayout> All = new ControllerLayout[]
    {
        new("xbox360", "Xbox 360 Controller", PromptStyle.Xbox, "xbox", Pad, LabelOverrides: new Dictionary<PhysicalControl, string> { [PhysicalControl.Back] = "Back", [PhysicalControl.Start] = "Start", [PhysicalControl.Guide] = "Guide" }),
        new("xbox", "Xbox One / Series X|S Controller", PromptStyle.Xbox, "xbox", Pad with { Misc1 = true }),
        new("xbox-elite", "Xbox Elite Controller", PromptStyle.Xbox, "xbox", Pad with { Paddles = true }),
        new("playstation3", "PlayStation DualShock 3", PromptStyle.PlayStation, "playstation", Pad with { },
            /*tr*/ "PlayStation family diagram", new Dictionary<PhysicalControl, string> { [PhysicalControl.Back] = "Select", [PhysicalControl.Start] = "Start" }),
        new("playstation4", "PlayStation DualShock 4", PromptStyle.PlayStation, "playstation", Pad with { Touchpad = true },
            LabelOverrides: new Dictionary<PhysicalControl, string> { [PhysicalControl.Back] = "Share" }),
        new("dualsense", "PlayStation DualSense", PromptStyle.PlayStation, "playstation", Pad with { Touchpad = true, Misc1 = true }),
        new("dualsense-edge", "PlayStation DualSense Edge", PromptStyle.PlayStation, "playstation", Pad with { Touchpad = true, Misc1 = true, Paddles = true, LowerPaddles = false }),
        new("switch-pro", "Nintendo Switch Pro Controller", PromptStyle.Nintendo, "switch", NintendoPad),
        new("joycon-pair", /*tr*/ "Nintendo Joy-Con (pair)", PromptStyle.Nintendo, "switch", NintendoPad, /*tr*/ "Nintendo Switch family diagram: Joy-Con pairs are drawn as a Pro Controller"),
        new("joycon-single", /*tr*/ "Nintendo Joy-Con (single, sideways)", PromptStyle.Nintendo, "generic",
            new ControllerCapabilities(RightStick: false, AnalogTriggers: false, DigitalTriggers: false, Guide: false, Misc1: false, StickPress: true),
            /*tr*/ "Generic diagram: a single sideways Joy-Con has one stick, four buttons and SL/SR"),
        new("switch2-pro", "Nintendo Switch 2 Pro Controller", PromptStyle.Nintendo, "switch", NintendoPad with { Paddles = true, LowerPaddles = false },
            /*tr*/ "Nintendo Switch family diagram; GL/GR are shown as rear buttons. Not verified on hardware",
            new Dictionary<PhysicalControl, string> { [PhysicalControl.LeftPaddle1] = "GL", [PhysicalControl.RightPaddle1] = "GR" }),
        new("snes", /*tr*/ "SNES / Super Famicom style", PromptStyle.Snes, "snes", Retro),
        new("8bitdo-sn30pro-usb", "8BitDo SN30 Pro USB", PromptStyle.Snes, "sn30pro",
            new ControllerCapabilities(AnalogTriggers: false, DigitalTriggers: true)),
        new("8bitdo-sn30pro", "8BitDo SN30 Pro / SN30 Pro+", PromptStyle.Snes, "sn30pro",
            new ControllerCapabilities(AnalogTriggers: false, DigitalTriggers: true), LabelOverrides: null),
        new("8bitdo-sn30", /*tr*/ "8BitDo SN30 (no sticks)", PromptStyle.Snes, "snes", Retro with { Guide = true }),
        new("steam-deck", "Steam Deck", PromptStyle.Xbox, "handheld", Pad with { Paddles = true, Misc1 = true },
            /*tr*/ "Handheld family diagram; trackpads are not drawn", new Dictionary<PhysicalControl, string> { [PhysicalControl.Guide] = "Steam", [PhysicalControl.Misc1] = "···",
                [PhysicalControl.LeftPaddle1] = "L4", [PhysicalControl.LeftPaddle2] = "L5", [PhysicalControl.RightPaddle1] = "R4", [PhysicalControl.RightPaddle2] = "R5" }),
        new("rog-ally", "ASUS ROG Ally", PromptStyle.Xbox, "handheld", Pad, /*tr*/ "Handheld family diagram"),
        new(Odin3, "AYN Odin 3", PromptStyle.Generic, "handheld", Pad with { DigitalTriggers = true, Paddles = true, LowerPaddles = false },
            /*tr*/ "Handheld family diagram; face buttons are shown by position. Not verified on hardware",
            new Dictionary<PhysicalControl, string> { [PhysicalControl.LeftPaddle1] = "M1", [PhysicalControl.RightPaddle1] = "M2" })
        {
            PositionOverrides = new Dictionary<PhysicalControl, string> { [PhysicalControl.LeftPaddle1] = /*tr*/ "Left rear button", [PhysicalControl.RightPaddle1] = /*tr*/ "Right rear button" },
        },
        new("generic", /*tr*/ "Generic controller", PromptStyle.Generic, "generic", Pad, /*tr*/ "Generic diagram: buttons are shown by position"),
        new(RawJoystick, /*tr*/ "Plain joystick (button numbers)", PromptStyle.Generic, "generic", Pad with { Guide = true, LowerPaddles = false },
            /*tr*/ "Generic diagram: a plain joystick's buttons are shown by number, as the game reads them", RawLabels()),
    };

    /// <summary>The layout of a plain joystick (0.16.0): labels are the raw button and axis numbers the game reads.</summary>
    public const string RawJoystick = "raw-joystick";
    internal const string RawButtonLabel = "Button ";

    /// <summary>The AYN Odin 3's built-in controls (0.20.0).</summary>
    public const string Odin3 = "ayn-odin3";

    private static Dictionary<PhysicalControl, string> RawLabels()
    {
        var labels = new Dictionary<PhysicalControl, string>();
        for (var index = 0; index < Sdl3ControllerBackend.RawButtonsRead; index++) labels[(PhysicalControl)index] = RawButtonLabel + index;
        labels[PhysicalControl.LeftStickLeft] = "Axis 0−"; labels[PhysicalControl.LeftStickRight] = "Axis 0+";
        labels[PhysicalControl.LeftStickUp] = "Axis 1−"; labels[PhysicalControl.LeftStickDown] = "Axis 1+";
        labels[PhysicalControl.RightStickLeft] = "Axis 2−"; labels[PhysicalControl.RightStickRight] = "Axis 2+";
        labels[PhysicalControl.RightStickUp] = "Axis 3−"; labels[PhysicalControl.RightStickDown] = "Axis 3+";
        labels[PhysicalControl.LeftTrigger] = "Axis 4"; labels[PhysicalControl.RightTrigger] = "Axis 5";
        return labels;
    }

    /// <summary>Layout menu shown to the player, in this order. "Custom" means: choose diagram and prompts separately.</summary>
    public static readonly IReadOnlyList<(string Id, string Title)> Menu = new (string, string)[]
    {
        (Automatic, /*tr*/ "Automatic detection"), ("xbox", "Xbox"), ("xbox360", "Xbox 360"), ("dualsense", "PlayStation (DualSense)"),
        ("playstation4", "PlayStation (DualShock 4)"), ("playstation3", "PlayStation (DualShock 3)"), ("dualsense-edge", "PlayStation (DualSense Edge)"),
        ("switch-pro", "Nintendo Switch"), ("joycon-pair", "Nintendo Switch Joy-Con pair"), ("switch2-pro", "Nintendo Switch 2"),
        ("snes", "SNES / Retro Nintendo"), ("8bitdo-sn30pro-usb", "8BitDo SN30 Pro USB"), ("8bitdo-sn30pro", "8BitDo SN30 Pro / Pro+"), ("8bitdo-sn30", "8BitDo SN30"),
        ("steam-deck", "Steam Deck"), ("rog-ally", "ASUS ROG Ally"), (Odin3, "AYN Odin 3"), ("generic", /*tr*/ "Generic"), (RawJoystick, /*tr*/ "Plain joystick (button numbers)"), ("custom", /*tr*/ "Custom"),
    };

    public static ControllerLayout Get(string id) => All.FirstOrDefault(layout => layout.Id == id) ?? All.First(layout => layout.Id == "generic");
    public static bool Exists(string id) => All.Any(layout => layout.Id == id);
}

public enum IdentificationConfidence { Unknown, Ambiguous, Likely, Exact, Manual }

/// <summary>What the launcher knows about one connected device. Values come from the backend; missing ones are zero/empty.</summary>
public sealed record ControllerDeviceInfo(
    string InstanceId, string Name, ushort Vendor, ushort Product, string Guid, string BackendType,
    string Connection = "unknown", string? Serial = null, ushort Version = 0, string Api = "SDL3",
    ControllerCapabilities? Reported = null, bool Rumble = false, bool TriggerRumble = false, int PlayerIndex = -1)
{
    public string HardwareId => $"{Vendor:x4}:{Product:x4}";
    public bool IsSteamVirtual => Vendor == 0x28de && Product == 0x11ff;
    /// <summary>A plain joystick: SDL has no gamepad mapping for it, so the game reads its raw buttons and axes (0.16.0).</summary>
    public bool IsRawJoystick => BackendType == Sdl3ControllerBackend.RawJoystickType;
    /// <summary>For a plain joystick, how many buttons, axes and hats it reports (null for a gamepad).</summary>
    public RawJoystickCounts? RawCounts { get; init; }
    /// <summary>Buttons beyond a standard pad's that the device has, with the system's name for each (0.20.0). They can be
    /// picked on any layout, since the layout may not know about them.</summary>
    public IReadOnlyDictionary<PhysicalControl, string>? ExtraButtons { get; init; }
    /// <summary>The model of the device the launcher runs on, for built-in controls whose USB IDs several models share (0.20.0).</summary>
    public string? HostModel { get; init; }
    /// <summary>Profile key: identical controllers share it, different models never collide.</summary>
    public string ProfileKey => $"{HardwareId}:{ControllerIdentifier.Slug(Name)}";
}

/// <summary>What a plain joystick reports. The game reads buttons 0–14 and axes 0–5; it does not read hats.</summary>
public sealed record RawJoystickCounts(int Buttons, int Axes, int Hats)
{
    /// <summary>A note for the player when the joystick has controls the game cannot read, or null.</summary>
    public string? UnreadNote()
    {
        var unread = new List<string>();
        static string Range(string one, string many, int first, int last) => first == last ? $"{one} {first}" : $"{many} {first}–{last}";
        if (Buttons > Sdl3ControllerBackend.RawButtonsRead) unread.Add(Range("button", "buttons", Sdl3ControllerBackend.RawButtonsRead, Buttons - 1));
        if (Axes > 6) unread.Add(Range("axis", "axes", 6, Axes - 1));
        if (Hats > 0) unread.Add(Hats == 1 ? Tr("its hat (D-pad)") : TrF($"its {Hats} hats"));
        return unread.Count == 0 ? null : TrF($"The game does not read {string.Join(", ", unread)} on a plain joystick.");
    }
}

public sealed record ControllerIdentification(string LayoutId, IdentificationConfidence Confidence, string Reason)
{
    public ControllerLayout Layout => ControllerLayouts.Get(LayoutId);
}

/// <summary>
/// Picks a layout from hardware IDs, the name and the backend's own type, in that order of trust. It never claims more
/// than the data supports: IDs shared by many products (Microsoft's Xbox 360 USB ID, which 8BitDo pads also use in
/// X-input mode) are reported as ambiguous so the player can correct them with a saved override.
/// </summary>
public static class ControllerIdentifier
{
    public const string SharedXboxIdNote = /*tr*/ "This is Microsoft's Xbox 360 USB ID. Many third-party controllers (8BitDo pads in X-input mode, for example) report the same ID, so the printed labels can differ. If they do, choose your controller from the layout menu; the choice is saved for this device.";

    private static readonly Dictionary<(ushort, ushort), (string Layout, string Note)> Known = new()
    {
        [(0x045e, 0x028e)] = ("xbox360", SharedXboxIdNote),
        [(0x045e, 0x0719)] = ("xbox360", /*tr*/ "Xbox 360 Wireless Receiver."),
        [(0x045e, 0x02d1)] = ("xbox", "Microsoft Xbox One Controller."),
        [(0x045e, 0x02dd)] = ("xbox", "Microsoft Xbox One Controller."),
        [(0x045e, 0x02ea)] = ("xbox", "Microsoft Xbox One S Controller."),
        [(0x045e, 0x0b12)] = ("xbox", "Microsoft Xbox Series X|S Controller."),
        [(0x045e, 0x0b13)] = ("xbox", "Microsoft Xbox Series X|S Controller (Bluetooth)."),
        [(0x045e, 0x02e3)] = ("xbox-elite", "Microsoft Xbox Elite Controller."),
        [(0x045e, 0x0b00)] = ("xbox-elite", "Microsoft Xbox Elite Series 2 Controller."),
        [(0x054c, 0x0268)] = ("playstation3", "Sony DualShock 3."),
        [(0x054c, 0x05c4)] = ("playstation4", "Sony DualShock 4."),
        [(0x054c, 0x09cc)] = ("playstation4", /*tr*/ "Sony DualShock 4 (second revision)."),
        [(0x054c, 0x0ce6)] = ("dualsense", "Sony DualSense."),
        [(0x054c, 0x0df2)] = ("dualsense-edge", "Sony DualSense Edge."),
        [(0x057e, 0x2009)] = ("switch-pro", "Nintendo Switch Pro Controller."),
        [(0x057e, 0x2006)] = ("joycon-single", "Nintendo Joy-Con (L)."),
        [(0x057e, 0x2007)] = ("joycon-single", "Nintendo Joy-Con (R)."),
        [(0x28de, 0x1205)] = ("steam-deck", /*tr*/ "Valve Steam Deck built-in controls."),
        [(0x2dc8, 0x6001)] = ("8bitdo-sn30pro", /*tr*/ "8BitDo SN30 Pro in D-input mode."),
        [(0x2dc8, 0x6002)] = ("8bitdo-sn30pro", /*tr*/ "8BitDo SN30 Pro+ in D-input mode."),
    };

    public static ControllerIdentification Identify(ControllerDeviceInfo device, string? manualLayoutId = null)
    {
        if (manualLayoutId is { } manual && manual != ControllerLayouts.Automatic && ControllerLayouts.Exists(manual))
            return new(manual, IdentificationConfidence.Manual, Tr("Chosen by you and saved for this controller."));
        // A plain joystick is read by raw index whatever its IDs say, so its labels are the raw numbers.
        if (device.IsRawJoystick)
            return new(ControllerLayouts.RawJoystick, IdentificationConfidence.Exact,
                TrF($"SDL has no gamepad mapping for this controller, so the game reads it as a plain joystick: buttons and axes by number. {(device.RawCounts?.UnreadNote() is { } note ? note + " " : "")}If this is a gamepad, adding its SDL mapping (or a newer SDL3) lets the game read it as one."));
        // Other handhelds use these IDs too, with the rear buttons the other way round, so the model must match.
        if (device is { Vendor: 0x2020, Product: 0x0111 or 0x0112 } && string.Equals(device.HostModel, "Odin3", StringComparison.OrdinalIgnoreCase))
            return new(ControllerLayouts.Odin3, IdentificationConfidence.Exact, "AYN Odin 3 built-in controls.");
        var name = device.Name ?? "";
        var named = FromName(name);
        if (Known.TryGetValue((device.Vendor, device.Product), out var known))
        {
            // A shared ID plus an explicit 8BitDo/SNES name is the one case where the name is more specific than the ID.
            if (known.Layout == "xbox360" && device.Product == 0x028e && named is { } better && better != "xbox360")
                return new(better, IdentificationConfidence.Likely, TrF($"The device reports Microsoft's shared Xbox 360 ID but calls itself \"{name}\"."));
            return new(known.Layout, known.Note == SharedXboxIdNote ? IdentificationConfidence.Ambiguous : IdentificationConfidence.Exact, Tr(known.Note));
        }
        if (device.IsSteamVirtual)
        {
            var fromType = FromBackendType(device.BackendType) ?? "xbox";
            return new(named ?? fromType, IdentificationConfidence.Ambiguous,
                Tr("Steam Input virtual controller: Steam is translating another controller. Its labels follow the type Steam reports; choose your controller if they look wrong, or turn Steam Input off for this game."));
        }
        if (device.Vendor == 0x2dc8)
            return new(named ?? "8bitdo-sn30pro", named is null ? IdentificationConfidence.Ambiguous : IdentificationConfidence.Likely,
                Tr("8BitDo vendor ID. 8BitDo makes several layouts; confirm your model in the layout menu if needed."));
        if (named is not null) return new(named, IdentificationConfidence.Likely, TrF($"Recognised from the name \"{name}\"."));
        if (FromBackendType(device.BackendType) is { } typed)
            return new(typed, IdentificationConfidence.Likely, TrF($"The input system reports a {device.BackendType} controller."));
        return new("generic", IdentificationConfidence.Unknown, Tr("Unrecognised controller. Buttons are shown by position; choose a layout if you know it."));
    }

    /// <summary>Name rules for products whose IDs vary by mode or firmware.</summary>
    public static string? FromName(string name)
    {
        var text = name.ToLowerInvariant();
        bool Has(params string[] words) => words.All(text.Contains);
        if (Has("8bitdo") || Has("sn30") || Has("8bit do"))
        {
            if (text.Contains("sn30 pro") || text.Contains("sn30pro") || text.Contains("sn30 pro+"))
                return text.Contains("usb") || text.Contains("wired") ? "8bitdo-sn30pro-usb" : "8bitdo-sn30pro";
            if (text.Contains("sn30")) return "8bitdo-sn30";
            if (text.Contains("snes") || text.Contains("sfc")) return "snes";
            return null;
        }
        if (Has("dualsense edge")) return "dualsense-edge";
        if (Has("dualsense")) return "dualsense";
        if (Has("dualshock 4") || Has("ps4")) return "playstation4";
        if (Has("dualshock 3") || Has("playstation(r)3") || Has("ps3")) return "playstation3";
        if (Has("switch 2") && Has("pro")) return "switch2-pro";
        if (Has("joy-con") && (Has("(l/r)") || Has("pair") || Has("dual"))) return "joycon-pair";
        if (Has("joy-con")) return "joycon-single";
        if (Has("nintendo") && Has("pro controller") || Has("switch pro")) return "switch-pro";
        if (Has("snes") || Has("super nintendo") || Has("super famicom")) return "snes";
        if (Has("steam deck")) return "steam-deck";
        if (Has("rog ally")) return "rog-ally";
        if (Has("xbox 360")) return "xbox360";
        if (Has("elite") && Has("xbox")) return "xbox-elite";
        if (Has("xbox")) return "xbox";
        return null;
    }

    /// <summary>Maps SDL3's <c>SDL_GamepadType</c> names (without prefix) to a layout.</summary>
    public static string? FromBackendType(string type) => type.ToUpperInvariant() switch
    {
        "XBOX360" => "xbox360",
        "XBOXONE" => "xbox",
        "PS3" => "playstation3",
        "PS4" => "playstation4",
        "PS5" => "dualsense",
        "NINTENDO_SWITCH_PRO" => "switch-pro",
        "NINTENDO_SWITCH_JOYCON_PAIR" => "joycon-pair",
        "NINTENDO_SWITCH_JOYCON_LEFT" or "NINTENDO_SWITCH_JOYCON_RIGHT" => "joycon-single",
        _ => null,
    };

    public static string Slug(string name)
    {
        var chars = (name ?? "").ToLowerInvariant().Select(character => char.IsAsciiLetterOrDigit(character) ? character : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        if (slug.Length > 48) slug = slug[..48].TrimEnd('-');
        return slug.Length == 0 ? "unnamed" : slug;
    }

    /// <summary>
    /// Collapses one physical controller reported through several APIs (e.g. XInput and raw HID) into one entry.
    /// Devices with a serial are matched by serial; otherwise the backend's instance IDs are trusted as distinct.
    /// </summary>
    public static IReadOnlyList<ControllerDeviceInfo> Deduplicate(IEnumerable<ControllerDeviceInfo> devices)
    {
        var result = new List<ControllerDeviceInfo>();
        foreach (var device in devices)
        {
            if (result.Any(existing => existing.InstanceId == device.InstanceId)) continue;
            if (device.Serial is { Length: > 0 } serial && result.Any(existing => existing.Serial == serial && existing.HardwareId == device.HardwareId)) continue;
            result.Add(device);
        }
        return result;
    }
}
