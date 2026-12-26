using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Companion.Launcher.Core;

/// <summary>
/// One track of a disc image: its part of a file. <paramref name="Offset"/> and <paramref name="Length"/> cover the whole
/// track inside <paramref name="FilePath"/>; a track in its own file has offset 0 and the file's length.
/// </summary>
public sealed record DiscTrack(int Number, string Mode, string FilePath, long Offset, long Length)
{
    public bool IsData => !Mode.Equals("AUDIO", StringComparison.OrdinalIgnoreCase);
}

public enum DiscFileKind { Cue, Image, Chd }

/// <summary>A problem with a disc image, in words for the player.</summary>
public sealed class DiscImageException(string message) : IOException(message);

/// <summary>
/// A player's disc image, found from any of its files (0.21.0): a .cue gives its tracks, a .bin finds the .cue that names
/// it, an image without a .cue is one data track, a .chd is only described by its header. Nothing is changed or copied.
/// </summary>
public sealed class DiscImage
{
    public const int RawSector = 2352;
    private const int MaximumCueBytes = 256 * 1024;

    public DiscFileKind Kind { get; }
    /// <summary>What to give the game: the .cue when there is one, else the file itself.</summary>
    public string Path { get; }
    public IReadOnlyList<DiscTrack> Tracks { get; }
    public ChdInfo? Chd { get; }
    /// <summary>The first data track, or null.</summary>
    public DiscTrack? DataTrack => Tracks.FirstOrDefault(track => track.IsData);

    private DiscImage(DiscFileKind kind, string path, IReadOnlyList<DiscTrack> tracks, ChdInfo? chd = null) { Kind = kind; Path = path; Tracks = tracks; Chd = chd; }

    /// <exception cref="DiscImageException">Something is missing or not a disc image; the message is for the player.</exception>
    public static DiscImage Open(string path)
    {
        path = LauncherPaths.ResolveUserPath(path);
        var name = System.IO.Path.GetFileName(path);
        try
        {
            if (Directory.Exists(path)) throw new DiscImageException(Tr("This is a folder. Open it and choose the .cue file inside."));
            if (!File.Exists(path)) throw new DiscImageException(TrF($"{name} was not found."));
            var start = Head(path, 16);
            if (RomIdentity.ArchiveKind(start) is { } archive) throw new DiscImageException(TrF($"This is a {archive} archive. Unpack it first and choose the .cue file."));
            if (ChdInfo.Matches(start)) return new(DiscFileKind.Chd, path, Array.Empty<DiscTrack>(), ChdInfo.Read(path));
            switch (System.IO.Path.GetExtension(path).ToLowerInvariant())
            {
                case ".cue": return new(DiscFileKind.Cue, path, ReadCue(path));
                case ".chd": throw new DiscImageException(TrF($"{name} is not a CHD disc image, or it is damaged."));
            }
            if (FindCue(path) is { } cue) return new(DiscFileKind.Cue, cue, ReadCue(cue));
            return new(DiscFileKind.Image, path, new[] { new DiscTrack(1, "MODE2/2352", path, 0, new FileInfo(path).Length) });
        }
        catch (UnauthorizedAccessException) { throw new DiscImageException(TrF($"{name} cannot be opened: this account may not read it.")); }
        catch (Exception error) when (error is IOException and not DiscImageException) { throw new DiscImageException(TrF($"{name} cannot be read: {error.Message}")); }
    }

    /// <summary>The .cue in the same folder that names this file, or null.</summary>
    public static string? FindCue(string binPath)
    {
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(binPath))!;
        var name = System.IO.Path.GetFileName(binPath);
        foreach (var cue in Directory.EnumerateFiles(folder, "*.cue").Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (new FileInfo(cue).Length <= MaximumCueBytes && Lines(cue).Any(line => FileName(line) is { } listed && LastPart(listed).Equals(name, StringComparison.OrdinalIgnoreCase))) return cue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private sealed class Draft { public int Number; public string Mode = ""; public string File = ""; public long? Start, Pregap; }

    private static IReadOnlyList<DiscTrack> ReadCue(string cue)
    {
        var cueName = System.IO.Path.GetFileName(cue);
        if (new FileInfo(cue).Length > MaximumCueBytes) throw new DiscImageException(TrF($"{cueName} is not a cue sheet: it is too large."));
        var folder = System.IO.Path.GetDirectoryName(cue)!;
        var tracks = new List<Draft>();
        string? file = null;
        foreach (var line in Lines(cue))
        {
            if (FileName(line) is { } listed) { file = Locate(folder, listed); continue; }
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length < 3) continue;
            if (words[0].Equals("TRACK", StringComparison.OrdinalIgnoreCase) && int.TryParse(words[1], out var number))
            {
                if (file is null) throw new DiscImageException(TrF($"{cueName} has a track without a file. It is damaged."));
                tracks.Add(new() { Number = number, Mode = words[2].ToUpperInvariant(), File = file });
            }
            else if (words[0].Equals("INDEX", StringComparison.OrdinalIgnoreCase) && tracks.Count > 0 && int.TryParse(words[1], out var index) && Frames(words[2]) is { } frames)
            {
                if (index == 0) tracks[^1].Pregap = frames;
                else if (index == 1) tracks[^1].Start = frames;
            }
        }
        if (tracks.Count == 0) throw new DiscImageException(TrF($"{cueName} lists no tracks. It is not a cue sheet, or it is damaged."));
        var missing = tracks.Select(track => track.File).Distinct(StringComparer.OrdinalIgnoreCase).Where(path => !System.IO.File.Exists(path)).Select(path => System.IO.Path.GetFileName(path)).ToArray();
        if (missing.Length > 0)
            throw new DiscImageException(TrF($"{cueName} needs files that are missing from its folder: {string.Join(", ", missing)}. Keep every file of the disc together."));
        var result = new List<DiscTrack>();
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            var sector = SectorSize(track.Mode);
            var length = new FileInfo(track.File).Length;
            var shares = tracks.Count(other => other.File == track.File) > 1;
            var from = shares ? (track.Pregap ?? track.Start ?? 0) * sector : 0;
            var next = shares && i + 1 < tracks.Count && tracks[i + 1].File == track.File ? tracks[i + 1] : null;
            var to = next is null ? length : (next.Pregap ?? next.Start ?? 0) * sector;
            if (to > length || from >= to) throw new DiscImageException(TrF($"{System.IO.Path.GetFileName(track.File)} is shorter than {cueName} says. Copy it again."));
            result.Add(new(track.Number, track.Mode, track.File, from, to - from));
        }
        return result;
    }

    private static int SectorSize(string mode) => mode.IndexOf('/') is var slash and > 0 && int.TryParse(mode[(slash + 1)..], out var size) && size is >= 2048 and <= 2448 ? size : RawSector;

    private static IEnumerable<string> Lines(string cue) => File.ReadAllText(cue, Encoding.UTF8).Split('\n').Select(line => line.Trim());

    private static string? FileName(string line)
    {
        var match = Regex.Match(line, "^\\s*FILE\\s+(?:\"([^\"]+)\"|(\\S+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value : null;
    }

    private static string LastPart(string listed) => listed[(listed.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];

    /// <summary>The file a cue names: as written, or a file of that name beside the cue whatever its case.</summary>
    private static string Locate(string folder, string listed)
    {
        var written = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, OperatingSystem.IsWindows() ? listed : listed.Replace('\\', '/')));
        if (System.IO.File.Exists(written)) return written;
        var beside = System.IO.Path.Combine(folder, LastPart(listed));
        return System.IO.File.Exists(beside) ? beside
            : Directory.EnumerateFiles(folder).FirstOrDefault(path => System.IO.Path.GetFileName(path).Equals(LastPart(listed), StringComparison.OrdinalIgnoreCase)) ?? beside;
    }

    /// <summary>"MM:SS:FF" in sectors (75 a second).</summary>
    private static long? Frames(string text)
    {
        var parts = text.Split(':');
        return parts.Length == 3 && int.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var s) && int.TryParse(parts[2], out var f) && m >= 0 && s is >= 0 and < 60 && f is >= 0 and < 75
            ? (m * 60L + s) * 75 + f : null;
    }

    internal static byte[] Head(string path, int count)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[count];
        return bytes[..file.ReadAtLeast(bytes, count, throwOnEndOfStream: false)];
    }
}

/// <summary>
/// The header of a CHD disc image (0.21.0). Its data is compressed and not read here, but its track list is plain text, so
/// a launcher can tell another disc by the length of its tracks. Version 5 (since 2012) is read in full.
/// </summary>
public sealed record ChdInfo(uint Version, IReadOnlyList<ChdTrack> Tracks, bool NeedsParent)
{
    internal static bool Matches(ReadOnlySpan<byte> start) => start.StartsWith("MComprHD"u8);

    internal static ChdInfo Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = new byte[124];
        var got = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (got < 16) throw new DiscImageException(Tr("This CHD file is damaged: it has no header."));
        var version = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12));
        if (version != 5) return new(version, Array.Empty<ChdTrack>(), false);
        if (got < header.Length) throw new DiscImageException(Tr("This CHD file is damaged: its header is cut off."));
        var tracks = new List<ChdTrack>();
        var next = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(48));
        for (var n = 0; next != 0 && n < 512; n++)
        {
            var entry = new byte[16];
            if (next > (ulong)file.Length) throw new DiscImageException(Tr("This CHD file is cut off. Copy it again."));
            file.Position = (long)next;
            if (file.ReadAtLeast(entry, 16, throwOnEndOfStream: false) < 16) throw new DiscImageException(Tr("This CHD file is cut off. Copy it again."));
            var length = (int)(BinaryPrimitives.ReadUInt32BigEndian(entry.AsSpan(4)) & 0xffffff);
            if (entry.AsSpan(0, 4).SequenceEqual("CHT2"u8) || entry.AsSpan(0, 4).SequenceEqual("CHTR"u8))
            {
                var data = new byte[Math.Min(length, 1024)];
                file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
                var fields = Encoding.ASCII.GetString(data).TrimEnd('\0').Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(field => field.Split(':', 2)).Where(field => field.Length == 2).GroupBy(field => field[0]).ToDictionary(group => group.Key, group => group.First()[1], StringComparer.Ordinal);
                if (fields.TryGetValue("TRACK", out var number) && fields.TryGetValue("TYPE", out var type) && fields.TryGetValue("FRAMES", out var frames)
                    && int.TryParse(number, out var n1) && long.TryParse(frames, out var f1)) tracks.Add(new(n1, type, f1));
            }
            next = BinaryPrimitives.ReadUInt64BigEndian(entry.AsSpan(8));
        }
        return new(version, tracks.OrderBy(track => track.Number).ToArray(), header.AsSpan(104, 20).ContainsAnyExcept((byte)0));
    }
}

/// <summary>A track in a CHD's list; <paramref name="Sectors"/> is its length.</summary>
public sealed record ChdTrack(int Number, string Type, long Sectors);

/// <summary>Reads files from the ISO 9660 file system of a data track: raw 2352-byte sectors (mode 1 and 2) or plain 2048-byte ones.</summary>
public sealed class DiscFileSystem : IDisposable
{
    private readonly FileStream file;
    private readonly DiscTrack track;
    private readonly int sectorSize, dataOffset;
    private readonly byte[] descriptor;

    /// <exception cref="DiscImageException">The track holds no file system.</exception>
    public DiscFileSystem(DiscTrack track)
    {
        this.track = track;
        file = new FileStream(track.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            var start = new byte[16];
            file.Position = track.Offset;
            var raw = file.ReadAtLeast(start, 16, throwOnEndOfStream: false) == 16 && start[0] == 0 && start[11] == 0 && !start.AsSpan(1, 10).ContainsAnyExcept((byte)0xff);
            (sectorSize, dataOffset) = raw ? (DiscImage.RawSector, start[15] == 2 ? 24 : 16) : (2048, 0);
            descriptor = Sector(16) ?? Array.Empty<byte>();
            if (descriptor.Length == 0 || descriptor[0] != 1 || !descriptor.AsSpan(1, 5).SequenceEqual("CD001"u8))
                throw new DiscImageException(TrF($"{Path.GetFileName(track.FilePath)} is not the data track of a disc, or it is damaged."));
        }
        catch { file.Dispose(); throw; }
    }

    /// <summary>The console the disc says it is for: "PLAYSTATION" on PS1 and PS2 discs.</summary>
    public string SystemName => Encoding.ASCII.GetString(descriptor, 8, 32).Trim(' ', '\0');
    public string VolumeName => Encoding.ASCII.GetString(descriptor, 40, 32).Trim(' ', '\0');

    /// <summary>The 2048 data bytes of a sector, or null past the end.</summary>
    public byte[]? Sector(long number)
    {
        var at = number * sectorSize + dataOffset;
        if (number < 0 || at + 2048 > track.Length) return null;
        var data = new byte[2048];
        file.Position = track.Offset + at;
        return file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false) == data.Length ? data : null;
    }

    /// <summary>A file's bytes, or null when it is not on the disc. Folders are separated by "/"; case does not matter.</summary>
    public byte[]? ReadFile(string path, int maximumBytes = 4 * 1024 * 1024)
    {
        var (sector, size) = Extent(descriptor.AsSpan(156));
        var parts = path.Split('/', '\\');
        for (var i = 0; i < parts.Length; i++)
        {
            if (Lookup(sector, size, parts[i], folder: i < parts.Length - 1) is not { } found) return null;
            (sector, size) = found;
        }
        return size > maximumBytes ? throw new DiscImageException(TrF($"{path} on the disc is larger than expected.")) : Bytes(sector, size);
    }

    private static (long Sector, long Size) Extent(ReadOnlySpan<byte> record) =>
        (BinaryPrimitives.ReadUInt32LittleEndian(record[2..]), BinaryPrimitives.ReadUInt32LittleEndian(record[10..]));

    private byte[]? Bytes(long sector, long size)
    {
        var result = new byte[size];
        for (long done = 0; done < size; done += 2048)
        {
            if (Sector(sector + done / 2048) is not { } data) return null;
            data.AsSpan(0, (int)Math.Min(2048, size - done)).CopyTo(result.AsSpan((int)done));
        }
        return result;
    }

    private (long, long)? Lookup(long sector, long size, string name, bool folder)
    {
        if (size > 1024 * 1024 || Bytes(sector, size) is not { } listing) return null;
        for (var at = 0; at + 33 < listing.Length;)
        {
            int length = listing[at];
            if (length == 0) { at = (at / 2048 + 1) * 2048; continue; }   // a record never crosses a sector
            if (length < 34 || at + length > listing.Length || 33 + listing[at + 32] > length) return null;
            var record = listing.AsSpan(at, length);
            var written = Encoding.ASCII.GetString(record.Slice(33, record[32])).Split(';')[0].TrimEnd('.');
            if ((record[25] & 2) != 0 == folder && written.Equals(name.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)) return Extent(record);
            at += length;
        }
        return null;
    }

    public void Dispose() => file.Dispose();
}

public enum PlayStationRegion { Unknown, America, Europe, Japan, Asia }

/// <summary>Which PlayStation game a data track holds. <see cref="Serial"/> is as printed on the disc ("SLUS-00000"), or null.</summary>
public sealed record PlayStationDisc(string? Serial, PlayStationRegion Region, string? BootFile)
{
    /// <summary>Reads SYSTEM.CNF, as the console does. Null when the disc is not a PlayStation game.</summary>
    /// <exception cref="DiscImageException">The track holds no file system.</exception>
    public static PlayStationDisc? Read(DiscTrack track)
    {
        using var disc = new DiscFileSystem(track);
        if (disc.ReadFile("SYSTEM.CNF", 64 * 1024) is { } config)
        {
            var boot = Regex.Match(Encoding.ASCII.GetString(config), @"^\s*BOOT\s*=\s*cdrom:\\*([^\s;]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
            if (!boot.Success) return null;   // a PS2 disc has BOOT2
            var name = boot.Groups[1].Value.Replace('\\', '/');
            var serial = SerialOf(name[(name.LastIndexOf('/') + 1)..]);
            return new(serial, RegionOf(serial), name);
        }
        if (disc.ReadFile("PSX.EXE") is not null) return new(null, PlayStationRegion.Unknown, "PSX.EXE");
        return null;
    }

    /// <summary>"SLUS_000.00" to "SLUS-00000", or null.</summary>
    public static string? SerialOf(string bootFile)
    {
        var match = Regex.Match(bootFile, @"^([A-Z]{4})[_-]?(\d{3})\.?(\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() + "-" + match.Groups[2].Value + match.Groups[3].Value : null;
    }

    public static PlayStationRegion RegionOf(string? serial) => serial is not { Length: >= 4 } ? PlayStationRegion.Unknown : serial[..4] switch
    {
        "SLUS" or "SCUS" or "PUPX" => PlayStationRegion.America,
        "SLES" or "SCES" or "SLED" or "SCED" => PlayStationRegion.Europe,
        "SLPS" or "SLPM" or "SCPS" or "SCPM" or "SIPS" or "PAPX" or "PCPX" => PlayStationRegion.Japan,
        "SCAJ" or "SLKA" or "SCZS" => PlayStationRegion.Asia,
        _ => PlayStationRegion.Unknown,
    };
}
