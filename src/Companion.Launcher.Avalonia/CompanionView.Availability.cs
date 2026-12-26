using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Companion.Launcher.Core;

namespace Companion.Launcher.Avalonia;

/// <summary>Options and choices the game rules out for the current settings (0.19.0, <see cref="IOptionAvailability"/>).</summary>
public sealed partial class CompanionView
{
    OptionAvailability? availability;   // this page's answer; asked once per page and once per change
    readonly HashSet<Control> unavailable = new();
    bool settingChoice;

    OptionAvailability AskAvailability()
    {
        var answer = controller.CheckAvailability();
        if (controller.AvailabilityError is { } error) Notify(TrF($"Could not check which settings go together: {error}"), true);
        return answer;
    }

    /// <summary>Asks the game again and updates the options on this page in place.</summary>
    void RefreshAvailability()
    {
        var inputs = page.GetLogicalDescendants().OfType<Control>().Where(control => control.Name?.StartsWith("option:", StringComparison.Ordinal) == true)
            .ToDictionary(control => control.Name!["option:".Length..], StringComparer.Ordinal);
        if (inputs.Count == 0) return;
        availability = AskAvailability();
        foreach (var option in controller.Definition.Options)
            if (inputs.TryGetValue(option.Id, out var input)) ShowAvailability(option, input);
    }

    void ShowAvailability(OptionDefinition option, Control input)
    {
        availability ??= AskAvailability();
        var value = controller.Snapshot.Values[option.Id];
        var reason = availability.ReasonFor(option, value);
        var text = availability.NoteFor(option, value);
        if (input is ComboBox choice) ShowChoices(option, choice, availability);
        foreach (var block in page.GetLogicalDescendants().OfType<TextBlock>().ToList())
        {
            if (block.Name == "option-label:" + option.Id) block.Foreground = reason is null ? foreground : muted;
            else if (block is AvailabilityNote note && block.Name == "option-note:" + option.Id)
            {
                note.Text = text ?? "";
                note.IsVisible = text is not null;
                note.Focusable = reason is not null;
                AutomationProperties.SetName(note, text is null ? "" : reason is null ? $"{option.Label}. {text}" : TrF($"{option.Label} is not available. {text}"));
            }
        }
        AutomationProperties.SetName(input, option.Label);
        AutomationProperties.SetHelpText(input, text is null ? option.Help : ((reason is null ? text : TrF($"Not available. {reason}")) + " " + option.Help).Trim());
        var controls = page.GetLogicalDescendants().OfType<Control>().Where(control => control == input || control.Name == "browse:" + option.Id);
        foreach (var control in controls)
        {
            if (reason is null) unavailable.Remove(control); else unavailable.Add(control);
            control.IsEnabled = !busy && reason is null;
        }
    }

    ComboBox ChoiceBox(OptionDefinition option, string? value)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var choice in option.Choices!) box.Items.Add(new ComboBoxItem { Content = choice.Label, Tag = choice });
        box.SelectedIndex = IndexOf(box, value);
        box.SelectionChanged += (_, _) =>
        {
            if (settingChoice || box.SelectedItem is not ComboBoxItem { Tag: ChoiceItem picked }) return;
            var saved = controller.Snapshot.Values[option.Id].GetString();
            if (picked.Value != saved && availability?.ReasonFor(option, picked.Value) is { } reason)
            {
                Select(box, IndexOf(box, saved));
                sounds.Play(UiSound.Error);
                Notify(TrF($"{picked.Label} is not available: {reason}"), true);
                return;
            }
            CommitOption(option, OptionValue.From(picked.Value));
        };
        return box;
    }

    static int IndexOf(ComboBox box, string? value) => box.Items.OfType<ComboBoxItem>().ToList().FindIndex(item => item.Tag is ChoiceItem choice && choice.Value == value);

    void Select(ComboBox box, int index)
    {
        settingChoice = true;
        try { box.SelectedIndex = index; }
        finally { settingChoice = false; }
    }

    void ShowChoices(OptionDefinition option, ComboBox box, OptionAvailability available)
    {
        var redraw = false;
        foreach (var item in box.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is not ChoiceItem choice) continue;
            item.IsEnabled = available.ReasonFor(option, choice.Value) is null;
            var words = available.LabelFor(option, choice);
            if (words.Equals(item.Content)) continue;
            item.Content = words;
            redraw |= item == box.SelectedItem;
        }
        // The closed box keeps the words it had when the item was selected: select it again, after this event.
        if (redraw) Dispatcher.UIThread.Post(() => { var index = box.SelectedIndex; Select(box, -1); Select(box, index); });
    }

    static int NextChoice(ComboBox box, int step, bool wrap) =>
        OptionAvailability.NextIndex(box.ItemCount, box.SelectedIndex, step, index => box.Items[index] is not Control { IsEnabled: false }, wrap);
}

/// <summary>
/// The line under a greyed-out option that says why. Tab and the controller stop on it, so the reason can be read and
/// scrolled to although the greyed control itself is passed over.
/// </summary>
internal sealed class AvailabilityNote : TextBlock
{
    protected override Type StyleKeyOverride => typeof(TextBlock);
}
