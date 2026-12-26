using System.Globalization;
using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>
/// The launcher's words in the player's language (0.22.0). The English text is the key: <c>Tr("Play")</c> gives the translation,
/// or the English itself when there is none, so a missing one is never a blank. A text with values goes through
/// <see cref="TrF"/>, whose key has {0}, {1}… in their place. <c>scripts/check_languages.py</c> fails when a text in the source
/// has no translation; a text that cannot be passed to Tr where it is written (a const, a table) is marked <c>/*tr*/ "…"</c>
/// there and translated where it is shown.
/// </summary>
public static class UiText
{
    private sealed record Table(string Code, IReadOnlyDictionary<string, string> Kit, IReadOnlyDictionary<string, string> Game, bool Marked = false);
    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();
    private static volatile Table table = new(UiLanguages.English, Empty, Empty);

    /// <summary>The language in use, e.g. "en" or "pt-BR".</summary>
    public static string Code => table.Code;

    internal static object State => table;

    /// <summary>One of the launcher's own texts.</summary>
    public static string Tr(string english)
    {
        var now = table;
        return now.Marked ? Mark(english) : now.Kit.TryGetValue(english, out var text) || now.Game.TryGetValue(english, out text) ? text : english;
    }

    /// <summary>
    /// A word that means different things in different places: <c>Tr("Play", "music")</c> looks up "music|Play", so another
    /// language can have one word for a game and another for a song.
    /// </summary>
    public static string Tr(string english, string context)
    {
        var now = table;
        return now.Marked ? Mark(english) : now.Kit.TryGetValue(context + "|" + english, out var text) ? text : english;
    }

    /// <summary>One of the launcher's own texts with values in it: <c>TrF($"Saved {name}.")</c> looks up "Saved {0}.".</summary>
    public static string TrF(FormattableString english)
    {
        var translated = Tr(english.Format);
        try { return string.Format(CultureInfo.CurrentCulture, translated, english.GetArguments()); }
        catch (FormatException) { return english.ToString(CultureInfo.CurrentCulture); }
    }

    /// <summary>
    /// A text that comes from the game (a setting's name, a tool's title), from the game's own language file. Words the
    /// launcher knows too, such as "On" or "Music", need no translation there.
    /// </summary>
    public static string GameText(string? english)
    {
        if (string.IsNullOrEmpty(english)) return english ?? "";
        var now = table;
        if (now.Marked) return english.StartsWith(MarkStart) ? english : Mark(english);
        return now.Game.TryGetValue(english, out var text) || now.Kit.TryGetValue(english, out text) ? text : english;
    }

    internal static void Use(string code, IReadOnlyDictionary<string, string>? kit, IReadOnlyDictionary<string, string>? game) =>
        table = new(code, kit ?? Empty, game ?? Empty);

    /// <summary>For tests: puts every text that goes through here between ⟦ and ⟧, so one that does not stands out.</summary>
    public static void MarkEverything() => table = new("marked", Empty, Empty, Marked: true);
    public const char MarkStart = '⟦', MarkEnd = '⟧';
    private static string Mark(string text) => MarkStart + text + MarkEnd;
}

/// <summary>
/// A language file: <c>{ "language": "pt-BR", "name": "Português (Brasil)", "texts": { "English": "Translation" } }</c>. The
/// launcher has its own for its own words; a game ships one for its settings, help texts and tools
/// (<see cref="GameDefinition.Languages"/>). Texts left out or empty stay English.
/// </summary>
public sealed record UiLanguage(string Code, string Name, IReadOnlyDictionary<string, string> Texts)
{
    private static readonly JsonDocumentOptions Relaxed = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static UiLanguage Read(Stream stream)
    {
        using var document = JsonDocument.Parse(stream, Relaxed);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("texts", out var texts) || texts.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("language", out var code) || code.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(code.GetString()))
            throw new InvalidDataException("A language file needs \"language\" and \"texts\".");
        var name = root.TryGetProperty("name", out var given) && given.ValueKind == JsonValueKind.String ? given.GetString() : null;
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in texts.EnumerateObject())
            if (text.Value.ValueKind == JsonValueKind.String && text.Value.GetString() is { Length: > 0 } value) found[text.Name] = value;
        return new(code.GetString()!, string.IsNullOrWhiteSpace(name) ? code.GetString()! : name, found);
    }

    public static UiLanguage Read(string path) { using var stream = File.OpenRead(path); return Read(stream); }

    /// <summary>
    /// Every language file (*.json) in a folder, for <see cref="GameDefinition.Languages"/>. A missing folder gives none, and a
    /// file that cannot be read is left out: a mistake in a translation must not keep the launcher from opening.
    /// </summary>
    public static IReadOnlyList<UiLanguage> Folder(string directory)
    {
        var found = new List<UiLanguage>();
        try
        {
            if (!Directory.Exists(directory)) return found;
            foreach (var file in Directory.GetFiles(directory, "*.json").OrderBy(file => file, StringComparer.Ordinal))
                try { found.Add(Read(file)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return found;
    }
}

/// <summary>Which languages the launcher can be shown in, and which one it is (0.22.0).</summary>
public static class UiLanguages
{
    public const string English = "en";
    private static readonly Lazy<IReadOnlyList<UiLanguage>> Kit = new(() =>
    {
        var assembly = typeof(UiLanguages).Assembly;
        return assembly.GetManifestResourceNames().Where(name => name.StartsWith("languages/", StringComparison.Ordinal)).OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => { using var stream = assembly.GetManifestResourceStream(name)!; return UiLanguage.Read(stream); }).ToArray();
    });

    /// <summary>The launcher's own translations.</summary>
    public static IReadOnlyList<UiLanguage> BuiltIn => Kit.Value;

    /// <summary>What the player can choose: English, the launcher's own languages, and any the game adds.</summary>
    public static IReadOnlyList<(string Code, string Name)> Available(GameDefinition definition)
    {
        var all = new List<(string Code, string Name)> { (English, "English") };
        foreach (var language in BuiltIn.Concat(definition.Languages))
            if (!all.Any(known => Same(known.Code, language.Code))) all.Add((language.Code, language.Name));
        return all;
    }

    /// <summary>
    /// The language to start in: the player's choice, else the system's when the game has a translation for it. Without one
    /// from the game the launcher stays in English until the player chooses, rather than turning half of each page.
    /// </summary>
    public static string Choose(string? saved, GameDefinition definition, CultureInfo? system = null)
    {
        if (saved is not null && Available(definition).FirstOrDefault(language => Same(language.Code, saved)).Code is { } chosen) return chosen;
        system ??= CultureInfo.CurrentUICulture;
        var games = definition.Languages.Where(language => Available(definition).Any(known => Same(known.Code, language.Code))).ToArray();
        return (games.FirstOrDefault(language => Same(language.Code, system.Name)) ??
                games.FirstOrDefault(language => Same(Family(language.Code), Family(system.Name))))?.Code ?? English;
    }

    /// <summary>Shows the launcher in this language from now on. A shell then fills its window again.</summary>
    public static void Use(string code, GameDefinition definition)
    {
        if (code == "marked") { UiText.MarkEverything(); return; }   // for tests
        if (Same(code, English)) { UiText.Use(English, null, definition.Languages.FirstOrDefault(language => Same(language.Code, English))?.Texts); return; }
        UiText.Use(code, BuiltIn.FirstOrDefault(language => Same(language.Code, code))?.Texts, definition.Languages.FirstOrDefault(language => Same(language.Code, code))?.Texts);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Family(string code) => code.Split('-', '_')[0];

    /// <summary>A game's list can grow while the launcher runs (packs the player adds), so it is read again each time (0.24.0).</summary>
    private sealed class TranslatedChoices(IReadOnlyList<ChoiceItem> source) : IReadOnlyList<ChoiceItem>
    {
        private static ChoiceItem Shown(ChoiceItem choice) => UiText.GameText(choice.Label) is var label && label == choice.Label ? choice : choice with { Label = label };
        public int Count => source.Count;
        public ChoiceItem this[int index] => Shown(source[index]);
        public IEnumerator<ChoiceItem> GetEnumerator() => source.Select(Shown).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>The definition in the language in use. Ids, sections and stored values stay as they are; only what is shown changes.</summary>
    internal static GameDefinition Translate(GameDefinition definition) => definition with
    {
        Description = UiText.GameText(definition.Description),
        Options = definition.Options.Select(option => option with
        {
            Label = UiText.GameText(option.Label),
            Help = UiText.GameText(option.Help),
            Choices = option.Choices is { } choices ? new TranslatedChoices(choices) : null,
            Picker = option.Picker is { FilterName.Length: > 0 } picker ? picker with { FilterName = UiText.GameText(picker.FilterName) } : option.Picker,
            Original = option
        }).ToArray(),
        SectionIntros = definition.SectionIntros.ToDictionary(pair => pair.Key, pair => UiText.GameText(pair.Value), StringComparer.Ordinal)
    };

    /// <summary>
    /// A language file for a game to translate: every text the launcher shows from this adapter, with the translations
    /// <paramref name="existing"/> already has and "" for the rest. Texts the launcher translates itself are left out, and
    /// texts the game builds while running (readiness, results) have to be added by hand. <paramref name="more"/>: texts of
    /// parts this library does not know, such as controller actions.
    /// </summary>
    public static string Template(IGameAdapter adapter, string code, UiLanguage? existing = null, IEnumerable<string?>? more = null)
    {
        var definition = adapter.Definition;
        var texts = new List<string?> { definition.Description, definition.Theme.Kicker };
        foreach (var option in definition.Options)
        {
            texts.Add(option.Section); texts.Add(option.Label); texts.Add(option.Help); texts.Add(option.Picker?.FilterName);
            if (option.Choices is { } choices) texts.AddRange(choices.Select(choice => choice.Label));
        }
        texts.AddRange(definition.SectionIntros.Values);
        texts.AddRange(adapter.Profiles.Select(profile => profile.Title));
        if (adapter is IGamePresets presets) foreach (var preset in presets.Presets) { texts.Add(preset.Title); texts.Add(preset.Description); }
        if (adapter is IGameTools tools) foreach (var tool in tools.Tools) { texts.Add(tool.Title); texts.Add(tool.Description); }
        if (adapter is IGameCredits { Credits: { } credits })
        {
            texts.Add(credits.Intro); texts.Add(credits.Closing);
            texts.AddRange(credits.Links.Select(link => link.Label));
            foreach (var group in credits.Groups) { texts.Add(group.Title); texts.Add(group.Note); texts.AddRange(group.Entries.Select(entry => entry.Role)); }
        }
        if (adapter is IGameTexts own) texts.AddRange(own.MoreTexts);
        if (more is not null) texts.AddRange(more);
        var kit = BuiltIn.FirstOrDefault(language => Same(language.Code, code));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in texts)
            if (!string.IsNullOrWhiteSpace(text) && kit?.Texts.ContainsKey(text) != true) result.TryAdd(text, existing?.Texts.GetValueOrDefault(text) ?? "");
        if (existing is not null) foreach (var pair in existing.Texts) result.TryAdd(pair.Key, pair.Value);   // added by hand
        return JsonSerializer.Serialize(new { language = code, name = existing?.Name ?? kit?.Name ?? code, texts = result },
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}

/// <summary>
/// For a game with texts the kit cannot find in its definition: what it says when something must be chosen first, reasons an
/// option is unavailable, track titles. They are listed in the file <c>--language-template</c> writes. Optional.
/// </summary>
public interface IGameTexts
{
    IEnumerable<string> MoreTexts { get; }
}
