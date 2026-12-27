using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Companion.Launcher.Updates;

/// <summary>Context for <see cref="IUpdatableGame.MigrateInstall"/>. Reads only from the old install; writes only into the new one.</summary>
public sealed class UpdateMigrationContext
{
    private readonly HashSet<string> package;
    private static readonly StringComparer Names = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly List<string> carried = new();
    private readonly HashSet<string> carriedNames = new(Names);
    private readonly HashSet<string> linked = new(Names);   // one file with a name in both installs: never write into it
    private readonly Action<string>? step;

    /// <summary>Folders ('/'-separated) whose files may be hard-linked (<see cref="IUpdatableGame.LinkedFolders"/>).</summary>
    internal IReadOnlyList<string> LinkedFolders { get; init; } = Array.Empty<string>();
    internal Func<string, string, bool> Link { get; init; } = HardLinks.TryCreate;
    internal Action<long, long>? Progress { get; init; }
    internal CancellationToken Cancel { get; init; }

    internal UpdateMigrationContext(string previous, string next, SemanticVersion? previousVersion, SemanticVersion version,
        string userData, IReadOnlyList<string> packageFiles, Action<string>? step)
    {
        PreviousInstall = previous; NewInstall = next; PreviousVersion = previousVersion; NewVersion = version;
        UserDataDirectory = userData; PackageFiles = packageFiles; this.step = step;
        package = new HashSet<string>(packageFiles, Names);
    }

    public string PreviousInstall { get; }
    public string NewInstall { get; }
    public SemanticVersion? PreviousVersion { get; }
    public SemanticVersion NewVersion { get; }
    /// <summary>The user data folder shared by both versions. Informational: the updater never writes or deletes there.</summary>
    public string UserDataDirectory { get; }
    /// <summary>Files shipped by the new package ('/'-separated, relative to the install).</summary>
    public IReadOnlyList<string> PackageFiles { get; }
    public IReadOnlyList<string> Carried => carried;

    /// <summary>
    /// Copies one file from the old install into the new one, or hard-links it in a folder the game named in
    /// <see cref="IUpdatableGame.LinkedFolders"/>. A file the new package ships is kept unless
    /// <paramref name="replacePackaged"/> is true. Returns false when the source does not exist or was kept.
    /// The old install is never modified, so a rollback only has to remove the new folder.
    /// </summary>
    public bool CarryFile(string relative, bool replacePackaged = false)
    {
        Cancel.ThrowIfCancellationRequested();
        relative = UpdatePaths.NormaliseRelative(relative, nameof(relative));
        var source = UpdatePaths.Combine(PreviousInstall, relative);
        var destination = UpdatePaths.Combine(NewInstall, relative);
        var info = new FileInfo(source);
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        if (package.Contains(relative) && !replacePackaged) return false;
        step?.Invoke("carry:" + relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (linked.Contains(relative)) return true;   // already the same file
        if (MayLink(relative, info))
        {
            File.Delete(destination);
            if (Link(destination, source)) { linked.Add(relative); Note(relative); return true; }
        }
        File.Copy(source, destination, overwrite: true);   // the new folder holds only the package and what was carried
        Note(relative);
        return true;
    }

    // Both names share the read-only mark, and a rollback clears it to delete the new name: such a file is copied.
    private bool MayLink(string relative, FileInfo file) => (file.Attributes & FileAttributes.ReadOnly) == 0
        && LinkedFolders.Any(folder => relative.Length > folder.Length && relative[folder.Length] == '/' && Names.Equals(relative[..folder.Length], folder));

    private void Note(string relative) { if (carriedNames.Add(relative)) carried.Add(relative); }

    /// <summary>
    /// Carries every file of the old install that its package did not ship: the player's own files and folders (a
    /// diagnostics folder, screenshots, a portable settings file), whatever they are called (0.13.0). The old install's
    /// package list (<c>.companion-package.json</c>) says which files were shipped. A folder unzipped by hand has no
    /// list, so there program files (.exe, .dll, .pdb, .so, .dylib, .deps.json, .runtimeconfig.json) are left behind
    /// as the old version's. Files the new package ships are never replaced here. Returns the number of files carried.
    /// </summary>
    public int CarryPlayerFiles()
    {
        var shipped = ReadPackageList(PreviousInstall);
        var files = new List<string>();
        void Visit(DirectoryInfo directory, string path)
        {
            Cancel.ThrowIfCancellationRequested();
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var child = path.Length == 0 ? entry.Name : path + "/" + entry.Name;
                if (entry is DirectoryInfo sub) { Visit(sub, child); continue; }
                if (path.Length == 0 && (entry.Name.StartsWith(".companion-", StringComparison.OrdinalIgnoreCase) || entry.Name == UpdateInstaller.PointerName)) continue;
                if (package.Contains(child)) continue;
                if (shipped is not null ? shipped.Contains(child) : LooksLikeProgramFile(entry.Name)) continue;
                files.Add(child);
            }
        }
        Visit(new DirectoryInfo(PreviousInstall), "");
        var count = 0;
        var shown = System.Diagnostics.Stopwatch.StartNew();
        for (var index = 0; index < files.Count; index++)
        {
            if (CarryFile(files[index])) count++;
            if (shown.ElapsedMilliseconds < 100 && index + 1 < files.Count) continue;   // ten reports a second are enough
            Progress?.Invoke(index + 1, files.Count);
            shown.Restart();
        }
        return count;
    }

    private static HashSet<string>? ReadPackageList(string install)
    {
        try
        {
            var list = JsonSerializer.Deserialize<UpdateInstaller.PackageManifest>(File.ReadAllText(Path.Combine(install, UpdateInstaller.ManifestName)),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return list?.Files is { Count: > 0 } files ? new HashSet<string>(files, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static bool LooksLikeProgramFile(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".exe" or ".dll" or ".pdb" or ".so" or ".dylib"
        || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)
        || name.Contains(".so.", StringComparison.Ordinal);

    /// <summary>Copies a folder tree (links are skipped, never followed). Returns the number of files copied.</summary>
    public int CarryDirectory(string relative, bool replacePackaged = false)
    {
        relative = UpdatePaths.NormaliseRelative(relative, nameof(relative));
        var root = new DirectoryInfo(UpdatePaths.Combine(PreviousInstall, relative));
        if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0) return 0;
        var count = 0;
        void Visit(DirectoryInfo directory, string path)
        {
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var child = path + "/" + entry.Name;
                if (entry is DirectoryInfo sub) Visit(sub, child);
                else if (CarryFile(child, replacePackaged)) count++;
            }
        }
        Visit(root, relative);
        return count;
    }

    /// <summary>Writes a file into the new install (for example a settings file with rewritten paths).</summary>
    public void WriteFile(string relative, byte[] contents)
    {
        relative = UpdatePaths.NormaliseRelative(relative, nameof(relative));
        var destination = UpdatePaths.Combine(NewInstall, relative);
        step?.Invoke("write:" + relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (linked.Remove(relative)) File.Delete(destination);   // written in place, it would change the old install too
        File.WriteAllBytes(destination, contents);
        Note(relative);
    }
}

/// <summary>Test and integration options.</summary>
public sealed class UpdateInstallOptions
{
    /// <summary>Folders whose .lnk shortcuts are pointed at the new version (Windows). Default: Desktop and Start menu.</summary>
    public IReadOnlyList<string>? ShortcutDirectories { get; init; }
    /// <summary>Test hook called before each install step ("unpack", "switch-folder", "carry:&lt;path&gt;", "marker", "pointer", "switched"); throwing simulates a failure there.</summary>
    public Action<string>? Step { get; init; }
    /// <summary>Tests: makes a hard link (new name, existing file), or says that the disk cannot.</summary>
    internal Func<string, string, bool>? Link { get; init; }
}

/// <summary>Side-by-side installation with rollback.</summary>
public static class UpdateInstaller
{
    public const string ManifestName = ".companion-package.json";
    public const string MarkerName = ".companion-update.json";
    /// <summary>Written beside the version folders: names the current one, so a stub or script can find it.</summary>
    public const string PointerName = "companion-current.json";
    private const string WorkPrefix = ".companion-update-";
    private const string LockName = ".companion-update.lock";
    private const int MaxEntries = 200_000;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal sealed record PackageManifest(string Version, List<string> Files);
    internal sealed record Marker(string From, string FromVersion, string Version);
    internal sealed record Pointer(string Version, string Directory, string Launcher);

    internal static IReadOnlyList<string> LinkedFolders(IUpdatableGame game) =>
        game.LinkedFolders.Select(folder => UpdatePaths.NormaliseRelative(folder?.TrimEnd('/', '\\'), nameof(game.LinkedFolders))).ToList();

    /// <summary>Why this launcher cannot update itself, or null when it can.</summary>
    public static string? CannotSelfUpdateReason(IUpdatableGame game, string? platform)
    {
        if (platform is null || UpdatePlatform.IsAndroid(platform)) return Tr("Self-update is not available on this platform.");
        if (!game.UpdateSource.AssetPatterns.ContainsKey(platform)) return TrF($"No {platform} builds are published for this game.");
        string install;
        try { install = Path.GetFullPath(game.InstallDirectory); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return Tr("The install folder could not be read."); }
        if (Path.GetDirectoryName(install.TrimEnd(Path.DirectorySeparatorChar)) is null) return Tr("The launcher cannot update itself from a drive's root folder.");
        if (UpdateEnvironment.IsManagedByRecompLauncher(install))
            return Tr("RecompLauncher manages this install. Update the game from RecompLauncher instead.");
        if (!File.Exists(UpdatePaths.Combine(install, game.UpdateSource.LauncherPath)))
            return Tr("This launcher is not running from an installed release folder, so it cannot update itself.");
        if (UpdatePaths.IsInside(game.UpdateDataDirectory, install))
            return Tr("This game keeps its update preferences inside the install folder. Updates need a user data folder outside it.");
        return null;
    }

    /// <summary>
    /// Unpacks the zip and checks every entry: no absolute paths, drive letters, ".." or duplicates, a bounded
    /// total size, and the launcher present. A single top folder is stripped. Returns the staged root and files.
    /// </summary>
    public static (string Root, IReadOnlyList<string> Files) ExtractVerified(string zipPath, string staging, string launcherPath, long maxBytes)
    {
        var root = Path.GetFullPath(staging);
        Directory.CreateDirectory(root);
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count > MaxEntries) throw new UpdateException(Tr("The package lists far too many files. It was refused."));
        var names = new List<(ZipArchiveEntry Entry, string[] Parts)>();
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            var parts = name.Split('/');
            if (name.StartsWith('/') || name.Contains(':') || name.Contains('\0') || Path.IsPathRooted(name) || parts.Any(part => part is ".." or "."))
                throw new UpdateException(TrF($"The package contains an unsafe path ({entry.FullName}). It was refused."));
            if (name.EndsWith('/')) continue;
            if (parts.Any(part => part.Length == 0)) throw new UpdateException(TrF($"The package contains an unsafe path ({entry.FullName}). It was refused."));
            names.Add((entry, parts));
        }
        if (names.Count == 0) throw new UpdateException(Tr("The package is empty. It was refused."));
        var strip = names.All(item => item.Parts.Length > 1) && names.Select(item => item.Parts[0]).Distinct(StringComparer.Ordinal).Count() == 1 ? 1 : 0;
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var files = new List<string>();
        long total = 0;
        foreach (var (entry, parts) in names)
        {
            var relative = string.Join('/', parts.Skip(strip));
            if (relative is ManifestName or MarkerName) throw new UpdateException(TrF($"The package contains a reserved file ({relative}). It was refused."));
            if (!seen.Add(relative)) throw new UpdateException(TrF($"The package lists {relative} twice. It was refused."));
            total += Math.Max(0, entry.Length);
            if (total > maxBytes) throw new UpdateException(Tr("The package unpacks to more than this launcher accepts. It was refused."));
            files.Add(relative);
        }
        if (!seen.Contains(launcherPath)) throw new UpdateException(TrF($"The package is missing {launcherPath}. It was refused."));
        foreach (var (entry, parts) in names)
        {
            var target = UpdatePaths.Combine(root, string.Join('/', parts.Skip(strip)));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: false);
            if (new FileInfo(target).Length != entry.Length) throw new UpdateException(Tr("The package is damaged. It was refused."));
        }
        return (root, files);
    }

    /// <summary>
    /// The new version's folder, named after the current one (0.13.0): its version swapped for the new one when the name
    /// holds it ("v1.0.0" → "v1.2.0", "game-1.0.0-windows-x64" → "game-1.2.0-windows-x64"), otherwise the name with the
    /// new version added ("My Game" → "My Game v1.2.0"), so the player still recognises it beside the old one.
    /// </summary>
    public static string FolderNameFor(string installDirectory, SemanticVersion? current, SemanticVersion next)
    {
        var name = Path.GetFileName(Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (current is not null)
        {
            var old = current.ToString();
            var at = name.LastIndexOf(old, StringComparison.OrdinalIgnoreCase);
            var digitBefore = at > 0 && char.IsDigit(name[at - 1]);
            var digitAfter = at >= 0 && at + old.Length < name.Length && char.IsDigit(name[at + old.Length]);
            if (at >= 0 && !digitBefore && !digitAfter) return name[..at] + next + name[(at + old.Length)..];
        }
        return name.Length == 0 ? "v" + next : name + " v" + next;
    }

    /// <summary>
    /// Installs a verified package beside the current install (named by <see cref="FolderNameFor"/>), runs the game's migration
    /// hook, then switches the pointer. Any failure before the switch completes removes the new folder and restores
    /// the pointer, leaving the current install exactly as it was. The user data folder is never written.
    /// </summary>
    public static UpdateInstallResult Install(IUpdatableGame game, UpdateRelease release, string verifiedZip, string workDirectory,
        UpdateInstallOptions? options = null, IProgress<UpdateProgress>? progress = null, CancellationToken cancel = default)
    {
        options ??= new();
        var source = game.UpdateSource;
        var oldDir = Path.GetFullPath(game.InstallDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var parent = Path.GetDirectoryName(oldDir) ?? throw new UpdateException(Tr("The launcher cannot update itself from a drive's root folder."));
        var previousVersion = SemanticVersion.TryParse(game.CurrentVersion, out var parsed) ? parsed : null;
        var folderName = FolderNameFor(oldDir, previousVersion, release.Version);
        var target = Path.Combine(parent, folderName);
        if (string.Equals(target, oldDir, PathComparison)) throw new UpdateException(Tr("This version is already installed here."));
        if (Directory.Exists(target) || File.Exists(target))
            throw new UpdateException(TrF($"A folder named {folderName} already exists next to this install. Rename or remove it, then try again."));
        if (!UpdatePaths.IsInside(workDirectory, parent)) throw new UpdateException("Internal error: the update work folder must sit beside the install.");
        if (UpdatePaths.IsInside(game.UpdateDataDirectory, oldDir)) throw new UpdateException(Tr("Updates need a user data folder outside the install."));

        var linkedFolders = LinkedFolders(game);

        progress?.Report(new(/*tr*/ "Unpacking", 0, 1));
        options.Step?.Invoke("unpack");
        var (staged, files) = ExtractVerified(verifiedZip, Path.Combine(workDirectory, "extract"), source.LauncherPath, source.MaxDownloadBytes);
        File.WriteAllText(Path.Combine(staged, ManifestName), JsonSerializer.Serialize(new PackageManifest(release.Version.ToString(), files.ToList()), Json), new UTF8Encoding(false));
        cancel.ThrowIfCancellationRequested();

        var pointerPath = Path.Combine(parent, PointerName);
        byte[]? previousPointer = File.Exists(pointerPath) ? File.ReadAllBytes(pointerPath) : null;
        var created = false;
        var pointerWritten = false;
        UpdateMigrationContext context;
        try
        {
            options.Step?.Invoke("switch-folder");
            Directory.Move(staged, target);   // same volume: the whole folder appears at once
            created = true;
            progress?.Report(new(/*tr*/ "Carrying your files", 0, 1));
            context = new UpdateMigrationContext(oldDir, target, previousVersion, release.Version, Path.GetFullPath(game.UpdateDataDirectory), files, options.Step)
            {
                LinkedFolders = linkedFolders, Link = options.Link ?? HardLinks.TryCreate, Cancel = cancel,
                Progress = (done, total) => progress?.Report(new("Carrying your files", done, total)),
            };
            if (game.CarryPlayerFiles) context.CarryPlayerFiles();
            game.MigrateInstall(context);
            cancel.ThrowIfCancellationRequested();
            options.Step?.Invoke("marker");
            File.WriteAllText(Path.Combine(target, MarkerName),
                JsonSerializer.Serialize(new Marker(oldDir, previousVersion?.ToString() ?? "", release.Version.ToString()), Json), new UTF8Encoding(false));
            options.Step?.Invoke("pointer");
            var pointer = new Pointer(release.Version.ToString(), folderName, folderName + "/" + source.LauncherPath);
            var temporary = pointerPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(pointer, Json), new UTF8Encoding(false));
            pointerWritten = true;
            File.Move(temporary, pointerPath, overwrite: true);   // atomic replace on the same volume
            options.Step?.Invoke("switched");
            progress?.Report(new(/*tr*/ "Installed", 1, 1));
        }
        catch (Exception error)
        {
            var problems = new List<string>();
            if (pointerWritten)
            {
                try
                {
                    if (previousPointer is null) { if (File.Exists(pointerPath)) File.Delete(pointerPath); }
                    else File.WriteAllBytes(pointerPath, previousPointer);
                }
                catch (Exception undo) { problems.Add(TrF($"restore {pointerPath} ({undo.Message})")); }
                foreach (var leftover in Directory.EnumerateFiles(parent, PointerName + ".*.tmp")) TryDelete(leftover);
            }
            if (created)
            {
                try { DeleteTree(target); }
                catch (Exception undo) { problems.Add(TrF($"remove {target} by hand ({undo.Message})")); }
            }
            if (error is OperationCanceledException && problems.Count == 0) throw;
            var why = error is UpdateException ? error.Message : error.Message.TrimEnd('.') + ".";
            throw new UpdateException(problems.Count == 0
                ? TrF($"The update could not be installed: {why} Your current version was left exactly as it was.")
                : TrF($"The update failed ({why}) and could not be fully undone: {string.Join("; ", problems)}."), error);
        }

        var warnings = new List<string>();
        var shortcuts = new List<string>();
        try { shortcuts.AddRange(Shortcuts.Retarget(oldDir, target, options.ShortcutDirectories ?? Shortcuts.DefaultDirectories())); }
        catch (Exception error) { warnings.Add(TrF($"Shortcuts could not be updated: {error.Message}")); }
        return new(release.Version, oldDir, target, UpdatePaths.Combine(target, source.LauncherPath), context.Carried.ToList(), shortcuts, warnings);
    }

    /// <summary>Holds the update lock, downloads and verifies into a work folder beside the install, installs, and always removes the work folder.</summary>
    public static async Task<UpdateInstallResult> DownloadAndInstallAsync(IUpdatableGame game, UpdateRelease release, UpdateClient client,
        IProgress<UpdateProgress>? progress = null, UpdateInstallOptions? options = null, CancellationToken cancel = default)
    {
        var oldDir = Path.GetFullPath(game.InstallDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var parent = Path.GetDirectoryName(oldDir) ?? throw new UpdateException(Tr("The launcher cannot update itself from a drive's root folder."));
        FileStream gate;
        try { gate = new FileStream(Path.Combine(parent, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (UnauthorizedAccessException) { throw new UpdateException(TrF($"The launcher cannot write to {parent}. Move the game folder somewhere you own to use updates. Administrator rights are never needed.")); }
        catch (IOException) { throw new UpdateException(Tr("Another update is already running.")); }
        var work = Path.Combine(parent, WorkPrefix + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(work);
            var zip = Path.Combine(work, "package.zip");
            await client.DownloadVerifiedAsync(release, zip, progress, cancel).ConfigureAwait(false);
            return await Task.Run(() => Install(game, release, zip, work, options, progress, cancel), cancel).ConfigureAwait(false);
        }
        finally
        {
            try { DeleteTree(work); } catch (Exception) { /* a hidden leftover beside the install; harmless */ }
            gate.Dispose();
        }
    }

    /// <summary>
    /// Run by the new version on its first start: reads and removes the marker the installer left. The previous
    /// version's folder is kept as a fallback; it is never deleted automatically.
    /// </summary>
    public static UpdateFinish? FinishPending(string installDirectory)
    {
        var markerPath = Path.Combine(Path.GetFullPath(installDirectory), MarkerName);
        if (!File.Exists(markerPath)) return null;
        Marker? marker = null;
        try { marker = JsonSerializer.Deserialize<Marker>(File.ReadAllText(markerPath), Json); }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { }
        TryDelete(markerPath);
        if (marker is null || string.IsNullOrWhiteSpace(marker.From)) return null;
        return new(marker.Version, marker.FromVersion, marker.From, Directory.Exists(marker.From));
    }

    internal static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    /// <summary>Deletes a tree without following links out of it.</summary>
    internal static void DeleteTree(string path)
    {
        var root = new DirectoryInfo(path);
        if (!root.Exists) return;
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0) { root.Delete(false); return; }
        foreach (var entry in root.EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo sub)
            {
                if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) sub.Delete(false); else DeleteTree(sub.FullName);
            }
            else
            {
                if ((entry.Attributes & FileAttributes.ReadOnly) != 0) entry.Attributes &= ~FileAttributes.ReadOnly;
                entry.Delete();
            }
        }
        root.Delete(false);
    }
}
