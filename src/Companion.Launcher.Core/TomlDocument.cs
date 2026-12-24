using System.Globalization;
using System.Text;

namespace Companion.Launcher.Core;

/// <summary>What kind of value a TOML key holds. <see cref="Other"/> (arrays, inline tables, dates) is kept but not edited.</summary>
public enum TomlKind { String, Boolean, Integer, Float, Other }

/// <summary>A TOML value: its kind, and its text without quotes ("true", "4", "0.5", "4x").</summary>
public sealed record TomlValue(TomlKind Kind, string Text)
{
    public static TomlValue Of(string text) => new(TomlKind.String, text);
    public static TomlValue Of(bool value) => new(TomlKind.Boolean, value ? "true" : "false");
    public static TomlValue Of(long value) => new(TomlKind.Integer, value.ToString(CultureInfo.InvariantCulture));
    /// <summary>Always written with a decimal point ("1.0"), so typed readers see a float.</summary>
    public static TomlValue Of(double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentException("Only finite numbers can be stored.", nameof(value));
        var text = value.ToString("0.0###############", CultureInfo.InvariantCulture);
        return new(TomlKind.Float, text);
    }
}

/// <summary>
/// A line-preserving editor for a TOML file a game owns (0.21.0). Comments, order, unknown keys and tables, the newline
/// style and the byte-order mark survive; only keys that are set change. Reading is strict: a file this class cannot
/// read throws <see cref="InvalidDataException"/> naming the line, so a launcher never overwrites a file it did not
/// understand. The table "" is the part before the first [table].
/// </summary>
public sealed class TomlDocument
{
    private sealed record Entry(string[] Path, int Table, int Line, int Start, int EndLine, int End, TomlValue Value);
    private sealed record Header(string[] Path, int Line, bool Array);

    private readonly List<string> lines;
    private readonly List<Entry> entries = new();
    private readonly List<Header> headers = new();
    public string NewLine { get; }
    public bool HasByteOrderMark { get; }

    private TomlDocument(List<string> lines, string newLine, bool bom)
    {
        this.lines = lines;
        NewLine = newLine;
        HasByteOrderMark = bom;
        Scan();
    }

    public static TomlDocument Parse(string text, bool byteOrderMark = false)
    {
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var split = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (split[^1].Length == 0) split.RemoveAt(split.Count - 1);
        return new TomlDocument(split, newLine, byteOrderMark);
    }

    public static TomlDocument FromBytes(byte[] bytes)
    {
        var bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf });
        try { return Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), bom); }
        catch (DecoderFallbackException) { throw new InvalidDataException("The file is not text in UTF-8."); }
    }

    public override string ToString() => string.Join(NewLine, lines) + (lines.Count > 0 ? NewLine : "");

    public byte[] ToBytes()
    {
        var body = new UTF8Encoding(false).GetBytes(ToString());
        return HasByteOrderMark ? new byte[] { 0xef, 0xbb, 0xbf }.Concat(body).ToArray() : body;
    }

    /// <summary>The value of a key, or null when it is not there. <paramref name="table"/> may be dotted ("a.b").</summary>
    public TomlValue? Get(string table, string key) => Find(Address(table, key))?.Value;

    /// <summary>Every key of a table, in file order (not those of its sub-tables).</summary>
    public IReadOnlyList<KeyValuePair<string, TomlValue>> Read(string table)
    {
        var path = Address(table, null);
        return entries.Where(entry => entry.Path.Length == path.Length + 1 && entry.Path.AsSpan(0, path.Length).SequenceEqual(path))
            .Select(entry => new KeyValuePair<string, TomlValue>(entry.Path[^1], entry.Value)).ToArray();
    }

    /// <summary>Changes a value in place (its comment stays), or adds the key at the end of its table, making the table if needed.</summary>
    public void Set(string table, string key, TomlValue value)
    {
        var path = Address(table, key);
        var text = Format(value);
        if (Find(path) is { } entry)
        {
            if (entry.Value == value) return;
            lines[entry.Line] = lines[entry.Line][..entry.Start] + text + lines[entry.EndLine][entry.End..];
            lines.RemoveRange(entry.Line + 1, entry.EndLine - entry.Line);
        }
        else Insert(path, text);
        Scan();
    }

    /// <summary>Removes a key and its line. False when it was not there.</summary>
    public bool Remove(string table, string key)
    {
        if (Find(Address(table, key)) is not { } entry) return false;
        lines.RemoveRange(entry.Line, entry.EndLine - entry.Line + 1);
        Scan();
        return true;
    }

    private void Insert(string[] path, string text)
    {
        var table = path[..^1];
        if (entries.Any(entry => entry.Path.Length < path.Length && path.AsSpan(0, entry.Path.Length).SequenceEqual(entry.Path)))
            throw new InvalidDataException($"{string.Join('.', path)} cannot be added: {string.Join('.', table)} is already a value.");
        var owner = table.Length == 0 ? -1 : headers.FindIndex(header => !header.Array && header.Path.AsSpan().SequenceEqual(table));
        var written = Key(path[^1]);
        if (table.Length > 0 && owner < 0)
        {
            // "video.vsync = ..." in another table makes [video] without a header; a header then would be an error.
            var dotted = entries.LastOrDefault(entry => entry.Path.Length > table.Length && entry.Path.AsSpan(0, table.Length).SequenceEqual(table)
                && TablePath(entry.Table).Length < table.Length);
            if (dotted is null)
            {
                if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
                lines.Add("[" + string.Join('.', table.Select(Key)) + "]");
                lines.Add(written + " = " + text);
                return;
            }
            lines.Insert(dotted.EndLine + 1, string.Join('.', path[TablePath(dotted.Table).Length..].Select(Key)) + " = " + text);
            return;
        }
        var last = entries.LastOrDefault(entry => entry.Table == owner);
        var at = last is not null ? last.EndLine + 1 : owner >= 0 ? headers[owner].Line + 1 : 0;
        lines.Insert(at, written + " = " + text);
        if (owner < 0 && last is null && at + 1 < lines.Count && lines[at + 1].Trim().Length > 0) lines.Insert(at + 1, "");
    }

    private string[] TablePath(int table) => table < 0 ? Array.Empty<string>() : headers[table].Path;
    private Entry? Find(string[] path) => entries.FirstOrDefault(entry => entry.Path.AsSpan().SequenceEqual(path));

    private static string[] Address(string table, string? key)
    {
        var parts = table.Length == 0 ? new List<string>() : table.Split('.').ToList();
        if (key is not null) parts.Add(key);
        if (parts.Any(part => part.Length == 0 || part.Any(char.IsControl))) throw new ArgumentException("Not a TOML name: " + table + "." + key);
        return parts.ToArray();
    }

    private static bool Bare(char value) => value is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-';
    private static string Key(string name) => name.All(Bare) ? name : Quote(name);

    private static string Format(TomlValue value) => value.Kind switch
    {
        TomlKind.String => Quote(value.Text),
        TomlKind.Boolean when value.Text is "true" or "false" => value.Text,
        TomlKind.Integer when long.TryParse(value.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) => value.Text,
        TomlKind.Float when value.Text.AsSpan().ContainsAny('.', 'e', 'E') && double.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => value.Text,
        _ => throw new ArgumentException($"{value.Text} is not a {value.Kind} that can be written."),
    };

    private static string Quote(string text)
    {
        var result = new StringBuilder("\"");
        foreach (var c in text)
            result.Append(c switch
            {
                '"' => "\\\"", '\\' => "\\\\", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t",
                < ' ' or '\u007f' => "\\u" + ((int)c).ToString("X4"),
                _ => c.ToString(),
            });
        return result.Append('"').ToString();
    }

    // ---------------------------------------------------------------- reading

    private int line, column;

    private InvalidDataException Bad(string what) => new($"Line {line + 1} cannot be read: {what}");
    private string Text => lines[line];
    private char Here => column < Text.Length ? Text[column] : '\0';
    private void Blank() { while (Here is ' ' or '\t') column++; }

    private void EndOfLine()
    {
        Blank();
        if (column < Text.Length && Here != '#') throw Bad("there is something after the value.");
        line++;
        column = 0;
    }

    private void Scan()
    {
        entries.Clear();
        headers.Clear();
        (line, column) = (0, 0);
        var arrays = 0;
        var table = -1;
        while (line < lines.Count)
        {
            Blank();
            if (column >= Text.Length || Here == '#') { line++; column = 0; continue; }
            if (Here == '[')
            {
                var start = line;
                var array = column + 1 < Text.Length && Text[column + 1] == '[';
                column += array ? 2 : 1;
                var path = ReadKey();
                foreach (var _ in array ? "]]" : "]") { if (Here != ']') throw Bad("the table name has no end."); column++; }
                if (!array && headers.Any(header => !header.Array && header.Path.AsSpan().SequenceEqual(path))) throw Bad($"[{string.Join('.', path)}] is there twice.");
                // Tables under [[array]] items are kept apart by number, so their keys are never mistaken for plain ones.
                if (array) path = path.Append("#" + arrays++).ToArray();
                else if (headers.LastOrDefault(header => header.Array && path.Length > header.Path.Length - 1 && path.AsSpan(0, header.Path.Length - 1).SequenceEqual(header.Path.AsSpan(0, header.Path.Length - 1))) is { } parent)
                    path = parent.Path.Concat(path[(parent.Path.Length - 1)..]).ToArray();
                headers.Add(new(path, start, array));
                table = headers.Count - 1;
                EndOfLine();
                continue;
            }
            var key = ReadKey();
            if (Here != '=') throw Bad("a name without a value.");
            column++;
            Blank();
            var (first, from) = (line, column);
            var value = ReadValue();
            var full = TablePath(table).Concat(key).ToArray();
            if (Find(full) is not null) throw Bad($"{string.Join('.', key)} is there twice.");
            entries.Add(new(full, table, first, from, line, column, value));
            EndOfLine();
        }
    }

    private string[] ReadKey()
    {
        var parts = new List<string>();
        while (true)
        {
            Blank();
            if (Here is '"' or '\'') parts.Add(ReadString());
            else
            {
                var start = column;
                while (Bare(Here)) column++;
                if (column == start) throw Bad("a name is missing.");
                parts.Add(Text[start..column]);
            }
            Blank();
            if (Here != '.') return parts.ToArray();
            column++;
        }
    }

    private TomlValue ReadValue()
    {
        if (Here is '"' or '\'') return new(TomlKind.String, ReadString());
        if (Here is '[' or '{') { ReadNested(); return new(TomlKind.Other, ""); }
        var start = column;
        while (column < Text.Length && Here is not ('#' or ',' or ']' or '}' or '\t')
            && !(Here == ' ' && !(column - start == 10 && Text[start + 4] == '-'))) column++;   // "1979-05-27 07:32:00" has a space
        var word = Text[start..column].TrimEnd();
        column = start + word.Length;
        if (word is "true" or "false") return new(TomlKind.Boolean, word);
        var number = word.Replace("_", "", StringComparison.Ordinal);
        if (word.Length > 0 && word[0] != '_' && word[^1] != '_')
        {
            if (long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole)) return TomlValue.Of(whole);
            if (number.Length > 2 && number[0] == '0' && number[1] is 'x' or 'o' or 'b')
            {
                try { return TomlValue.Of(Convert.ToInt64(number[2..], number[1] switch { 'x' => 16, 'o' => 8, _ => 2 })); }
                catch (Exception error) when (error is FormatException or OverflowException or ArgumentException) { throw Bad($"{word} is not a number."); }
            }
            if (number.TrimStart('+', '-') is "inf" or "nan") return new(TomlKind.Other, number);
            if (char.IsAsciiDigit(number[^1]) && number.All(c => char.IsAsciiDigit(c) || c is '.' or 'e' or 'E' or '+' or '-')
                && double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return new(TomlKind.Float, number);
            if (char.IsAsciiDigit(word[0]) && (word.Contains(':') || word.Count(c => c == '-') >= 2)) return new(TomlKind.Other, word);
        }
        throw Bad(word.Length == 0 ? "a value is missing." : $"{word} is not a value (text needs quotes).");
    }

    private void ReadNested()
    {
        var closing = new Stack<char>();
        do
        {
            while (column >= Text.Length || Here == '#')
            {
                line++;
                column = 0;
                if (line >= lines.Count) { line = lines.Count - 1; throw Bad("a list has no end."); }
            }
            switch (Here)
            {
                case '[': closing.Push(']'); column++; break;
                case '{': closing.Push('}'); column++; break;
                case ']' or '}':
                    if (closing.Pop() != Here) throw Bad("brackets do not match.");
                    column++;
                    break;
                case '"' or '\'': ReadString(); break;
                default: column++; break;
            }
        } while (closing.Count > 0);
    }

    private string ReadString()
    {
        var quote = Here;
        var triple = new string(quote, 3);
        var result = new StringBuilder();
        if (string.CompareOrdinal(Text, column, triple, 0, 3) == 0)
        {
            column += 3;
            var began = line;
            if (column >= Text.Length) { NextLine(); }
            while (true)
            {
                if (column >= Text.Length) { NextLine(); result.Append('\n'); continue; }
                if (string.CompareOrdinal(Text, column, triple, 0, 3) == 0)
                {
                    column += 3;
                    while (Here == quote) { result.Append(quote); column++; }   // up to two quotes may stand before the end
                    return result.ToString();
                }
                if (quote == '"' && Here == '\\')
                {
                    if (Text[(column + 1)..].Trim().Length == 0)   // a line ending in \ joins the next, without its indent
                    {
                        do NextLine(); while (Text.Trim().Length == 0);
                        Blank();
                    }
                    else ReadEscape(result);
                }
                else result.Append(Text[column++]);
            }
            void NextLine()
            {
                if (++line >= lines.Count) { line = began; throw Bad("a text has no end."); }
                column = 0;
            }
        }
        column++;
        while (Here != quote || column >= Text.Length)
        {
            if (column >= Text.Length) throw Bad("a text has no closing quote.");
            if (quote == '"' && Here == '\\') ReadEscape(result);
            else result.Append(Text[column++]);
        }
        column++;
        return result.ToString();
    }

    private void ReadEscape(StringBuilder result)
    {
        column++;
        var code = Here;
        column++;
        if (code is 'u' or 'U')
        {
            var length = code == 'u' ? 4 : 8;
            if (column + length > Text.Length || !int.TryParse(Text.AsSpan(column, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rune) || !Rune.IsValid(rune))
                throw Bad("a \\u code is not right.");
            column += length;
            result.Append(new Rune(rune).ToString());
            return;
        }
        result.Append(code switch
        {
            'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', '"' => '"', '\\' => '\\',
            _ => throw Bad("a \\ in a text is not followed by a code it knows (a Windows path needs '...' or \\\\)."),
        });
    }
}
