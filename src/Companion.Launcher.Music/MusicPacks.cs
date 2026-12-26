using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Companion.Launcher.Core;

namespace Companion.Launcher.Music;

/// <summary>One track the game can play from a pack: its MSU-1 number and where it plays.</summary>
public sealed record MusicTrack(int Number, string Title, string Scene = "");

/// <summary>A pack someone published. The launcher opens <see cref="Page"/> in the browser; it never downloads.
/// <see cref="Size"/> and <see cref="Sha256"/> describe the file the page offers, so an import can say which pack it is.</summary>
public sealed record KnownMusicPack(string Id, string Title, string Author, Uri Page, long? Size = null, string? Sha256 = null, string Notes = "");

/// <summary>A game whose runtime plays MSU-1 tracks. Options in a section named "Music" (for example
/// "Use original music") move to the Music page.</summary>
public interface IMusicPackGame
{
    /// <summary>Every track the game asks for, by MSU-1 number.</summary>
    IReadOnlyList<MusicTrack> Tracks { get; }
    /// <summary>The folder the runtime reads tracks from. The importer owns it: an import replaces it whole.</summary>
    string MusicDirectory(ProfileDescriptor profile);
    /// <summary>The file name the runtime opens for a track, such as "game-12.pcm".</summary>
    string TrackFileName(int number);
    /// <summary>Packs the game's authors know of. Empty when none exist yet.</summary>
    IReadOnlyList<KnownMusicPack> KnownPacks => Array.Empty<KnownMusicPack>();
}

/// <summary>What the music folder holds now, or what an import put there.</summary>
public sealed record MusicPackStatus(
    bool Installed, string? Source, string? KnownPackId, DateTimeOffset? Imported,
    IReadOnlyList<int> Found, IReadOnlyList<MusicTrack> Missing, IReadOnlyList<string> Ignored)
{
    /// <summary>One plain sentence for the player.</summary>
    public string Summary(int total) => !Installed
        ? Tr("No music pack. The game plays its original music.")
        : Missing.Count == 0
            ? TrF($"All {total} tracks are here.")
            : Missing.Count == 1 ? TrF($"{Found.Count} of {total} tracks are here. The other track plays the original music.")
            : TrF($"{Found.Count} of {total} tracks are here. The other {Missing.Count} play the original music.");
}

/// <summary>Imports MSU-1 packs (.pcm tracks) from a ZIP or a folder into the game's music folder.</summary>
public static class MusicPackImporter
{
    /// <summary>Written beside the tracks; describes the import.</summary>
    public const string ManifestName = "music-pack.json";
    /// <summary>Largest single track accepted (a long CD-quality track is about 50 MB).</summary>
    public const long MaximumTrackBytes = 512L * 1024 * 1024;

    sealed record Candidate(string Name, string Stem, int Number, long Length, Func<Stream> Open);

    /// <summary>What a source holds, before anything is written.</summary>
    public sealed record Scan(IReadOnlyDictionary<int, string> Tracks, IReadOnlyList<string> Ignored, string? KnownPackId);

    /// <summary>Reads the music folder.</summary>
    public static MusicPackStatus Read(IMusicPackGame game, ProfileDescriptor profile)
    {
        var directory = game.MusicDirectory(profile);
        var found = game.Tracks.Where(track => File.Exists(Path.Combine(directory, game.TrackFileName(track.Number)))).Select(track => track.Number).ToList();
        string? source = null, known = null;
        DateTimeOffset? imported = null;
        var ignored = new List<string>();
        var manifest = Path.Combine(directory, ManifestName);
        if (File.Exists(manifest))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
                var root = document.RootElement;
                if (root.TryGetProperty("source", out var s)) source = s.GetString();
                if (root.TryGetProperty("knownPack", out var k) && k.ValueKind == JsonValueKind.String) known = k.GetString();
                if (root.TryGetProperty("imported", out var i) && i.TryGetDateTimeOffset(out var when)) imported = when;
                if (root.TryGetProperty("ignored", out var g) && g.ValueKind == JsonValueKind.Array) ignored.AddRange(g.EnumerateArray().Select(x => x.GetString() ?? ""));
            }
            catch (JsonException) { }
        }
        var missing = game.Tracks.Where(track => !found.Contains(track.Number)).ToList();
        return new MusicPackStatus(found.Count > 0, source, known, imported, found, missing, ignored);
    }

    /// <summary>Lists what <paramref name="source"/> (a .zip file or a folder) would import. Throws InvalidDataException for
    /// a source with no usable track.</summary>
    public static Scan Inspect(IMusicPackGame game, string source)
    {
        var (candidates, ignored, dispose) = Collect(game, source);
        try { return new Scan(Choose(candidates, ignored).ToDictionary(pair => pair.Key, pair => pair.Value.Name), ignored, Recognise(game, source)); }
        finally { dispose(); }
    }

    /// <summary>Imports <paramref name="source"/> (a .zip file or a folder). The music folder is replaced only when every
    /// chosen track was copied and checked; on failure or cancellation the previous pack stays as it was.</summary>
    public static async Task<MusicPackStatus> ImportAsync(IMusicPackGame game, ProfileDescriptor profile, string source,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        progress?.Report(new OperationProgress(Tr("Reading the music pack…"), 0));
        var (candidates, ignored, dispose) = Collect(game, source);
        try
        {
            var chosen = Choose(candidates, ignored);
            var target = Path.GetFullPath(game.MusicDirectory(profile));
            var parent = Path.GetDirectoryName(target) ?? throw new IOException(Tr("The music folder has no parent folder."));
            Directory.CreateDirectory(parent);
            var staging = Path.Combine(parent, "." + Path.GetFileName(target) + ".import-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(staging);
            try
            {
                var done = 0;
                foreach (var (number, candidate) in chosen.OrderBy(pair => pair.Key))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new OperationProgress(TrF($"Copying track {number} ({candidate.Name})"), (double)done / chosen.Count));
                    var destination = Path.Combine(staging, game.TrackFileName(number));
                    await using (var input = candidate.Open())
                    await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                        await CopyLimitedAsync(input, output, MaximumTrackBytes, cancellationToken);
                    if (new FileInfo(destination).Length != candidate.Length) throw new InvalidDataException(TrF($"{candidate.Name} could not be read completely."));
                    done++;
                }
                var known = Recognise(game, source);
                var manifest = new
                {
                    source = Path.GetFileName(Path.TrimEndingDirectorySeparator(source)),
                    knownPack = known,
                    imported = DateTimeOffset.Now,
                    tracks = chosen.Keys.OrderBy(n => n).ToArray(),
                    ignored,
                };
                await File.WriteAllBytesAsync(Path.Combine(staging, ManifestName), JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Swap(staging, target);
                staging = "";
            }
            finally { if (staging.Length > 0) TryDelete(staging); }
            progress?.Report(new OperationProgress(Tr("Music pack imported."), 1));
            return Read(game, profile);
        }
        finally { dispose(); }
    }

    /// <summary>Removes the imported pack; the game plays its original music.</summary>
    public static void Remove(IMusicPackGame game, ProfileDescriptor profile)
    {
        var target = Path.GetFullPath(game.MusicDirectory(profile));
        if (!Directory.Exists(target)) return;
        var parent = Path.GetDirectoryName(target)!;
        var old = Path.Combine(parent, "." + Path.GetFileName(target) + ".removed-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.Move(target, old);
        TryDelete(old);
    }

    /// <summary>The track number a file name gives, or null. "pack-12.pcm", "track12.pcm" and "12 - Title.pcm" all give 12:
    /// a number at the end of the name wins, then one at the start.</summary>
    public static int? TrackNumber(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var end = Regex.Match(stem, @"(\d{1,4})\s*$");
        if (end.Success) return int.Parse(end.Groups[1].Value);
        var start = Regex.Match(stem, @"^\s*(\d{1,4})(?!\d)");
        return start.Success ? int.Parse(start.Groups[1].Value) : null;
    }

    static (List<Candidate>, List<string>, Action) Collect(IMusicPackGame game, string source)
    {
        var candidates = new List<Candidate>();
        var ignored = new List<string>();
        var known = game.Tracks.Select(track => track.Number).ToHashSet();
        void Consider(string name, long length, Func<Stream> open, Func<byte[]> head)
        {
            var file = Path.GetFileName(name);
            if (!file.EndsWith(".pcm", StringComparison.OrdinalIgnoreCase))
            {
                if (file.Length > 0 && !file.StartsWith('.')) ignored.Add(TrF($"{file}: not a music track (the game needs no patch, ROM or .msu file)"));
                return;
            }
            if (TrackNumber(file) is not { } number) { ignored.Add(TrF($"{file}: no track number in its name")); return; }
            if (!known.Contains(number)) { ignored.Add(TrF($"{file}: track {number} is not one this game plays")); return; }
            if (length < 8 || length > MaximumTrackBytes) { ignored.Add(TrF($"{file}: not a valid MSU-1 track (size)")); return; }
            var bytes = head();
            if (bytes.Length < 4 || bytes[0] != 'M' || bytes[1] != 'S' || bytes[2] != 'U' || bytes[3] != '1') { ignored.Add(TrF($"{file}: not an MSU-1 track (no MSU1 header)")); return; }
            candidates.Add(new Candidate(file, Regex.Replace(Path.GetFileNameWithoutExtension(file), @"\d+", "#"), number, length, open));
        }

        if (Directory.Exists(source))
        {
            var root = Path.GetFullPath(source);
            foreach (var path in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }))
            {
                var length = new FileInfo(path).Length;
                Consider(Path.GetRelativePath(root, path), length, () => File.OpenRead(path), () => ReadHead(File.OpenRead(path)));
            }
            return (candidates, ignored, () => { });
        }
        if (!File.Exists(source)) throw new FileNotFoundException(Tr("That file or folder does not exist."), source);
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(source); }
        catch (InvalidDataException) { throw new InvalidDataException(Tr("That file is not a ZIP archive. Choose the pack's .zip, or the folder you extracted it to.")); }
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) continue;
            var e = entry;
            Consider(entry.FullName, entry.Length, () => e.Open(), () => ReadHead(e.Open()));
        }
        return (candidates, ignored, zip.Dispose);
    }

    static byte[] ReadHead(Stream stream)
    {
        using (stream)
        {
            var buffer = new byte[8];
            var read = 0;
            while (read < buffer.Length) { var n = stream.Read(buffer, read, buffer.Length - read); if (n == 0) break; read += n; }
            return buffer[..read];
        }
    }

    /// <summary>One file per track. When two files claim a track, the one named like most of the pack wins (packs often
    /// ship alternates beside the main set); a tie is reported and neither is taken.</summary>
    static Dictionary<int, Candidate> Choose(List<Candidate> candidates, List<string> ignored)
    {
        if (candidates.Count == 0)
            throw new InvalidDataException(Tr("No music tracks were found. An MSU-1 pack has .pcm files with a track number in each name."));
        var usual = candidates.GroupBy(c => c.Stem, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).First().Key;
        var chosen = new Dictionary<int, Candidate>();
        foreach (var group in candidates.GroupBy(c => c.Number))
        {
            var list = group.ToList();
            if (list.Count == 1) { chosen[group.Key] = list[0]; continue; }
            var main = list.Where(c => string.Equals(c.Stem, usual, StringComparison.OrdinalIgnoreCase)).ToList();
            if (main.Count == 1)
            {
                chosen[group.Key] = main[0];
                ignored.AddRange(list.Where(c => c != main[0]).Select(c => TrF($"{c.Name}: another version of track {group.Key}; {main[0].Name} was used")));
            }
            else ignored.AddRange(list.Select(c => TrF($"{c.Name}: track {group.Key} appears more than once, so neither copy was used")));
        }
        if (chosen.Count == 0) throw new InvalidDataException(Tr("Every track in this pack appears more than once, so none could be chosen."));
        return chosen;
    }

    static string? Recognise(IMusicPackGame game, string source)
    {
        if (!File.Exists(source)) return null;
        var length = new FileInfo(source).Length;
        var candidates = game.KnownPacks.Where(p => p.Sha256 is { Length: > 0 } && (p.Size is null || p.Size == length)).ToList();
        if (candidates.Count == 0) return null;
        using var stream = File.OpenRead(source);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        return candidates.FirstOrDefault(p => string.Equals(p.Sha256, hash, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    static async Task CopyLimitedAsync(Stream input, Stream output, long limit, CancellationToken cancellationToken)
    {
        var buffer = new byte[1 << 16];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > limit) throw new InvalidDataException(Tr("A track is larger than any MSU-1 track should be."));
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    static void Swap(string staging, string target)
    {
        if (!Directory.Exists(target)) { Directory.Move(staging, target); return; }
        var parent = Path.GetDirectoryName(target)!;
        var old = Path.Combine(parent, "." + Path.GetFileName(target) + ".previous-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.Move(target, old);
        try { Directory.Move(staging, target); }
        catch { Directory.Move(old, target); throw; }
        TryDelete(old);
    }

    static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
