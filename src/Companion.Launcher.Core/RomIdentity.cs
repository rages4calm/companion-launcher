using System.Security.Cryptography;

namespace Companion.Launcher.Core;

/// <summary>How a console's dumps may carry a copier header that is not part of the game data.</summary>
public enum CopierHeaderRule
{
    /// <summary>Hash the file exactly as it is.</summary>
    None,
    /// <summary>SNES/Super Famicom: drop a 512-byte header when the size is 512 more than a multiple of 8 KiB.</summary>
    Snes512,
    /// <summary>NES iNES/NES 2.0: drop the 16-byte header (RetroAchievements hashes NES data without it).</summary>
    Ines16,
    /// <summary>PC Engine: drop a 512-byte header when the size is 512 more than a multiple of 128 KiB.</summary>
    PcEngine512,
}

/// <summary>Hashes of the game data after any copier header is removed. <see cref="Md5"/> is the RetroAchievements hash for cartridge systems.</summary>
public sealed record RomIdentityResult(string Path, long FileSize, int HeaderBytes, long DataSize, string Crc32, string Md5, string Sha1, string Sha256);

public sealed record RomExpectation(string Title, string Sha256, long? DataSize = null);

/// <summary>Verifies a player's own ROM without modifying it. No ROM data is bundled or downloaded.</summary>
public static class RomIdentity
{
    public const long DefaultMaximumBytes = 64L * 1024 * 1024;

    public static RomIdentityResult Compute(string path, CopierHeaderRule rule = CopierHeaderRule.None, long maximumBytes = DefaultMaximumBytes)
    {
        path = LauncherPaths.ResolveUserPath(path);
        if (Directory.Exists(path)) throw new InvalidDataException(Tr("This is a folder. Open it and choose the ROM file inside."));
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException(Tr("The ROM file was not found."), path);
        if (info.Length == 0) throw new InvalidDataException(Tr("The ROM file is empty."));
        if (info.Length > maximumBytes) throw new InvalidDataException(Tr("The file is too large to be a ROM for this game."));
        var bytes = File.ReadAllBytes(path);
        if (ArchiveKind(bytes) is { } archive) throw new InvalidDataException(TrF($"This is a {archive} archive. Extract the ROM first and choose the extracted file."));
        var header = HeaderLength(bytes, rule);
        var data = bytes.AsSpan(header);
        return new(path, bytes.Length, header, data.Length, Crc32(data).ToString("x8"),
            Hex(MD5.HashData(data)), Hex(SHA1.HashData(data)), Hex(SHA256.HashData(data)));
    }

    /// <summary>Returns the matching expectation, or throws an exception whose message is safe to show the player.</summary>
    public static (RomIdentityResult Identity, RomExpectation Match) Verify(string path, CopierHeaderRule rule, IReadOnlyList<RomExpectation> expected)
    {
        if (expected.Count == 0) throw new ArgumentException("At least one expected ROM is required.", nameof(expected));
        var identity = Compute(path, rule);
        var match = expected.FirstOrDefault(value => string.Equals(value.Sha256, identity.Sha256, StringComparison.OrdinalIgnoreCase) &&
            (value.DataSize is null || value.DataSize == identity.DataSize));
        if (match is null)
            throw new InvalidDataException(TrF($"This ROM does not match {string.Join(" or ", expected.Select(value => value.Title))}. Its SHA-256 is {identity.Sha256}. Use a clean, unpatched dump."));
        return (identity, match);
    }

    public static int HeaderLength(ReadOnlySpan<byte> bytes, CopierHeaderRule rule) => rule switch
    {
        CopierHeaderRule.Snes512 => bytes.Length % 0x2000 == 512 ? 512 : 0,
        CopierHeaderRule.PcEngine512 => bytes.Length % 0x20000 == 512 ? 512 : 0,
        CopierHeaderRule.Ines16 => bytes.Length > 16 && bytes[0] == 'N' && bytes[1] == 'E' && bytes[2] == 'S' && bytes[3] == 0x1a ? 16 : 0,
        _ => 0,
    };

    public static string? ArchiveKind(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith("PK\u0003\u0004"u8) ? "ZIP" :
        bytes.StartsWith(new byte[] { 0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c }) ? "7-Zip" :
        bytes.StartsWith("Rar!"u8) ? "RAR" :
        bytes.StartsWith(new byte[] { 0x1f, 0x8b }) ? "gzip" : null;

    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(index =>
    {
        var value = (uint)index;
        for (var bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xedb88320u ^ (value >> 1) : value >> 1;
        return value;
    }).ToArray();

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xffffffffu;
        foreach (var value in data) crc = Table[(crc ^ value) & 0xff] ^ (crc >> 8);
        return ~crc;
    }

    private static string Hex(byte[] value) => Convert.ToHexString(value).ToLowerInvariant();
}
