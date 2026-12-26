using System.Globalization;
using System.Text;
using Companion.Launcher.Core;

namespace Companion.Launcher.Input;

/// <summary>
/// The snesrecomp desktop host's <c>[GamepadMap] Controls</c> list: twelve positional pad names in the order
/// Up, Down, Left, Right, Select, Start, A, B, X, Y, L, R. Pad names are positions (A = South), so this round-trips with
/// <see cref="PhysicalControl"/> without any Xbox assumptions. Both spellings in use (L1/R1 and Lb/Rb) are read.
/// </summary>
public static class SnesRecompGamepadMap
{
    public static readonly string[] SnesOrder = { "up", "down", "left", "right", "select", "start", "a", "b", "x", "y", "l", "r" };
    public const string DefaultControls = "DpadUp, DpadDown, DpadLeft, DpadRight, Back, Start, B, A, Y, X, L1, R1";

    private static readonly Dictionary<string, PhysicalControl> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A"] = PhysicalControl.South, ["B"] = PhysicalControl.East, ["X"] = PhysicalControl.West, ["Y"] = PhysicalControl.North,
        ["Back"] = PhysicalControl.Back, ["Guide"] = PhysicalControl.Guide, ["Start"] = PhysicalControl.Start,
        ["L3"] = PhysicalControl.LeftStickPress, ["R3"] = PhysicalControl.RightStickPress,
        ["L1"] = PhysicalControl.LeftShoulder, ["Lb"] = PhysicalControl.LeftShoulder, ["R1"] = PhysicalControl.RightShoulder, ["Rb"] = PhysicalControl.RightShoulder,
        ["L2"] = PhysicalControl.LeftTrigger, ["R2"] = PhysicalControl.RightTrigger,
        ["DpadUp"] = PhysicalControl.DpadUp, ["DpadDown"] = PhysicalControl.DpadDown, ["DpadLeft"] = PhysicalControl.DpadLeft, ["DpadRight"] = PhysicalControl.DpadRight,
    };

    public static string Name(PhysicalControl control, bool shoulderAsLb = false) => control switch
    {
        PhysicalControl.South => "A", PhysicalControl.East => "B", PhysicalControl.West => "X", PhysicalControl.North => "Y",
        PhysicalControl.Back => "Back", PhysicalControl.Guide => "Guide", PhysicalControl.Start => "Start",
        PhysicalControl.LeftStickPress => "L3", PhysicalControl.RightStickPress => "R3",
        PhysicalControl.LeftShoulder => shoulderAsLb ? "Lb" : "L1", PhysicalControl.RightShoulder => shoulderAsLb ? "Rb" : "R1",
        PhysicalControl.LeftTrigger => "L2", PhysicalControl.RightTrigger => "R2",
        PhysicalControl.DpadUp => "DpadUp", PhysicalControl.DpadDown => "DpadDown", PhysicalControl.DpadLeft => "DpadLeft", PhysicalControl.DpadRight => "DpadRight",
        // InvalidOperationException, so a shell shows it and keeps the saved binding, like every other refused change.
        _ => throw new InvalidOperationException(TrF($"The snesrecomp pad map has no name for {PhysicalControls.PositionName(control)}. Choose a button, trigger or stick click.")),
    };

    public static bool Supports(PhysicalControl control) => Names.ContainsValue(control);

    public static PadBinding ParseBinding(string text)
    {
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2 || parts.Any(part => !Names.ContainsKey(part))) throw new FormatException($"Unknown pad name: {text}");
        return parts.Length == 1 ? new(Names[parts[0]]) : new(Names[parts[1]], Names[parts[0]]);
    }

    public static string Format(PadBinding binding, bool shoulderAsLb = false) =>
        binding.Modifier is { } modifier ? Name(modifier, shoulderAsLb) + "+" + Name(binding.Control, shoulderAsLb) : Name(binding.Control, shoulderAsLb);

    /// <summary>Reads a Controls value into action bindings. <paramref name="actionIds"/> maps the twelve SNES slots to adapter action IDs.</summary>
    public static Dictionary<string, List<string>> Read(string controls, IReadOnlyList<string> actionIds)
    {
        if (actionIds.Count != 12) throw new ArgumentException("Twelve action IDs are required, in snesrecomp order.", nameof(actionIds));
        var names = controls.Split(',', StringSplitOptions.TrimEntries);
        if (names.Length != 12) throw new FormatException("[GamepadMap] Controls must list twelve pad buttons.");
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var index = 0; index < 12; index++)
            result[actionIds[index]] = names[index].Length == 0 || names[index].Equals("None", StringComparison.OrdinalIgnoreCase)
                ? new() : new() { ParseBinding(names[index]).ToString() };
        return result;
    }

    /// <summary>Formats the first binding of each SNES action (snesrecomp holds one pad button per SNES button).</summary>
    public static string Write(ControllerProfile profile, IReadOnlyList<string> actionIds, bool shoulderAsLb = false)
    {
        if (actionIds.Count != 12) throw new ArgumentException("Twelve action IDs are required, in snesrecomp order.", nameof(actionIds));
        return string.Join(", ", actionIds.Select(id => profile.BindingsFor(id).FirstOrDefault() is { } binding ? Format(binding, shoulderAsLb) : "None"));
    }

    /// <summary>
    /// Standard SNES action set for snesrecomp games. Defaults are positional: the bottom face button is SNES B,
    /// exactly as the snesrecomp default map and an SNES pad.
    /// </summary>
    public static IReadOnlyList<InputActionDefinition> SnesActions(string prefix = "snes.") => new InputActionDefinition[]
    {
        new(prefix + "up", /*tr*/ "Up", /*tr*/ "D-pad", new[] { new PadBinding(PhysicalControl.DpadUp) }, "SNES Up", MaximumBindings: 1),
        new(prefix + "down", /*tr*/ "Down", /*tr*/ "D-pad", new[] { new PadBinding(PhysicalControl.DpadDown) }, "SNES Down", MaximumBindings: 1),
        new(prefix + "left", /*tr*/ "Left", /*tr*/ "D-pad", new[] { new PadBinding(PhysicalControl.DpadLeft) }, "SNES Left", MaximumBindings: 1),
        new(prefix + "right", /*tr*/ "Right", /*tr*/ "D-pad", new[] { new PadBinding(PhysicalControl.DpadRight) }, "SNES Right", MaximumBindings: 1),
        new(prefix + "select", "Select", /*tr*/ "Buttons", new[] { new PadBinding(PhysicalControl.Back) }, "SNES Select", MaximumBindings: 1),
        new(prefix + "start", "Start", /*tr*/ "Buttons", new[] { new PadBinding(PhysicalControl.Start) }, "SNES Start", MaximumBindings: 1),
        new(prefix + "a", "A", /*tr*/ "Buttons", new[] { new PadBinding(PhysicalControl.East) }, "SNES A", MaximumBindings: 1),
        new(prefix + "b", "B", /*tr*/ "Buttons", new[] { new PadBinding(PhysicalControl.South) }, "SNES B", MaximumBindings: 1),
        new(prefix + "x", "X", /*tr*/ "Buttons", new[] { new PadBinding(PhysicalControl.North) }, "SNES X", MaximumBindings: 1),
        new(prefix + "y", "Y", /*tr*/ "Buttons", new[] { new PadBinding(PhysicalControl.West) }, "SNES Y", MaximumBindings: 1),
        new(prefix + "l", "L", /*tr*/ "Buttons", new[] { new PadBinding(PhysicalControl.LeftShoulder) }, "SNES L", MaximumBindings: 1),
        new(prefix + "r", "R", /*tr*/ "Buttons", new[] { new PadBinding(PhysicalControl.RightShoulder) }, "SNES R", MaximumBindings: 1),
    };

    public static IReadOnlyList<string> SnesActionIds(string prefix = "snes.") => SnesOrder.Select(name => prefix + name).ToArray();

    /// <summary>Deadzone in the host's 0–32767 units from a profile's left stick.</summary>
    public static int Deadzone(ControllerProfile profile) => (int)Math.Round(Math.Clamp(profile.LeftStick.InnerDeadzone, 0, 0.9) * 32767);
}

/// <summary>
/// Writes <c>controllers.ini</c>, the flat file read by <c>runtime/companion_input.h</c>. A runtime that includes the
/// header gets per-device profiles, bindings, stick shaping, trigger thresholds, vibration preferences and prompt style
/// without a JSON parser, and without the launcher running.
/// </summary>
public static class CompanionInputIni
{
    public const int Version = 1;

    public static string Write(ControllerConfiguration configuration, IReadOnlyList<InputActionDefinition> actions)
    {
        var text = new StringBuilder();
        string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        text.Append("# Written by the Companion launcher. Edit controls in the launcher; manual edits are replaced on Apply.\n");
        text.Append("[companion-input]\nversion=").Append(Version).Append('\n');
        foreach (var profile in configuration.Profiles)
        {
            var layout = profile.Layout == "custom" ? profile.CustomDiagramLayout ?? "generic" : profile.Layout;
            text.Append("\n[profile ").Append(profile.Id).Append("]\n");
            text.Append("name=").Append(Clean(profile.Name)).Append('\n');
            text.Append("device=").Append(profile.DeviceKey ?? "").Append('\n');
            text.Append("layout=").Append(layout).Append('\n');
            text.Append("prompts=").Append(profile.Prompts == PromptStyle.Auto
                ? (layout == ControllerLayouts.Automatic ? "auto" : ControllerLayouts.Get(layout).Prompts.ToString().ToLowerInvariant())
                : profile.Prompts.ToString().ToLowerInvariant()).Append('\n');
            foreach (var (name, stick) in new[] { ("left", profile.LeftStick), ("right", profile.RightStick) })
                text.Append(name).Append("_stick=").Append(F(stick.InnerDeadzone)).Append(',').Append(F(stick.OuterDeadzone)).Append(',')
                    .Append(F(stick.Sensitivity)).Append(',').Append(stick.InvertX ? 1 : 0).Append(',').Append(stick.InvertY ? 1 : 0).Append('\n');
            text.Append("swap_sticks=").Append(profile.SwapSticks ? 1 : 0).Append('\n');
            text.Append("triggers=").Append(F(profile.Triggers.Deadzone)).Append(',').Append(F(profile.Triggers.PressThreshold)).Append('\n');
            text.Append("vibration=").Append(profile.Vibration.Enabled ? profile.Vibration.Strength : 0).Append('\n');
            foreach (var action in actions)
                text.Append("action.").Append(action.Id).Append('=').Append(string.Join(",", profile.BindingsFor(action.Id))).Append('\n');
        }
        foreach (var player in configuration.Players.OrderBy(player => player.Seat))
            text.Append("\n[player ").Append(player.Seat).Append("]\ndevice=").Append(player.PreferredDeviceKey ?? "").Append("\nprofile=").Append(player.ProfileId ?? "").Append('\n');
        return text.ToString();
    }

    /// <summary>Atomic write next to the runtime (no revision check: the launcher's controller document is authoritative).</summary>
    public static void WriteFile(string path, ControllerConfiguration configuration, IReadOnlyList<InputActionDefinition> actions)
    {
        var store = new NativeFileStore(path);
        var (_, revision) = store.Read();
        store.Write(Encoding.UTF8.GetBytes(Write(configuration, actions)), revision);
    }

    private static string Clean(string value) => new(value.Where(character => character is not ('\r' or '\n' or '\0')).ToArray());
}
