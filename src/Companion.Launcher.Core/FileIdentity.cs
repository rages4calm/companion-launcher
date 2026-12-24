using System.Security.Cryptography;
using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>Size and hashes of a file, or of one part of it. Hashes are lower-case hex.</summary>
public sealed record FileHashes(long Size, string Crc32, string Md5, string Sha1);

/// <summary>Hashes big files (disc images) in pieces, with progress and without holding them in memory (0.21.0).</summary>
public static class FileHasher
{
    private const int BlockSize = 1 << 20;

    /// <param name="offset">Where to start, for a track inside a bigger file.</param>
    /// <param name="length">How many bytes; null is to the end.</param>
    public static async Task<FileHashes> ComputeAsync(string path, long offset = 0, long? length = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BlockSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var total = length ?? file.Length - offset;
        if (offset < 0 || total < 0 || offset + total > file.Length) throw new InvalidDataException("The file is shorter than it should be.");
        file.Position = offset;
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var crc = 0xffffffffu;
        var buffer = new byte[BlockSize];
        for (long done = 0; done < total;)
        {
            var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(BlockSize, total - done)), cancellationToken).ConfigureAwait(false);
            if (read == 0) throw new InvalidDataException("The file is shorter than it should be.");
            md5.AppendData(buffer, 0, read);
            sha1.AppendData(buffer, 0, read);
            crc = Update(crc, buffer.AsSpan(0, read));
            done += read;
            progress?.Report((double)done / total);
        }
        return new(total, (~crc).ToString("x8"), Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant(), Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant());
    }

    // Eight bytes at a time: table n holds the CRC of a byte followed by n zero bytes.
    private static readonly uint[][] Tables = BuildTables();

    private static uint[][] BuildTables()
    {
        var tables = new uint[8][];
        for (var n = 0; n < 8; n++) tables[n] = new uint[256];
        for (var i = 0u; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xedb88320u ^ (value >> 1) : value >> 1;
            tables[0][i] = value;
        }
        for (var i = 0; i < 256; i++)
            for (var n = 1; n < 8; n++) tables[n][i] = tables[0][tables[n - 1][i] & 0xff] ^ (tables[n - 1][i] >> 8);
        return tables;
    }

    private static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        var t = Tables;
        while (data.Length >= 8)
        {
            var a = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data) ^ crc;
            var b = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            crc = t[7][a & 0xff] ^ t[6][(a >> 8) & 0xff] ^ t[5][(a >> 16) & 0xff] ^ t[4][a >> 24]
                ^ t[3][b & 0xff] ^ t[2][(b >> 8) & 0xff] ^ t[1][(b >> 16) & 0xff] ^ t[0][b >> 24];
            data = data[8..];
        }
        foreach (var value in data) crc = t[0][(crc ^ value) & 0xff] ^ (crc >> 8);
        return crc;
    }
}

/// <summary>
/// Remembers the hashes of files between starts (0.21.0). An entry counts only while the file has the same path, size and
/// time, so a replaced file is hashed again. A cache file that cannot be read or written is ignored: it only costs time.
/// </summary>
public sealed class FileHashCache
{
    private const int MaximumEntries = 32;
    private sealed record Item(string Path, long FileSize, long Time, long Offset, FileHashes Hashes);
    private readonly object gate = new();
    private List<Item>? items;

    public string FilePath { get; }
    public FileHashCache(string filePath) => FilePath = Path.GetFullPath(filePath);

    public FileHashes? Find(string path, long offset = 0, long? length = null)
    {
        if (Stamp(path) is not { } stamp) return null;
        var size = length ?? stamp.Size - offset;
        lock (gate) return Items().FirstOrDefault(item => Same(item, stamp, offset) && item.Hashes.Size == size)?.Hashes;
    }

    /// <summary>The remembered hashes, or new ones, remembered for next time.</summary>
    public async Task<FileHashes> GetAsync(string path, long offset = 0, long? length = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Find(path, offset, length) is { } known) return known;
        var before = Stamp(path);
        var hashes = await FileHasher.ComputeAsync(path, offset, length, progress, cancellationToken).ConfigureAwait(false);
        if (before is { } stamp && stamp == Stamp(path))   // not when the file changed meanwhile
            lock (gate)
            {
                Items().RemoveAll(item => Same(item, stamp, offset) && item.Hashes.Size == hashes.Size);
                items!.Insert(0, new(stamp.Path, stamp.Size, stamp.Time, offset, hashes));
                if (items.Count > MaximumEntries) items.RemoveRange(MaximumEntries, items.Count - MaximumEntries);
                Save();
            }
        return hashes;
    }

    private static bool Same(Item item, (string Path, long Size, long Time) stamp, long offset) =>
        item.FileSize == stamp.Size && item.Time == stamp.Time && item.Offset == offset &&
        string.Equals(item.Path, stamp.Path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static (string Path, long Size, long Time)? Stamp(string path)
    {
        try
        {
            var info = new FileInfo(Path.GetFullPath(path));
            return info.Exists ? (info.FullName, info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    private List<Item> Items()
    {
        if (items is not null) return items;
        try { items = JsonSerializer.Deserialize<List<Item>>(File.ReadAllBytes(FilePath))?.Where(item => item is { Path: not null, Hashes: { Crc32: not null, Md5: not null, Sha1: not null } }).ToList(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        return items ??= new();
    }

    private void Save()
    {
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(items));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
}
