using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>Stages edits; adapters remain responsible for translating them into the game's settings format.</summary>
public sealed class LauncherController
{
    private SettingsSnapshot saved;
    public IGameAdapter Adapter { get; }
    public GameDefinition Definition => Adapter.Definition;
    public IReadOnlyList<ProfileDescriptor> Profiles => Adapter.Profiles;
    public ProfileDescriptor Profile { get; private set; }
    public SettingsSnapshot Snapshot { get; private set; }
    private readonly List<IDraftExtension> extensions = new();
    public IReadOnlyList<IDraftExtension> Extensions => extensions;
    public bool HasOptionChanges => saved.Values.Count != Snapshot.Values.Count || saved.Values.Any(pair =>
        !Snapshot.Values.TryGetValue(pair.Key, out var value) || value.GetRawText() != pair.Value.GetRawText());
    public bool HasChanges => HasOptionChanges || extensions.Any(extension => extension.HasChanges);
    public IReadOnlyList<OptionPreset> Presets => Adapter is IGamePresets presets ? presets.Presets : Array.Empty<OptionPreset>();

    /// <summary>Adds a draft (for example controller profiles) that Apply/Revert/Play rules also cover.</summary>
    public void AddExtension(IDraftExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        if (extensions.Any(existing => existing.Name == extension.Name)) throw new ArgumentException("An extension with this name is already attached.");
        extensions.Add(extension);
    }

    public T? Extension<T>() where T : class, IDraftExtension => extensions.OfType<T>().FirstOrDefault();

    /// <summary>Loads a preset's values into the draft. Nothing is written until Apply.</summary>
    public void ApplyPreset(string id)
    {
        var preset = Presets.FirstOrDefault(value => value.Id == id) ?? throw new ArgumentException("Unknown preset.", nameof(id));
        var errors = new List<string>();
        foreach (var pair in preset.Values)
        {
            var option = Definition.Options.FirstOrDefault(option => option.Id == pair.Key);
            if (option is null) errors.Add($"Preset {preset.Title} names an undeclared option: {pair.Key}");
            else if (OptionValidation.ValidateValue(option, pair.Value) is { } error) errors.Add(error);
        }
        if (errors.Count > 0) throw new SettingsValidationException(errors);
        foreach (var pair in preset.Values) Snapshot.Values[pair.Key] = pair.Value.Clone();
    }

    /// <summary>The preset whose values all match the draft, if any.</summary>
    public OptionPreset? MatchingPreset() => Presets.FirstOrDefault(preset => preset.Values.All(pair =>
        Snapshot.Values.TryGetValue(pair.Key, out var value) && value.GetRawText() == pair.Value.GetRawText()));

    /// <summary>Re-reads settings only when nothing is unapplied, e.g. after the game or another tool changed them.</summary>
    public bool ReloadIfClean()
    {
        if (HasChanges) return false;
        Reload();
        return true;
    }

    public LauncherController(IGameAdapter adapter)
    {
        Adapter = adapter;
        OptionValidation.ValidateDefinition(adapter.Definition, adapter.Profiles);
        Profile = Profiles[0];
        saved = Snapshot = new(new(), "missing");
        Reload();
    }

    public void SelectProfile(string id)
    {
        if (id == Profile.Id) return;
        if (HasChanges) throw new InvalidOperationException("Apply or revert your changes before switching profiles.");
        var selected = Profiles.FirstOrDefault(profile => profile.Id == id) ?? throw new ArgumentException("Unknown profile.", nameof(id));
        // A failed profile read must leave the current profile and draft intact.
        var next = ReadWithDefaults(selected);
        Profile = selected;
        saved = Copy(next);
        Snapshot = Copy(next);
        foreach (var extension in extensions) extension.ProfileChanged(selected);
    }

    public void SetOption(string id, JsonElement value)
    {
        var option = Definition.Options.FirstOrDefault(option => option.Id == id) ?? throw new ArgumentException("Unknown option.", nameof(id));
        if (OptionValidation.ValidateValue(option, value) is { } error) throw new SettingsValidationException(new[] { error });
        Snapshot.Values[id] = value.Clone();
    }

    public void Apply()
    {
        var errors = OptionValidation.Validate(Definition, Snapshot.Values).Concat(Adapter.ValidateCustom(Profile, Snapshot.Values))
            .Concat(extensions.Where(extension => extension.HasChanges).SelectMany(extension => extension.Validate())).ToArray();
        if (errors.Length > 0) throw new SettingsValidationException(errors);
        if (HasOptionChanges)
        {
            Adapter.ApplySettings(Profile, Copy(Snapshot).Values, saved.Revision);
            var next = ReadWithDefaults(Profile);
            saved = Copy(next);
            Snapshot = Copy(next);
        }
        // Each extension owns its own atomic store; a failure leaves that extension's draft in place for a retry.
        foreach (var extension in extensions.Where(extension => extension.HasChanges)) extension.Apply();
    }

    public void Reload()
    {
        var next = ReadWithDefaults(Profile);
        saved = Copy(next);
        Snapshot = Copy(next);
        foreach (var extension in extensions) extension.Reload();
    }

    private SettingsSnapshot ReadWithDefaults(ProfileDescriptor profile)
    {
        var next = Copy(Adapter.ReadSettings(profile));
        foreach (var option in Definition.Options) next.Values.TryAdd(option.Id, option.DefaultValue.Clone());
        var errors = OptionValidation.Validate(Definition, next.Values);
        if (errors.Count > 0) throw new SettingsValidationException(errors);
        return next;
    }

    public Readiness GetReadiness() => Adapter.CheckReady(Profile, Snapshot.Values);

    public LaunchPlan BuildLaunchPlan(bool resume = false)
    {
        if (HasChanges) throw new InvalidOperationException("Apply or revert your changes before playing.");
        if (resume && !Definition.CanResume) throw new NotSupportedException("This game does not provide quick-save resume.");
        var readiness = GetReadiness();
        if (!readiness.Ready) throw new InvalidOperationException(readiness.Summary);
        return Adapter.BuildLaunchPlan(Profile, Copy(saved).Values, resume);
    }

    public Task SetupAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (!Definition.HasSetup) throw new NotSupportedException("This game does not provide launcher setup.");
        if (HasChanges) throw new InvalidOperationException("Apply or revert your changes before setup.");
        return Adapter.SetupAsync(Profile, progress, cancellationToken);
    }

    /// <summary>The game's documents for the current profile; only those with at least one page that exists.</summary>
    public IReadOnlyList<LibraryDocument> ReadLibrary() =>
        Adapter.ReadLibrary(Profile).Where(document => document.Pages.Any(File.Exists)).ToList();
    public AchievementSnapshot ReadAchievements() => Definition.HasAchievements ? Adapter.ReadAchievements(Profile) : new("Achievements", Array.Empty<AchievementEntry>());

    private static SettingsSnapshot Copy(SettingsSnapshot value) => new(value.Values.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal), value.Revision);
}
