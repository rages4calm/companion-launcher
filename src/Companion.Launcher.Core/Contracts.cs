using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>How an option is edited. <see cref="Path"/> (0.9.0) is a text value with a Browse button; see <see cref="PathPicker"/>.</summary>
/// <summary>How an option is edited. <see cref="Key"/> (0.12.0) is a keyboard key or hotkey: "press a key…", stored as an
/// SDL key name (see <see cref="KeyNames"/>).</summary>
public enum OptionKind { Boolean, Integer, Choice, Text, Path, Key }

/// <summary>What a <see cref="OptionKind.Path"/> option's Browse button picks.</summary>
public enum PathTarget { File, Folder }

/// <summary>The native picker for a <see cref="OptionKind.Path"/> option. <paramref name="Extensions"/> are lowercase, without the dot
/// (e.g. "sfc", "smc"); none means any file. <paramref name="FilterName"/> names them in the picker (e.g. "SNES ROMs").</summary>
public sealed record PathPicker(PathTarget Target, string FilterName = "", IReadOnlyList<string>? Extensions = null)
{
    public static PathPicker Folder { get; } = new(PathTarget.Folder);
    public static PathPicker File(string filterName, params string[] extensions) => new(PathTarget.File, filterName, extensions);
}

public sealed record ChoiceItem(string Value, string Label);

/// <param name="BackgroundImage">Optional full path to a picture drawn faintly behind the page area (PNG/JPEG/BMP).
/// A missing or unreadable file is ignored. Ship game art only in the packaged build, not in source control.</param>
/// <param name="BackgroundOpacity">How strongly the picture shows through the background colour, 0-1 (default 0.12).</param>
public sealed record LauncherTheme(string Background, string Surface, string Accent, string Text, string Muted,
    string? BackgroundImage = null, double BackgroundOpacity = 0.12)
{
    public static LauncherTheme Default { get; } = new("#10121A", "#1B1E2B", "#AD8DFF", "#F1F2F7", "#A3A8BB");

    /// <summary>
    /// 0.10.0: key art for the Play page's stage (PNG/JPEG). It fills the right of the page at full strength and fades into
    /// <see cref="Background"/> behind the title. Wide art (16:9 or wider) with the subject on the right works best.
    /// Without it the stage draws a glow in <see cref="Accent"/>. Ship game art only in the packaged build.
    /// </summary>
    public string? HeroImage { get; init; }

    /// <summary>A title logo (PNG with transparency) shown on the stage instead of the title in type.</summary>
    public string? Logo { get; init; }

    /// <summary>The small line above the title on the stage, e.g. "Super Nintendo · Recompiled". Default "Companion".</summary>
    public string? Kicker { get; init; }

    /// <summary>A display font file (.ttf/.otf) for the stage title and page headings. Body text stays in the system face.</summary>
    public string? DisplayFont { get; init; }

    /// <summary>Colour of titles and headings (default <see cref="Text"/>).</summary>
    public string? TitleColor { get; init; }

    /// <summary>Colour of the short rule under the stage title and the selected page marker (default <see cref="Accent"/>).</summary>
    public string? RuleColor { get; init; }

    /// <summary>
    /// The game's interface sounds (16-bit PCM WAVs). Moments left out use the launcher's built-in sounds; null uses
    /// them all. The player can turn sounds off in the sidebar.
    /// </summary>
    public UiSoundFiles? Sounds { get; init; }

    /// <summary>Interface sound volume, 0 to 1 (default 0.5). 0 turns them off for this game.</summary>
    public double SoundVolume { get; init; } = 0.5;
}

public sealed record OptionDefinition(
    string Id, string Section, string Label, OptionKind Kind, JsonElement DefaultValue,
    string Help = "", int? Minimum = null, int? Maximum = null, IReadOnlyList<ChoiceItem>? Choices = null)
{
    /// <summary>For <see cref="OptionKind.Path"/>: file or folder, and which files. Null means any file.</summary>
    public PathPicker? Picker { get; init; }

    /// <summary>For <see cref="OptionKind.Key"/>: true for a hotkey that may be a chord ("Shift+F1"), false for a single key
    /// such as a player's control ("Right Shift").</summary>
    public bool KeyChords { get; init; }

    /// <summary>For <see cref="OptionKind.Integer"/>: how far one press of an arrow, or of left or right on a controller, moves
    /// the number (default 1). Typed numbers are not rounded: an adapter that takes only whole steps still refuses the others.</summary>
    public int? Step { get; init; }

    /// <summary>
    /// A keyboard key (0.12.0): the player clicks it (or presses South on a controller), then presses the key. Stored as an
    /// SDL key name, "None" when cleared. <paramref name="chords"/> allows Ctrl/Shift/Alt combinations, for hotkeys.
    /// The shells flag two Key options on the same page bound to the same key.
    /// </summary>
    public static OptionDefinition KeyBinding(string id, string section, string label, string defaultValue, string help = "", bool chords = false) =>
        new(id, section, label, OptionKind.Key, OptionValue.From(KeyNames.Normalize(defaultValue, chords) ?? defaultValue), help) { KeyChords = chords };

    /// <summary>A file path option: a text box plus a Browse button that opens the file picker. Typed paths still work.</summary>
    public static OptionDefinition FilePath(string id, string section, string label, string defaultValue, PathPicker picker, string help = "") =>
        new(id, section, label, OptionKind.Path, OptionValue.From(defaultValue), help) { Picker = picker };

    /// <summary>A folder path option: a text box plus a Browse button that opens the folder picker.</summary>
    public static OptionDefinition FolderPath(string id, string section, string label, string defaultValue, string help = "") =>
        new(id, section, label, OptionKind.Path, OptionValue.From(defaultValue), help) { Picker = PathPicker.Folder };

    /// <summary>In a translated definition: the option as the game wrote it (an English "On" says more than its translation).</summary>
    internal OptionDefinition? Original { get; init; }

    /// <summary>
    /// True for a Choice with exactly two values labelled On/Off (or Enabled/Disabled, Yes/No): shells show it as a switch,
    /// like a Boolean. <paramref name="on"/> and <paramref name="off"/> are the stored values.
    /// </summary>
    public bool IsOnOffChoice(out string on, out string off)
    {
        if (Original is { } original) return original.IsOnOffChoice(out on, out off);
        on = off = "";
        if (Kind != OptionKind.Choice || Choices is not { Count: 2 } items) return false;
        static int Sense(string label) => label.Trim().ToLowerInvariant() switch
        {
            "on" or "enabled" or "yes" => 1,
            "off" or "disabled" or "no" => -1,
            _ => 0
        };
        int first = Sense(items[0].Label), second = Sense(items[1].Label);
        if (first == 0 || second == 0 || first == second) return false;
        on = first > 0 ? items[0].Value : items[1].Value;
        off = first > 0 ? items[1].Value : items[0].Value;
        return true;
    }
}

public sealed record GameDefinition(
    string Id, string Title, string Description, IReadOnlyList<OptionDefinition> Options,
    bool HasSetup = false, bool HasAchievements = false, bool CanResume = false, LauncherTheme? Branding = null)
{
    public LauncherTheme Theme => Branding ?? LauncherTheme.Default;

    /// <summary>
    /// A short paragraph shown at the top of a section's page, above its tools and settings, keyed by section name
    /// (e.g. ["Archipelago"] = "1. Install … 2. Save your player file …"). Line breaks are kept (0.15.0).
    /// </summary>
    public IReadOnlyDictionary<string, string> SectionIntros { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The game's own texts in other languages (0.22.0), e.g. <c>UiLanguage.Folder(Path.Combine(AppContext.BaseDirectory, "languages"))</c>.
    /// The launcher brings its own words; these add the settings, help texts and tools.
    /// </summary>
    public IReadOnlyList<UiLanguage> Languages { get; init; } = Array.Empty<UiLanguage>();

    /// <summary>The intro for <paramref name="section"/>, or null.</summary>
    public string? SectionIntro(string section) => SectionIntros.TryGetValue(section, out var intro) && !string.IsNullOrWhiteSpace(intro) ? intro.Trim() : null;
}

/// <summary>Optional: the version the launcher shows at all times (sidebar and window title), so
/// players can always tell which build they have, updated or not.</summary>
public interface IGameVersion
{
    string DisplayVersion { get; }
}

public sealed record ProfileDescriptor(string Id, string Title, string EditionId, string? SeedId = null);
public sealed record SettingsSnapshot(Dictionary<string, JsonElement> Values, string Revision);
public sealed record Readiness(bool Ready, string Summary)
{
    /// <summary>
    /// Options the player has to choose before the game can start (e.g. the game folder or the ROM), in order. The Play page
    /// offers each one right there: a Browse button for a <see cref="OptionKind.Path"/> option, a way to its page otherwise.
    /// Unknown ids are ignored. Empty when nothing needs choosing.
    /// </summary>
    public IReadOnlyList<string> Choose { get; init; } = Array.Empty<string>();
}
public sealed record OperationProgress(string Detail, double? Fraction = null);

public sealed record LaunchPlan(
    string Executable, string WorkingDirectory, IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string>? Environment = null);

public sealed record AchievementEntry(string Id, string Title, string Description, uint Target, uint Progress, ulong UnlockedAt);
public sealed record AchievementSnapshot(string Title, IReadOnlyList<AchievementEntry> Entries);

/// <summary>
/// A document a game ships for its players: a manual, a reference card, box art. Its pages are image
/// files (anything the shell can decode; PNG and JPEG everywhere), shown in order. Optional: a game
/// that returns none gets no library page.
/// </summary>
public sealed record LibraryDocument(string Id, string Title, string Description, IReadOnlyList<string> Pages);

public interface IGameAdapter
{
    GameDefinition Definition { get; }
    IReadOnlyList<ProfileDescriptor> Profiles { get; }
    SettingsSnapshot ReadSettings(ProfileDescriptor profile);
    IReadOnlyList<string> ValidateCustom(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values);
    void ApplySettings(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, string expectedRevision);
    Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values);
    Task SetupAsync(ProfileDescriptor profile, IProgress<OperationProgress>? progress, CancellationToken cancellationToken);
    LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume);
    AchievementSnapshot ReadAchievements(ProfileDescriptor profile);
    /// <summary>Documents to show on the "Manual & extras" page. Defaults to none.</summary>
    IReadOnlyList<LibraryDocument> ReadLibrary(ProfileDescriptor profile) => Array.Empty<LibraryDocument>();
}

public sealed class SettingsValidationException : InvalidOperationException
{
    public IReadOnlyList<string> Errors { get; }
    public SettingsValidationException(IReadOnlyList<string> errors) : base(string.Join(System.Environment.NewLine, errors)) => Errors = errors;
}

public sealed class SettingsConflictException : IOException
{
    public SettingsConflictException() : base(Tr("Settings changed outside this window. They were reloaded; make your change again.")) { }
}

public static class OptionValue
{
    public static JsonElement From<T>(T value) => JsonSerializer.SerializeToElement(value);
}
