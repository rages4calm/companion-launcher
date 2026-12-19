using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>
/// An extra draft that lives beside the option draft (for example controller profiles). The controller treats it
/// exactly like options: it blocks Play/profile switches while dirty, is applied by Apply and discarded by Revert.
/// </summary>
public interface IDraftExtension
{
    string Name { get; }
    bool HasChanges { get; }
    IReadOnlyList<string> Validate();
    void Apply();
    void Reload();
    /// <summary>Called after the selected profile changed (the extension is clean at that point).</summary>
    void ProfileChanged(ProfileDescriptor profile) { }
}

/// <summary>
/// Optional for an extension: lets <see cref="LauncherController.Undo"/> take back its last saved change.
/// </summary>
public interface IUndoableExtension : IDraftExtension
{
    /// <summary>A copy of the saved state, taken just before a change is saved.</summary>
    object SavedState();
    /// <summary>Puts <paramref name="state"/> (from <see cref="SavedState"/>) into the draft; the controller then calls Apply.</summary>
    void RestoreDraft(object state);
}

/// <summary>A named set of option values the player can load into the draft in one step (e.g. Classic, Enhanced).</summary>
public sealed record OptionPreset(string Id, string Title, string Description, IReadOnlyDictionary<string, JsonElement> Values);

/// <summary>A game-owned action shown on the Tools page, so adapters never need to reach into a shell's controls.
/// With <paramref name="Section"/> set to an option section (e.g. "Mods"), the shell shows it at the top of that section's page, above its settings,
/// instead of on the Tools page; a shell without section pages keeps it on Tools.</summary>
public sealed record LauncherTool(string Id, string Title, string Description, Func<LauncherToolContext, Task> RunAsync, bool RequiresCleanDraft = true, string? Section = null);

/// <summary>What a tool receives. <see cref="Owner"/> is the host window handle object (a Form or an Avalonia TopLevel) or null.</summary>
public sealed record LauncherToolContext(ProfileDescriptor Profile, IReadOnlyDictionary<string, JsonElement> Values, object? Owner, IProgress<OperationProgress>? Progress, CancellationToken CancellationToken);

/// <summary>Optional: game-owned tools (soundtrack import, language packs, save copies, edition rebuilds…).</summary>
public interface IGameTools
{
    IReadOnlyList<LauncherTool> Tools { get; }
}

/// <summary>Optional: presets for the option draft.</summary>
public interface IGamePresets
{
    IReadOnlyList<OptionPreset> Presets { get; }
}

/// <summary>Optional: where the game writes logs and crash reports, so the launcher can point at them after a failed run.</summary>
public interface IGameDiagnostics
{
    string? LogDirectory(ProfileDescriptor profile);
}

/// <summary>Optional: player save files the launcher snapshots before each session (see <see cref="SaveBackups"/>).</summary>
public interface IGameSaves
{
    /// <summary>Files or folders holding player progress for this profile. Missing entries are skipped.</summary>
    IReadOnlyList<string> SaveSources(ProfileDescriptor profile);
    /// <summary>A folder outside the install for backup zips, e.g. under the adapter's data root.</summary>
    string BackupDirectory(ProfileDescriptor profile);
    /// <summary>How many automatic snapshots to keep (oldest are removed). Manual backups are kept too.</summary>
    int KeepBackups => 10;
    bool BackupBeforePlay => true;
}
