using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>
/// Optional (0.19.0): settings that cannot be used together. The launcher asks when a settings page opens and once after
/// each change, so an answer may look at the disk. What it lists is greyed out with its reason; the stored values are
/// never changed, and still validate and save. Games that do not implement it see no change.
/// </summary>
public interface IOptionAvailability
{
    /// <summary>What cannot be used with <paramref name="values"/> (every option's current value). Return
    /// <see cref="OptionAvailability.Everything"/> when nothing is ruled out.</summary>
    OptionAvailability CheckOptions(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values);
}

/// <summary>
/// Options and choices that cannot be used right now, each with a reason in plain words for the player. IDs and values
/// the game does not declare are ignored.
/// </summary>
public sealed class OptionAvailability
{
    /// <summary>Nothing is ruled out.</summary>
    public static OptionAvailability Everything => new();

    private readonly Dictionary<string, string> options = new(StringComparer.Ordinal);
    private readonly Dictionary<(string OptionId, string Value), string> choices = new();
    private readonly Dictionary<string, string> notes = new(StringComparer.Ordinal);

    /// <summary>Greys out a whole option; <paramref name="reason"/> is shown under it, e.g. "The German script has its own font."</summary>
    public OptionAvailability Disable(string optionId, string reason)
    {
        options[optionId] = Words(reason);
        return this;
    }

    /// <summary>Greys out one value of a Choice option; the list shows it as "Label (reason)", e.g. "needs its .ips file".</summary>
    public OptionAvailability DisableChoice(string optionId, string value, string reason)
    {
        choices[(optionId, value)] = Words(reason);
        return this;
    }

    /// <summary>
    /// Shows a line under an option that stays usable, for a partial conflict, e.g. "Portraits is set to GBA, so the menus
    /// show the GBA faces." When the option is also greyed out, its reason is shown instead. A blank note is ignored.
    /// </summary>
    public OptionAvailability Note(string optionId, string note)
    {
        if (!string.IsNullOrWhiteSpace(note)) notes[optionId] = note.Trim();
        return this;
    }

    private static string Words(string reason) => string.IsNullOrWhiteSpace(reason) ? Tr("Not available with your other settings.") : reason.Trim();

    public IReadOnlyDictionary<string, string> Options => options;
    public IReadOnlyDictionary<(string OptionId, string Value), string> Choices => choices;
    public IReadOnlyDictionary<string, string> Notes => notes;

    /// <summary>
    /// Why the player cannot change <paramref name="option"/> now, or null. An on/off choice (shown as a switch) is also
    /// ruled out when the value it would switch to is.
    /// </summary>
    public string? ReasonFor(OptionDefinition option, JsonElement current)
    {
        if (options.TryGetValue(option.Id, out var reason)) return reason;
        if (!option.IsOnOffChoice(out var on, out var off) || current.ValueKind != JsonValueKind.String) return null;
        return ReasonFor(option, current.GetString() == on ? off : on);
    }

    /// <summary>Why this value of a Choice option cannot be picked, or null.</summary>
    public string? ReasonFor(OptionDefinition option, string value) => choices.TryGetValue((option.Id, value), out var reason) ? GameText(reason) : null;

    /// <summary>
    /// The line shown under <paramref name="option"/>: why it is greyed out, or why its current value does not work
    /// and the game's <see cref="Note"/>, or null.
    /// </summary>
    public string? NoteFor(OptionDefinition option, JsonElement current)
    {
        if (ReasonFor(option, current) is { } reason) return reason;
        var note = notes.GetValueOrDefault(option.Id);
        if (option.Kind != OptionKind.Choice || current.ValueKind != JsonValueKind.String || current.GetString() is not { } value || ReasonFor(option, value) is not { } why) return note;
        var problem = (option.Choices?.FirstOrDefault(choice => choice.Value == value)?.Label ?? value) + ": " + why;
        return note is null ? problem : problem + "\n" + note;
    }

    /// <summary>A choice as the list shows it: "Label", or "Label (reason)" when it cannot be picked.</summary>
    public string LabelFor(OptionDefinition option, ChoiceItem choice) =>
        ReasonFor(option, choice.Value) is { } reason ? $"{choice.Label} ({reason.TrimEnd('.')})" : choice.Label;

    /// <summary>
    /// The next index from <paramref name="from"/> in direction <paramref name="step"/> (1 or -1) that can be picked, skipping
    /// those that cannot; <paramref name="from"/> itself when there is none.
    /// </summary>
    public static int NextIndex(int count, int from, int step, Func<int, bool> canPick, bool wrap = false)
    {
        for (var moved = 1; moved <= count; moved++)
        {
            var index = from + moved * step;
            if (wrap) index = (index % count + count) % count;
            else if (index < 0 || index >= count) break;
            if (canPick(index)) return index;
        }
        return from;
    }
}
