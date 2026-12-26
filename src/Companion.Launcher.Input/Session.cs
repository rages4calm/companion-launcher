using System.Text.Json;
using Companion.Launcher.Core;

namespace Companion.Launcher.Input;

/// <summary>
/// Opt-in for adapters with controller support. The launcher edits <see cref="ControllerConfiguration"/> and the adapter
/// writes what its runtime actually reads (snesrecomp <c>[GamepadMap]</c>, the <c>companion_input.h</c> INI, …).
/// </summary>
public interface IControllerAwareGame
{
    IReadOnlyList<InputActionDefinition> InputActions { get; }
    /// <summary>Seats the runtime supports. The Controls page only offers player selection above 1.</summary>
    int MaxPlayers => 1;
    /// <summary>Where the controller document lives; usually per game (not per profile) under the adapter's data root.</summary>
    string ControllerConfigurationPath(ProfileDescriptor profile);
    /// <summary>
    /// Builds the first document from the runtime's existing files so current players keep their exact mapping.
    /// Return null to start from <see cref="InputActionDefinition.Defaults"/>.
    /// </summary>
    ControllerConfiguration? ImportExisting(ProfileDescriptor profile) => null;
    /// <summary>Writes the runtime's own input files. Throwing aborts Apply and leaves the saved document unchanged.</summary>
    void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration);
    /// <summary>Folders holding the game's SDL3 library, so the launcher identifies controllers exactly as the game does.</summary>
    IEnumerable<string> Sdl3SearchDirectories => Array.Empty<string>();
    /// <summary>
    /// The game's own list of controller mappings (0.24.0), which the game loads with <c>SDL_AddGamepadMappingsFromFile</c> before it
    /// opens controllers. Return a path only when it does: the page then offers a guided setup for a controller SDL does not know
    /// or knows wrongly, and writes the result here, one standard SDL mapping per line. Keep the file with the player's settings.
    /// </summary>
    string? GamepadMappingsPath(ProfileDescriptor profile) => null;
    /// <summary>Whether the runtime implements rumble/stick shaping/trigger settings. Unimplemented settings are hidden.</summary>
    ControllerRuntimeFeatures RuntimeFeatures => new();
}

public sealed record ControllerRuntimeFeatures(bool Vibration = false, bool StickShaping = true, bool StickInversion = false, bool Sensitivity = false, bool SwapSticks = false, bool TriggerDeadzone = false, bool PerDeviceProfiles = true)
{
    /// <summary>The runtime has one stick deadzone for every controller and both sticks (0.21.0): the page shows one slider, and it changes every profile.</summary>
    public bool OneDeadzone { get; init; }
    /// <summary>The stick settings the game comes with (0.21.1), for a first start and "Restore default controls". 10% deadzone when not given.</summary>
    public StickSettings DefaultStick { get; init; } = new();
}

public enum ControllerMode { Test, Remap }

/// <summary>
/// The Controls page's state: draft document, live devices, chosen layout, test/remap mode and input capture.
/// Implements <see cref="IDraftExtension"/>, so Play, profile switches, Apply and Revert treat it like options.
/// Changing the visual layout or prompts never changes bindings.
/// </summary>
public sealed class ControllerSession : IUndoableExtension, IDisposable
{
    private readonly IControllerAwareGame game;
    private ProfileDescriptor profile;
    private ControllerConfiguration saved;
    private string savedJson;
    private string revision;
    private ControllerConfigurationStore store;
    private HashSet<PhysicalControl> captureBaseline = new();
    private PhysicalControl? captureHeld;

    public ControllerSession(IControllerAwareGame game, ProfileDescriptor profile, IControllerBackend? backend)
    {
        this.game = game;
        this.profile = profile;
        Backend = backend;
        store = new ControllerConfigurationStore(game.ControllerConfigurationPath(profile));
        (saved, revision) = Load();
        savedJson = ControllerConfigurationJson.Serialize(saved);
        Draft = saved.DeepCopy();
        LoadMappings();
    }

    public string Name => "controllers";
    /// <summary>The game's actions, their labels in the launcher's language (0.22.0).</summary>
    public IReadOnlyList<InputActionDefinition> Actions
    {
        get
        {
            var source = game.InputActions;
            var code = UiText.Code;
            if (code == UiLanguages.English && game is not IGameAdapter { Definition.Languages.Count: > 0 }) return source;
            if (translated is { } known && ReferenceEquals(known.Source, source) && known.Code == code) return known.Result;
            var result = source.Select(action => action with { Label = GameText(action.Label), Group = GameText(action.Group) }).ToArray();
            translated = (source, code, result);
            return result;
        }
    }
    private (IReadOnlyList<InputActionDefinition> Source, string Code, InputActionDefinition[] Result)? translated;
    public ControllerRuntimeFeatures Features => game.RuntimeFeatures;
    public int MaxPlayers => Math.Clamp(game.MaxPlayers, 1, 8);
    public IControllerBackend? Backend { get; }
    public ControllerConfiguration Draft { get; private set; }
    public bool HasChanges => ControllerConfigurationJson.Serialize(Draft) != savedJson;
    /// <summary>True when the document did not exist and was built from the runtime's existing files or defaults.</summary>
    public bool Migrated { get; private set; }
    public string StorePath => store.FilePath;
    /// <summary>
    /// Why the saved document cannot be used (damaged, or written by a newer launcher), or null. The controls then start from
    /// the runtime's existing files or the defaults, and <see cref="Apply"/> refuses, so the document stays as it is.
    /// </summary>
    public string? Problem { get; private set; }

    public ControllerMode Mode { get; set; } = ControllerMode.Test;
    public int Seat { get; set; } = 1;
    public IReadOnlyList<ControllerDeviceInfo> Devices { get; private set; } = Array.Empty<ControllerDeviceInfo>();
    public string? SelectedDeviceId { get; private set; }
    public ControllerDeviceInfo? SelectedDevice => Devices.FirstOrDefault(device => device.InstanceId == SelectedDeviceId);
    public ControllerState? State { get; private set; }
    public PhysicalControl? Selected { get; set; }
    public (string ActionId, int Slot)? Capturing { get; private set; }
    public event Action? Changed;

    // ---------- persistence ----------

    private (ControllerConfiguration, string) Load()
    {
        var (configuration, currentRevision) = Read();
        if (configuration is not null) { Migrated = false; return (Normalize(configuration), currentRevision); }
        Migrated = Problem is null;
        return (Normalize(game.ImportExisting(profile) ?? CreateDefault()), currentRevision);
    }

    private ControllerConfiguration CreateDefault()
    {
        var configuration = ControllerConfiguration.CreateDefault(Actions);
        return configuration with { Profiles = configuration.Profiles.Select(value => value with { LeftStick = Features.DefaultStick, RightStick = Features.DefaultStick }).ToList() };
    }

    private (ControllerConfiguration?, string Revision) Read()
    {
        try
        {
            var read = store.Read();
            Problem = null;
            return read;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            Problem = TrF($"The saved controller settings cannot be read, so changes made here are not saved. {error.Message} To start again, delete {store.FilePath}.");
            return (null, "unreadable");
        }
    }

    /// <summary>Adds bindings for actions declared after the document was written; never removes the player's choices.</summary>
    private ControllerConfiguration Normalize(ControllerConfiguration configuration)
    {
        var profiles = configuration.Profiles.Select(value =>
        {
            var bindings = value.Bindings.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal);
            foreach (var action in Actions) if (!bindings.ContainsKey(action.Id)) bindings[action.Id] = action.Defaults.Select(binding => binding.ToString()).ToList();
            return value with { Bindings = bindings };
        }).ToList();
        var players = configuration.Players.Count == 0 ? new List<PlayerAssignment> { new(1, null, null) } : configuration.Players.ToList();
        for (var seat = players.Count + 1; seat <= MaxPlayers; seat++) players.Add(new(seat, null, null));
        return configuration with { Profiles = profiles, Players = players };
    }

    public IReadOnlyList<string> Validate() =>
        Draft.Profiles.SelectMany(value => BindingEditor.Validate(value, Actions).Select(error => (value.DeviceKey is null ? "" : value.Name + ": ") + error)).ToArray();

    public void Apply()
    {
        var errors = Validate();
        if (errors.Count > 0) throw new SettingsValidationException(errors);
        var (_, current) = Read();
        if (Problem is not null) throw new InvalidOperationException(Problem);
        if (current != revision) throw new SettingsConflictException();
        var copy = Draft.DeepCopy();
        game.ExportToRuntime(profile, copy);
        revision = store.Write(copy, revision);
        saved = copy;
        savedJson = ControllerConfigurationJson.Serialize(saved);
        Migrated = false;
        Changed?.Invoke();
    }

    public object SavedState() => saved.DeepCopy();

    public void RestoreDraft(object state)
    {
        CancelCapture();
        Draft = ((ControllerConfiguration)state).DeepCopy();
        Changed?.Invoke();
    }

    public void Reload() => Reload(force: false);

    private void Reload(bool force)
    {
        // Window activation reloads often; skip when nothing changed on disk and nothing is pending.
        if (!force && !HasChanges && Read().Revision == revision) return;
        CancelCapture();
        (saved, revision) = Load();
        savedJson = ControllerConfigurationJson.Serialize(saved);
        Draft = saved.DeepCopy();
        Changed?.Invoke();
    }

    public void ProfileChanged(ProfileDescriptor next)
    {
        profile = next;
        store = new ControllerConfigurationStore(game.ControllerConfigurationPath(next));
        CancelSetup();
        LoadMappings();
        Reload(force: true);
    }

    // ---------- devices ----------

    /// <summary>Polls the backend (call from a UI timer). Keeps the selection on hot-plug and picks the seat's preferred device.</summary>
    public void Poll()
    {
        if (Backend is null || !Backend.Available) { Devices = Array.Empty<ControllerDeviceInfo>(); State = null; return; }
        // A device can turn out to have extra buttons when one is first pressed: the page then shows them.
        static string Listed(IReadOnlyList<ControllerDeviceInfo> devices) => string.Join("|", devices.Select(device => device.InstanceId + (device.ExtraButtons is null ? "" : "+")));
        var before = Listed(Devices);
        Devices = Backend.Poll();
        var changed = before != Listed(Devices);
        if (SelectedDeviceId is null || SelectedDevice is null)
        {
            var preferred = Draft.Players.FirstOrDefault(player => player.Seat == Seat)?.PreferredDeviceKey;
            var next = Devices.FirstOrDefault(device => device.ProfileKey == preferred) ?? Devices.FirstOrDefault();
            if (next?.InstanceId != SelectedDeviceId) { SelectedDeviceId = next?.InstanceId; changed = true; }
        }
        State = SelectedDeviceId is null ? null : Backend.State(SelectedDeviceId);
        if (Setup is not null)
        {
            State = null;   // its buttons mean nothing yet
            if (SelectedDeviceId != setupDevice || Backend is not IGamepadMappingBackend mapper || mapper.Raw(setupDevice!) is not { } raw) { CancelSetup(); return; }
            if (Setup.Update(raw, Clock())) SetupMoved();
        }
        else if (Capturing is not null && State is not null)
        {
            ProcessCapture(State);
            if (Capturing is not null) CheckCaptureWait();
        }
        if (changed) Changed?.Invoke();
    }

    public void SelectDevice(string? instanceId)
    {
        SelectedDeviceId = Devices.Any(device => device.InstanceId == instanceId) ? instanceId : null;
        CancelCapture();
        CancelSetup();
        Changed?.Invoke();
    }

    public ControllerIdentification? Identification => SelectedDevice is { } device ? ControllerIdentifier.Identify(device, OwnProfile(device)?.Layout) : null;

    // ---------- profiles, layout and prompts ----------

    private ControllerProfile? OwnProfile(ControllerDeviceInfo device) => Draft.Profiles.FirstOrDefault(value => value.DeviceKey == device.ProfileKey);

    /// <summary>The profile being shown and edited: the selected device's own profile, else the default.</summary>
    public ControllerProfile Profile => SelectedDevice is { } device && Features.PerDeviceProfiles ? OwnProfile(device) ?? Draft.DefaultProfile : Draft.DefaultProfile;
    public bool EditingDeviceProfile => SelectedDevice is { } device && Features.PerDeviceProfiles && OwnProfile(device) is not null;

    /// <summary>The layout shown, including any extra buttons the selected device has.</summary>
    public ControllerLayout Layout => BaseLayout.WithExtraButtons(SelectedDevice?.ExtraButtons);

    private ControllerLayout BaseLayout
    {
        get
        {
            if (Setup is not null) return ControllerLayouts.Get("generic");
            var chosen = Profile.Layout;
            if (chosen == "custom") return ControllerLayouts.Get(Profile.CustomDiagramLayout ?? "generic");
            if (chosen != ControllerLayouts.Automatic && ControllerLayouts.Exists(chosen)) return ControllerLayouts.Get(chosen);
            return Identification?.Layout ?? ControllerLayouts.Get("generic");
        }
    }

    public PromptStyle Prompts => Profile.Prompts != PromptStyle.Auto ? Profile.Prompts : Layout.Prompts;
    public ControllerDiagram Diagram => ControllerDiagrams.Get(Layout.DiagramId);

    /// <summary>What can be drawn and bound: the layout's hardware, narrowed by what a connected device reports.</summary>
    public ControllerCapabilities Capabilities
    {
        get
        {
            var layout = Layout.Capabilities;
            if (Setup is not null || SelectedDevice?.Reported is not { } reported || Profile.Layout != ControllerLayouts.Automatic) return layout;
            return new(layout.LeftStick && reported.LeftStick, layout.RightStick && reported.RightStick,
                layout.AnalogTriggers && reported.AnalogTriggers, layout.DigitalTriggers,
                layout.Guide && reported.Guide, layout.Misc1 && reported.Misc1, layout.Touchpad && reported.Touchpad, layout.Paddles && reported.Paddles, layout.StickPress && reported.StickPress,
                layout.LowerPaddles && reported.LowerPaddles);
        }
    }

    /// <summary>The label printed on a control in the chosen prompt style (the layout's own labels unless prompts are overridden).</summary>
    public string Label(PhysicalControl control) => Profile.Prompts == PromptStyle.Auto || IsRear(control) ? Layout.Label(control) : PromptSets.Label(Profile.Prompts, control);

    /// <summary>Where the control is, in words, on the chosen layout (0.20.0).</summary>
    public string PositionName(PhysicalControl control) => Layout.PositionName(control);

    /// <summary>Every control the binding list offers: what the diagram shows, the left stick's directions, and rear or
    /// extra buttons on diagrams that have no place for them (0.20.0).</summary>
    public IReadOnlyList<PhysicalControl> BindableControls
    {
        get
        {
            var caps = Capabilities;
            return Diagram.VisibleControls(caps).Select(control => control.Control)
                .Concat(new[] { PhysicalControl.LeftStickUp, PhysicalControl.LeftStickDown, PhysicalControl.LeftStickLeft, PhysicalControl.LeftStickRight,
                    PhysicalControl.LeftPaddle1, PhysicalControl.RightPaddle1, PhysicalControl.LeftPaddle2, PhysicalControl.RightPaddle2 }.Where(caps.Has)).Distinct().ToArray();
        }
    }

    // Rear buttons keep the names printed on the hardware (M1, GL, L4) whatever prompt style is chosen.
    private static bool IsRear(PhysicalControl control) => control is >= PhysicalControl.RightPaddle1 and <= PhysicalControl.LeftPaddle2;

    /// <summary>Visual only: sets the saved layout for this controller (or the default profile when none is connected).</summary>
    public void SetLayout(string layoutId, string? customDiagramLayout = null)
    {
        if (layoutId != ControllerLayouts.Automatic && layoutId != "custom" && !ControllerLayouts.Exists(layoutId)) throw new ArgumentException("Unknown layout.");
        Mutate(value => value with { Layout = layoutId, CustomDiagramLayout = layoutId == "custom" ? customDiagramLayout ?? value.CustomDiagramLayout ?? Layout.Id : null });
    }

    public void SetPrompts(PromptStyle style) => Mutate(value => value with { Prompts = style });
    public void Rename(string name) => Mutate(value => value with { Name = string.IsNullOrWhiteSpace(name) ? value.Name : name.Trim()[..Math.Min(60, name.Trim().Length)] });
    public void SetLeftStick(StickSettings settings)
    {
        if (!Features.OneDeadzone) { Mutate(value => value with { LeftStick = settings }); return; }
        Draft = Draft with { Profiles = Draft.Profiles.Select(value => value with { LeftStick = settings, RightStick = settings }).ToList() };
        Changed?.Invoke();
    }
    public void SetRightStick(StickSettings settings) => Mutate(value => value with { RightStick = settings });
    public void SetSwapSticks(bool swap) => Mutate(value => value with { SwapSticks = swap });
    public void SetTriggers(TriggerSettings settings) => Mutate(value => value with { Triggers = settings });
    public void SetVibration(VibrationSettings settings) => Mutate(value => value with { Vibration = settings });

    public BindingChange Assign(string actionId, PadBinding binding, int slot, ConflictPolicy policy)
    {
        BindingChange? change = null;
        Mutate(value => { var (next, result) = BindingEditor.Assign(value, Actions, actionId, binding, slot, policy, Capabilities); change = result; return next; });
        return change!;
    }

    public void ClearBinding(string actionId, int slot) => Mutate(value => BindingEditor.Clear(value, actionId, slot));
    public void RestoreBinding(string actionId) => Mutate(value => BindingEditor.RestoreDefault(value, Actions.First(action => action.Id == actionId)));
    public void RestoreDefaults()
    {
        Mutate(value => BindingEditor.RestoreAll(value, Actions) with { Layout = value.Layout, Prompts = value.Prompts, Name = value.Name, LeftStick = Features.DefaultStick, RightStick = Features.DefaultStick });
        if (Features.OneDeadzone) SetLeftStick(Features.DefaultStick);
    }

    /// <summary>Deletes the selected device's own profile so it falls back to the default again.</summary>
    public void ForgetDeviceProfile()
    {
        if (SelectedDevice is not { } device) return;
        Draft = Draft with { Profiles = Draft.Profiles.Where(value => value.DeviceKey != device.ProfileKey).ToList() };
        Changed?.Invoke();
    }

    public void AssignSeat(int seat, string? deviceKey)
    {
        if (seat < 1 || seat > MaxPlayers) throw new ArgumentOutOfRangeException(nameof(seat));
        Draft = Draft with { Players = Draft.Players.Select(player => player.Seat == seat ? player with { PreferredDeviceKey = deviceKey } : player).ToList() };
        Changed?.Invoke();
    }

    /// <summary>Edits go to the selected device's own profile, created from the default on first edit (copy-on-write).</summary>
    private void Mutate(Func<ControllerProfile, ControllerProfile> change)
    {
        var target = Profile;
        if (SelectedDevice is { } device && Features.PerDeviceProfiles && target.DeviceKey is null)
            target = target with { Id = "device-" + device.ProfileKey.Replace(':', '-'), DeviceKey = device.ProfileKey, Name = device.Name };
        if (target.DeviceKey is not null && SelectedDevice is { Guid.Length: > 0 } connected && connected.ProfileKey == target.DeviceKey) target = target with { DeviceGuid = connected.Guid };
        var next = change(target);
        var profiles = Draft.Profiles.Where(value => value.Id != next.Id).Append(next).OrderBy(value => value.DeviceKey is null ? 0 : 1).ThenBy(value => value.Name, StringComparer.Ordinal).ToList();
        Draft = Draft with { Profiles = profiles };
        Changed?.Invoke();
    }

    // ---------- live testing and capture ----------

    public IReadOnlySet<PhysicalControl> Pressed => State is null ? new HashSet<PhysicalControl>() : State.Pressed(Profile.Triggers).ToHashSet();

    /// <summary>Waits for the next new press on the selected controller. Testing never changes bindings; only capture does.</summary>
    public void BeginCapture(string actionId, int slot)
    {
        if (Mode != ControllerMode.Remap) throw new InvalidOperationException(Tr("Switch to Remap to change bindings."));
        if (SelectedDevice is null) throw new InvalidOperationException(Tr("Connect a controller to capture a button, or pick one on the diagram."));
        Capturing = (actionId, slot);
        captureBaseline = Pressed.ToHashSet();
        captureHeld = null;
        captureSince = Clock();
        captureRaw = SelectedDevice is { IsRawJoystick: true } device ? (Backend as IGamepadMappingBackend)?.Raw(device.InstanceId) : null;
        Changed?.Invoke();
    }

    /// <summary>How long a capture waits for a button before it gives up (0.24.0).</summary>
    public static readonly TimeSpan CaptureLimit = TimeSpan.FromSeconds(12);
    /// <summary>The time used by captures and the guided setup; tests replace it.</summary>
    public Func<TimeSpan> Clock { get; set; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);
    /// <summary>A capture ended without a button, with the reason for the player (0.24.0).</summary>
    public event Action<string>? CaptureFailed;
    private TimeSpan captureSince;
    private RawJoystickState? captureRaw;

    /// <summary>Ends a capture that cannot succeed: nothing pressed for a while, or a control the game does not read.</summary>
    private void CheckCaptureWait()
    {
        string? problem = null;
        if (captureRaw is { } before && (Backend as IGamepadMappingBackend)?.Raw(SelectedDeviceId!) is { } raw)
        {
            var unread = raw.Hats.Where((value, index) => value != 0 && index < before.Hats.Length && value != before.Hats[index]).Any()
                || raw.Buttons.Where((down, index) => down && index >= Sdl3ControllerBackend.RawButtonsRead && index < before.Buttons.Length && !before.Buttons[index]).Any();
            if (unread) problem = Tr("The game does not read that control on a plain joystick, so it cannot be used here.");
        }
        if (problem is null && captureHeld is null && Clock() - captureSince >= CaptureLimit) problem = Tr("No button was noticed, so nothing changed.");
        if (problem is null) return;
        if (CanSetUp) problem += " " + Tr("Set up this controller first: then all of its controls work.");
        Capturing = null;
        captureHeld = null;
        CaptureFailed?.Invoke(problem);
        Changed?.Invoke();
    }

    // ---------- guided setup of a controller SDL does not know (0.24.0) ----------

    private string? MappingsPath => Backend is IGamepadMappingBackend && Backend.Available ? game.GamepadMappingsPath(profile) : null;
    private string? setupDevice;

    /// <summary>The guided setup while it runs, else null.</summary>
    public GamepadSetup? Setup { get; private set; }
    /// <summary>Whether the page can offer the setup: the game loads mappings, and the backend reads this controller's raw inputs.</summary>
    public bool CanSetUp => MappingsPath is not null && SelectedDevice is { IsSteamVirtual: false, Guid.Length: 32 };
    /// <summary>SDL does not know this controller: the game cannot use it as a gamepad until it is set up.</summary>
    public bool NeedsSetup => CanSetUp && SelectedDevice!.IsRawJoystick;
    /// <summary>This controller was set up here before.</summary>
    public bool WasSetUp => CanSetUp && MappingsPath is { } path && ReadMappings(() => GamepadMappingFile.Has(path, SelectedDevice!.Guid, Mapper.MappingPlatform), false);
    /// <summary>A setup finished or was removed, with a message for the player.</summary>
    public event Action<string>? SetupEnded;
    private IGamepadMappingBackend Mapper => (IGamepadMappingBackend)Backend!;

    private static T ReadMappings<T>(Func<T> read, T otherwise)
    {
        try { return read(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return otherwise; }
    }

    private void LoadMappings()
    {
        if (MappingsPath is { } path) Mapper.UseMappings(ReadMappings(() => GamepadMappingFile.Mappings(GamepadMappingFile.Read(path), Mapper.MappingPlatform), Array.Empty<string>()));
    }

    public void BeginSetup()
    {
        if (!CanSetUp) return;
        CancelCapture();
        Mode = ControllerMode.Test;
        setupDevice = SelectedDeviceId;
        Setup = new GamepadSetup(SelectedDevice!.Name);
        Selected = Setup.Current!.Control;
        State = null;
        Changed?.Invoke();
    }

    public void SkipSetupStep() { if (Setup is null) return; Setup.Skip(); SetupMoved(); }
    public void UndoSetupStep() { if (Setup is null) return; Setup.Back(); SetupMoved(); }

    public void CancelSetup()
    {
        if (Setup is null) return;
        Setup = null; setupDevice = null; Selected = null;
        Changed?.Invoke();
    }

    /// <summary>Forgets the setup made here: SDL's own mapping, if it has one, counts again.</summary>
    public void RemoveSetup()
    {
        if (!WasSetUp) return;
        var device = SelectedDevice!;
        try { GamepadMappingFile.Remove(MappingsPath!, device.Guid, Mapper.MappingPlatform); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SetupEnded?.Invoke(TrF($"The setup could not be saved. {error.Message}")); Changed?.Invoke(); return; }
        UseNewMappings(Tr("The setup of this controller was removed."));
    }

    private void SetupMoved()
    {
        if (Setup is not { } setup) return;
        if (!setup.Finished) { Selected = setup.Current!.Control; Changed?.Invoke(); return; }
        var device = SelectedDevice!;
        Setup = null; setupDevice = null; Selected = null;
        if (setup.Answers.Count == 0) { SetupEnded?.Invoke(Tr("Nothing was pressed, so nothing changed.")); Changed?.Invoke(); return; }
        try
        {
            var platform = Mapper.MappingPlatform;
            GamepadMappingFile.Set(MappingsPath!, device.Guid, platform, GamepadMappingFile.Compose(device.Guid, device.Name, platform, setup.Answers));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SetupEnded?.Invoke(TrF($"The setup could not be saved. {error.Message}")); Changed?.Invoke(); return; }
        UseNewMappings(Tr("Your controller is set up. Press its buttons to check them below."));
    }

    private void UseNewMappings(string message)
    {
        LoadMappings();
        Devices = Backend!.Poll();
        // Bindings made with the old meaning of the buttons would now be wrong: this controller starts from the defaults.
        if (EditingDeviceProfile) Mutate(value => BindingEditor.RestoreAll(value, Actions) with { Layout = ControllerLayouts.Automatic, CustomDiagramLayout = null, Prompts = PromptStyle.Auto, Name = value.Name });
        SetupEnded?.Invoke(message);
        Changed?.Invoke();
    }

    public void CancelCapture() { if (Capturing is null) return; Capturing = null; captureHeld = null; Changed?.Invoke(); }

    public event Action<string, int, PadBinding>? Captured;

    /// <summary>Feeds a state into capture (Poll calls this). Public so simulated tests can drive it directly.</summary>
    public void ProcessCapture(ControllerState state)
    {
        if (Capturing is not { } capture) return;
        var pressed = state.Pressed(Profile.Triggers).Where(control => Capabilities.Has(control)).ToHashSet();
        // A control that was down when the capture began counts again once it is clearly let go: an axis that rests half way and
        // trembles around the threshold would otherwise answer by itself (0.24.0).
        captureBaseline.RemoveWhere(control => Amount(state, control) < 0.25);
        var fresh = pressed.Except(captureBaseline).Where(control => !PhysicalControls.IsStickDirection(control) || !pressed.Contains(StickPress(control))).ToList();
        if (fresh.Count == 0) { if (captureHeld is not null) ReleaseCaptureModifier(); return; }
        var action = Actions.First(value => value.Id == capture.ActionId);
        if (action.AllowChord && fresh.Count == 1 && captureHeld is null && IsModifierCandidate(fresh[0])) { captureHeld = fresh[0]; return; }
        PadBinding binding;
        if (action.AllowChord && captureHeld is { } held && fresh.Count >= 2) binding = new(fresh.First(control => control != held), held);
        else if (captureHeld is { } single && fresh.Count == 1 && fresh[0] == single) return;
        else binding = new(fresh[0]);
        Capturing = null;
        captureHeld = null;
        Captured?.Invoke(capture.ActionId, capture.Slot, binding);
        Changed?.Invoke();
    }

    /// <summary>Completes a pending chord capture when the held modifier is released alone (it becomes a plain binding).</summary>
    public void ReleaseCaptureModifier()
    {
        if (Capturing is not { } capture || captureHeld is not { } held) return;
        Capturing = null;
        captureHeld = null;
        Captured?.Invoke(capture.ActionId, capture.Slot, new(held));
        Changed?.Invoke();
    }

    private static double Amount(ControllerState state, PhysicalControl control) => control switch
    {
        PhysicalControl.LeftTrigger => state.LeftTrigger, PhysicalControl.RightTrigger => state.RightTrigger,
        PhysicalControl.LeftStickUp => -state.LeftY, PhysicalControl.LeftStickDown => state.LeftY,
        PhysicalControl.LeftStickLeft => -state.LeftX, PhysicalControl.LeftStickRight => state.LeftX,
        PhysicalControl.RightStickUp => -state.RightY, PhysicalControl.RightStickDown => state.RightY,
        PhysicalControl.RightStickLeft => -state.RightX, PhysicalControl.RightStickRight => state.RightX,
        _ => state.IsPressed(control) ? 1 : 0,
    };

    private static bool IsModifierCandidate(PhysicalControl control) => PhysicalControls.IsTrigger(control) || control is PhysicalControl.LeftShoulder or PhysicalControl.RightShoulder or PhysicalControl.Back or PhysicalControl.Guide;
    private static PhysicalControl StickPress(PhysicalControl direction) => PhysicalControls.StickOf(direction) == AnalogStick.Left ? PhysicalControl.LeftStickPress : PhysicalControl.RightStickPress;

    public bool TestVibration()
    {
        if (SelectedDevice is not { Rumble: true } device || Backend is null || !Profile.Vibration.Enabled) return false;
        var strength = Profile.Vibration.Strength / 100.0;
        return Backend.Rumble(device.InstanceId, strength, strength * 0.6, 450);
    }

    /// <summary>The processed stick values the game will see (deadzone, sensitivity, inversion, swap) for live preview.</summary>
    public (double X, double Y) ProcessedStick(AnalogStick stick)
    {
        if (State is null) return (0, 0);
        var source = Profile.SwapSticks ? (stick == AnalogStick.Left ? AnalogStick.Right : AnalogStick.Left) : stick;
        var (x, y) = source == AnalogStick.Left ? (State.LeftX, State.LeftY) : (State.RightX, State.RightY);
        return (stick == AnalogStick.Left ? Profile.LeftStick : Profile.RightStick).Apply(x, y);
    }

    public void Dispose() => Backend?.Dispose();
}
