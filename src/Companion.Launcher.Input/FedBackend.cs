namespace Companion.Launcher.Input;

/// <summary>
/// A controller backend that a host feeds with events (0.14.0): the platform's own input system reports devices,
/// buttons and axes, and this keeps each controller's state for the launcher to poll like any backend. Android uses it
/// through <c>AndroidControllers</c> in Companion.Launcher.Android; it holds no platform code, so it is testable
/// anywhere. Thread-safe: events and polls may come from different threads.
/// </summary>
public sealed class FedControllerBackend(string name = "Platform input", Func<TimeSpan>? clock = null) : IControllerBackend
{
    private readonly object gate = new();
    private readonly Dictionary<string, (ControllerDeviceInfo Info, ControllerState State)> devices = new();
    private readonly List<string> order = new();
    // A tap shorter than the launcher's poll would be missed: each press is held for at least MinimumHold.
    private readonly Dictionary<(string Id, PhysicalControl Control), TimeSpan> pressedAt = new();
    private readonly Dictionary<(string Id, PhysicalControl Control), TimeSpan> releaseAt = new();
    private readonly Func<TimeSpan> now = clock ?? System.Diagnostics.Stopwatch.StartNew().ToClock();
    private bool suspended;

    /// <summary>How long a press reads as held even when it was released sooner (a quick tap, or an injected key).</summary>
    public TimeSpan MinimumHold { get; init; } = TimeSpan.FromMilliseconds(80);

    public string Name { get; } = name;
    public bool IsSimulated => false;
    public bool Available => true;
    public string? UnavailableReason => null;

    /// <summary>Plays rumble on the real device: (instance id, low, high, milliseconds) → whether it played.</summary>
    public Func<string, double, double, int, bool>? RumbleHandler { get; set; }

    /// <summary>Adds a controller, or updates its description. Its state is kept.</summary>
    public void Connect(ControllerDeviceInfo info)
    {
        lock (gate)
        {
            if (!devices.TryGetValue(info.InstanceId, out var known)) { devices[info.InstanceId] = (info, new ControllerState()); order.Add(info.InstanceId); }
            else devices[info.InstanceId] = (info, known.State);
        }
    }

    /// <summary>Changes a connected controller's description. Its state is kept.</summary>
    internal void Describe(string instanceId, Func<ControllerDeviceInfo, ControllerDeviceInfo> change)
    {
        lock (gate) if (devices.TryGetValue(instanceId, out var device)) devices[instanceId] = (change(device.Info), device.State);
    }

    public void Disconnect(string instanceId)
    {
        lock (gate)
        {
            devices.Remove(instanceId);
            order.Remove(instanceId);
            foreach (var key in pressedAt.Keys.Where(key => key.Id == instanceId).ToArray()) { pressedAt.Remove(key); releaseAt.Remove(key); }
        }
    }

    public bool IsConnected(string instanceId) { lock (gate) return devices.ContainsKey(instanceId); }

    public void SetButton(string instanceId, PhysicalControl control, bool down)
    {
        lock (gate)
        {
            if (suspended || !devices.TryGetValue(instanceId, out var device)) return;
            var key = (instanceId, control);
            var time = now();
            if (down) { pressedAt[key] = time; releaseAt.Remove(key); }
            else if (pressedAt.TryGetValue(key, out var since) && time - since < MinimumHold) { releaseAt[key] = since + MinimumHold; return; }
            Apply(device.State, control, down);
        }
    }

    private static void Apply(ControllerState state, PhysicalControl control, bool down)
    {
        switch (control)
        {
            case PhysicalControl.LeftTrigger: state.LeftTrigger = down ? 1 : 0; break;   // a digital trigger
            case PhysicalControl.RightTrigger: state.RightTrigger = down ? 1 : 0; break;
            default: if (PhysicalControls.IsButton(control)) state.Buttons[(int)control] = down; break;
        }
    }

    /// <summary>Sets sticks (-1..1, +Y down) and triggers (0..1); values outside are clamped.</summary>
    public void SetAxes(string instanceId, double? leftX = null, double? leftY = null, double? rightX = null, double? rightY = null,
        double? leftTrigger = null, double? rightTrigger = null)
    {
        lock (gate)
        {
            if (suspended || !devices.TryGetValue(instanceId, out var device)) return;
            var state = device.State;
            if (leftX is { } lx) state.LeftX = Math.Clamp(lx, -1, 1);
            if (leftY is { } ly) state.LeftY = Math.Clamp(ly, -1, 1);
            if (rightX is { } rx) state.RightX = Math.Clamp(rx, -1, 1);
            if (rightY is { } ry) state.RightY = Math.Clamp(ry, -1, 1);
            if (leftTrigger is { } lt) state.LeftTrigger = Math.Clamp(lt, 0, 1);
            if (rightTrigger is { } rt) state.RightTrigger = Math.Clamp(rt, 0, 1);
        }
    }

    public IReadOnlyList<ControllerDeviceInfo> Poll()
    {
        lock (gate)
        {
            suspended = false;
            return ControllerIdentifier.Deduplicate(order.Select(id => devices[id].Info));
        }
    }

    public ControllerState? State(string instanceId)
    {
        lock (gate)
        {
            if (!devices.TryGetValue(instanceId, out var device)) return null;
            if (releaseAt.Count > 0)
            {
                var time = now();
                foreach (var (key, due) in releaseAt.Where(pair => pair.Key.Id == instanceId && pair.Value <= time).ToArray())
                {
                    Apply(device.State, key.Control, false);
                    releaseAt.Remove(key);
                }
            }
            return device.State.Clone();
        }
    }

    public bool Rumble(string instanceId, double low, double high, int milliseconds)
    {
        bool connected;
        lock (gate) connected = devices.TryGetValue(instanceId, out var device) && device.Info.Rumble;
        return connected && RumbleHandler is { } rumble && rumble(instanceId, Math.Clamp(low, 0, 1), Math.Clamp(high, 0, 1), Math.Clamp(milliseconds, 0, 5000));
    }

    /// <summary>While the game runs: every button reads released, and events are ignored until the next poll.</summary>
    public void Suspend()
    {
        lock (gate)
        {
            suspended = true;
            pressedAt.Clear();
            releaseAt.Clear();
            foreach (var id in order.ToArray()) devices[id] = (devices[id].Info, new ControllerState());
        }
    }

    public void Dispose() { lock (gate) { devices.Clear(); order.Clear(); } }
}

/// <summary>
/// Android's gamepad input, as numbers (<c>android.view.KeyEvent</c> key codes and <c>MotionEvent</c> axis ids), so
/// the mapping is testable off-device (0.14.0). Android names face buttons by position on a standard gamepad
/// (BUTTON_A is the bottom one), which is how the launcher names them too.
/// </summary>
public static class AndroidGamepad
{
    public const int KeyBack = 4, KeyDpadUp = 19, KeyDpadDown = 20, KeyDpadLeft = 21, KeyDpadRight = 22, KeyDpadCenter = 23, KeyMenu = 82,
        KeyButtonA = 96, KeyButtonB = 97, KeyButtonC = 98, KeyButtonX = 99, KeyButtonY = 100, KeyButtonZ = 101,
        KeyButtonL1 = 102, KeyButtonR1 = 103, KeyButtonL2 = 104, KeyButtonR2 = 105, KeyThumbL = 106, KeyThumbR = 107,
        KeyButtonStart = 108, KeyButtonSelect = 109, KeyButtonMode = 110;

    public const int AxisX = 0, AxisY = 1, AxisZ = 11, AxisRx = 12, AxisRy = 13, AxisRz = 14, AxisHatX = 15, AxisHatY = 16,
        AxisLTrigger = 17, AxisRTrigger = 18, AxisGas = 22, AxisBrake = 23;

    /// <summary><c>InputDevice.SOURCE_GAMEPAD</c> and <c>SOURCE_JOYSTICK</c>: the sources that mean "a controller".</summary>
    public const int SourceGamepad = 0x00000401, SourceJoystick = 0x01000010;

    public static bool IsControllerSource(int source) => (source & SourceGamepad) == SourceGamepad || (source & SourceJoystick) == SourceJoystick;

    /// <summary>The control a key code is, or null for keys a controller page has no use for.</summary>
    public static PhysicalControl? Button(int keyCode) => keyCode switch
    {
        KeyButtonA or KeyDpadCenter => PhysicalControl.South,
        KeyButtonB => PhysicalControl.East,
        KeyButtonX => PhysicalControl.West,
        KeyButtonY => PhysicalControl.North,
        KeyButtonL1 => PhysicalControl.LeftShoulder,
        KeyButtonR1 => PhysicalControl.RightShoulder,
        KeyButtonL2 => PhysicalControl.LeftTrigger,
        KeyButtonR2 => PhysicalControl.RightTrigger,
        KeyThumbL => PhysicalControl.LeftStickPress,
        KeyThumbR => PhysicalControl.RightStickPress,
        KeyButtonStart or KeyMenu => PhysicalControl.Start,
        KeyButtonSelect or KeyBack => PhysicalControl.Back,
        KeyButtonMode => PhysicalControl.Guide,
        KeyButtonC => PhysicalControl.LeftPaddle1,
        KeyButtonZ => PhysicalControl.RightPaddle1,
        KeyDpadUp => PhysicalControl.DpadUp,
        KeyDpadDown => PhysicalControl.DpadDown,
        KeyDpadLeft => PhysicalControl.DpadLeft,
        KeyDpadRight => PhysicalControl.DpadRight,
        _ => null,
    };

    private static readonly IReadOnlyDictionary<PhysicalControl, string> ExtraLabels =
        new Dictionary<PhysicalControl, string> { [PhysicalControl.LeftPaddle1] = "C", [PhysicalControl.RightPaddle1] = "Z" };

    /// <summary>
    /// Adds the C and Z buttons to a controller's description (0.20.0). Android has no key code for rear buttons;
    /// handhelds send these two. Which is left differs between models, and on some pads they are not on the back at
    /// all, so they are called C and Z unless the layout knows better.
    /// </summary>
    public static ControllerDeviceInfo WithExtraButtons(ControllerDeviceInfo info) => info with
    {
        ExtraButtons = ExtraLabels,
        Reported = info.Reported is { } reported ? reported with { Paddles = true, LowerPaddles = false } : null,
    };

    /// <summary>
    /// Feeds one key event into the backend. False when the key is not a controller button. A C or Z press also shows
    /// those buttons on a controller that did not report them.
    /// </summary>
    public static bool ApplyKey(FedControllerBackend backend, string instanceId, int keyCode, bool down)
    {
        if (Button(keyCode) is not { } control) return false;
        if (down && ExtraLabels.ContainsKey(control)) backend.Describe(instanceId, info => info.ExtraButtons is null ? WithExtraButtons(info) : info);
        backend.SetButton(instanceId, control, down);
        return true;
    }

    /// <summary>Which Android axes feed the right stick and the triggers on one device (they differ between pads).</summary>
    public sealed record AxisLayout(int RightX, int RightY, int LeftTrigger, int RightTrigger, bool Hat)
    {
        public bool HasRightStick => RightX >= 0;
        public bool HasAnalogTriggers => LeftTrigger >= 0;
    }

    /// <summary>
    /// Chooses the axes for a device from the ones it reports: the right stick on Z/RZ (Android's standard), else
    /// RX/RY; triggers on LTRIGGER/RTRIGGER, else BRAKE/GAS. -1 marks an axis the pad does not have.
    /// </summary>
    public static AxisLayout Layout(IReadOnlyCollection<int> axes)
    {
        var standardRight = axes.Contains(AxisZ) && axes.Contains(AxisRz);
        var altRight = axes.Contains(AxisRx) && axes.Contains(AxisRy);
        // RX/RY are the triggers on pads that put the right stick on Z/RZ and report no trigger axes.
        var triggers = axes.Contains(AxisLTrigger) && axes.Contains(AxisRTrigger) ? (AxisLTrigger, AxisRTrigger)
            : axes.Contains(AxisBrake) && axes.Contains(AxisGas) ? (AxisBrake, AxisGas)
            : standardRight && altRight ? (AxisRx, AxisRy) : (-1, -1);
        var right = standardRight ? (AxisZ, AxisRz) : altRight && triggers.Item1 != AxisRx ? (AxisRx, AxisRy) : (-1, -1);
        return new(right.Item1, right.Item2, triggers.Item1, triggers.Item2, axes.Contains(AxisHatX) && axes.Contains(AxisHatY));
    }

    /// <summary>Feeds one motion event (its current axis values) into the backend.</summary>
    public static void ApplyMotion(FedControllerBackend backend, string instanceId, AxisLayout layout, Func<int, float> axis)
    {
        double Trigger(int id) => id < 0 ? 0 : Math.Clamp(axis(id), 0, 1);
        backend.SetAxes(instanceId, axis(AxisX), axis(AxisY),
            layout.HasRightStick ? axis(layout.RightX) : null, layout.HasRightStick ? axis(layout.RightY) : null,
            layout.HasAnalogTriggers ? Trigger(layout.LeftTrigger) : null, layout.HasAnalogTriggers ? Trigger(layout.RightTrigger) : null);
        if (!layout.Hat) return;
        var hatX = axis(AxisHatX);
        var hatY = axis(AxisHatY);
        backend.SetButton(instanceId, PhysicalControl.DpadLeft, hatX <= -0.5f);
        backend.SetButton(instanceId, PhysicalControl.DpadRight, hatX >= 0.5f);
        backend.SetButton(instanceId, PhysicalControl.DpadUp, hatY <= -0.5f);
        backend.SetButton(instanceId, PhysicalControl.DpadDown, hatY >= 0.5f);
    }

    /// <summary>An SDL-style GUID from the USB ids, so profiles and diagnostics read the same as on desktop.</summary>
    public static string Guid(ushort vendor, ushort product, bool bluetooth) =>
        $"{(bluetooth ? "05" : "03")}000000{vendor & 0xff:x2}{vendor >> 8:x2}0000{product & 0xff:x2}{product >> 8:x2}000000000000";
}

internal static class StopwatchClock
{
    public static Func<TimeSpan> ToClock(this System.Diagnostics.Stopwatch watch) => () => watch.Elapsed;
}
