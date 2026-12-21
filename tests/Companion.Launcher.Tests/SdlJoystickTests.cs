using System.Runtime.InteropServices;
using Companion.Launcher.Input;

/// <summary>
/// 0.16.0: a plain joystick (an SDL virtual joystick that is NOT a gamepad) is listed, identified, read by raw index
/// the way the game reads it, and follows hot-plug. Needs a real SDL3 library: set COMPANION_TEST_SDL3 to the folder
/// holding it. Without one (CI has no SDL3) the checks are reported as skipped, never as passed.
/// </summary>
static class SdlJoystickTests
{
    [StructLayout(LayoutKind.Sequential)]
    struct VirtualJoystickDesc
    {
        public uint Version;
        public ushort Type, Padding, VendorId, ProductId, Axes, Buttons, Balls, Hats, Touchpads, Sensors, Padding2a, Padding2b;
        public uint ButtonMask, AxisMask;
        public IntPtr Name, TouchpadDescs, SensorDescs, UserData;
        public IntPtr Update, SetPlayerIndex, Rumble, RumbleTriggers, SetLed, SendEffect, SetSensorsEnabled, Cleanup;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint Attach(IntPtr desc);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte Detach(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Open(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Close(IntPtr joystick);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte SetButton(IntPtr joystick, int button, byte down);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte SetAxis(IntPtr joystick, int axis, short value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte IsGamepad(uint id);

    const ushort TypeUnknown = 0, TypeGamepad = 1;

    /// <summary>Returns the number of checks, or -1 when no SDL3 was supplied.</summary>
    public static int Run()
    {
        var folder = Environment.GetEnvironmentVariable("COMPANION_TEST_SDL3");
        if (string.IsNullOrWhiteSpace(folder)) return -1;
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        var file = Path.Combine(folder, OperatingSystem.IsWindows() ? "SDL3.dll" : OperatingSystem.IsMacOS() ? "libSDL3.0.dylib" : "libSDL3.so.0");
        Check(File.Exists(file), "COMPANION_TEST_SDL3 holds an SDL3 library");

        using var backend = new Sdl3ControllerBackend(new[] { folder });
        Check(backend.Available, "the SDL3 backend starts: " + backend.UnavailableReason);
        var library = NativeLibrary.Load(file);   // the same module the backend loaded
        T F<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
        var attach = F<Attach>("SDL_AttachVirtualJoystick");
        var detach = F<Detach>("SDL_DetachVirtualJoystick");
        var open = F<Open>("SDL_OpenJoystick");
        var close = F<Close>("SDL_CloseJoystick");
        var setButton = F<SetButton>("SDL_SetJoystickVirtualButton");
        var setAxis = F<SetAxis>("SDL_SetJoystickVirtualAxis");
        var isGamepad = F<IsGamepad>("SDL_IsGamepad");

        uint AttachJoystick(string name, ushort type, ushort buttons, ushort axes, ushort hats)
        {
            var text = Marshal.StringToCoTaskMemUTF8(name);
            var desc = new VirtualJoystickDesc
            {
                Version = (uint)Marshal.SizeOf<VirtualJoystickDesc>(), Type = type, VendorId = 0x1209, ProductId = (ushort)(0x7000 + type),
                Buttons = buttons, Axes = axes, Hats = hats, Name = text,
            };
            var memory = Marshal.AllocCoTaskMem(Marshal.SizeOf<VirtualJoystickDesc>());
            try { Marshal.StructureToPtr(desc, memory, false); return attach(memory); }
            finally { Marshal.FreeCoTaskMem(memory); Marshal.FreeCoTaskMem(text); }
        }

        var before = backend.Poll().Count;
        var id = AttachJoystick("Synthetic Plain Joystick", TypeUnknown, 16, 6, 1);
        Check(id != 0, "SDL attaches a virtual joystick");
        Check(isGamepad(id) == 0, "SDL does not see the virtual joystick as a gamepad (the case this release is for)");
        var listed = backend.Poll().SingleOrDefault(device => device.InstanceId == id.ToString());
        Check(listed is { IsRawJoystick: true, Name: "Synthetic Plain Joystick", Vendor: 0x1209 } && backend.Poll().Count == before + 1,
            "a joystick SDL has no gamepad mapping for is listed, as a plain joystick");
        Check(listed!.RawCounts == new RawJoystickCounts(16, 6, 1), "its raw button, axis and hat counts are reported");
        var identified = ControllerIdentifier.Identify(listed);
        Check(identified.LayoutId == ControllerLayouts.RawJoystick && identified.Layout.Label(PhysicalControl.North) == "Button 3"
            && identified.Layout.Label(PhysicalControl.LeftStickLeft) == "Axis 0−" && identified.Reason.Contains("button 15,") && identified.Reason.Contains("hat"),
            "it is labelled by raw number, with a note about the controls the game does not read");

        var joystick = open(id);
        Check(joystick != IntPtr.Zero, "the test opens the virtual joystick to drive it");
        try
        {
            setAxis(joystick, 4, short.MinValue); setAxis(joystick, 5, short.MinValue);   // raw triggers rest at the bottom
            setButton(joystick, 3, 1);
            setButton(joystick, 15, 1);
            setAxis(joystick, 0, short.MinValue);
            backend.Poll();
            var state = backend.State(id.ToString())!;
            Check(state.IsPressed(PhysicalControl.North) && state.Pressed().Count(control => (int)control < 21) == 1,
                "raw button 3 reads as control 3 (North), as in game; button 15, which the game ignores, reads as nothing");
            Check(state.IsPressed(PhysicalControl.LeftStickLeft) && state.LeftTrigger == 0 && state.RightTrigger == 0, "axis 0 is the left stick; resting raw triggers read as released");
            setButton(joystick, 3, 0); setAxis(joystick, 0, 0); setAxis(joystick, 4, short.MaxValue); setAxis(joystick, 3, short.MaxValue);
            backend.Poll();
            state = backend.State(id.ToString())!;
            Check(state.IsPressed(PhysicalControl.LeftTrigger) && state.IsPressed(PhysicalControl.RightStickDown) && !state.IsPressed(PhysicalControl.North),
                "axis 4 is the left trigger and axis 3 the right stick's Y, as in game");
        }
        finally { close(joystick); }

        // Hot-plug: unplugged, it goes; plugged back in, it returns.
        Check(detach(id) != 0, "SDL detaches the virtual joystick");
        Check(backend.Poll().All(device => device.InstanceId != id.ToString()) && backend.State(id.ToString()) is null, "an unplugged plain joystick leaves the list");
        var again = AttachJoystick("Synthetic Plain Joystick", TypeUnknown, 12, 4, 0);
        Check(backend.Poll().Any(device => device.InstanceId == again.ToString() && device.IsRawJoystick && device.RawCounts!.UnreadNote() is null),
            "plugged back in, it is listed again (and a 12-button, 4-axis pad has nothing the game cannot read)");

        // A virtual gamepad stays a gamepad: the two kinds are never mixed up.
        var pad = AttachJoystick("Synthetic Gamepad", TypeGamepad, 15, 6, 0);
        var asPad = backend.Poll().SingleOrDefault(device => device.InstanceId == pad.ToString());
        Check(isGamepad(pad) != 0 && asPad is { IsRawJoystick: false }, "a joystick SDL maps as a gamepad is still listed as a gamepad, once");

        backend.Suspend();
        Check(backend.State(again.ToString()) is null, "suspending closes plain joysticks too");
        Check(backend.Poll().Any(device => device.InstanceId == again.ToString()), "and the next poll opens them again");
        detach(again); detach(pad);
        Check(!backend.Poll().Any(device => device.InstanceId == again.ToString() || device.InstanceId == pad.ToString()), "both detach cleanly");
        return checks;
    }
}
