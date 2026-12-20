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
/// With <paramref name="Section"/> set to an option section (e.g. "Mods"), the shell shows it on that section's page
/// instead of on the Tools page: at the top, above its settings, or right after the option named by <see cref="After"/>.
/// A shell without section pages keeps it on Tools.
/// <para>A tool that returns a <see cref="LauncherToolResult"/> (the second constructor) has its message shown to the
/// player on its card and in the status line, instead of "&lt;Title&gt; finished.". Throwing still reports a failure.</para></summary>
public sealed record LauncherTool(string Id, string Title, string Description, Func<LauncherToolContext, Task> RunAsync, bool RequiresCleanDraft = true, string? Section = null)
{
    /// <summary>A tool that says how it went: its result's message is shown to the player (0.15.0).</summary>
    public LauncherTool(string Id, string Title, string Description, Func<LauncherToolContext, Task<LauncherToolResult>> RunAsync, bool RequiresCleanDraft = true, string? Section = null)
        : this(Id, Title, Description, (Func<LauncherToolContext, Task>)RunAsync, RequiresCleanDraft, Section) { }

    /// <summary>
    /// With <see cref="Section"/> set: the id of an option in that section; the tool's card goes right after that option
    /// (several tools after one option keep their order). Null, or an id not on that page, puts it at the top (0.15.0).
    /// </summary>
    public string? After { get; init; }

    /// <summary>Runs the tool and returns its result, or null when it returns none (a plain <c>Task</c>).</summary>
    public async Task<LauncherToolResult?> RunForResultAsync(LauncherToolContext context)
    {
        var task = RunAsync(context);
        await task.ConfigureAwait(true);
        return task is Task<LauncherToolResult> typed ? typed.Result : null;
    }
}

/// <summary>How a tool went, in words for the player, e.g. "Installed to C:\ProgramData\Archipelago\custom_worlds".</summary>
public sealed record LauncherToolResult(bool Succeeded, string Message)
{
    public static LauncherToolResult Success(string message) => new(true, message);
    public static LauncherToolResult Failure(string message) => new(false, message);
}

/// <summary>
/// Which tools go where: those placed on a section page (<see cref="LauncherTool.Section"/> naming one of the game's
/// option sections) and those left for the Tools page. Both shells use it, so they always agree.
/// </summary>
public static class LauncherToolLayout
{
    /// <summary>
    /// The tools for the Tools page: those with no section, or whose section has no settings page in this shell
    /// (<paramref name="sectionPages"/>: the sections shown as a plain settings page, not the Music, Language or
    /// RetroAchievements pages, which have their own layout).
    /// </summary>
    public static IReadOnlyList<LauncherTool> ForToolsPage(IGameTools tools, IEnumerable<string> sectionPages)
    {
        var pages = sectionPages.ToHashSet(StringComparer.Ordinal);
        return tools.Tools.Where(tool => tool.Section is null || !pages.Contains(tool.Section)).ToArray();
    }

    /// <summary>The tools at the top of <paramref name="section"/>'s page: no <see cref="LauncherTool.After"/>, or one not on the page.</summary>
    public static IReadOnlyList<LauncherTool> AtTop(GameDefinition definition, IGameTools tools, string section)
    {
        var here = definition.Options.Where(option => option.Section == section).Select(option => option.Id).ToHashSet(StringComparer.Ordinal);
        return tools.Tools.Where(tool => tool.Section == section && (tool.After is null || !here.Contains(tool.After))).ToArray();
    }

    /// <summary>The tools right after option <paramref name="optionId"/> on <paramref name="section"/>'s page.</summary>
    public static IReadOnlyList<LauncherTool> After(IGameTools tools, string section, string optionId) =>
        tools.Tools.Where(tool => tool.Section == section && tool.After == optionId).ToArray();
}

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
