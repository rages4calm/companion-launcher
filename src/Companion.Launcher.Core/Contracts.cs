using System.Text.Json;

namespace Companion.Launcher.Core;

public enum OptionKind { Boolean, Integer, Choice, Text }

public sealed record ChoiceItem(string Value, string Label);

/// <param name="BackgroundImage">Optional full path to a picture drawn faintly behind the page area (PNG/JPEG/BMP).
/// A missing or unreadable file is ignored. Ship game art only in the packaged build, not in source control.</param>
/// <param name="BackgroundOpacity">How strongly the picture shows through the background colour, 0-1 (default 0.12).</param>
public sealed record LauncherTheme(string Background, string Surface, string Accent, string Text, string Muted,
    string? BackgroundImage = null, double BackgroundOpacity = 0.12)
{
    public static LauncherTheme Default { get; } = new("#10121A", "#1B1E2B", "#AD8DFF", "#F1F2F7", "#A3A8BB");
}

public sealed record OptionDefinition(
    string Id, string Section, string Label, OptionKind Kind, JsonElement DefaultValue,
    string Help = "", int? Minimum = null, int? Maximum = null, IReadOnlyList<ChoiceItem>? Choices = null);

public sealed record GameDefinition(
    string Id, string Title, string Description, IReadOnlyList<OptionDefinition> Options,
    bool HasSetup = false, bool HasAchievements = false, bool CanResume = false, LauncherTheme? Branding = null)
{
    public LauncherTheme Theme => Branding ?? LauncherTheme.Default;
}

/// <summary>Optional: the version the launcher shows at all times (sidebar and window title), so
/// players can always tell which build they have, updated or not.</summary>
public interface IGameVersion
{
    string DisplayVersion { get; }
}

public sealed record ProfileDescriptor(string Id, string Title, string EditionId, string? SeedId = null);
public sealed record SettingsSnapshot(Dictionary<string, JsonElement> Values, string Revision);
public sealed record Readiness(bool Ready, string Summary);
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
    public SettingsConflictException() : base("Settings changed outside this window. Revert to reload them before applying your changes.") { }
}

public static class OptionValue
{
    public static JsonElement From<T>(T value) => JsonSerializer.SerializeToElement(value);
}
