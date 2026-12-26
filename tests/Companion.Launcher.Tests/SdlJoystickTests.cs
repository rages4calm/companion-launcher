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

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte SetHat(IntPtr joystick, int hat, byte value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int AddFile(IntPtr path);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte Reload();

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
        var setHat = F<SetHat>("SDL_SetJoystickVirtualHat");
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

        // 0.24.0: the guided setup against the real SDL. D-pad on the hat, right stick on axes 3 and 4, triggers resting at -1 on
        // axes 2 and 5, the left stick's Y upside down, Start on button 15.
        var folderForMappings = Directory.CreateTempSubdirectory("companion-mappings-").FullName;
        var mappingFile = Path.Combine(folderForMappings, "controller-mappings.txt");
        joystick = open(id);
        var time = TimeSpan.Zero;
        var setup = new GamepadSetup(listed.Name);
        void Feed(int times = 1) { for (; times > 0; times--) { time += TimeSpan.FromMilliseconds(60); backend.Poll(); setup.Update(backend.Raw(id.ToString())!, time); } }
        try
        {
            for (var index = 0; index < 16; index++) setButton(joystick, index, 0);
            for (var index = 0; index < 6; index++) setAxis(joystick, index, index is 2 or 5 ? short.MinValue : (short)0);
            var buttonFor = new Dictionary<string, int> { ["a"] = 2, ["b"] = 1, ["x"] = 3, ["y"] = 0, ["leftshoulder"] = 4, ["rightshoulder"] = 5, ["back"] = 8, ["start"] = 15, ["leftstick"] = 10, ["rightstick"] = 11 };
            var hatFor = new Dictionary<string, byte> { ["dpup"] = 1, ["dpright"] = 2, ["dpdown"] = 4, ["dpleft"] = 8 };
            var axisFor = new Dictionary<string, (int Axis, short To, short Home)> { ["lefttrigger"] = (2, short.MaxValue, short.MinValue), ["righttrigger"] = (5, short.MaxValue, short.MinValue),
                ["leftx"] = (0, short.MaxValue, 0), ["lefty"] = (1, short.MinValue, 0), ["rightx"] = (3, short.MaxValue, 0), ["righty"] = (4, short.MaxValue, 0) };
            while (setup.Current is { } step)
            {
                Feed(5);
                if (buttonFor.TryGetValue(step.Target, out var press)) { setButton(joystick, press, 1); Feed(2); setButton(joystick, press, 0); Feed(2); }
                else if (hatFor.TryGetValue(step.Target, out var way)) { setHat(joystick, 0, way); Feed(2); setHat(joystick, 0, 0); Feed(2); }
                else if (axisFor.TryGetValue(step.Target, out var pull)) { setAxis(joystick, pull.Axis, pull.To); Feed(5); setAxis(joystick, pull.Axis, pull.Home); Feed(6); }
                else setup.Skip();
                Check(setup.Current != step, $"the setup takes {step.Target}");
            }
            var line = GamepadMappingFile.Compose(listed.Guid, listed.Name, backend.MappingPlatform, setup.Answers);
            Check(line.Contains(",a:b2,b:b1,x:b3,y:b0,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,") && line.Contains("lefttrigger:a2,righttrigger:a5,") && line.Contains("start:b15,leftx:a0,lefty:a1~,rightx:a3,righty:a4,"), "and finds each control: " + line);
            GamepadMappingFile.Set(mappingFile, listed.Guid, backend.MappingPlatform, line);
        }
        finally { close(joystick); }
        backend.UseMappings(GamepadMappingFile.Mappings(GamepadMappingFile.Read(mappingFile), backend.MappingPlatform));
        var mapped = backend.Poll().Single(device => device.InstanceId == id.ToString());
        Check(isGamepad(id) != 0 && !mapped.IsRawJoystick && mapped.ProfileKey == listed.ProfileKey, "SDL takes the line: the joystick is a gamepad now, under the same profile");
        joystick = open(id);
        try
        {
            setButton(joystick, 15, 1); setButton(joystick, 2, 1); setHat(joystick, 0, 9); setAxis(joystick, 1, short.MinValue); setAxis(joystick, 5, short.MaxValue);
            backend.Poll();
            var state = backend.State(id.ToString())!;
            Check(state.Pressed().ToHashSet().SetEquals(new[] { PhysicalControl.Start, PhysicalControl.South, PhysicalControl.DpadUp, PhysicalControl.DpadLeft, PhysicalControl.LeftStickDown, PhysicalControl.RightTrigger }) && state.LeftTrigger == 0,
                "every control reads as what the player said: " + string.Join(", ", state.Pressed()));
            setButton(joystick, 15, 0); setButton(joystick, 2, 0); setHat(joystick, 0, 0); setAxis(joystick, 1, 0); setAxis(joystick, 5, short.MinValue);
        }
        finally { close(joystick); }
        // What the game does: the file, through SDL's own reader.
        backend.UseMappings(Array.Empty<string>());
        Check(backend.Poll().Single(device => device.InstanceId == id.ToString()).IsRawJoystick, "without the line it is a plain joystick again");
        var path = Marshal.StringToCoTaskMemUTF8(mappingFile);
        Check(F<AddFile>("SDL_AddGamepadMappingsFromFile")(path) == 1 && isGamepad(id) != 0, "SDL_AddGamepadMappingsFromFile reads the file, as the game will");
        Marshal.FreeCoTaskMem(path);
        F<Reload>("SDL_ReloadGamepadMappings")();
        Check(backend.Poll().Single(device => device.InstanceId == id.ToString()).IsRawJoystick, "SDL is back as it was");
        Directory.Delete(folderForMappings, recursive: true);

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
