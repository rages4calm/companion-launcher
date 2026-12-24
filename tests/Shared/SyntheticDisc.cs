using System.Buffers.Binary;
using System.Text;

/// <summary>Makes tiny disc images for tests: an ISO 9660 track in raw MODE2/2352 sectors with made-up files, and cue sheets.</summary>
static class SyntheticDisc
{
    public const int Sectors = 24;

    /// <summary>A data track. <paramref name="files"/> go in the root folder; each takes one sector.</summary>
    public static byte[] Track(string system, params (string Name, string Text)[] files)
    {
        var data = new byte[Sectors][];
        for (var i = 0; i < Sectors; i++) data[i] = new byte[2048];
        var volume = data[16];
        volume[0] = 1;
        "CD001"u8.CopyTo(volume.AsSpan(1));
        Encoding.ASCII.GetBytes(system.PadRight(32)).CopyTo(volume, 8);
        Encoding.ASCII.GetBytes("MADE UP".PadRight(32)).CopyTo(volume, 40);
        Record("\0", 18, 2048, folder: true).CopyTo(volume, 156);
        var at = 0;
        void Add(byte[] record) { record.CopyTo(data[18], at); at += record.Length; }
        Add(Record("\0", 18, 2048, folder: true));
        Add(Record("\u0001", 18, 2048, folder: true));
        for (var i = 0; i < files.Length; i++)
        {
            var text = Encoding.ASCII.GetBytes(files[i].Text);
            text.CopyTo(data[19 + i], 0);
            Add(Record(files[i].Name + ";1", 19 + i, text.Length, folder: false));
        }
        var raw = new byte[Sectors * 2352];
        for (var i = 0; i < Sectors; i++)
        {
            var sector = raw.AsSpan(i * 2352, 2352);
            sector.Slice(1, 10).Fill(0xff);
            sector[15] = 2;
            data[i].CopyTo(sector[24..]);
        }
        return raw;
    }

    private static byte[] Record(string name, int sector, int size, bool folder)
    {
        var bytes = Encoding.Latin1.GetBytes(name);
        var record = new byte[(33 + bytes.Length + 1) & ~1];
        record[0] = (byte)record.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(2), (uint)sector);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(10), (uint)size);
        record[25] = folder ? (byte)2 : (byte)0;
        record[32] = (byte)bytes.Length;
        bytes.CopyTo(record, 33);
        return record;
    }

    /// <summary>A two-track disc: "NAME (Track 1).bin", "NAME (Track 2).bin" (silence) and "NAME.cue". Returns the cue's path.</summary>
    public static string Write(string folder, string name, byte[] track, int silentSectors = 4)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, name + " (Track 1).bin"), track);
        File.WriteAllBytes(Path.Combine(folder, name + " (Track 2).bin"), new byte[silentSectors * 2352]);
        var cue = Path.Combine(folder, name + ".cue");
        File.WriteAllText(cue, $"FILE \"{name} (Track 1).bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\nFILE \"{name} (Track 2).bin\" BINARY\r\n  TRACK 02 AUDIO\r\n    INDEX 00 00:00:00\r\n    INDEX 01 00:00:02\r\n");
        return cue;
    }

    /// <summary>Only a CHD's header and track list; there is no data in it.</summary>
    public static byte[] Chd(bool parent, params (string Type, int Frames)[] tracks)
    {
        var file = new MemoryStream();
        var header = new byte[124];
        "MComprHD"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), 124);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), 5);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(48), 124);
        if (parent) header[110] = 7;
        file.Write(header);
        for (var i = 0; i < tracks.Length; i++)
        {
            var text = Encoding.ASCII.GetBytes($"TRACK:{i + 1} TYPE:{tracks[i].Type} SUBTYPE:NONE FRAMES:{tracks[i].Frames} PREGAP:0 PGTYPE:MODE1 PGSUB:NONE POSTGAP:0\0");
            var entry = new byte[16];
            "CHT2"u8.CopyTo(entry);
            BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(4), 0x01000000u | (uint)text.Length);
            BinaryPrimitives.WriteUInt64BigEndian(entry.AsSpan(8), i + 1 < tracks.Length ? (ulong)(file.Length + 16 + text.Length) : 0);
            file.Write(entry);
            file.Write(text);
        }
        return file.ToArray();
    }
}

/// <summary>Puts made-up saves on a blank memory card.</summary>
static class SyntheticCard
{
    /// <param name="saves">File name, title (written in Shift-JIS) and the blocks it uses, in order; blocks may be apart.</param>
    public static byte[] With(byte[] blank, params (string Name, string Title, int[] Blocks)[] saves)
    {
        var card = (byte[])blank.Clone();
        foreach (var (name, title, blocks) in saves)
            for (var i = 0; i < blocks.Length; i++)
            {
                var entry = card.AsSpan(blocks[i] * 128, 128);
                entry.Clear();
                entry[0] = (byte)(i == 0 ? 0x51 : i == blocks.Length - 1 ? 0x53 : 0x52);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], (uint)(blocks.Length * 8192));
                BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], i + 1 < blocks.Length ? (ushort)(blocks[i + 1] - 1) : (ushort)0xffff);
                if (i == 0)
                {
                    Encoding.ASCII.GetBytes(name).CopyTo(entry[10..]);
                    var block = card.AsSpan(blocks[0] * 8192);
                    "SC"u8.CopyTo(block);
                    CodePagesEncodingProvider.Instance.GetEncoding(932)!.GetBytes(title).CopyTo(block[4..]);
                }
                byte sum = 0;
                foreach (var value in entry[..127]) sum ^= value;
                entry[127] = sum;
            }
        return card;
    }
}
