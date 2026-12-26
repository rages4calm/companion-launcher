using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Companion.Launcher.Core;

namespace Companion.Launcher.Avalonia;

/// <summary>
/// 0.17.0: something the player picked, as the launcher needs it: a name, the local path when there is one, and a way
/// to read it when there is not (Android's content:// documents). <see cref="From"/> wraps a system picker's item.
/// </summary>
public abstract record PickedItem(string Name, string? LocalPath) : IDisposable
{
    internal IDisposable? Owner { get; init; }
    public void Dispose() => Owner?.Dispose();

    /// <summary>Wraps an item from Avalonia's storage provider; disposing the result disposes it.</summary>
    public static PickedItem? From(IStorageItem? item) => item switch
    {
        IStorageFile file => new PickedFile(file.Name, file.TryGetLocalPath(), _ => file.OpenReadAsync()) { Owner = file },
        IStorageFolder folder => new PickedFolder(folder.Name, folder.TryGetLocalPath(), () => FilesOf(folder, "", 0)) { Owner = folder },
        _ => null,
    };

    static async IAsyncEnumerable<PickedFolderFile> FilesOf(IStorageFolder folder, string prefix, int depth)
    {
        if (depth > 8) throw new PickedImportException(Tr("That folder is nested too deeply to copy."));
        await foreach (var item in folder.GetItemsAsync())
        {
            var relative = prefix.Length == 0 ? item.Name : prefix + "/" + item.Name;
            if (item is IStorageFile file) yield return new PickedFolderFile(relative, _ => file.OpenReadAsync());
            else if (item is IStorageFolder child)
                await foreach (var nested in FilesOf(child, relative, depth + 1)) yield return nested;
        }
    }
}

/// <summary>A picked file; <see cref="OpenRead"/> is used only when there is no local path.</summary>
public sealed record PickedFile(string Name, string? LocalPath, Func<CancellationToken, Task<Stream>> OpenRead) : PickedItem(Name, LocalPath);

/// <summary>A picked folder; <see cref="Files"/> lists every file in it (relative paths) when there is no local path.</summary>
public sealed record PickedFolder(string Name, string? LocalPath, Func<IAsyncEnumerable<PickedFolderFile>> Files) : PickedItem(Name, LocalPath);

/// <summary>Where "Save a copy" writes: the chosen name and a way to open it for writing.</summary>
public sealed record PickedSaveTarget(string Name, Func<Task<Stream>> OpenWrite);

/// <summary>
/// 0.17.0: picks without a local path. Android's document picker hands over <c>content://</c> items, which have no
/// path a game can open, so the launcher copies them into an app-private import folder and uses the copy. Copies
/// that no setting uses any more are removed when the view opens; a copy that is still selected is never removed.
/// </summary>
public sealed partial class CompanionView
{
    string? importDirectory;
    bool importsPruned;

    /// <summary>
    /// Where copies of picked files are kept. Defaults to an app-private folder (on Android, inside the app's own
    /// storage). Copies are only made when the picker gives no local path.
    /// </summary>
    public string ImportDirectory
    {
        get => importDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CompanionImports", PickedImports.SafeName(controller.Definition.Id, "game"));
        set => importDirectory = value;
    }

    /// <summary>Test hook: answers a picker prompt with an item (which may have no local path), or null for cancel.
    /// Used when <see cref="PickPath"/> is null. Null shows the platform picker.</summary>
    public Func<string, PickedItem?>? PickItem { get; set; }

    /// <summary>Test hook: answers "save a copy" with where to write (suggested name in), or null for cancel.</summary>
    public Func<string, PickedSaveTarget?>? PickSaveFile { get; set; }

    /// <summary>A picked path, and when it is a copy, the copy to delete once a one-time import has used it.</summary>
    sealed record Picked(string Path, bool IsCopy);

    /// <summary>The picked item's own path when it has one, otherwise a fresh copy. Null (after telling the player) on failure.</summary>
    async Task<Picked?> ResolvePickedAsync(PickedItem item)
    {
        if (item.LocalPath is { } local && (File.Exists(local) || Directory.Exists(local))) return new(local, false);
        Notify(TrF($"Copying {item.Name} into the launcher…"));
        try
        {
            var path = item switch
            {
                PickedFile file => await PickedImports.ImportFileAsync(file.OpenRead, file.Name, ImportDirectory),
                PickedFolder folder => await PickedImports.ImportFolderAsync(folder.Files(), folder.Name, ImportDirectory),
                _ => null,
            };
            if (path is null) { Notify(Tr("That item cannot be used here."), true); return null; }
            Notify(TrF($"Copied {item.Name}."));
            return new(path, true);
        }
        catch (PickedImportException error) { Notify(error.Message, true); return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { Notify(TrF($"Copying {item.Name} failed: {error.Message}"), true); return null; }
    }

    /// <summary>Removes a one-time copy (music pack source, patch source) after it was used.</summary>
    void DiscardCopy(Picked? picked)
    {
        if (picked is { IsCopy: true }) PickedImports.Delete(picked.Path, ImportDirectory);
    }

    /// <summary>
    /// Once per view: deletes copies no profile's settings point at. Skipped entirely if any profile's settings
    /// cannot be read, so a copy is never removed because its user was not seen.
    /// </summary>
    void PruneImports()
    {
        if (importsPruned) return;
        importsPruned = true;
        if (!Directory.Exists(ImportDirectory)) return;
        var used = new List<string>();
        try
        {
            foreach (var profile in controller.Profiles) used.AddRange(Strings(controller.Adapter.ReadSettings(profile).Values));
            used.AddRange(Strings(controller.Snapshot.Values));
        }
        catch (Exception) { return; }
        PickedImports.Prune(ImportDirectory, used);
    }

    static IEnumerable<string> Strings(IReadOnlyDictionary<string, JsonElement> values) =>
        values.Values.Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString()).OfType<string>().Where(text => text.Length > 0);

    // ---------- saves out and back in ----------

    async Task ExportSavesAsync(IGameSaves saves)
    {
        SaveBackupEntry? backup;
        try { backup = SaveBackups.Create(saves.SaveSources(controller.Profile), saves.BackupDirectory(controller.Profile), automatic: false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { Notify(TrF($"The backup failed: {error.Message}"), true); return; }
        if (backup is null) { Notify(Tr("There are no save files yet.")); Navigate("saves"); return; }
        await SaveCopyAsync(backup);
        Navigate("saves");
    }

    async Task SaveCopyAsync(SaveBackupEntry backup)
    {
        var name = SaveBackups.ExportName(controller.Definition.Id, backup);
        PickedSaveTarget? target;
        IStorageFile? file = null;
        if (PickSaveFile is not null) target = PickSaveFile(name);
        else
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null || !storage.CanSave) { Notify(TrF($"This device cannot save files elsewhere. The backup is in {backup.Path}")); return; }
            // The suggested name goes without ".zip": the save dialog adds the extension itself (Android's added it a
            // second time: "...-1259.zip.zip").
            file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr("Save a copy of your saves"), SuggestedFileName = Path.GetFileNameWithoutExtension(name), DefaultExtension = "zip",
                FileTypeChoices = new[] { new FilePickerFileType(Tr("ZIP archives")) { Patterns = new[] { "*.zip" } } },
            });
            target = file is null ? null : new PickedSaveTarget(file.Name, file.OpenWriteAsync);
        }
        if (target is null) return;
        try
        {
            await using (var output = await target.OpenWrite())
            await using (var input = File.OpenRead(backup.Path))
            {
                if (output.CanSeek) output.SetLength(0);
                await input.CopyToAsync(output);
            }
            Notify(TrF($"Saved a copy as {target.Name}. Keep it somewhere safe: uninstalling the game removes its own saves."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { Notify(TrF($"Saving the copy failed: {error.Message}"), true); }
        finally { file?.Dispose(); }
    }

    async Task ImportBackupAsync(IGameSaves saves)
    {
        PickedItem? item;
        if (PickPath is not null) item = PickPath("saves-import") is { } path ? new PickedFile(Path.GetFileName(path), path, _ => Task.FromResult<Stream>(File.OpenRead(path))) : null;
        else if (PickItem is not null) item = PickItem("saves-import");
        else
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null) { Notify(Tr("This device has no file picker.")); return; }
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Tr("Choose a saves backup (.zip)"), AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType(Tr("ZIP archives")) { Patterns = new[] { "*.zip" } }, FilePickerFileTypes.All },
            });
            item = PickedItem.From(files.FirstOrDefault());
        }
        if (item is null) return;
        var picked = await ResolvePickedAsync(item);
        if (picked is null) return;
        try
        {
            var entry = SaveBackups.Import(picked.Path, saves.BackupDirectory(controller.Profile));
            Notify(TrF($"Added the backup from {entry.Created.LocalDateTime:g}. Choose Restore on it to bring those saves back."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { Notify(error.Message, true); }
        finally { DiscardCopy(picked); item.Dispose(); }
        Navigate("saves");
    }
}
