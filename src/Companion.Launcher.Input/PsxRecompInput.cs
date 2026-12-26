using System.Globalization;
using Companion.Launcher.Core;

namespace Companion.Launcher.Input;

/// <summary>
/// The psxrecomp runtime's <c>input.ini</c> (0.21.0): <c>[controller]</c> with one stick deadzone, <c>[mapping]</c> with the
/// pad buttons for each PlayStation button, and <c>[mapping.GUID]</c> for one controller. Several pad buttons for one
/// PlayStation button are separated by commas, "none" is no button, and ";" or "#" starts a comment anywhere.
/// </summary>
public static class PsxRecompInput
{
    public const string ControllerSection = "controller", MappingSection = "mapping";
    public static string DeviceSection(string guid) => MappingSection + "." + guid.ToLowerInvariant();

    private static readonly (string Key, string Label, string Group, string Original, PhysicalControl Default)[] Buttons =
    {
        ("up", /*tr*/ "Up", /*tr*/ "D-pad", "D-pad Up", PhysicalControl.DpadUp), ("down", /*tr*/ "Down", /*tr*/ "D-pad", "D-pad Down", PhysicalControl.DpadDown),
        ("left", /*tr*/ "Left", /*tr*/ "D-pad", "D-pad Left", PhysicalControl.DpadLeft), ("right", /*tr*/ "Right", /*tr*/ "D-pad", "D-pad Right", PhysicalControl.DpadRight),
        ("cross", /*tr*/ "Cross", /*tr*/ "Buttons", "✕", PhysicalControl.South), ("circle", /*tr*/ "Circle", /*tr*/ "Buttons", "○", PhysicalControl.East),
        ("square", /*tr*/ "Square", /*tr*/ "Buttons", "□", PhysicalControl.West), ("triangle", /*tr*/ "Triangle", /*tr*/ "Buttons", "△", PhysicalControl.North),
        ("l1", "L1", /*tr*/ "Buttons", "L1", PhysicalControl.LeftShoulder), ("r1", "R1", /*tr*/ "Buttons", "R1", PhysicalControl.RightShoulder),
        ("l2", "L2", /*tr*/ "Buttons", "L2", PhysicalControl.LeftTrigger), ("r2", "R2", /*tr*/ "Buttons", "R2", PhysicalControl.RightTrigger),
        ("start", "Start", /*tr*/ "Buttons", "Start", PhysicalControl.Start), ("select", "Select", /*tr*/ "Buttons", "Select", PhysicalControl.Back),
        ("l3", "L3", /*tr*/ "Stick presses", "L3", PhysicalControl.LeftStickPress), ("r3", "R3", /*tr*/ "Stick presses", "R3", PhysicalControl.RightStickPress),
        ("ls_up", /*tr*/ "Left stick up", /*tr*/ "Left stick", "Left stick", PhysicalControl.LeftStickUp), ("ls_down", /*tr*/ "Left stick down", /*tr*/ "Left stick", "Left stick", PhysicalControl.LeftStickDown),
        ("ls_left", /*tr*/ "Left stick left", /*tr*/ "Left stick", "Left stick", PhysicalControl.LeftStickLeft), ("ls_right", /*tr*/ "Left stick right", /*tr*/ "Left stick", "Left stick", PhysicalControl.LeftStickRight),
        ("rs_up", /*tr*/ "Right stick up", /*tr*/ "Right stick", "Right stick", PhysicalControl.RightStickUp), ("rs_down", /*tr*/ "Right stick down", /*tr*/ "Right stick", "Right stick", PhysicalControl.RightStickDown),
        ("rs_left", /*tr*/ "Right stick left", /*tr*/ "Right stick", "Right stick", PhysicalControl.RightStickLeft), ("rs_right", /*tr*/ "Right stick right", /*tr*/ "Right stick", "Right stick", PhysicalControl.RightStickRight),
    };

    /// <summary>
    /// The PlayStation buttons as launcher actions, with the runtime's own defaults. Leave out what the game never reads:
    /// a game for the first, digital PlayStation pad has no stick presses and no right stick. Its left stick is still
    /// useful, because the runtime lets it stand in for the D-pad.
    /// </summary>
    public static IReadOnlyList<InputActionDefinition> Actions(string prefix = "psx.", bool leftStick = true, bool rightStick = true, bool stickPresses = true) =>
        Buttons.Where(button => (leftStick || !button.Key.StartsWith("ls_", StringComparison.Ordinal)) && (rightStick || !button.Key.StartsWith("rs_", StringComparison.Ordinal))
                && (stickPresses || button.Key is not ("l3" or "r3")))
            .Select(button => new InputActionDefinition(prefix + button.Key, button.Label, button.Group, new[] { new PadBinding(button.Default) },
                button.Original == button.Label || button.Group is not ("Buttons" or "D-pad") ? null : button.Original)).ToArray();

    private static readonly Dictionary<string, PhysicalControl> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = PhysicalControl.South, ["b"] = PhysicalControl.East, ["x"] = PhysicalControl.West, ["y"] = PhysicalControl.North,
        ["back"] = PhysicalControl.Back, ["guide"] = PhysicalControl.Guide, ["start"] = PhysicalControl.Start,
        ["leftstick"] = PhysicalControl.LeftStickPress, ["rightstick"] = PhysicalControl.RightStickPress,
        ["leftshoulder"] = PhysicalControl.LeftShoulder, ["rightshoulder"] = PhysicalControl.RightShoulder,
        ["dpup"] = PhysicalControl.DpadUp, ["dpdown"] = PhysicalControl.DpadDown, ["dpleft"] = PhysicalControl.DpadLeft, ["dpright"] = PhysicalControl.DpadRight,
        ["misc1"] = PhysicalControl.Misc1, ["paddle1"] = PhysicalControl.RightPaddle1, ["paddle2"] = PhysicalControl.LeftPaddle1,
        ["paddle3"] = PhysicalControl.RightPaddle2, ["paddle4"] = PhysicalControl.LeftPaddle2, ["touchpad"] = PhysicalControl.Touchpad,
        ["lefttrigger"] = PhysicalControl.LeftTrigger, ["righttrigger"] = PhysicalControl.RightTrigger,
        ["lefty-"] = PhysicalControl.LeftStickUp, ["lefty+"] = PhysicalControl.LeftStickDown, ["leftx-"] = PhysicalControl.LeftStickLeft, ["leftx+"] = PhysicalControl.LeftStickRight,
        ["righty-"] = PhysicalControl.RightStickUp, ["righty+"] = PhysicalControl.RightStickDown, ["rightx-"] = PhysicalControl.RightStickLeft, ["rightx+"] = PhysicalControl.RightStickRight,
    };

    private static PhysicalControl? Parse(string text) =>
        Names.TryGetValue(text, out var control) ? control : text.ToLowerInvariant() switch
        {
            "lefttrigger+" => PhysicalControl.LeftTrigger, "righttrigger+" => PhysicalControl.RightTrigger,
            "lsup" => PhysicalControl.LeftStickUp, "lsdown" => PhysicalControl.LeftStickDown, "lsleft" => PhysicalControl.LeftStickLeft, "lsright" => PhysicalControl.LeftStickRight,
            "rsup" => PhysicalControl.RightStickUp, "rsdown" => PhysicalControl.RightStickDown, "rsleft" => PhysicalControl.RightStickLeft, "rsright" => PhysicalControl.RightStickRight,
            _ => null,
        };

    public static string Name(PhysicalControl control) => Names.FirstOrDefault(pair => pair.Value == control).Key
        ?? throw new NotSupportedException($"The psxrecomp pad map has no name for {PhysicalControls.PositionName(control)}.");

    private static string Clean(string value)
    {
        var comment = value.IndexOfAny(new[] { ';', '#' });
        return (comment < 0 ? value : value[..comment]).Trim();
    }

    private static List<string> Bindings(string value, int most) =>
        Clean(value).Split(',', StringSplitOptions.TrimEntries).Select(Parse).OfType<PhysicalControl>().Distinct().Take(most).Select(control => new PadBinding(control).ToString()).ToList();

    /// <summary>
    /// What the runtime does now for these actions: a controller's own section first, then [mapping], then its defaults.
    /// </summary>
    public static Dictionary<string, List<string>> Read(IniDocument document, IReadOnlyList<InputActionDefinition> actions, string prefix = "psx.", string? guid = null)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var action in actions)
        {
            var key = action.Id[prefix.Length..];
            var value = (guid is null ? null : document.Get(DeviceSection(guid), key)) ?? document.Get(MappingSection, key);
            result[action.Id] = value is null ? action.Defaults.Select(binding => binding.ToString()).ToList() : Bindings(value, action.MaximumBindings);
        }
        return result;
    }

    /// <summary>
    /// Writes a profile's bindings into [mapping], or into the section of one controller. Lines that already say the same,
    /// and keys that are not among <paramref name="actions"/>, stay as they are.
    /// </summary>
    public static void Write(IniDocument document, ControllerProfile profile, IReadOnlyList<InputActionDefinition> actions, string prefix = "psx.", string? guid = null)
    {
        var section = guid is null ? MappingSection : DeviceSection(guid);
        foreach (var action in actions)
        {
            var key = action.Id[prefix.Length..];
            var bindings = profile.BindingsFor(action.Id);
            if (document.Get(section, key) is { } now && Bindings(now, int.MaxValue).SequenceEqual(bindings.Select(binding => binding.ToString()))) continue;
            document.Set(section, key, bindings.Count == 0 ? "none" : string.Join(",", bindings.Select(binding => Name(binding.Control))));
        }
    }

    /// <summary>[controller] deadzone (0 to 32767) as a fraction; the runtime's 10% when it is missing.</summary>
    public static double ReadDeadzone(IniDocument document) =>
        document.Get(ControllerSection, "deadzone") is { } text && int.TryParse(Clean(text), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var raw) ? FromRaw(raw) : 0.10;

    public static double FromRaw(long raw) => Math.Round(Math.Clamp(raw / 32767.0, 0, 0.9), 2);
    public static int ToRaw(double deadzone) => (int)Math.Round(Math.Clamp(deadzone, 0, 0.9) * 32767);

    /// <summary>An <c>input.ini</c> with the runtime's defaults, for a game that has not made its own yet.</summary>
    public static IniDocument Default()
    {
        var document = IniDocument.Parse("[controller]\nenabled = true\ndevice = 0\ndeadzone = 3277\n\n[mapping]\n");
        foreach (var button in Buttons) document.Set(MappingSection, button.Key, Name(button.Default));
        return document;
    }
}
