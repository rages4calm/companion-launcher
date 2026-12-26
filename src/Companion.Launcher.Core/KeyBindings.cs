using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>
/// Keyboard keys as SDL names them (0.12.0): the value a <see cref="OptionKind.Key"/> option stores, e.g. "Right Shift",
/// "F1", "Shift+F1", "Ctrl+R" or "None". These are the names SDL_GetKeyFromName reads (case-insensitively), so an engine can
/// take the value straight from its config file; chords use "Ctrl+", "Shift+" and "Alt+" prefixes, the form snesrecomp's
/// [KeyMap] reads. <see cref="Display"/> turns a value into what the player sees.
/// </summary>
public static class KeyNames
{
    public const string None = "None";

    static readonly string[] Named =
    [
        "Return", "Escape", "Backspace", "Tab", "Space", "Delete", "Insert", "Home", "End", "PageUp", "PageDown",
        "Up", "Down", "Left", "Right", "CapsLock", "Numlock", "ScrollLock", "PrintScreen", "Pause", "Application", "Menu",
        "Left Ctrl", "Left Shift", "Left Alt", "Left GUI", "Right Ctrl", "Right Shift", "Right Alt", "Right GUI",
        "Keypad /", "Keypad *", "Keypad -", "Keypad +", "Keypad Enter", "Keypad .", "Keypad =",
        "Keypad 0", "Keypad 1", "Keypad 2", "Keypad 3", "Keypad 4", "Keypad 5", "Keypad 6", "Keypad 7", "Keypad 8", "Keypad 9",
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "F13", "F14", "F15", "F16", "F17", "F18", "F19", "F20", "F21", "F22", "F23", "F24",
        "-", "=", "[", "]", "\\", ";", "'", "`", ",", ".", "/", "#",
    ];

    static readonly Dictionary<string, string> Canonical = BuildCanonical();

    static Dictionary<string, string> BuildCanonical()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Named) names[name] = name;
        for (var c = 'A'; c <= 'Z'; c++) names[c.ToString()] = c.ToString();
        for (var c = '0'; c <= '9'; c++) names[c.ToString()] = c.ToString();
        // Names other tools write for the same keys.
        names["Enter"] = "Return";
        names["Esc"] = "Escape";
        names["Page Up"] = "PageUp";
        names["Page Down"] = "PageDown";
        names["Caps Lock"] = "CapsLock";
        names["Num Lock"] = "Numlock";
        names["NumLock"] = "Numlock";
        names["Scroll Lock"] = "ScrollLock";
        names["Print Screen"] = "PrintScreen";
        names["Left Windows"] = "Left GUI";
        names["Right Windows"] = "Right GUI";
        return names;
    }

    /// <summary>Every single key name this kit offers, in SDL's spelling.</summary>
    public static IReadOnlyCollection<string> All => Canonical.Values.Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>True for Ctrl, Shift, Alt and the GUI (Windows/Command) keys on either side.</summary>
    public static bool IsModifier(string key) => key is "Left Ctrl" or "Right Ctrl" or "Left Shift" or "Right Shift" or
        "Left Alt" or "Right Alt" or "Left GUI" or "Right GUI";

    /// <summary>
    /// The value in canonical form ("shift+f1" → "Shift+F1", "" → "None"), or null when it is not a key this kit knows.
    /// Without <paramref name="chords"/> a value with modifiers is refused.
    /// </summary>
    public static string? Normalize(string? value, bool chords = true)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0 || text.Equals(None, StringComparison.OrdinalIgnoreCase)) return None;
        bool ctrl = false, shift = false, alt = false;
        while (true)
        {
            if (Strip(ref text, "Ctrl+") || Strip(ref text, "Control+")) ctrl = true;
            else if (Strip(ref text, "Shift+")) shift = true;
            else if (Strip(ref text, "Alt+")) alt = true;
            else break;
        }
        if (!Canonical.TryGetValue(text, out var key)) return null;
        if ((ctrl || shift || alt) && (!chords || IsModifier(key))) return null;
        return Compose(ctrl, shift, alt, key);
    }

    static bool Strip(ref string text, string prefix)
    {
        if (text.Length <= prefix.Length || !text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        text = text[prefix.Length..];
        return true;
    }

    /// <summary>"Ctrl+Shift+Alt+Key" in that order, for a key already in SDL spelling.</summary>
    public static string Compose(bool ctrl, bool shift, bool alt, string key) =>
        (ctrl ? "Ctrl+" : "") + (shift ? "Shift+" : "") + (alt ? "Alt+" : "") + key;

    /// <summary>What the player reads: "Right Shift", "Shift+F1", "Enter", "Page Up", "Numpad 4", or "None".</summary>
    public static string Display(string? value)
    {
        if (Normalize(value) is not { } key) return value ?? "";
        if (key == None) return Tr("None", "key");
        var split = key.Length < 2 ? -1 : key.LastIndexOf('+', key.Length - 2);
        var prefix = split < 0 ? "" : key[..(split + 1)];
        var name = split < 0 ? key : key[(split + 1)..];
        var gui = OperatingSystem.IsMacOS() ? "Command" : OperatingSystem.IsWindows() ? "Windows" : "Super";
        name = name switch
        {
            "Return" => "Enter",
            "PageUp" => "Page Up",
            "PageDown" => "Page Down",
            "CapsLock" => "Caps Lock",
            "Numlock" => "Num Lock",
            "ScrollLock" => "Scroll Lock",
            "PrintScreen" => "Print Screen",
            "Escape" => "Esc",
            "Left GUI" => TrF($"Left {gui}"),
            "Right GUI" => TrF($"Right {gui}"),
            "Left Shift" => Tr("Left Shift"), "Right Shift" => Tr("Right Shift"),
            "Left Ctrl" => Tr("Left Ctrl"), "Right Ctrl" => Tr("Right Ctrl"),
            "Left Alt" => Tr("Left Alt"), "Right Alt" => Tr("Right Alt"),
            "Space" => Tr("Space"), "Up" => Tr("Up"), "Down" => Tr("Down"), "Left" => Tr("Left"), "Right" => Tr("Right"),
            _ when name.StartsWith("Keypad ", StringComparison.Ordinal) => TrF($"Numpad {name[7..]}"),
            _ => name
        };
        return prefix + name;
    }

    /// <summary>True when two values are the same key (case and spelling aside). "None" matches nothing.</summary>
    public static bool Same(string? a, string? b) =>
        Normalize(a) is { } x && x != None && string.Equals(x, Normalize(b), StringComparison.Ordinal);

    /// <summary>Splits a comma list such as snesrecomp's "Load = Shift+F1,Shift+F2,..." into single values.</summary>
    public static IReadOnlyList<string> SplitList(string? list) =>
        (list ?? "").Split(',').Select(item => item.Trim()).Select(item => item.Length == 0 ? None : item).ToArray();

    /// <summary>
    /// Joins single values back into a comma list. The comma key itself has no spelling in one (it would read as two empty
    /// entries and move every key after it), so it is refused with a message for the player.
    /// </summary>
    public static string JoinList(IEnumerable<string> values)
    {
        var items = values.ToArray();
        if (items.FirstOrDefault(item => item.Contains(',')) is { } comma)
            throw new InvalidOperationException(TrF($"\"{Display(comma)}\" cannot be used here, because the game separates these keys with commas. Choose another key."));
        return string.Join(",", items);
    }

    /// <summary>
    /// For each <see cref="OptionKind.Key"/> option among <paramref name="options"/> (shells pass one page's options),
    /// the labels of the other options bound to the same key. Options with no clash are left out.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Conflicts(IEnumerable<OptionDefinition> options, IReadOnlyDictionary<string, JsonElement> values)
    {
        var keys = options.Where(option => option.Kind == OptionKind.Key)
            .Select(option => (option, value: values.TryGetValue(option.Id, out var saved) && saved.ValueKind == JsonValueKind.String ? Normalize(saved.GetString()) : null))
            .Where(pair => pair.value is { } value && value != None)
            .ToList();
        var found = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (option, value) in keys)
        {
            var others = keys.Where(other => other.option.Id != option.Id && other.value == value).Select(other => other.option.Label).ToArray();
            if (others.Length > 0) found[option.Id] = others;
        }
        return found;
    }

    /// <summary>"Also used by Jump and Run." for a conflict list, or null when there is none.</summary>
    public static string? ConflictText(IReadOnlyList<string>? others) => others is not { Count: > 0 } ? null :
        TrF($"Also used by {(others.Count == 1 ? others[0] : string.Join(", ", others.Take(others.Count - 1)) + Tr(" and ") + others[^1])}.");
}

public enum KeyCaptureOutcome { Waiting, Bound, Cancelled }

public readonly record struct KeyCaptureResult(KeyCaptureOutcome Outcome, string? Value = null);

/// <summary>
/// "Press a key…" for one <see cref="OptionKind.Key"/> option, shared by the shells, which feed it SDL key names.
/// Escape cancels; every other key binds, Backspace and Delete included (they are real game keys: snesrecomp rewinds on
/// Backspace), so clearing to "None" is a separate gesture the shells give when not listening. With chords, a modifier
/// pressed and released on its own binds itself ("Right Shift"), and a modifier held while another key goes down makes
/// a chord ("Shift+F1"). Without chords, the first key binds, modifiers included, and held modifiers are ignored.
/// </summary>
public sealed class KeyCapture(bool chords)
{
    string? heldModifier;

    public bool Chords { get; } = chords;

    public KeyCaptureResult Down(string key, bool ctrl, bool shift, bool alt)
    {
        if (key == "Escape" && !ctrl && !shift && !alt) return new(KeyCaptureOutcome.Cancelled);
        if (!Chords) return new(KeyCaptureOutcome.Bound, key);
        if (KeyNames.IsModifier(key))
        {
            heldModifier ??= key;
            return new(KeyCaptureOutcome.Waiting);
        }
        heldModifier = null;
        return new(KeyCaptureOutcome.Bound, KeyNames.Compose(ctrl, shift, alt, key));
    }

    /// <summary>A key released. A shell that cannot tell left from right on release may pass either side.</summary>
    public KeyCaptureResult Up(string key)
    {
        if (!Chords || heldModifier is null || Family(key) != Family(heldModifier)) return new(KeyCaptureOutcome.Waiting);
        var bound = heldModifier;
        heldModifier = null;
        return new(KeyCaptureOutcome.Bound, bound);
    }

    static string Family(string key) => key.Replace("Left ", "", StringComparison.Ordinal).Replace("Right ", "", StringComparison.Ordinal);
}
