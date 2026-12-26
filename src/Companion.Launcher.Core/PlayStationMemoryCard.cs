using System.Buffers.Binary;
using System.Text;

namespace Companion.Launcher.Core;

/// <summary>One save on a memory card. <paramref name="Blocks"/> is how many of the 15 it takes.</summary>
public sealed record MemoryCardSave(string FileName, string Title, int Blocks)
{
    /// <summary>The game's serial, from the save's name ("BASLUS-00000NAME" gives "SLUS-00000"), or null.</summary>
    public string? Serial => FileName.Length >= 12 && FileName[6] == '-' && FileName.AsSpan(7, 5).IndexOfAnyExceptInRange('0', '9') < 0 ? FileName[2..12] : null;
}

/// <summary>
/// A PlayStation memory card image (0.21.0): lists its saves, and reads and writes the usual whole-card files. The formats
/// are those that hold the plain 128 KB card, alone (.mcr, .mcd, .mc, .srm, .mem, .bin, .ps) or after a fixed header
/// (.gme from a DexDrive, .vmp from a PSP; a .vmp is only read, because writing one needs a signature).
/// </summary>
public sealed class PlayStationMemoryCard
{
    public const int Size = 128 * 1024, BlockSize = 8192, FrameSize = 128, SaveBlocks = 15;
    private const int DexDriveHeader = 3904, PspHeader = 128;

    /// <summary>File extensions of cards that can be read, for a file picker.</summary>
    public static IReadOnlyList<string> ReadExtensions { get; } = new[] { "mcd", "mcr", "mc", "srm", "mem", "ps", "gme", "vmp", "bin" };

    private readonly byte[] data;
    private PlayStationMemoryCard(byte[] data) => this.data = data;

    /// <summary>The plain 128 KB card.</summary>
    public byte[] ToBytes() => (byte[])data.Clone();
    public IReadOnlyList<MemoryCardSave> Saves { get; private init; } = Array.Empty<MemoryCardSave>();
    public int UsedBlocks => Saves.Sum(save => save.Blocks);

    /// <exception cref="InvalidDataException">Not a memory card; the message is for the player.</exception>
    public static PlayStationMemoryCard ReadFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException(Tr("The memory card file was not found."), path);
        if (info.Length > Size + DexDriveHeader) throw new InvalidDataException(TrF($"{info.Name} is too large to be a PlayStation memory card."));
        try { return Parse(File.ReadAllBytes(path)); }
        catch (InvalidDataException error) { throw new InvalidDataException($"{info.Name}: {error.Message}"); }
    }

    public static PlayStationMemoryCard Parse(byte[] file)
    {
        var skip = file.Length switch
        {
            Size => 0,
            Size + DexDriveHeader when file.AsSpan().StartsWith("123-456-STD"u8) => DexDriveHeader,
            Size + PspHeader when file.AsSpan().StartsWith("\0PMV"u8) => PspHeader,
            _ => throw new InvalidDataException(Tr("this is not a whole PlayStation memory card (128 KB). A file with a single save cannot be used.")),
        };
        var data = file[skip..];
        if (!data.AsSpan().ContainsAnyExcept((byte)0) || !data.AsSpan().ContainsAnyExcept((byte)0xff)) return Blank();   // never formatted: as good as empty
        if (data[0] != 'M' || data[1] != 'C') throw new InvalidDataException(Tr("this is not a PlayStation memory card."));
        return new(data) { Saves = List(data) };
    }

    /// <summary>A formatted, empty card.</summary>
    public static PlayStationMemoryCard Blank()
    {
        var data = new byte[Size];
        (data[0], data[1]) = ((byte)'M', (byte)'C');
        Seal(data, 0);
        for (var frame = 1; frame <= SaveBlocks; frame++)
        {
            data[frame * FrameSize] = 0xa0;
            data.AsSpan(frame * FrameSize + 8, 2).Fill(0xff);
            Seal(data, frame);
        }
        for (var frame = 16; frame < 36; frame++)   // the list of worn-out sectors: none
        {
            data.AsSpan(frame * FrameSize, 4).Fill(0xff);
            data.AsSpan(frame * FrameSize + 8, 2).Fill(0xff);
            Seal(data, frame);
        }
        data.AsSpan(0, FrameSize).CopyTo(data.AsSpan(63 * FrameSize));
        return new(data);
    }

    private static void Seal(byte[] data, int frame)
    {
        var checksum = (byte)0;
        foreach (var value in data.AsSpan(frame * FrameSize, FrameSize - 1)) checksum ^= value;
        data[frame * FrameSize + FrameSize - 1] = checksum;
    }

    private static IReadOnlyList<MemoryCardSave> List(byte[] data)
    {
        var saves = new List<MemoryCardSave>();
        for (var first = 1; first <= SaveBlocks; first++)
        {
            var entry = data.AsSpan(first * FrameSize, FrameSize);
            if (entry[0] != 0x51) continue;   // the first block of a save; 0x52 and 0x53 continue one, 0xA0 to 0xA3 are free
            var blocks = 1;
            var seen = new HashSet<int> { first };
            for (var next = BinaryPrimitives.ReadUInt16LittleEndian(entry[8..]); next < SaveBlocks && seen.Add(next + 1); blocks++)
                next = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((next + 1) * FrameSize + 8));
            var name = Ascii(entry.Slice(10, 20));
            var block = data.AsSpan(first * BlockSize, FrameSize);
            var title = block[0] == 'S' && block[1] == 'C' ? Title(block.Slice(4, 64)) : "";
            saves.Add(new(name, title.Length > 0 ? title : name, blocks));
        }
        return saves;
    }

    private static string Ascii(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        return string.Concat(Encoding.ASCII.GetString(end < 0 ? bytes : bytes[..end]).Where(c => !char.IsControl(c)));
    }

    /// <summary>A save's title: Shift-JIS, usually in wide letters, which are shown as normal ones.</summary>
    private static string Title(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        var text = CodePagesEncodingProvider.Instance.GetEncoding(932)!.GetString(end < 0 ? bytes : bytes[..end]);
        text = text.Normalize(NormalizationForm.FormKC);
        return string.Join(' ', string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
