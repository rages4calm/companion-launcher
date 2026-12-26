using System.Text.Json;
using System.Text.Json.Serialization;
using Companion.Launcher.Core;

namespace Companion.Launcher.Input;

/// <summary>A physical control, optionally held together with a modifier (for hotkey chords such as Left trigger + Start).</summary>
public sealed record PadBinding(PhysicalControl Control, PhysicalControl? Modifier = null)
{
    public override string ToString() => Modifier is { } modifier ? PhysicalControls.Token(modifier) + "+" + PhysicalControls.Token(Control) : PhysicalControls.Token(Control);
    public static PadBinding Parse(string text)
    {
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2 || !parts.All(part => PhysicalControls.TryParse(part, out _))) throw new FormatException($"Unknown controller binding: {text}");
        PhysicalControls.TryParse(parts[^1], out var control);
        PhysicalControl? modifier = null;
        if (parts.Length == 2) { PhysicalControls.TryParse(parts[0], out var value); modifier = value; }
        if (modifier == control) throw new FormatException("A chord needs two different controls.");
        return new(control, modifier);
    }
    public string Describe(ControllerLayout layout) => Modifier is { } modifier ? layout.Label(modifier) + " + " + layout.Label(Control) : layout.Label(Control);
}

/// <summary>
/// A game action declared by the adapter. <paramref name="OriginalButton"/> is what the original hardware called it
/// (e.g. "SNES B"), shown next to the physical control. Actions in the same <paramref name="Context"/> cannot share a binding.
/// </summary>
public sealed record InputActionDefinition(
    string Id, string Label, string Group, IReadOnlyList<PadBinding> Defaults,
    string? OriginalButton = null, string Context = "gameplay", bool AllowChord = false, bool Required = false, int MaximumBindings = 2);

/// <summary>Analog stick shaping. Deadzones are fractions of full deflection; sensitivity is an exponent-free gain.</summary>
public sealed record StickSettings(double InnerDeadzone = 0.10, double OuterDeadzone = 0.02, double Sensitivity = 1.0, bool InvertX = false, bool InvertY = false)
{
    public IReadOnlyList<string> Validate(string name)
    {
        var errors = new List<string>();
        if (InnerDeadzone is < 0 or > 0.9) errors.Add(TrF($"{name}: the inner deadzone must be between 0% and 90%."));
        if (OuterDeadzone is < 0 or > 0.5) errors.Add(TrF($"{name}: the outer deadzone must be between 0% and 50%."));
        if (InnerDeadzone + OuterDeadzone >= 0.95) errors.Add(TrF($"{name}: the deadzones leave no usable range."));
        if (Sensitivity is < 0.25 or > 3) errors.Add(TrF($"{name}: sensitivity must be between 0.25 and 3."));
        return errors;
    }

    /// <summary>Radial deadzone with rescale, then gain, then inversion. The C runtime header implements the same math.</summary>
    public (double X, double Y) Apply(double x, double y)
    {
        var magnitude = Math.Sqrt(x * x + y * y);
        if (magnitude <= InnerDeadzone || magnitude == 0) return (0, 0);
        var live = Math.Clamp((magnitude - InnerDeadzone) / Math.Max(1e-6, 1 - InnerDeadzone - OuterDeadzone), 0, 1);
        var scaled = Math.Min(1, live * Sensitivity);
        var outX = x / magnitude * scaled;
        var outY = y / magnitude * scaled;
        return (InvertX ? -outX : outX, InvertY ? -outY : outY);
    }
}

public sealed record TriggerSettings(double Deadzone = 0.05, double PressThreshold = 0.50)
{
    public IReadOnlyList<string> Validate(string name) =>
        Deadzone is < 0 or > 0.9 || PressThreshold is < 0.05 or > 0.95 || PressThreshold <= Deadzone
            ? new[] { TrF($"{name}: the trigger deadzone must be below its press point (5%–95%).") } : Array.Empty<string>();
    public double Apply(double value) => value <= Deadzone ? 0 : Math.Clamp((value - Deadzone) / (1 - Deadzone), 0, 1);
    public bool IsPressed(double value) => value >= PressThreshold;
}

public sealed record VibrationSettings(bool Enabled = true, int Strength = 100);

/// <summary>Everything saved for one controller model (or the default used for unknown controllers).</summary>
public sealed record ControllerProfile
{
    public required string Id { get; init; }
    public string Name { get; init; } = "Default";
    /// <summary>Null for the default profile; otherwise <see cref="ControllerDeviceInfo.ProfileKey"/>.</summary>
    public string? DeviceKey { get; init; }
    /// <summary>SDL's GUID of the controller this profile was last edited with, for runtimes that keep a map per GUID (0.21.0).</summary>
    public string? DeviceGuid { get; init; }
    /// <summary>"auto" or a layout ID. Visual only.</summary>
    public string Layout { get; init; } = ControllerLayouts.Automatic;
    /// <summary>"custom" layouts choose the diagram here; ignored otherwise.</summary>
    public string? CustomDiagramLayout { get; init; }
    public PromptStyle Prompts { get; init; } = PromptStyle.Auto;
    public Dictionary<string, List<string>> Bindings { get; init; } = new(StringComparer.Ordinal);
    public StickSettings LeftStick { get; init; } = new();
    public StickSettings RightStick { get; init; } = new();
    public bool SwapSticks { get; init; }
    public TriggerSettings Triggers { get; init; } = new();
    public VibrationSettings Vibration { get; init; } = new();

    public IReadOnlyList<PadBinding> BindingsFor(string actionId) =>
        Bindings.TryGetValue(actionId, out var values) ? values.Select(PadBinding.Parse).ToArray() : Array.Empty<PadBinding>();
}

public sealed record PlayerAssignment(int Seat, string? PreferredDeviceKey, string? ProfileId);

/// <summary>The persisted controller document (<c>controllers.json</c>). Unknown fields are preserved on write.</summary>
public sealed record ControllerConfiguration
{
    public const int CurrentSchema = 1;
    public int SchemaVersion { get; init; } = CurrentSchema;
    public List<ControllerProfile> Profiles { get; init; } = new();
    public List<PlayerAssignment> Players { get; init; } = new() { new(1, null, null) };
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }

    public ControllerProfile DefaultProfile => Profiles.First(profile => profile.DeviceKey is null);

    /// <summary>The profile for a device: its own, else the default. Never creates or overwrites another device's profile.</summary>
    public ControllerProfile ProfileFor(string? deviceKey) =>
        (deviceKey is null ? null : Profiles.FirstOrDefault(profile => profile.DeviceKey == deviceKey)) ?? DefaultProfile;

    public static ControllerConfiguration CreateDefault(IReadOnlyList<InputActionDefinition> actions) => new()
    {
        Profiles = { new ControllerProfile { Id = "default", Name = "Default", Bindings = Defaults(actions) } },
    };

    public static Dictionary<string, List<string>> Defaults(IReadOnlyList<InputActionDefinition> actions) =>
        actions.ToDictionary(action => action.Id, action => action.Defaults.Select(binding => binding.ToString()).ToList(), StringComparer.Ordinal);

    public ControllerConfiguration DeepCopy() => ControllerConfigurationJson.Parse(ControllerConfigurationJson.Serialize(this));
}

public static class ControllerConfigurationJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    public static string Serialize(ControllerConfiguration configuration) => JsonSerializer.Serialize(configuration, Options);
    public static ControllerConfiguration Parse(string json)
    {
        var configuration = JsonSerializer.Deserialize<ControllerConfiguration>(json, Options) ?? throw new InvalidDataException(Tr("The controller settings are empty."));
        if (configuration.SchemaVersion is < 1 or > ControllerConfiguration.CurrentSchema) throw new InvalidDataException(Tr("These controller settings come from a newer launcher."));
        if (configuration.Profiles.Count(profile => profile.DeviceKey is null) != 1) throw new InvalidDataException(Tr("Controller settings need exactly one default profile."));
        if (configuration.Profiles.Select(profile => profile.Id).Distinct(StringComparer.Ordinal).Count() != configuration.Profiles.Count) throw new InvalidDataException(Tr("Duplicate controller profile."));
        return configuration;
    }
}

/// <summary>Atomic, revision-checked storage for <see cref="ControllerConfiguration"/> (same rules as settings).</summary>
public sealed class ControllerConfigurationStore
{
    private readonly NativeFileStore file;
    public ControllerConfigurationStore(string path) => file = new NativeFileStore(path);
    public string FilePath => file.FilePath;

    public (ControllerConfiguration? Configuration, string Revision) Read()
    {
        var (bytes, revision) = file.Read();
        if (bytes is null) return (null, revision);
        var offset = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
        return (ControllerConfigurationJson.Parse(System.Text.Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset)), revision);
    }

    public string Write(ControllerConfiguration configuration, string expectedRevision)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(ControllerConfigurationJson.Serialize(configuration));
        file.Write(bytes, expectedRevision);
        return NativeFileStore.Revision(bytes);
    }
}

public enum ConflictPolicy { Swap, Replace, Allow }

public sealed record BindingConflict(string ActionId, string ActionLabel, PadBinding Binding);

/// <summary>Result of an assignment: what changed and which other action was affected.</summary>
public sealed record BindingChange(string ActionId, PadBinding? Old, PadBinding New, BindingConflict? Conflict, string? DisplacedTo);

/// <summary>Pure binding operations with conflict detection. Shells and tests use the same code.</summary>
public static class BindingEditor
{
    public static IReadOnlyList<BindingConflict> FindConflicts(ControllerProfile profile, IReadOnlyList<InputActionDefinition> actions, string actionId, PadBinding binding)
    {
        var action = actions.First(value => value.Id == actionId);
        return actions.Where(other => other.Id != actionId && other.Context == action.Context)
            .SelectMany(other => profile.BindingsFor(other.Id).Where(existing => existing == binding).Select(existing => new BindingConflict(other.Id, other.Label, existing)))
            .ToArray();
    }

    /// <summary>All pairs of same-context actions sharing an identical binding (shown as warnings in the list).</summary>
    public static IReadOnlyList<(string A, string B, PadBinding Binding)> AllConflicts(ControllerProfile profile, IReadOnlyList<InputActionDefinition> actions)
    {
        var result = new List<(string, string, PadBinding)>();
        for (var i = 0; i < actions.Count; i++)
            for (var j = i + 1; j < actions.Count; j++)
                if (actions[i].Context == actions[j].Context)
                    foreach (var binding in profile.BindingsFor(actions[i].Id).Intersect(profile.BindingsFor(actions[j].Id)))
                        result.Add((actions[i].Id, actions[j].Id, binding));
        return result;
    }

    /// <summary>
    /// Puts <paramref name="binding"/> in <paramref name="slot"/> of the action. Swap gives the conflicting action this
    /// action's previous binding in that slot (or nothing if there was none); Replace removes it from the other action.
    /// </summary>
    public static (ControllerProfile Profile, BindingChange Change) Assign(ControllerProfile profile, IReadOnlyList<InputActionDefinition> actions,
        string actionId, PadBinding binding, int slot, ConflictPolicy policy, ControllerCapabilities? capabilities = null)
    {
        var action = actions.FirstOrDefault(value => value.Id == actionId) ?? throw new ArgumentException("Unknown action.", nameof(actionId));
        if (binding.Modifier is not null && !action.AllowChord) throw new InvalidOperationException(TrF($"{action.Label} cannot use a button combination."));
        if (capabilities is not null && (!capabilities.Has(binding.Control) || binding.Modifier is { } m && !capabilities.Has(m)))
            throw new InvalidOperationException(Tr("This controller does not have that control."));
        if (slot < 0 || slot >= action.MaximumBindings) throw new ArgumentOutOfRangeException(nameof(slot));
        var bindings = Copy(profile.Bindings);
        var list = bindings.TryGetValue(actionId, out var existing) ? existing : bindings[actionId] = new();
        var old = slot < list.Count ? PadBinding.Parse(list[slot]) : null;
        if (old == binding) return (profile, new(actionId, old, binding, null, null));
        var conflict = FindConflicts(profile, actions, actionId, binding).FirstOrDefault();
        string? displacedTo = null;
        if (conflict is not null && policy != ConflictPolicy.Allow)
        {
            var other = bindings[conflict.ActionId];
            var index = other.IndexOf(conflict.Binding.ToString());
            if (policy == ConflictPolicy.Swap && old is not null && !other.Contains(old.ToString())) { other[index] = old.ToString(); displacedTo = old.ToString(); }
            else other.RemoveAt(index);
        }
        list.Remove(binding.ToString());
        if (slot < list.Count) list[slot] = binding.ToString(); else list.Add(binding.ToString());
        return (profile with { Bindings = bindings }, new(actionId, old, binding, conflict, displacedTo));
    }

    public static ControllerProfile Clear(ControllerProfile profile, string actionId, int slot)
    {
        var bindings = Copy(profile.Bindings);
        if (bindings.TryGetValue(actionId, out var list) && slot < list.Count) list.RemoveAt(slot);
        return profile with { Bindings = bindings };
    }

    public static ControllerProfile RestoreDefault(ControllerProfile profile, InputActionDefinition action)
    {
        var bindings = Copy(profile.Bindings);
        bindings[action.Id] = action.Defaults.Select(value => value.ToString()).ToList();
        return profile with { Bindings = bindings };
    }

    public static ControllerProfile RestoreAll(ControllerProfile profile, IReadOnlyList<InputActionDefinition> actions) =>
        profile with { Bindings = ControllerConfiguration.Defaults(actions), LeftStick = new(), RightStick = new(), SwapSticks = false, Triggers = new(), Vibration = new() };

    /// <summary>Actions bound to a control (directly or as the main control of a chord).</summary>
    public static IReadOnlyList<(InputActionDefinition Action, PadBinding Binding)> ActionsOn(ControllerProfile profile, IReadOnlyList<InputActionDefinition> actions, PhysicalControl control) =>
        actions.SelectMany(action => profile.BindingsFor(action.Id).Where(binding => binding.Control == control).Select(binding => (action, binding))).ToArray();

    public static IReadOnlyList<string> Validate(ControllerProfile profile, IReadOnlyList<InputActionDefinition> actions)
    {
        var errors = new List<string>();
        errors.AddRange(profile.LeftStick.Validate(Tr("Left stick")));
        errors.AddRange(profile.RightStick.Validate(Tr("Right stick")));
        errors.AddRange(profile.Triggers.Validate(Tr("Triggers")));
        if (profile.Vibration.Strength is < 0 or > 100) errors.Add(Tr("Vibration strength must be 0–100%."));
        foreach (var action in actions)
        {
            IReadOnlyList<PadBinding> bindings;
            try { bindings = profile.BindingsFor(action.Id); }
            catch (FormatException error) { errors.Add($"{action.Label}: {error.Message}"); continue; }
            if (action.Required && bindings.Count == 0) errors.Add(TrF($"{action.Label} needs a controller binding."));
            if (bindings.Count > action.MaximumBindings) errors.Add(TrF($"{action.Label} has too many bindings."));
            if (!action.AllowChord && bindings.Any(binding => binding.Modifier is not null)) errors.Add(TrF($"{action.Label} cannot use a button combination."));
        }
        // Shared bindings are allowed when the player chose them; AllConflicts reports them as warnings.
        return errors;
    }

    private static Dictionary<string, List<string>> Copy(Dictionary<string, List<string>> source) =>
        source.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal);
}
