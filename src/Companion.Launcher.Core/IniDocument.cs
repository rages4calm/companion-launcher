using System.Security.Cryptography;
using System.Text;

namespace Companion.Launcher.Core;

/// <summary>
/// A line-preserving INI editor for engine-owned files (snesrecomp <c>config.ini</c>, <c>keybinds.ini</c>, …).
/// Comments, ordering, unknown keys, the byte-order mark and the file's newline style survive a round trip; only
/// keys that are set change. Section and key matching ignores case, as the native parsers do. When a key repeats,
/// the last occurrence is the one native parsers use, so it is the one read and written.
/// </summary>
public sealed class IniDocument
{
    private readonly List<string> lines;
    public string NewLine { get; }
    public bool HasByteOrderMark { get; }

    private IniDocument(List<string> lines, string newLine, bool bom) { this.lines = lines; NewLine = newLine; HasByteOrderMark = bom; }

    public static IniDocument Parse(string text, bool byteOrderMark = false)
    {
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var split = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (split.Count > 0 && split[^1].Length == 0) split.RemoveAt(split.Count - 1);
        return new IniDocument(split, newLine, byteOrderMark);
    }

    public static IniDocument FromBytes(byte[] bytes)
    {
        var bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf });
        var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        return Parse(text, bom);
    }

    public byte[] ToBytes()
    {
        var text = string.Join(NewLine, lines) + (lines.Count > 0 ? NewLine : "");
        var body = new UTF8Encoding(false).GetBytes(text);
        return HasByteOrderMark ? new byte[] { 0xef, 0xbb, 0xbf }.Concat(body).ToArray() : body;
    }

    public override string ToString() => string.Join(NewLine, lines) + (lines.Count > 0 ? NewLine : "");

    public IEnumerable<string> Sections => lines.Select(SectionName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);

    public string? Get(string section, string key)
    {
        string? found = null;
        foreach (var (_, value) in Entries(section, key)) found = value;
        return found;
    }

    public bool TryGet(string section, string key, out string value) { value = Get(section, key)!; return value is not null; }

    /// <summary>Every key/value in a section in file order (duplicates included).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Read(string section)
    {
        var result = new List<KeyValuePair<string, string>>();
        string? current = null;
        foreach (var line in lines)
        {
            if (SectionName(line) is { } name) { current = name; continue; }
            if (current is not null && string.Equals(current, section, StringComparison.OrdinalIgnoreCase) && Pair(line) is { } pair) result.Add(pair);
        }
        return result;
    }

    /// <summary>Sets the last occurrence of a key in place, or appends it to the (last) section, creating the section if needed.</summary>
    public void Set(string section, string key, string value)
    {
        ValidateToken(section, "section");
        ValidateToken(key, "key");
        if (value.Contains('\n') || value.Contains('\r') || value.Contains('\0')) throw new ArgumentException("INI values cannot contain line breaks.", nameof(value));
        var index = -1;
        foreach (var (lineIndex, _) in Entries(section, key)) index = lineIndex;
        if (index >= 0)
        {
            var line = lines[index];
            var equals = line.IndexOf('=');
            var keyPart = line[..equals];
            var spaced = line.Length > equals + 1 && line[equals + 1] == ' ';
            lines[index] = keyPart + "=" + (spaced ? " " : "") + value;
            return;
        }
        var sectionEnd = -1;
        var sectionFound = false;
        for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            if (SectionName(lines[lineIndex]) is { } name)
            {
                sectionFound = string.Equals(name, section, StringComparison.OrdinalIgnoreCase);
                if (sectionFound) sectionEnd = lineIndex + 1;
                continue;
            }
            if (sectionFound && lines[lineIndex].Trim().Length > 0) sectionEnd = lineIndex + 1;
        }
        if (sectionEnd < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add("[" + section + "]");
            sectionEnd = lines.Count;
        }
        lines.Insert(sectionEnd, key + "=" + value);
    }

    /// <summary>Removes every occurrence of a key. Returns whether anything was removed.</summary>
    public bool Remove(string section, string key)
    {
        var indexes = Entries(section, key).Select(entry => entry.Index).Reverse().ToArray();
        foreach (var index in indexes) lines.RemoveAt(index);
        return indexes.Length > 0;
    }

    /// <summary>Removes a section with everything in it, wherever it appears (0.21.0). Returns whether it was there.</summary>
    public bool RemoveSection(string section)
    {
        var removing = false;
        var keep = new List<string>();
        foreach (var line in lines)
        {
            if (SectionName(line) is { } name) removing = string.Equals(name, section, StringComparison.OrdinalIgnoreCase);
            if (!removing) keep.Add(line);
        }
        if (keep.Count == lines.Count) return false;
        lines.Clear();
        lines.AddRange(keep);
        return true;
    }

    private IEnumerable<(int Index, string Value)> Entries(string section, string key)
    {
        string? current = null;
        for (var index = 0; index < lines.Count; index++)
        {
            if (SectionName(lines[index]) is { } name) { current = name; continue; }
            if (current is null || !string.Equals(current, section, StringComparison.OrdinalIgnoreCase)) continue;
            if (Pair(lines[index]) is { } pair && string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) yield return (index, pair.Value);
        }
    }

    private static string? SectionName(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length > 2 && trimmed[0] == '[' && trimmed[^1] == ']' ? trimmed[1..^1].Trim() : null;
    }

    private static KeyValuePair<string, string>? Pair(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] is '#' or ';') return null;
        var equals = line.IndexOf('=');
        if (equals <= 0) return null;
        return new(line[..equals].Trim(), line[(equals + 1)..].Trim());
    }

    private static void ValidateToken(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(new[] { '[', ']', '=', '\r', '\n', '\0', ';', '#' }) >= 0 || value.Trim() != value)
            throw new ArgumentException($"Invalid INI {field}: {value}");
    }
}

/// <summary>
/// Reads and atomically writes an engine-owned text file with the same revision/conflict rules as
/// <see cref="JsonSettingsStore"/>. The revision is the SHA-256 of the bytes read; a write fails with
/// <see cref="SettingsConflictException"/> if the file changed since then, and leaves it untouched.
/// </summary>
public sealed class NativeFileStore
{
    private const int MaximumBytes = 4 * 1024 * 1024;
    public string FilePath { get; }
    public NativeFileStore(string path) => FilePath = Path.GetFullPath(path);

    public (byte[]? Bytes, string Revision) Read()
    {
        if (!File.Exists(FilePath)) return (null, "missing");
        var bytes = ReadBounded(FilePath);
        return (bytes, Revision(bytes));
    }

    public (IniDocument? Document, string Revision) ReadIni()
    {
        var (bytes, revision) = Read();
        return (bytes is null ? null : IniDocument.FromBytes(bytes), revision);
    }

    public void Write(byte[] bytes, string expectedRevision)
    {
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("The file exceeds the size limit.");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        using var gate = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var actual = File.Exists(FilePath) ? Revision(ReadBounded(FilePath)) : "missing";
        if (actual != expectedRevision) throw new SettingsConflictException();
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static string Revision(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] ReadBounded(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > MaximumBytes) throw new InvalidDataException("The file exceeds the 4 MiB size limit.");
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        return bytes;
    }
}
