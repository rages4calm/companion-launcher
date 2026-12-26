using System.Runtime.InteropServices;

namespace Companion.Launcher.Input;

/// <summary>A snapshot of one controller. Axes are -1..1 (sticks, +Y is down as in SDL) and 0..1 (triggers).</summary>
public sealed class ControllerState
{
    public bool[] Buttons { get; } = new bool[21];
    public double LeftX { get; set; }
    public double LeftY { get; set; }
    public double RightX { get; set; }
    public double RightY { get; set; }
    public double LeftTrigger { get; set; }
    public double RightTrigger { get; set; }

    /// <summary>Raw press state, with triggers and stick directions converted by <paramref name="triggers"/> and a 50% stick threshold.</summary>
    public bool IsPressed(PhysicalControl control, TriggerSettings? triggers = null)
    {
        triggers ??= new();
        return control switch
        {
            PhysicalControl.LeftTrigger => triggers.IsPressed(LeftTrigger),
            PhysicalControl.RightTrigger => triggers.IsPressed(RightTrigger),
            PhysicalControl.LeftStickUp => LeftY <= -0.5, PhysicalControl.LeftStickDown => LeftY >= 0.5,
            PhysicalControl.LeftStickLeft => LeftX <= -0.5, PhysicalControl.LeftStickRight => LeftX >= 0.5,
            PhysicalControl.RightStickUp => RightY <= -0.5, PhysicalControl.RightStickDown => RightY >= 0.5,
            PhysicalControl.RightStickLeft => RightX <= -0.5, PhysicalControl.RightStickRight => RightX >= 0.5,
            _ => (int)control < Buttons.Length && Buttons[(int)control],
        };
    }

    public IEnumerable<PhysicalControl> Pressed(TriggerSettings? triggers = null) => PhysicalControls.All.Where(control => IsPressed(control, triggers));

    public ControllerState Clone()
    {
        var copy = new ControllerState { LeftX = LeftX, LeftY = LeftY, RightX = RightX, RightY = RightY, LeftTrigger = LeftTrigger, RightTrigger = RightTrigger };
        Buttons.CopyTo(copy.Buttons, 0);
        return copy;
    }
}

/// <summary>Live controller access for the launcher only (testing, capture, rumble test). The game reads its own input.</summary>
public interface IControllerBackend : IDisposable
{
    string Name { get; }
    /// <summary>Simulated backends are for tests and demos; the UI labels them so they are never mistaken for hardware.</summary>
    bool IsSimulated { get; }
    bool Available { get; }
    string? UnavailableReason { get; }
    /// <summary>Refreshes hot-plugged devices and their states. Cheap enough to call at 30–60 Hz.</summary>
    IReadOnlyList<ControllerDeviceInfo> Poll();
    ControllerState? State(string instanceId);
    bool Rumble(string instanceId, double low, double high, int milliseconds);
    /// <summary>Closes devices (e.g. while the game runs) without unloading the backend.</summary>
    void Suspend();
}

/// <summary>An in-memory controller set for automated tests and the synthetic demo. Never used for real hardware.</summary>
public sealed class SimulatedControllerBackend : IControllerBackend, IGamepadMappingBackend
{
    private readonly Dictionary<string, (ControllerDeviceInfo Info, RawJoystickState State)> raws = new();
    private readonly Dictionary<string, string> types = new();
    /// <summary>The mapping lines last given to <see cref="UseMappings"/>.</summary>
    public IReadOnlyList<string> Mappings { get; private set; } = Array.Empty<string>();
    public string MappingPlatform => "Simulated";
    /// <summary>Gives a connected device raw inputs, for the guided setup.</summary>
    public RawJoystickState SetRaw(string instanceId, RawJoystickState state) { raws[instanceId] = (devices[instanceId].Info, state); return state; }
    public RawJoystickState? Raw(string instanceId) => devices.ContainsKey(instanceId) && raws.TryGetValue(instanceId, out var raw) ? raw.State.Copy() : null;
    /// <summary>As SDL does: a device with a mapping line is a gamepad, and without one it is what it was.</summary>
    public void UseMappings(IReadOnlyList<string> lines)
    {
        Mappings = lines.ToArray();
        foreach (var (id, device) in devices.ToArray())
        {
            var original = types.TryGetValue(id, out var type) ? type : types[id] = device.Info.BackendType;
            var mapped = device.Info.Guid.Length == 32 && lines.Any(line => line.StartsWith(GamepadMappingFile.Split(device.Info.Guid).Id, StringComparison.OrdinalIgnoreCase));
            devices[id] = (device.Info with { BackendType = mapped ? "STANDARD" : original }, device.State);
        }
    }

    private readonly Dictionary<string, (ControllerDeviceInfo Info, ControllerState State)> devices = new();
    public string Name => "Simulated controllers";
    public bool IsSimulated => true;
    public bool Available => true;
    public string? UnavailableReason => null;
    public List<(string Device, double Low, double High, int Milliseconds)> RumbleLog { get; } = new();

    public ControllerState Connect(ControllerDeviceInfo info) { var state = new ControllerState(); devices[info.InstanceId] = (info, state); return state; }
    public void Disconnect(string instanceId) => devices.Remove(instanceId);
    public IReadOnlyList<ControllerDeviceInfo> Poll() => ControllerIdentifier.Deduplicate(devices.Values.Select(value => value.Info));
    public ControllerState? State(string instanceId) => devices.TryGetValue(instanceId, out var device) ? device.State.Clone() : null;
    public bool Rumble(string instanceId, double low, double high, int milliseconds)
    {
        if (!devices.TryGetValue(instanceId, out var device) || !device.Info.Rumble) return false;
        RumbleLog.Add((instanceId, low, high, milliseconds));
        return true;
    }
    public void Suspend() { }
    public void Dispose() { }
}

/// <summary>
/// SDL3 gamepad backend, loaded at run time from the game's own SDL3 library (or one on the search path), so the
/// launcher identifies controllers exactly as the game's SDL3 runtime will. If SDL3 is missing the backend reports
/// itself unavailable and the Controls page still works through manual layout selection.
/// <para>Since 0.16.0 it also lists <b>plain joysticks</b>: devices SDL has no gamepad mapping for, which a snesrecomp
/// game still plays by raw index. Their raw button N (N &lt; 15) reads as <see cref="PhysicalControl"/> N, axes 0–1
/// as the left stick, 2–3 as the right stick and 4–5 as the triggers, exactly as the game reads them, so bindings
/// made on the page mean the same in game. They report <see cref="RawJoystickType"/> as their backend type.</para>
/// </summary>
public sealed unsafe class Sdl3ControllerBackend : IControllerBackend, IGamepadMappingBackend
{
    private const uint InitGamepad = 0x00002000;
    /// <summary>The backend type of a plain joystick (no SDL gamepad mapping); see <see cref="ControllerLayouts.RawJoystick"/>.</summary>
    public const string RawJoystickType = "JOYSTICK";
    /// <summary>Raw buttons the game reads (0–14, in <see cref="PhysicalControl"/> order); higher ones it ignores.</summary>
    public const int RawButtonsRead = 15;
    private readonly IntPtr library;
    private readonly Dictionary<uint, IntPtr> open = new();
    private readonly Dictionary<uint, IntPtr> joysticks = new();
    private readonly Dictionary<uint, ControllerDeviceInfo> info = new();
    // A device that will not open (another program holds it) is asked again later: each try can take long.
    private readonly Dictionary<uint, long> retryAt = new();
    private const long RetryMilliseconds = 3000;
    private IReadOnlyList<string> mappings = Array.Empty<string>();
    private bool initialized;

    public string Name => "SDL3";
    public bool IsSimulated => false;
    public bool Available => initialized;
    public string? UnavailableReason { get; }

    public Sdl3ControllerBackend(IEnumerable<string>? searchDirectories = null)
    {
        library = Sdl3Library.Load(searchDirectories);
        if (library == IntPtr.Zero) { UnavailableReason = Tr("SDL3 was not found, so live controller testing is off. Layouts and bindings can still be edited."); return; }
        try
        {
            Bind();
            fixed (byte* hint = "SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS\0"u8) fixed (byte* one = "1\0"u8) setHint(hint, one);
            if (init(InitGamepad) == 0) { UnavailableReason = TrF($"SDL3 could not start its gamepad system: {Error()}"); return; }
            initialized = true;
        }
        catch (EntryPointNotFoundException) { UnavailableReason = Tr("The SDL library found is not SDL 3.2 or newer."); }
    }

    private delegate* unmanaged[Cdecl]<uint, byte> init;
    private delegate* unmanaged[Cdecl]<uint, void> quitSubSystem;
    private delegate* unmanaged[Cdecl]<byte*, byte*, byte> setHint;
    private delegate* unmanaged[Cdecl]<byte*> getError;
    private delegate* unmanaged[Cdecl]<void> updateGamepads;
    private delegate* unmanaged[Cdecl]<int*, uint*> getGamepads;
    private delegate* unmanaged[Cdecl]<void*, void> free;
    private delegate* unmanaged[Cdecl]<uint, IntPtr> openGamepad;
    private delegate* unmanaged[Cdecl]<IntPtr, void> closeGamepad;
    private delegate* unmanaged[Cdecl]<IntPtr, byte*> gamepadName;
    private delegate* unmanaged[Cdecl]<IntPtr, ushort> vendor, product, productVersion;
    private delegate* unmanaged[Cdecl]<IntPtr, int> gamepadType, connectionState, playerIndex;
    private delegate* unmanaged[Cdecl]<IntPtr, byte*> serial;
    private delegate* unmanaged[Cdecl]<IntPtr, int, byte> button, hasButton, hasAxis;
    private delegate* unmanaged[Cdecl]<IntPtr, int, short> axis;
    private delegate* unmanaged[Cdecl]<IntPtr, ushort, ushort, uint, byte> rumble;
    private delegate* unmanaged[Cdecl]<IntPtr, uint> properties;
    private delegate* unmanaged[Cdecl]<uint, byte*, byte, byte> booleanProperty;
    private delegate* unmanaged[Cdecl]<uint, Guid16> guidForId;
    private delegate* unmanaged[Cdecl]<Guid16, byte*, int, void> guidToString;
    private delegate* unmanaged[Cdecl]<IntPtr, uint> instanceId;
    // Plain joysticks (0.16.0).
    private delegate* unmanaged[Cdecl]<void> updateJoysticks;
    private delegate* unmanaged[Cdecl]<int*, uint*> getJoysticks;
    private delegate* unmanaged[Cdecl]<uint, byte> isGamepad;
    private delegate* unmanaged[Cdecl]<uint, IntPtr> openJoystick;
    private delegate* unmanaged[Cdecl]<IntPtr, void> closeJoystick;
    private delegate* unmanaged[Cdecl]<IntPtr, byte*> joystickName, joystickSerial;
    private delegate* unmanaged[Cdecl]<IntPtr, ushort> joystickVendor, joystickProduct, joystickVersion;
    private delegate* unmanaged[Cdecl]<IntPtr, int> joystickAxes, joystickButtons, joystickHats, joystickConnection, joystickPlayer;
    private delegate* unmanaged[Cdecl]<IntPtr, int, byte> joystickButton;
    private delegate* unmanaged[Cdecl]<IntPtr, int, short> joystickAxis;
    private delegate* unmanaged[Cdecl]<IntPtr, ushort, ushort, uint, byte> joystickRumble;
    private delegate* unmanaged[Cdecl]<IntPtr, uint> joystickProperties;
    private delegate* unmanaged[Cdecl]<uint, Guid16> joystickGuidForId;

    // Guided setup (0.24.0).
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr> gamepadJoystick;
    private delegate* unmanaged[Cdecl]<IntPtr, int, byte> joystickHat;
    private delegate* unmanaged[Cdecl]<IntPtr, int, short*, byte> axisInitial;
    private delegate* unmanaged[Cdecl]<byte*, int> addMapping;
    private delegate* unmanaged[Cdecl]<byte> reloadMappings;
    private delegate* unmanaged[Cdecl]<byte*> platform;

    [StructLayout(LayoutKind.Sequential)] private struct Guid16 { public fixed byte Data[16]; }

    private void Bind()
    {
        IntPtr F(string name) => NativeLibrary.GetExport(library, name);
        init = (delegate* unmanaged[Cdecl]<uint, byte>)F("SDL_InitSubSystem");
        quitSubSystem = (delegate* unmanaged[Cdecl]<uint, void>)F("SDL_QuitSubSystem");
        setHint = (delegate* unmanaged[Cdecl]<byte*, byte*, byte>)F("SDL_SetHint");
        getError = (delegate* unmanaged[Cdecl]<byte*>)F("SDL_GetError");
        updateGamepads = (delegate* unmanaged[Cdecl]<void>)F("SDL_UpdateGamepads");
        getGamepads = (delegate* unmanaged[Cdecl]<int*, uint*>)F("SDL_GetGamepads");
        free = (delegate* unmanaged[Cdecl]<void*, void>)F("SDL_free");
        openGamepad = (delegate* unmanaged[Cdecl]<uint, IntPtr>)F("SDL_OpenGamepad");
        closeGamepad = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("SDL_CloseGamepad");
        gamepadName = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)F("SDL_GetGamepadName");
        vendor = (delegate* unmanaged[Cdecl]<IntPtr, ushort>)F("SDL_GetGamepadVendor");
        product = (delegate* unmanaged[Cdecl]<IntPtr, ushort>)F("SDL_GetGamepadProduct");
        productVersion = (delegate* unmanaged[Cdecl]<IntPtr, ushort>)F("SDL_GetGamepadProductVersion");
        gamepadType = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("SDL_GetGamepadType");
        connectionState = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("SDL_GetGamepadConnectionState");
        playerIndex = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("SDL_GetGamepadPlayerIndex");
        serial = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)F("SDL_GetGamepadSerial");
        button = (delegate* unmanaged[Cdecl]<IntPtr, int, byte>)F("SDL_GetGamepadButton");
        hasButton = (delegate* unmanaged[Cdecl]<IntPtr, int, byte>)F("SDL_GamepadHasButton");
        hasAxis = (delegate* unmanaged[Cdecl]<IntPtr, int, byte>)F("SDL_GamepadHasAxis");
        axis = (delegate* unmanaged[Cdecl]<IntPtr, int, short>)F("SDL_GetGamepadAxis");
        rumble = (delegate* unmanaged[Cdecl]<IntPtr, ushort, ushort, uint, byte>)F("SDL_RumbleGamepad");
        properties = (delegate* unmanaged[Cdecl]<IntPtr, uint>)F("SDL_GetGamepadProperties");
        booleanProperty = (delegate* unmanaged[Cdecl]<uint, byte*, byte, byte>)F("SDL_GetBooleanProperty");
        guidForId = (delegate* unmanaged[Cdecl]<uint, Guid16>)F("SDL_GetGamepadGUIDForID");
        guidToString = (delegate* unmanaged[Cdecl]<Guid16, byte*, int, void>)F("SDL_GUIDToString");
        instanceId = (delegate* unmanaged[Cdecl]<IntPtr, uint>)F("SDL_GetGamepadID");
        updateJoysticks = (delegate* unmanaged[Cdecl]<void>)F("SDL_UpdateJoysticks");
        getJoysticks = (delegate* unmanaged[Cdecl]<int*, uint*>)F("SDL_GetJoysticks");
        isGamepad = (delegate* unmanaged[Cdecl]<uint, byte>)F("SDL_IsGamepad");
        openJoystick = (delegate* unmanaged[Cdecl]<uint, IntPtr>)F("SDL_OpenJoystick");
        closeJoystick = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("SDL_CloseJoystick");
        joystickName = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)F("SDL_GetJoystickName");
        joystickSerial = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)F("SDL_GetJoystickSerial");
        joystickVendor = (delegate* unmanaged[Cdecl]<IntPtr, ushort>)F("SDL_GetJoystickVendor");
        joystickProduct = (delegate* unmanaged[Cdecl]<IntPtr, ushort>)F("SDL_GetJoystickProduct");
        joystickVersion = (delegate* unmanaged[Cdecl]<IntPtr, ushort>)F("SDL_GetJoystickProductVersion");
        joystickAxes = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("SDL_GetNumJoystickAxes");
        joystickButtons = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("SDL_GetNumJoystickButtons");
        joystickHats = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("SDL_GetNumJoystickHats");
        joystickConnection = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("SDL_GetJoystickConnectionState");
        joystickPlayer = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("SDL_GetJoystickPlayerIndex");
        joystickButton = (delegate* unmanaged[Cdecl]<IntPtr, int, byte>)F("SDL_GetJoystickButton");
        joystickAxis = (delegate* unmanaged[Cdecl]<IntPtr, int, short>)F("SDL_GetJoystickAxis");
        joystickRumble = (delegate* unmanaged[Cdecl]<IntPtr, ushort, ushort, uint, byte>)F("SDL_RumbleJoystick");
        joystickProperties = (delegate* unmanaged[Cdecl]<IntPtr, uint>)F("SDL_GetJoystickProperties");
        gamepadJoystick = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)F("SDL_GetGamepadJoystick");
        joystickHat = (delegate* unmanaged[Cdecl]<IntPtr, int, byte>)F("SDL_GetJoystickHat");
        axisInitial = (delegate* unmanaged[Cdecl]<IntPtr, int, short*, byte>)F("SDL_GetJoystickAxisInitialState");
        addMapping = (delegate* unmanaged[Cdecl]<byte*, int>)F("SDL_AddGamepadMapping");
        reloadMappings = (delegate* unmanaged[Cdecl]<byte>)F("SDL_ReloadGamepadMappings");
        platform = (delegate* unmanaged[Cdecl]<byte*>)F("SDL_GetPlatform");
        joystickGuidForId = (delegate* unmanaged[Cdecl]<uint, Guid16>)F("SDL_GetJoystickGUIDForID");
    }

    private static readonly string[] TypeNames = { "UNKNOWN", "STANDARD", "XBOX360", "XBOXONE", "PS3", "PS4", "PS5", "NINTENDO_SWITCH_PRO", "NINTENDO_SWITCH_JOYCON_LEFT", "NINTENDO_SWITCH_JOYCON_RIGHT", "NINTENDO_SWITCH_JOYCON_PAIR", "GAMECUBE" };

    public IReadOnlyList<ControllerDeviceInfo> Poll()
    {
        if (!initialized) return Array.Empty<ControllerDeviceInfo>();
        updateGamepads();
        int count;
        var ids = getGamepads(&count);
        var present = new HashSet<uint>();
        if (ids is not null)
        {
            for (var index = 0; index < count; index++) present.Add(ids[index]);
            free(ids);
        }
        // Plain joysticks: every joystick SDL has no gamepad mapping for (the game plays these by raw index).
        updateJoysticks();
        var raw = new HashSet<uint>();
        var all = getJoysticks(&count);
        if (all is not null)
        {
            for (var index = 0; index < count; index++) if (!present.Contains(all[index]) && isGamepad(all[index]) == 0) raw.Add(all[index]);
            free(all);
        }
        foreach (var gone in open.Keys.Where(id => !present.Contains(id)).ToArray()) { closeGamepad(open[gone]); open.Remove(gone); info.Remove(gone); }
        foreach (var gone in joysticks.Keys.Where(id => !raw.Contains(id)).ToArray()) { closeJoystick(joysticks[gone]); joysticks.Remove(gone); info.Remove(gone); }
        foreach (var gone in retryAt.Keys.Where(id => !present.Contains(id) && !raw.Contains(id)).ToArray()) retryAt.Remove(gone);
        bool Due(uint id) => !retryAt.TryGetValue(id, out var at) || Environment.TickCount64 >= at;
        foreach (var id in present.Where(id => !open.ContainsKey(id) && Due(id)))
        {
            var pad = openGamepad(id);
            if (pad == IntPtr.Zero) { retryAt[id] = Environment.TickCount64 + RetryMilliseconds; continue; }
            open[id] = pad;
            info[id] = Describe(id, pad);
        }
        foreach (var id in raw.Where(id => !joysticks.ContainsKey(id) && Due(id)))
        {
            var joystick = openJoystick(id);
            if (joystick == IntPtr.Zero) { retryAt[id] = Environment.TickCount64 + RetryMilliseconds; continue; }
            joysticks[id] = joystick;
            info[id] = DescribeJoystick(id, joystick);
        }
        return ControllerIdentifier.Deduplicate(info.OrderBy(pair => pair.Key).Select(pair => pair.Value));
    }

    private ControllerDeviceInfo DescribeJoystick(uint id, IntPtr joystick)
    {
        var buffer = stackalloc byte[40];
        guidToString(joystickGuidForId(id), buffer, 40);
        var props = joystickProperties(joystick);
        bool Cap(string name) { var bytes = System.Text.Encoding.ASCII.GetBytes(name + "\0"); fixed (byte* p = bytes) return booleanProperty(props, p, 0) != 0; }
        int axes = joystickAxes(joystick), buttons = Math.Min(joystickButtons(joystick), RawButtonsRead);
        bool Button(PhysicalControl control) => (int)control < buttons;
        var reported = new ControllerCapabilities(
            LeftStick: axes >= 2, RightStick: axes >= 4, AnalogTriggers: axes >= 6, DigitalTriggers: false,
            Guide: Button(PhysicalControl.Guide), Misc1: false, Touchpad: false, Paddles: false,
            StickPress: Button(PhysicalControl.LeftStickPress), LowerPaddles: false);
        var connection = joystickConnection(joystick) switch { 1 => "wired", 2 => "wireless", _ => "unknown" };
        return new(id.ToString(), Text(joystickName(joystick)) ?? "Joystick", joystickVendor(joystick), joystickProduct(joystick), Text(buffer) ?? "", RawJoystickType,
            connection, Text(joystickSerial(joystick)), joystickVersion(joystick), "SDL3", reported, Cap("SDL.joystick.cap.rumble"), Cap("SDL.joystick.cap.trigger_rumble"), joystickPlayer(joystick))
        {
            RawCounts = new RawJoystickCounts(joystickButtons(joystick), axes, joystickHats(joystick)),
        };
    }

    private ControllerDeviceInfo Describe(uint id, IntPtr pad)
    {
        var type = gamepadType(pad);
        var guid = guidForId(id);
        var buffer = stackalloc byte[40];
        guidToString(guid, buffer, 40);
        var props = properties(pad);
        bool Cap(string name) { var bytes = System.Text.Encoding.ASCII.GetBytes(name + "\0"); fixed (byte* p = bytes) return booleanProperty(props, p, 0) != 0; }
        bool Has(PhysicalControl control) => hasButton(pad, (int)control) != 0;
        var reported = new ControllerCapabilities(
            LeftStick: hasAxis(pad, 0) != 0, RightStick: hasAxis(pad, 2) != 0,
            AnalogTriggers: hasAxis(pad, 4) != 0, DigitalTriggers: false,
            Guide: Has(PhysicalControl.Guide), Misc1: Has(PhysicalControl.Misc1), Touchpad: Has(PhysicalControl.Touchpad),
            Paddles: Has(PhysicalControl.LeftPaddle1) || Has(PhysicalControl.RightPaddle1), StickPress: Has(PhysicalControl.LeftStickPress));
        var connection = connectionState(pad) switch { 1 => "wired", 2 => "wireless", _ => "unknown" };
        return new(id.ToString(), Text(gamepadName(pad)) ?? "Controller", vendor(pad), product(pad), Text(buffer) ?? "", type >= 0 && type < TypeNames.Length ? TypeNames[type] : "UNKNOWN",
            connection, Text(serial(pad)), productVersion(pad), "SDL3", reported, Cap("SDL.joystick.cap.rumble"), Cap("SDL.joystick.cap.trigger_rumble"), playerIndex(pad));
    }

    public ControllerState? State(string instanceId)
    {
        if (!uint.TryParse(instanceId, out var id)) return null;
        if (joysticks.TryGetValue(id, out var joystick)) return RawState(joystick);
        if (!open.TryGetValue(id, out var pad)) return null;
        var state = new ControllerState();
        for (var index = 0; index < state.Buttons.Length; index++) state.Buttons[index] = button(pad, index) != 0;
        static double Stick(short value) => Math.Clamp(value / 32767.0, -1, 1);
        state.LeftX = Stick(axis(pad, 0)); state.LeftY = Stick(axis(pad, 1));
        state.RightX = Stick(axis(pad, 2)); state.RightY = Stick(axis(pad, 3));
        state.LeftTrigger = Math.Clamp(axis(pad, 4) / 32767.0, 0, 1); state.RightTrigger = Math.Clamp(axis(pad, 5) / 32767.0, 0, 1);
        return state;
    }

    /// <summary>A plain joystick, read the way the game reads it (raw button N is control N; axes 0–5 as on a gamepad).</summary>
    private ControllerState RawState(IntPtr joystick)
    {
        var state = new ControllerState();
        var buttons = Math.Min(joystickButtons(joystick), RawButtonsRead);
        for (var index = 0; index < buttons; index++) state.Buttons[index] = joystickButton(joystick, index) != 0;
        var axes = joystickAxes(joystick);
        double Axis(int index) => index < axes ? joystickAxis(joystick, index) / 32767.0 : 0;
        state.LeftX = Math.Clamp(Axis(0), -1, 1); state.LeftY = Math.Clamp(Axis(1), -1, 1);
        state.RightX = Math.Clamp(Axis(2), -1, 1); state.RightY = Math.Clamp(Axis(3), -1, 1);
        // The game takes a trigger as pressed above 0 (a resting raw trigger sits at -32768).
        state.LeftTrigger = Math.Clamp(Axis(4), 0, 1); state.RightTrigger = Math.Clamp(Axis(5), 0, 1);
        return state;
    }

    public string MappingPlatform => initialized ? Text(platform()) ?? "" : "";

    public RawJoystickState? Raw(string instanceId)
    {
        if (!uint.TryParse(instanceId, out var id)) return null;
        var joystick = joysticks.TryGetValue(id, out var plain) ? plain : open.TryGetValue(id, out var pad) ? gamepadJoystick(pad) : IntPtr.Zero;
        if (joystick == IntPtr.Zero) return null;
        var buttons = new bool[Math.Clamp(joystickButtons(joystick), 0, 256)];
        var axes = new double[Math.Clamp(joystickAxes(joystick), 0, 64)];
        var hats = new int[Math.Clamp(joystickHats(joystick), 0, 9)];
        var seen = new bool[axes.Length];
        for (var index = 0; index < buttons.Length; index++) buttons[index] = joystickButton(joystick, index) != 0;
        for (var index = 0; index < axes.Length; index++)
        {
            short initial;
            seen[index] = axisInitial(joystick, index, &initial) != 0;
            axes[index] = Math.Clamp(joystickAxis(joystick, index) / 32767.0, -1, 1);
        }
        for (var index = 0; index < hats.Length; index++) hats[index] = joystickHat(joystick, index);
        return new(buttons, axes, hats, seen);
    }

    public void UseMappings(IReadOnlyList<string> lines)
    {
        if (!initialized) return;
        // Close first: an open device keeps the description made with its old mapping.
        Suspend();
        if (mappings.Any(line => !lines.Contains(line))) reloadMappings();
        mappings = lines.ToArray();
        foreach (var line in mappings) { var bytes = System.Text.Encoding.UTF8.GetBytes(line + "\0"); fixed (byte* text = bytes) addMapping(text); }
    }

    public bool Rumble(string instanceId, double low, double high, int milliseconds)
    {
        if (!uint.TryParse(instanceId, out var id)) return false;
        ushort Low() => (ushort)(Math.Clamp(low, 0, 1) * 65535);
        ushort High() => (ushort)(Math.Clamp(high, 0, 1) * 65535);
        var length = (uint)Math.Clamp(milliseconds, 0, 5000);
        if (open.TryGetValue(id, out var pad)) return rumble(pad, Low(), High(), length) != 0;
        return joysticks.TryGetValue(id, out var joystick) && joystickRumble(joystick, Low(), High(), length) != 0;
    }

    public void Suspend()
    {
        foreach (var pad in open.Values) closeGamepad(pad);
        foreach (var joystick in joysticks.Values) closeJoystick(joystick);
        open.Clear();
        joysticks.Clear();
        info.Clear();
        retryAt.Clear();
    }

    private string Error() => Text(getError()) ?? "unknown error";
    private static string? Text(byte* value) => value is null ? null : Marshal.PtrToStringUTF8((IntPtr)value);

    public void Dispose()
    {
        if (initialized) { Suspend(); quitSubSystem(InitGamepad); initialized = false; }
    }
}
