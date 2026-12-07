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
public sealed class SimulatedControllerBackend : IControllerBackend
{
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
/// </summary>
public sealed unsafe class Sdl3ControllerBackend : IControllerBackend
{
    private const uint InitGamepad = 0x00002000;
    private readonly IntPtr library;
    private readonly Dictionary<uint, IntPtr> open = new();
    private readonly Dictionary<uint, ControllerDeviceInfo> info = new();
    private bool initialized;

    public string Name => "SDL3";
    public bool IsSimulated => false;
    public bool Available => initialized;
    public string? UnavailableReason { get; }

    public Sdl3ControllerBackend(IEnumerable<string>? searchDirectories = null)
    {
        var names = OperatingSystem.IsWindows() ? new[] { "SDL3.dll" } : OperatingSystem.IsMacOS() ? new[] { "libSDL3.0.dylib", "libSDL3.dylib" } : new[] { "libSDL3.so.0", "libSDL3.so" };
        foreach (var directory in (searchDirectories ?? Array.Empty<string>()).Append(AppContext.BaseDirectory))
            foreach (var name in names)
                if (library == IntPtr.Zero && File.Exists(Path.Combine(directory, name))) NativeLibrary.TryLoad(Path.Combine(directory, name), out library);
        foreach (var name in names) if (library == IntPtr.Zero) NativeLibrary.TryLoad(name, out library);
        if (library == IntPtr.Zero) { UnavailableReason = "SDL3 was not found, so live controller testing is off. Layouts and bindings can still be edited."; return; }
        try
        {
            Bind();
            fixed (byte* hint = "SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS\0"u8) fixed (byte* one = "1\0"u8) setHint(hint, one);
            if (init(InitGamepad) == 0) { UnavailableReason = "SDL3 could not start its gamepad system: " + Error(); return; }
            initialized = true;
        }
        catch (EntryPointNotFoundException) { UnavailableReason = "The SDL library found is not SDL 3.2 or newer."; }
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
        foreach (var gone in open.Keys.Where(id => !present.Contains(id)).ToArray()) { closeGamepad(open[gone]); open.Remove(gone); info.Remove(gone); }
        foreach (var id in present.Where(id => !open.ContainsKey(id)))
        {
            var pad = openGamepad(id);
            if (pad == IntPtr.Zero) continue;
            open[id] = pad;
            info[id] = Describe(id, pad);
        }
        return ControllerIdentifier.Deduplicate(info.OrderBy(pair => pair.Key).Select(pair => pair.Value));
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
        if (!uint.TryParse(instanceId, out var id) || !open.TryGetValue(id, out var pad)) return null;
        var state = new ControllerState();
        for (var index = 0; index < state.Buttons.Length; index++) state.Buttons[index] = button(pad, index) != 0;
        static double Stick(short value) => Math.Clamp(value / 32767.0, -1, 1);
        state.LeftX = Stick(axis(pad, 0)); state.LeftY = Stick(axis(pad, 1));
        state.RightX = Stick(axis(pad, 2)); state.RightY = Stick(axis(pad, 3));
        state.LeftTrigger = Math.Clamp(axis(pad, 4) / 32767.0, 0, 1); state.RightTrigger = Math.Clamp(axis(pad, 5) / 32767.0, 0, 1);
        return state;
    }

    public bool Rumble(string instanceId, double low, double high, int milliseconds) =>
        uint.TryParse(instanceId, out var id) && open.TryGetValue(id, out var pad) &&
        rumble(pad, (ushort)(Math.Clamp(low, 0, 1) * 65535), (ushort)(Math.Clamp(high, 0, 1) * 65535), (uint)Math.Clamp(milliseconds, 0, 5000)) != 0;

    public void Suspend()
    {
        foreach (var pad in open.Values) closeGamepad(pad);
        open.Clear();
        info.Clear();
    }

    private string Error() => Text(getError()) ?? "unknown error";
    private static string? Text(byte* value) => value is null ? null : Marshal.PtrToStringUTF8((IntPtr)value);

    public void Dispose()
    {
        if (initialized) { Suspend(); quitSubSystem(InitGamepad); initialized = false; }
    }
}
