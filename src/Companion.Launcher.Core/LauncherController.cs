using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>
/// Holds the profile's settings. Since 0.9.0 the shells save each change at once with <see cref="Commit"/> (and
/// <see cref="CommitExtensions"/>), and <see cref="Undo"/> takes the last one back. The draft API (SetOption + Apply)
/// still works for older shells and tools. Adapters remain responsible for the game's settings format.
/// </summary>
public sealed class LauncherController
{
    private SettingsSnapshot saved;
    public IGameAdapter Adapter { get; }
    /// <summary>The game's definition, its texts in the launcher's language (0.22.0). Ids, sections and values are the game's own.</summary>
    public GameDefinition Definition
    {
        get
        {
            var source = Adapter.Definition;
            var language = UiText.State;
            if (UiText.Code == UiLanguages.English && source.Languages.Count == 0) return source;
            if (translated is { } known && ReferenceEquals(known.Source, source) && ReferenceEquals(known.Language, language)) return known.Result;
            var result = UiLanguages.Translate(source);
            translated = new(source, language, result);
            return result;
        }
    }
    private sealed record Translated(GameDefinition Source, object Language, GameDefinition Result);
    private Translated? translated;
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

    private readonly List<UndoStep> undo = new();
    private const int UndoLimit = 50;

    /// <summary>True when <see cref="Undo"/> has a saved change to take back.</summary>
    public bool CanUndo => undo.Count > 0;
    /// <summary>What <see cref="Undo"/> would take back, e.g. "Fullscreen", or null.</summary>
    public string? UndoDescription => undo.Count > 0 ? undo[^1].Description : null;

    /// <summary>
    /// Saves one option at once: the saved values plus this change go through the adapter's validation and
    /// <see cref="IGameAdapter.ApplySettings"/> with the saved revision. When the settings changed on disk meanwhile, they
    /// are re-read and the change is applied on top once. A refusal (validation, a running game, a locked file) throws
    /// and leaves the saved value in place; any unsaved draft is dropped either way.
    /// </summary>
    public void Commit(string id, JsonElement value)
    {
        var option = Definition.Options.FirstOrDefault(option => option.Id == id) ?? throw new ArgumentException("Unknown option.", nameof(id));
        Save(new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [id] = value.Clone() }, option.Label, record: true);
    }

    /// <summary>Saves a preset's values at once (one undo step).</summary>
    public void CommitPreset(string id)
    {
        var preset = Presets.FirstOrDefault(value => value.Id == id) ?? throw new ArgumentException("Unknown preset.", nameof(id));
        if (preset.Values.Keys.FirstOrDefault(key => Definition.Options.All(option => option.Id != key)) is { } unknown)
            throw new SettingsValidationException(new[] { $"Preset {preset.Title} names an undeclared option: {unknown}" });
        Save(preset.Values.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal), preset.Title, record: true);
    }

    /// <summary>
    /// Saves every extension with unsaved changes (controller bindings, …). One that refuses is reloaded, so it shows its
    /// saved state again, and its error is thrown after the others were saved.
    /// </summary>
    public void CommitExtensions()
    {
        Exception? failure = null;
        foreach (var extension in extensions.Where(extension => extension.HasChanges).ToArray())
        {
            var before = extension is IUndoableExtension undoable ? undoable.SavedState() : null;
            try
            {
                var errors = extension.Validate();
                if (errors.Count > 0) throw new SettingsValidationException(errors);
                extension.Apply();
                if (before is not null) Remember(new UndoStep(ExtensionTitle(extension), null, (IUndoableExtension)extension, before));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                try { extension.Reload(); } catch (Exception reload) when (reload is IOException or UnauthorizedAccessException or InvalidOperationException) { }
                failure ??= error;
            }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    /// <summary>Takes back the last saved change (an option, a preset or an extension that supports it), saving at once.</summary>
    public void Undo()
    {
        if (undo.Count == 0) throw new InvalidOperationException(Tr("There is nothing to undo."));
        var step = undo[^1];
        if (step.Options is not null) Save(step.Options, step.Description, record: false);
        else
        {
            step.Extension!.RestoreDraft(step.State!);
            try { step.Extension.Apply(); }
            catch { step.Extension.Reload(); throw; }
        }
        undo.RemoveAt(undo.Count - 1);
    }

    private void Save(Dictionary<string, JsonElement> changes, string description, bool record)
    {
        var errors = changes.Select(pair => (Option: Definition.Options.FirstOrDefault(option => option.Id == pair.Key), pair.Value))
            .Select(pair => pair.Option is null ? $"Unknown option: {description}" : OptionValidation.ValidateValue(pair.Option, pair.Value))
            .OfType<string>().ToArray();
        if (errors.Length > 0) { Snapshot = Copy(saved); throw new SettingsValidationException(errors); }
        for (var attempt = 0; ; attempt++)
        {
            var before = changes.Keys.ToDictionary(key => key, key => saved.Values[key].Clone(), StringComparer.Ordinal);
            if (changes.All(pair => before[pair.Key].GetRawText() == pair.Value.GetRawText())) { Snapshot = Copy(saved); return; }
            var candidate = Copy(saved).Values;
            foreach (var pair in changes) candidate[pair.Key] = pair.Value.Clone();
            try
            {
                var refused = OptionValidation.Validate(Definition, candidate).Concat(Adapter.ValidateCustom(Profile, candidate)).ToArray();
                if (refused.Length > 0) throw new SettingsValidationException(refused);
                Adapter.ApplySettings(Profile, candidate, saved.Revision);
            }
            catch (SettingsConflictException) when (attempt == 0)
            {
                Reload();   // someone else wrote the file: apply this change on top of what is there now
                continue;
            }
            catch
            {
                Snapshot = Copy(saved);
                throw;
            }
            var next = ReadWithDefaults(Profile);
            saved = Copy(next);
            Snapshot = Copy(next);
            if (record) Remember(new UndoStep(description, before, null, null));
            return;
        }
    }

    private void Remember(UndoStep step)
    {
        undo.Add(step);
        if (undo.Count > UndoLimit) undo.RemoveAt(0);
    }

    private static string ExtensionTitle(IDraftExtension extension) => extension.Name switch
    {
        "controllers" => Tr("Controller settings"),
        "" => Tr("Settings"),
        _ => char.ToUpperInvariant(extension.Name[0]) + extension.Name[1..]
    };

    private sealed record UndoStep(string Description, Dictionary<string, JsonElement>? Options, IUndoableExtension? Extension, object? State);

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
        if (HasChanges) throw new InvalidOperationException(Tr("Apply or revert your changes before switching profiles."));
        var selected = Profiles.FirstOrDefault(profile => profile.Id == id) ?? throw new ArgumentException("Unknown profile.", nameof(id));
        // A failed profile read must leave the current profile and draft intact.
        var next = ReadWithDefaults(selected);
        Profile = selected;
        saved = Copy(next);
        Snapshot = Copy(next);
        undo.Clear();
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

    /// <summary>Why the last <see cref="CheckAvailability"/> failed, or null. A failed check greys nothing out.</summary>
    public string? AvailabilityError { get; private set; }

    /// <summary>
    /// Asks the game which options and choices cannot be used with the current values (0.19.0, <see cref="IOptionAvailability"/>).
    /// Never throws: when the game's check fails, everything stays available and <see cref="AvailabilityError"/> says why.
    /// </summary>
    public OptionAvailability CheckAvailability()
    {
        AvailabilityError = null;
        if (Adapter is not IOptionAvailability game) return OptionAvailability.Everything;
        try { return game.CheckOptions(Profile, Copy(Snapshot).Values) ?? OptionAvailability.Everything; }
        catch (Exception error)
        {
            AvailabilityError = error.Message;
            return OptionAvailability.Everything;
        }
    }

    public Readiness GetReadiness() => Adapter.CheckReady(Profile, Snapshot.Values);

    public LaunchPlan BuildLaunchPlan(bool resume = false)
    {
        if (HasChanges) throw new InvalidOperationException(Tr("Apply or revert your changes before playing."));
        if (resume && !Definition.CanResume) throw new NotSupportedException(Tr("This game does not provide quick-save resume."));
        var readiness = GetReadiness();
        if (!readiness.Ready) throw new InvalidOperationException(readiness.Summary);
        return Adapter.BuildLaunchPlan(Profile, Copy(saved).Values, resume);
    }

    public Task SetupAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (!Definition.HasSetup) throw new NotSupportedException(Tr("This game does not provide launcher setup."));
        if (HasChanges) throw new InvalidOperationException(Tr("Apply or revert your changes before setup."));
        return Adapter.SetupAsync(Profile, progress, cancellationToken);
    }

    /// <summary>The game's documents for the current profile; only those with at least one page that exists.</summary>
    public IReadOnlyList<LibraryDocument> ReadLibrary() =>
        Adapter.ReadLibrary(Profile).Where(document => document.Pages.Any(File.Exists)).ToList();
    public AchievementSnapshot ReadAchievements() => Definition.HasAchievements ? Adapter.ReadAchievements(Profile) : new("Achievements", Array.Empty<AchievementEntry>());

    private static SettingsSnapshot Copy(SettingsSnapshot value) => new(value.Values.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal), value.Revision);
}
