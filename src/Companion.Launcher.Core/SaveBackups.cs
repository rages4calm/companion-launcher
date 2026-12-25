using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Companion.Launcher.Core;

public sealed record SaveBackupEntry(string Path, string Name, DateTimeOffset Created, bool Automatic, long Size, int FileCount);

/// <summary>
/// Zip snapshots of a game's save files. Restoring first takes a fresh snapshot of the current saves, then replaces
/// only the files recorded in the backup; nothing else in the save folders is deleted.
/// </summary>
public static class SaveBackups
{
    private const string ManifestName = "companion-save-manifest.json";
    private const long MaximumTotalBytes = 512L * 1024 * 1024;

    public static SaveBackupEntry? Create(IReadOnlyList<string> sources, string backupDirectory, bool automatic, int keepAutomatic = 10, DateTimeOffset? now = null)
    {
        var files = Collect(sources);
        if (files.Count == 0) return null;
        if (files.Sum(file => file.Info.Length) > MaximumTotalBytes) throw new IOException("The save files are too large to back up automatically.");
        Directory.CreateDirectory(backupDirectory);
        var stamp = (now ?? DateTimeOffset.Now).ToString("yyyyMMdd-HHmmss-fff");
        var name = (automatic ? "auto-" : "manual-") + stamp + ".zip";
        var target = Path.Combine(backupDirectory, name);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var manifest = new List<object>();
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                foreach (var (place, info, relative) in files)
                {
                    var entryName = $"{manifest.Count:000}/{(relative.Length == 0 ? info.Name : relative)}";
                    archive.CreateEntryFromFile(info.FullName, entryName, CompressionLevel.Optimal);
                    using var stream = info.OpenRead();
                    manifest.Add(new { entry = entryName, source = info.FullName, place, path = relative, sha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant(), size = info.Length });
                }
                using var writer = new StreamWriter(archive.CreateEntry(ManifestName).Open());
                writer.Write(JsonSerializer.Serialize(new { schemaVersion = 1, automatic, created = (now ?? DateTimeOffset.Now).ToString("O"), places = sources.Count, files = manifest }));
            }
            File.Move(temporary, target);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        if (automatic) Prune(backupDirectory, keepAutomatic);
        return List(backupDirectory).First(entry => entry.Name == name);
    }

    public static IReadOnlyList<SaveBackupEntry> List(string backupDirectory)
    {
        if (!Directory.Exists(backupDirectory)) return Array.Empty<SaveBackupEntry>();
        var result = new List<SaveBackupEntry>();
        foreach (var path in Directory.EnumerateFiles(backupDirectory, "*.zip"))
        {
            try
            {
                using var archive = ZipFile.OpenRead(path);
                var manifest = archive.GetEntry(ManifestName);
                if (manifest is null) continue;
                using var document = JsonDocument.Parse(manifest.Open());
                var created = DateTimeOffset.Parse(document.RootElement.GetProperty("created").GetString()!);
                result.Add(new(path, Path.GetFileName(path), created, document.RootElement.GetProperty("automatic").GetBoolean(),
                    new FileInfo(path).Length, document.RootElement.GetProperty("files").GetArrayLength()));
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or IOException or KeyNotFoundException or FormatException) { }
        }
        return result.OrderByDescending(entry => entry.Created).ToArray();
    }

    /// <summary>
    /// Restores the files recorded in a backup after snapshotting the current saves. They go back to their original paths,
    /// or, when the game was moved or the backup comes from another PC, to the same places in the current save locations.
    /// When a file cannot be replaced, those already replaced are put back and the error is thrown.
    /// </summary>
    public static SaveBackupEntry? Restore(SaveBackupEntry backup, IReadOnlyList<string> sources, string backupDirectory)
    {
        var allowedRoots = sources.Select(source => Path.GetFullPath(source)).ToArray();
        using var archive = ZipFile.OpenRead(backup.Path);
        using var document = JsonDocument.Parse(archive.GetEntry(ManifestName)?.Open() ?? throw new InvalidDataException("This backup has no manifest."));
        var plan = new List<(ZipArchiveEntry Entry, string Target, string Sha)>();
        foreach (var file in document.RootElement.GetProperty("files").EnumerateArray())
        {
            var target = Path.GetFullPath(file.GetProperty("source").GetString()!);
            if (!allowedRoots.Any(root => target == root || Inside(target, root)))
                target = MovedTarget(document.RootElement, file, allowedRoots) ?? throw new InvalidDataException("This backup names a file outside the game's save locations.");
            var entry = archive.GetEntry(file.GetProperty("entry").GetString()!) ?? throw new InvalidDataException("This backup is incomplete.");
            plan.Add((entry, target, file.GetProperty("sha256").GetString()!));
        }
        foreach (var (entry, _, sha) in plan)
        {
            using var stream = entry.Open();
            if (Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant() != sha) throw new InvalidDataException("This backup is damaged; nothing was restored.");
        }
        var safety = Create(sources, backupDirectory, automatic: false);
        var replaced = new List<(string Target, string? Old)>();
        try
        {
            foreach (var (entry, target, _) in plan)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var old = File.Exists(target) ? target + "." + Guid.NewGuid().ToString("N") + ".tmp" : null;
                try
                {
                    entry.ExtractToFile(temporary);
                    if (old is not null) { File.Move(target, old); replaced.Add((target, old)); }
                    File.Move(temporary, target);
                    if (old is null) replaced.Add((target, null));
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }
        catch
        {
            // One file could not be replaced (open in another program, …): all or nothing, never a mix of old and new saves.
            // Newest first: a file listed twice (a folder and a file in it) was replaced twice, and its first copy is the player's.
            foreach (var (target, old) in Enumerable.Reverse(replaced))
                try { if (old is null) File.Delete(target); else File.Move(old, target, overwrite: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }   // still put the others back
            throw;
        }
        foreach (var old in replaced.Select(file => file.Old).OfType<string>())
            try { File.SetAttributes(old, FileAttributes.Normal); File.Delete(old); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }   // restored all the same
        return safety;
    }

    private static bool Inside(string path, string root) =>
        path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where a file recorded outside the current save locations belongs now, or null when the backup does not say or names
    /// a path outside them. "place" is the save location it came from, "path" the file in it (empty: the location is a file).
    /// </summary>
    private static string? MovedTarget(JsonElement manifest, JsonElement file, string[] roots)
    {
        if (!file.TryGetProperty("place", out var place)) return OlderTarget(manifest, file, roots);
        if (!place.TryGetInt32(out var index) || index < 0 || index >= roots.Length || !file.TryGetProperty("path", out var path) ||
            !manifest.TryGetProperty("places", out var places) || places.GetInt32() != roots.Length) return null;
        var root = roots[index];
        var target = Path.GetFullPath(Path.Combine(root, path.GetString()!));
        if (target == root) return Directory.Exists(root) ? null : root;
        return Inside(target, root) && !File.Exists(root) ? target : null;
    }

    /// <summary>
    /// Backups made up to 0.20.0 record only full paths. With one save folder that is enough: every file must come from
    /// one old folder of the same name, which its path gives once the part in the entry name is taken off.
    /// </summary>
    private static string? OlderTarget(JsonElement manifest, JsonElement file, string[] roots)
    {
        static (string Folder, string Path)? Split(JsonElement file)
        {
            var source = file.GetProperty("source").GetString()!.Replace('\\', '/');
            var entry = file.GetProperty("entry").GetString()!;
            var path = entry[(entry.IndexOf('/') + 1)..];
            return source.EndsWith("/" + path, StringComparison.Ordinal) ? (source[..^(path.Length + 1)], path) : null;
        }
        if (roots.Length != 1 || Split(file) is not { } old) return null;
        if (!string.Equals(old.Folder[(old.Folder.LastIndexOf('/') + 1)..], Path.GetFileName(roots[0].TrimEnd(Path.DirectorySeparatorChar)), StringComparison.OrdinalIgnoreCase)) return null;
        if (manifest.GetProperty("files").EnumerateArray().Any(other => Split(other)?.Folder != old.Folder)) return null;
        var target = Path.GetFullPath(Path.Combine(roots[0], old.Path));
        return Inside(target, roots[0]) ? target : null;
    }

    /// <summary>
    /// 0.17.0: adds a backup the player brought back (one exported earlier, perhaps from before a reinstall) to the
    /// backup folder, after checking it is a complete, undamaged save backup. It is then restored like any other.
    /// </summary>
    public static SaveBackupEntry Import(string zipPath, string backupDirectory, DateTimeOffset? now = null)
    {
        if (new FileInfo(zipPath).Length > MaximumTotalBytes) throw new InvalidDataException("That file is too large to be a save backup.");
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            using var document = JsonDocument.Parse(archive.GetEntry(ManifestName)?.Open() ?? throw new InvalidDataException("That file is not a save backup from this launcher."));
            DateTimeOffset.Parse(document.RootElement.GetProperty("created").GetString()!);
            document.RootElement.GetProperty("automatic").GetBoolean();
            foreach (var file in document.RootElement.GetProperty("files").EnumerateArray())
            {
                var entry = archive.GetEntry(file.GetProperty("entry").GetString()!) ?? throw new InvalidDataException("That save backup is incomplete.");
                using var stream = entry.Open();
                if (Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant() != file.GetProperty("sha256").GetString())
                    throw new InvalidDataException("That save backup is damaged.");
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        { throw new InvalidDataException("That file is not a save backup from this launcher.", error); }
        Directory.CreateDirectory(backupDirectory);
        var name = "imported-" + (now ?? DateTimeOffset.Now).ToString("yyyyMMdd-HHmmss-fff") + ".zip";
        var target = Path.Combine(backupDirectory, name);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.Copy(zipPath, temporary); File.Move(temporary, target); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return List(backupDirectory).First(entry => entry.Name == name);
    }

    /// <summary>A file name for exporting a backup: the game's id plus the backup's date.</summary>
    public static string ExportName(string gameId, SaveBackupEntry backup) =>
        PickedImports.SafeName(gameId, "game") + "-saves-" + backup.Created.ToString("yyyy-MM-dd-HHmm") + ".zip";

    private static void Prune(string directory, int keep)
    {
        // Imported backups are the player's own copies: never pruned with the automatic ones.
        foreach (var old in List(directory).Where(entry => entry.Automatic && !entry.Name.StartsWith("imported-", StringComparison.Ordinal)).Skip(Math.Max(1, keep))) File.Delete(old.Path);
    }

    /// <summary>Every save file, with the position of its save location in <paramref name="sources"/> and its path in it (empty when the location is the file).</summary>
    private static List<(int Place, FileInfo Info, string Relative)> Collect(IReadOnlyList<string> sources)
    {
        var files = new List<(int, FileInfo, string)>();
        for (var place = 0; place < sources.Count; place++)
        {
            var source = Path.GetFullPath(sources[place]);
            if (File.Exists(source)) files.Add((place, new FileInfo(source), ""));
            else if (Directory.Exists(source))
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                    if (!file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
                        files.Add((place, new FileInfo(file), Path.GetRelativePath(source, file).Replace('\\', '/')));
        }
        return files;
    }
}
