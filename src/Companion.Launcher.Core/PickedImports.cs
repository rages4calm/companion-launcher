namespace Companion.Launcher.Core;

/// <summary>A copy could not be made; the message is written for the player.</summary>
public sealed class PickedImportException : IOException
{
    public PickedImportException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>One file inside a picked folder: its path relative to that folder (forward slashes) and how to read it.</summary>
public sealed record PickedFolderFile(string RelativePath, Func<CancellationToken, Task<Stream>> Open);

/// <summary>
/// 0.17.0: copies of files and folders the system picker hands over without a local path (Android's
/// <c>content://</c> documents). Each copy lives in its own folder under an app-private import root, keeps the
/// original name, and is built under a <c>.partial</c> name first, so a failed or cancelled copy never looks finished.
/// <see cref="Prune"/> removes copies no setting points at any more, and never one that is still in use.
/// </summary>
public static class PickedImports
{
    public const long DefaultMaximumFileBytes = 2L * 1024 * 1024 * 1024;
    public const long DefaultMaximumFolderBytes = 4L * 1024 * 1024 * 1024;
    public const int MaximumFolderFiles = 10_000;
    const string PartialSuffix = ".partial";

    /// <summary>Copies one picked file and returns the copy's full path: <c>root/&lt;id&gt;/&lt;original name&gt;</c>.</summary>
    public static async Task<string> ImportFileAsync(Func<CancellationToken, Task<Stream>> open, string name, string importRoot,
        long maximumBytes = DefaultMaximumFileBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(open);
        var safeName = SafeName(name, "picked-file");
        var (staging, final) = NewSlot(importRoot);
        try
        {
            await CopyAsync(open, Path.Combine(staging, safeName), safeName, maximumBytes, new long[1], cancellationToken);
            Directory.Move(staging, final);
            return Path.Combine(final, safeName);
        }
        catch (Exception error) { Discard(staging); throw Explain(error, safeName); }
    }

    /// <summary>Copies a picked folder's files and returns the copy's folder: <c>root/&lt;id&gt;/&lt;folder name&gt;</c>.</summary>
    public static async Task<string> ImportFolderAsync(IAsyncEnumerable<PickedFolderFile> files, string folderName, string importRoot,
        long maximumTotalBytes = DefaultMaximumFolderBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        var safeFolder = SafeName(folderName, "picked-folder");
        var (staging, final) = NewSlot(importRoot);
        var current = safeFolder;
        try
        {
            var target = Path.Combine(staging, safeFolder);
            Directory.CreateDirectory(target);
            var total = new long[1];
            var count = 0;
            await foreach (var file in files.WithCancellation(cancellationToken))
            {
                if (++count > MaximumFolderFiles) throw new PickedImportException(TrF($"That folder has more than {MaximumFolderFiles:N0} files. Choose the folder that holds only what you need."));
                var parts = file.RelativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || parts.Any(part => part is "." or "..")) throw new PickedImportException(TrF($"That folder holds a file with an unusable name: {file.RelativePath}"));
                current = string.Join('/', parts);
                var destination = Path.Combine(new[] { target }.Concat(parts.Select(part => SafeName(part, "file"))).ToArray());
                await CopyAsync(file.Open, destination, current, maximumTotalBytes, total, cancellationToken);
            }
            if (count == 0) throw new PickedImportException(Tr("That folder is empty, or this device would not list its files."));
            Directory.Move(staging, final);
            return Path.Combine(final, safeFolder);
        }
        catch (Exception error) { Discard(staging); throw Explain(error, current); }
    }

    /// <summary>The import slot (<c>root/&lt;id&gt;</c>) that holds <paramref name="importedPath"/>, or null when it is not an import.</summary>
    public static string? SlotOf(string importedPath, string importRoot)
    {
        var root = Path.GetFullPath(importRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string full;
        try { full = Path.GetFullPath(importedPath); } catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, PathComparison)) return null;
        var first = full[(root.Length + 1)..].Split(Path.DirectorySeparatorChar)[0];
        return first.Length == 0 ? null : Path.Combine(root, first);
    }

    /// <summary>Deletes one import (the whole slot that holds <paramref name="importedPath"/>). Paths outside the root are left alone.</summary>
    public static void Delete(string importedPath, string importRoot)
    {
        if (SlotOf(importedPath, importRoot) is { } slot) Discard(slot);
    }

    /// <summary>
    /// Deletes every import, and every unfinished copy, that none of <paramref name="pathsInUse"/> points into.
    /// Returns how many were removed. Anything that is not a folder under the root is left alone.
    /// </summary>
    public static int Prune(string importRoot, IEnumerable<string> pathsInUse)
    {
        if (!Directory.Exists(importRoot)) return 0;
        var used = new HashSet<string>(pathsInUse.Select(path => SlotOf(path, importRoot)).OfType<string>(), OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var removed = 0;
        foreach (var slot in Directory.EnumerateDirectories(importRoot))
        {
            if (used.Contains(Path.GetFullPath(slot))) continue;
            Discard(slot);
            if (!Directory.Exists(slot)) removed++;
        }
        return removed;
    }

    /// <summary>A file name that is safe on every platform, keeping the original wherever it can.</summary>
    public static string SafeName(string? name, string fallback)
    {
        var text = Path.GetFileName((name ?? "").Replace('\\', '/').TrimEnd('/')).Trim();
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '|', '?', '*', '/', '\\' }).ToHashSet();
        var cleaned = new string(text.Select(character => invalid.Contains(character) || char.IsControl(character) ? '_' : character).ToArray()).Trim(' ', '.');
        if (cleaned.Length == 0) cleaned = fallback;
        if (cleaned.EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase)) cleaned += "_";
        return cleaned.Length > 120 ? cleaned[..80] + cleaned[^40..] : cleaned;
    }

    static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    static (string Staging, string Final) NewSlot(string importRoot)
    {
        if (string.IsNullOrWhiteSpace(importRoot) || !Path.IsPathFullyQualified(importRoot)) throw new ArgumentException("The import folder must be a full path.", nameof(importRoot));
        var id = DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        var final = Path.Combine(Path.GetFullPath(importRoot), id);
        var staging = final + PartialSuffix;
        Directory.CreateDirectory(staging);
        return (staging, final);
    }

    static async Task CopyAsync(Func<CancellationToken, Task<Stream>> open, string destination, string label, long maximum, long[] total, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var source = await open(cancellationToken) ?? throw new PickedImportException(TrF($"This device would not open {label}."));
        await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total[0] += read;
            if (total[0] > maximum) throw new PickedImportException(TrF($"{label} is larger than {maximum / (1024 * 1024):N0} MB, so it was not copied."));
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    static Exception Explain(Exception error, string label) => error switch
    {
        PickedImportException or OperationCanceledException => error,
        UnauthorizedAccessException => new PickedImportException(TrF($"This device did not allow reading {label}. Choose it again, or copy it somewhere else first."), error),
        IOException => new PickedImportException(TrF($"Copying {label} failed: {error.Message}"), error),
        _ => error,
    };

    static void Discard(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
