using System.Globalization;
using System.Text;
using Companion.Launcher.Core;

namespace Companion.Launcher.Input;

/// <summary>Everything a joystick reports, by raw number: what a guided setup listens to (0.24.0).</summary>
/// <param name="Hats">Per hat the SDL bits: 1 up, 2 right, 4 down, 8 left.</param>
/// <param name="AxisSeen">Per axis whether its resting value is known. Some drivers report 0 until the axis first moves.</param>
public sealed record RawJoystickState(bool[] Buttons, double[] Axes, int[] Hats, bool[]? AxisSeen = null)
{
    internal RawJoystickState Copy() => new((bool[])Buttons.Clone(), (double[])Axes.Clone(), (int[])Hats.Clone(), (bool[]?)AxisSeen?.Clone());
    internal bool Knows(int axis) => AxisSeen is null || axis >= AxisSeen.Length || AxisSeen[axis];
}

/// <summary>A backend that can read raw joysticks and take SDL gamepad mappings (0.24.0). SDL3 can; Android's own input cannot.</summary>
public interface IGamepadMappingBackend
{
    /// <summary>The platform name for a mapping line, such as "Windows" or "Linux".</summary>
    string MappingPlatform { get; }
    RawJoystickState? Raw(string instanceId);
    /// <summary>Uses these mapping lines on top of SDL's own, dropping the lines of an earlier call. Devices are reopened.</summary>
    void UseMappings(IReadOnlyList<string> lines);
}

/// <summary>
/// The game's own list of controller mappings: plain text, one standard SDL mapping per line, the format of
/// <c>gamecontrollerdb.txt</c>. The game loads it with <c>SDL_AddGamepadMappingsFromFile</c>. Lines for other controllers and
/// platforms, and comments, are kept.
/// </summary>
public static class GamepadMappingFile
{
    public static IReadOnlyList<string> Read(string path) =>
        File.Exists(path) ? File.ReadAllLines(path).Select(line => line.Trim('\uFEFF', ' ', '\t')).ToArray() : Array.Empty<string>();

    /// <summary>The mapping lines among <paramref name="lines"/> (not comments) for a platform.</summary>
    public static IReadOnlyList<string> Mappings(IEnumerable<string> lines, string platform) =>
        lines.Where(line => line.Length > 33 && line[0] != '#' && Field(line, "platform") is { } value && value.Equals(platform, StringComparison.OrdinalIgnoreCase)).ToArray();

    public static bool Has(string path, string guid, string platform) => Mappings(Read(path), platform).Any(line => Same(line, guid));

    /// <summary>Adds the line, in place of an earlier one for the same controller and platform.</summary>
    public static void Set(string path, string guid, string platform, string mapping) => Write(path, Without(Read(path), guid, platform).Append(mapping));

    public static void Remove(string path, string guid, string platform) => Write(path, Without(Read(path), guid, platform));

    private static IEnumerable<string> Without(IReadOnlyList<string> lines, string guid, string platform)
    {
        var gone = Mappings(lines, platform).Where(line => Same(line, guid)).ToHashSet(StringComparer.Ordinal);
        return lines.Where(line => !gone.Contains(line));
    }

    private static void Write(string path, IEnumerable<string> lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".new";
        File.WriteAllText(temporary, string.Concat(lines.Select(line => line + "\n")), new UTF8Encoding(false));   // SDL reads no byte order mark
        File.Move(temporary, path, overwrite: true);
    }

    private static bool Same(string line, string guid)
    {
        var (id, crc) = Split(guid);
        return line[..32].Equals(id, StringComparison.OrdinalIgnoreCase) && string.Equals(Field(line, "crc") ?? crc, crc, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Field(string line, string name)
    {
        var start = line.IndexOf("," + name + ":", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += name.Length + 2;
        var end = line.IndexOf(',', start);
        return (end < 0 ? line[start..] : line[start..end]).Trim();
    }

    /// <summary>A device's GUID holds a checksum of its name (bytes 2–3). A mapping carries it as a field, not in its GUID.</summary>
    internal static (string Id, string Crc) Split(string guid) => guid.Length == 32 ? (guid[..4] + "0000" + guid[8..], guid[6..8] + guid[4..6]) : (guid, "0000");

    /// <summary>One mapping line from what each control was found to be, such as "a" → "b0" and "dpup" → "h0.1".</summary>
    public static string Compose(string guid, string name, string platform, IEnumerable<KeyValuePair<string, string>> controls)
    {
        var (id, crc) = Split(guid);
        var clean = new string(name.Select(letter => letter == ',' || char.IsControl(letter) ? ' ' : letter).ToArray()).Trim();
        var line = new StringBuilder(id).Append(',').Append(clean.Length == 0 ? "Controller" : clean).Append(',');
        foreach (var (control, input) in controls) line.Append(control).Append(':').Append(input).Append(',');
        if (crc != "0000") line.Append("crc:").Append(crc).Append(',');
        return line.Append("platform:").Append(platform).Append(',').ToString();
    }
}

public enum GamepadSetupKind { Button, Dpad, Trigger, Stick }

/// <summary>One question of the guided setup: the SDL name of the control, and where it is on the diagram.</summary>
public sealed record GamepadSetupStep(string Target, PhysicalControl Control, GamepadSetupKind Kind)
{
    public string Prompt => Target switch
    {
        "a" => Tr("Press the bottom face button (Xbox A, PlayStation Cross)"),
        "b" => Tr("Press the right face button (Xbox B, PlayStation Circle)"),
        "x" => Tr("Press the left face button (Xbox X, PlayStation Square)"),
        "y" => Tr("Press the top face button (Xbox Y, PlayStation Triangle)"),
        "dpup" => Tr("Press up on the D-pad"), "dpdown" => Tr("Press down on the D-pad"),
        "dpleft" => Tr("Press left on the D-pad"), "dpright" => Tr("Press right on the D-pad"),
        "leftshoulder" => Tr("Press the left shoulder button (LB, L1)"), "rightshoulder" => Tr("Press the right shoulder button (RB, R1)"),
        "lefttrigger" => Tr("Pull the left trigger all the way (LT, L2)"), "righttrigger" => Tr("Pull the right trigger all the way (RT, R2)"),
        "back" => Tr("Press Select (Back, Share, View)"), "start" => Tr("Press Start (Options, Menu)"),
        "leftx" => Tr("Push the left stick all the way right, then let go"), "lefty" => Tr("Push the left stick all the way down, then let go"),
        "rightx" => Tr("Push the right stick all the way right, then let go"), "righty" => Tr("Push the right stick all the way down, then let go"),
        "leftstick" => Tr("Click the left stick (press it in)"), "rightstick" => Tr("Click the right stick (press it in)"),
        _ => Tr("Press the Home button (Xbox, PS)"),
    };
}

/// <summary>
/// The guided setup of a controller SDL does not know (0.24.0): asks for one control after another, notices which raw button, hat
/// or axis answered, and composes SDL's mapping line. An axis is read against where it rests, so a trigger that rests at -1 or a
/// hat that arrives as an axis works. An answer counts when the control is let go. GUI-free; the clock comes from the caller.
/// </summary>
public sealed class GamepadSetup
{
    private const double Moved = 0.5, AtRest = 0.3, Far = 0.7, Steady = 0.12;
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(150), SettleLimit = TimeSpan.FromMilliseconds(1500);

    public static IReadOnlyList<GamepadSetupStep> Steps { get; } = new GamepadSetupStep[]
    {
        new("a", PhysicalControl.South, GamepadSetupKind.Button), new("b", PhysicalControl.East, GamepadSetupKind.Button),
        new("x", PhysicalControl.West, GamepadSetupKind.Button), new("y", PhysicalControl.North, GamepadSetupKind.Button),
        new("dpup", PhysicalControl.DpadUp, GamepadSetupKind.Dpad), new("dpdown", PhysicalControl.DpadDown, GamepadSetupKind.Dpad),
        new("dpleft", PhysicalControl.DpadLeft, GamepadSetupKind.Dpad), new("dpright", PhysicalControl.DpadRight, GamepadSetupKind.Dpad),
        new("leftshoulder", PhysicalControl.LeftShoulder, GamepadSetupKind.Button), new("rightshoulder", PhysicalControl.RightShoulder, GamepadSetupKind.Button),
        new("lefttrigger", PhysicalControl.LeftTrigger, GamepadSetupKind.Trigger), new("righttrigger", PhysicalControl.RightTrigger, GamepadSetupKind.Trigger),
        new("back", PhysicalControl.Back, GamepadSetupKind.Button), new("start", PhysicalControl.Start, GamepadSetupKind.Button),
        new("leftx", PhysicalControl.LeftStickRight, GamepadSetupKind.Stick), new("lefty", PhysicalControl.LeftStickDown, GamepadSetupKind.Stick),
        new("rightx", PhysicalControl.RightStickRight, GamepadSetupKind.Stick), new("righty", PhysicalControl.RightStickDown, GamepadSetupKind.Stick),
        new("leftstick", PhysicalControl.LeftStickPress, GamepadSetupKind.Button), new("rightstick", PhysicalControl.RightStickPress, GamepadSetupKind.Button),
        new("guide", PhysicalControl.Guide, GamepadSetupKind.Button),
    };

    private readonly Dictionary<string, string> answers = new(StringComparer.Ordinal);
    private readonly Stack<int> asked = new();
    private RawJoystickState? rest, last;
    private double[] low = Array.Empty<double>(), high = Array.Empty<double>(), window = Array.Empty<double>();
    private TimeSpan? waitingSince, steadySince;
    private int button = -1;
    private (int Hat, int Bit)? hat;
    private bool listening, pressing;

    public GamepadSetup(string deviceName) => DeviceName = deviceName;

    public string DeviceName { get; }
    public int Index { get; private set; }
    public GamepadSetupStep? Current => Index < Steps.Count ? Steps[Index] : null;
    public bool Finished => Current is null;
    /// <summary>What went wrong with the last press, for the player, or null.</summary>
    public string? Hint { get; private set; }
    public IReadOnlyDictionary<string, string> Answers => answers;
    public bool CanGoBack => asked.Count > 0;

    /// <summary>Leaves the control out (the controller does not have it).</summary>
    public void Skip() { if (Current is null) return; asked.Push(Index); Hint = null; Advance(); }

    /// <summary>Returns to the question before this one.</summary>
    public void Back()
    {
        if (!asked.TryPop(out var index)) return;
        Index = index;
        for (var step = index; step < Steps.Count; step++) answers.Remove(Steps[step].Target);
        Hint = null;
        Listen();
    }

    private void Listen() { listening = false; pressing = false; waitingSince = steadySince = null; button = -1; hat = null; }

    private void Advance()
    {
        do Index++; while (Current is { } next && !Possible(next));
        Listen();
    }

    /// <summary>Questions the controller cannot answer are not asked.</summary>
    private bool Possible(GamepadSetupStep step)
    {
        if (last is null) return true;
        var freeButtons = last.Buttons.Length - answers.Values.Count(value => value[0] == 'b');
        var freeAxes = Enumerable.Range(0, last.Axes.Length).Count(axis => !answers.Values.Any(value => AxisOf(value) == axis));
        return step.Target switch
        {
            "leftx" or "rightx" => freeAxes >= 2,
            "lefty" => answers.ContainsKey("leftx") && freeAxes >= 1,
            "righty" => answers.ContainsKey("rightx") && freeAxes >= 1,
            _ => step.Kind != GamepadSetupKind.Button || freeButtons > 0,
        };
    }

    /// <summary>Feeds one reading. Returns true when the question or the hint changed.</summary>
    public bool Update(RawJoystickState state, TimeSpan now)
    {
        last = state;
        if (Current is not { } step) return false;
        if (rest is not null && rest.Axes.Length != state.Axes.Length) Listen();
        if (!listening)
        {
            // Wait until nothing moves, so that a button still held or a stick swinging back is not the next answer.
            waitingSince ??= now;
            if (!IsSteady(state, now) && now - waitingSince < SettleLimit) return false;
            rest = state.Copy();
            low = (double[])state.Axes.Clone(); high = (double[])state.Axes.Clone();
            listening = true;
            return false;
        }
        for (var axis = 0; axis < state.Axes.Length; axis++) { low[axis] = Math.Min(low[axis], state.Axes[axis]); high[axis] = Math.Max(high[axis], state.Axes[axis]); }
        if (button < 0) button = Array.FindIndex(state.Buttons.Zip(rest!.Buttons, (is_, was) => is_ && !was).ToArray(), down => down);
        for (var index = 0; hat is null && index < state.Hats.Length; index++)
            if (state.Hats[index] != rest!.Hats[index] && state.Hats[index] is 1 or 2 or 4 or 8) hat = (index, state.Hats[index]);
        var steady = IsSteady(state, now);
        var moved = FurthestAxis(step);
        if (step.Kind == GamepadSetupKind.Stick && moved < 0)
        {
            if (button < 0 && hat is null) return false;
            var before = Hint;
            Hint = Tr("That was a button. Push the stick, or skip this one.");
            button = -1; hat = null;
            return before != Hint;
        }

        // A trigger can report a button and an axis at once: the axis is worth more there, the button everywhere else.
        string? found = null;
        var released = false;
        if (moved >= 0 && (step.Kind is GamepadSetupKind.Trigger or GamepadSetupKind.Stick || (button < 0 && hat is null)))
        {
            var up = high[moved] - rest!.Axes[moved] > Moved;
            var value = state.Axes[moved];
            double home;
            if (rest.Knows(moved)) { home = rest.Axes[moved]; up = high[moved] - home >= home - low[moved]; released = Math.Abs(value - home) < AtRest; }
            else { home = value; released = Math.Abs(value) < AtRest || (up ? value < -Far : value > Far); }
            released &= steady;
            found = step.Kind == GamepadSetupKind.Stick ? $"a{moved}{(up ? "" : "~")}"
                : home < -Moved ? $"a{moved}" : home > Moved ? $"a{moved}~" : $"{(up ? "+" : "-")}a{moved}";
        }
        else if (hat is { } direction && (step.Kind == GamepadSetupKind.Dpad || button < 0)) { found = $"h{direction.Hat}.{direction.Bit}"; released = state.Hats[direction.Hat] == rest!.Hats[direction.Hat]; }
        else if (button >= 0) { found = "b" + button; released = !state.Buttons[button]; }
        if (found is null) return false;
        pressing = true;
        if (!released) return false;

        if (answers.FirstOrDefault(pair => Overlaps(pair.Value, found)) is { Key: not null } taken)
        {
            Hint = TrF($"That one is already “{PhysicalControls.PositionName(Steps.First(value => value.Target == taken.Key).Control)}”. Press another one, or skip.");
            Listen();
            return true;
        }
        answers[step.Target] = found;
        asked.Push(Index);
        Hint = null;
        Advance();
        return true;
    }

    /// <summary>True while a control is held: the page says to let go.</summary>
    public bool Pressing => pressing;

    private bool IsSteady(RawJoystickState state, TimeSpan now)
    {
        if (window.Length != state.Axes.Length || steadySince is null || state.Axes.Zip(window, (a, b) => Math.Abs(a - b) > Steady).Any(far => far)) { window = (double[])state.Axes.Clone(); steadySince = now; }
        return now - steadySince >= SettleTime;
    }

    private int FurthestAxis(GamepadSetupStep step)
    {
        var best = -1;
        var most = Moved;
        for (var axis = 0; axis < low.Length; axis++)
        {
            var distance = Math.Max(high[axis] - rest.Axes[axis], rest.Axes[axis] - low[axis]);
            if (distance > most) { most = distance; best = axis; }
        }
        return best;
    }

    private static int AxisOf(string input)
    {
        var text = input.TrimStart('+', '-').TrimEnd('~');
        return text[0] == 'a' ? int.Parse(text[1..], CultureInfo.InvariantCulture) : -1;
    }

    private static bool Overlaps(string one, string other)
    {
        if (one == other) return true;
        if (AxisOf(one) < 0 || AxisOf(one) != AxisOf(other)) return false;
        return !(one[0] is '+' or '-' && other[0] is '+' or '-' && one[0] != other[0]);   // two halves of one axis are two controls
    }
}
