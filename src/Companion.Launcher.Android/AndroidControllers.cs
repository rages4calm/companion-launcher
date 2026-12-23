using global::Android.App;
using global::Android.Hardware.Input;
using global::Android.OS;
using global::Android.Views;
using Companion.Launcher.Input;

namespace Companion.Launcher.Android;

/// <summary>
/// Controllers on Android (0.14.0): Android's own input system, no SDL. Keeps a <see cref="FedControllerBackend"/> in
/// step with the connected gamepads (hot-plug through <see cref="InputManager"/>) and their buttons and sticks, and
/// plays rumble on the controller's own vibrator. Pass <see cref="Backend"/> to the Companion view, and forward the
/// activity's events:
/// <code>
/// public override bool DispatchKeyEvent(KeyEvent? e) => controllers.Handle(e) || base.DispatchKeyEvent(e);
/// public override bool DispatchGenericMotionEvent(MotionEvent? e) => controllers.Handle(e) || base.DispatchGenericMotionEvent(e);
/// </code>
/// Controller events are consumed while the launcher is in front, so a pad's B never acts as the system Back and the
/// D-pad moves focus once (through the launcher's own navigation), not twice.
/// </summary>
public sealed class AndroidControllers : IDisposable
{
    readonly InputManager? input;
    readonly DeviceListener listener;
    readonly Dictionary<int, AndroidGamepad.AxisLayout> layouts = new();
    readonly HashSet<int> virtualDevices = new();

    public FedControllerBackend Backend { get; } = new("Android");

    public AndroidControllers(Activity activity)
    {
        input = activity.GetSystemService(global::Android.Content.Context.InputService) as InputManager;
        Backend.RumbleHandler = Rumble;
        listener = new DeviceListener(this);
        input?.RegisterInputDeviceListener(listener, new Handler(Looper.MainLooper!));
        foreach (var id in input?.GetInputDeviceIds() ?? InputDevice.GetDeviceIds() ?? Array.Empty<int>()) OnInputDeviceAdded(id);
    }

    /// <summary>A key event from the activity. True when it was a controller's and has been used.</summary>
    public bool Handle(KeyEvent? e)
    {
        if (e is null || !AndroidGamepad.IsControllerSource((int)e.Source)) return false;
        if (AndroidGamepad.Button((int)e.KeyCode) is null) return false;
        var id = Ensure(e.DeviceId, e.Device);
        if (e.Action == KeyEventActions.Down) { if (e.RepeatCount == 0) AndroidGamepad.ApplyKey(Backend, id, (int)e.KeyCode, true); }
        else if (e.Action == KeyEventActions.Up) AndroidGamepad.ApplyKey(Backend, id, (int)e.KeyCode, false);
        return true;
    }

    /// <summary>A stick, trigger or hat movement from the activity. True when it was a controller's.</summary>
    public bool Handle(MotionEvent? e)
    {
        if (e is null || !AndroidGamepad.IsControllerSource((int)e.Source) || e.Action != MotionEventActions.Move) return false;
        var id = Ensure(e.DeviceId, e.Device);
        if (!layouts.TryGetValue(e.DeviceId, out var layout)) layouts[e.DeviceId] = layout = Layout(e.Device);
        AndroidGamepad.ApplyMotion(Backend, id, layout, axis => e.GetAxisValue((Axis)axis));
        return true;
    }

    public void OnInputDeviceAdded(int deviceId)
    {
        if (InputDevice.GetDevice(deviceId) is not { } device || device.IsVirtual || !AndroidGamepad.IsControllerSource((int)device.Sources)) return;
        layouts[deviceId] = Layout(device);
        Backend.Connect(Describe(deviceId, device));
    }

    public void OnInputDeviceChanged(int deviceId)
    {
        if (virtualDevices.Contains(deviceId)) return;
        Backend.Disconnect(deviceId.ToString());
        layouts.Remove(deviceId);
        OnInputDeviceAdded(deviceId);
    }

    public void OnInputDeviceRemoved(int deviceId)
    {
        Backend.Disconnect(deviceId.ToString());
        layouts.Remove(deviceId);
        virtualDevices.Remove(deviceId);
    }

    /// <summary>A device that sends controller events is a controller, even one Android lists as virtual (an emulator's
    /// or a streaming app's gamepad): it is added on its first event.</summary>
    string Ensure(int deviceId, InputDevice? device)
    {
        var id = deviceId.ToString();
        if (Backend.IsConnected(id)) return id;
        if (device is not null && !device.IsVirtual) { OnInputDeviceAdded(deviceId); if (Backend.IsConnected(id)) return id; }
        virtualDevices.Add(deviceId);
        Backend.Connect(new ControllerDeviceInfo(id, device?.Name is { Length: > 0 } name ? name : "Virtual controller", 0, 0, AndroidGamepad.Guid(0, 0, false), "UNKNOWN",
            Api: "Android", Reported: new ControllerCapabilities(DigitalTriggers: true, Guide: false)));
        return id;
    }

    static AndroidGamepad.AxisLayout Layout(InputDevice? device) =>
        AndroidGamepad.Layout(device?.MotionRanges?.Select(range => (int)range.Axis).Distinct().ToArray() ?? Array.Empty<int>());

    static ControllerDeviceInfo Describe(int deviceId, InputDevice device)
    {
        var layout = Layout(device);
        bool Has(Keycode key) => device.HasKeys((int)key) is { Length: > 0 } found && found[0];
        var reported = new ControllerCapabilities(
            LeftStick: device.GetMotionRange(Axis.X) is not null, RightStick: layout.HasRightStick,
            AnalogTriggers: layout.HasAnalogTriggers, DigitalTriggers: Has(Keycode.ButtonL2),
            Guide: Has(Keycode.ButtonMode), StickPress: Has(Keycode.ButtonThumbl));
        var vendor = (ushort)device.VendorId;
        var product = (ushort)device.ProductId;
        var info = new ControllerDeviceInfo(deviceId.ToString(), device.Name ?? "Controller", vendor, product, AndroidGamepad.Guid(vendor, product, false), "UNKNOWN",
            Api: "Android", Reported: reported, Rumble: HasVibrator(device), PlayerIndex: device.ControllerNumber - 1) { HostModel = Build.Model };
        return Has(Keycode.ButtonC) || Has(Keycode.ButtonZ) ? AndroidGamepad.WithExtraButtons(info) : info;
    }

    static bool HasVibrator(InputDevice device)
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(31)) return device.VibratorManager.GetVibratorIds() is { Length: > 0 };
#pragma warning disable CA1422 // Vibrator is the only per-device API before Android 12.
            return device.Vibrator?.HasVibrator == true;
#pragma warning restore CA1422
        }
        catch (Java.Lang.Exception) { return false; }
    }

    bool Rumble(string instanceId, double low, double high, int milliseconds)
    {
        if (!int.TryParse(instanceId, out var deviceId) || InputDevice.GetDevice(deviceId) is not { } device) return false;
        var strength = Math.Max(low, high);
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                if (strength <= 0 || milliseconds <= 0) { device.VibratorManager.Cancel(); return true; }
                device.VibratorManager.Vibrate(CombinedVibration.CreateParallel(VibrationEffect.CreateOneShot(milliseconds, Math.Clamp((int)Math.Round(strength * 255), 1, 255))!));
                return true;
            }
#pragma warning disable CA1422
            if (device.Vibrator is not { HasVibrator: true } vibrator) return false;
            if (strength <= 0 || milliseconds <= 0) { vibrator.Cancel(); return true; }
            vibrator.Vibrate(VibrationEffect.CreateOneShot(milliseconds, Math.Clamp((int)Math.Round(strength * 255), 1, 255)));
#pragma warning restore CA1422
            return true;
        }
        catch (Java.Lang.Exception) { return false; }
    }

    public void Dispose()
    {
        input?.UnregisterInputDeviceListener(listener);
        listener.Dispose();
        Backend.Dispose();
    }

    /// <summary>The Java side of hot-plug: Android calls it on the main thread.</summary>
    sealed class DeviceListener(AndroidControllers owner) : Java.Lang.Object, InputManager.IInputDeviceListener
    {
        public void OnInputDeviceAdded(int deviceId) => owner.OnInputDeviceAdded(deviceId);
        public void OnInputDeviceChanged(int deviceId) => owner.OnInputDeviceChanged(deviceId);
        public void OnInputDeviceRemoved(int deviceId) => owner.OnInputDeviceRemoved(deviceId);
    }
}
