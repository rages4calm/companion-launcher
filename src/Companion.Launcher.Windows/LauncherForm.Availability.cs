using System.Text.Json;
using Companion.Launcher.Core;

namespace Companion.Launcher.Windows;

/// <summary>Options and choices the game rules out for the current settings (0.19.0, <see cref="IOptionAvailability"/>).</summary>
public sealed partial class LauncherForm
{
    private OptionAvailability? availability;   // this page's answer; asked once per page and once per change
    private bool revertingChoice;

    private OptionAvailability AskAvailability()
    {
        var answer = controller.CheckAvailability();
        if (controller.AvailabilityError is { } error) Notify(TrF($"Could not check which settings go together: {error}"), true);
        return answer;
    }

    private JsonElement CurrentValue(OptionDefinition option) =>
        controller.Snapshot.Values.TryGetValue(option.Id, out var saved) ? saved : option.DefaultValue;

    /// <summary>Asks the game again and updates the options on this page in place.</summary>
    private void RefreshAvailability()
    {
        var shown = controller.Definition.Options
            .Select(option => (option, input: page.Controls.Find("option:" + option.Id, true).FirstOrDefault())).Where(pair => pair.input is not null).ToList();
        if (shown.Count == 0) return;
        availability = AskAvailability();
        page.SuspendLayout();
        foreach (var (option, input) in shown) ShowAvailability(option, input!);
        page.ResumeLayout(true);
    }

    private void ShowAvailability(OptionDefinition option, Control input)
    {
        availability ??= AskAvailability();
        var value = CurrentValue(option);
        var reason = availability.ReasonFor(option, value);
        var text = availability.NoteFor(option, value);
        if (input is ComboBox choice) ShowChoices(option, choice, availability);
        if (page.Controls.Find("option-note:" + option.Id, true).FirstOrDefault() is AvailabilityNote note)
        {
            note.Explain(option.Label, text, reason is not null);
        }
        if (page.Controls.Find("option-label:" + option.Id, true).FirstOrDefault() is Label label) label.ForeColor = reason is null ? palette.Text : palette.Muted;
        input.AccessibleDescription = text is null ? option.Help : (reason is null ? text : TrF($"Not available. {reason}")) + (string.IsNullOrEmpty(option.Help) ? "" : " " + option.Help);
        input.Enabled = reason is null;
        if (page.Controls.Find("browse:" + option.Id, true).FirstOrDefault() is { } browse) browse.Enabled = reason is null;
    }

    private static void ShowChoices(OptionDefinition option, ComboBox choice, OptionAvailability available)
    {
        var width = choice.Width;
        foreach (var item in choice.Items.OfType<OptionItem>())
        {
            item.Reason = available.ReasonFor(option, item.Choice.Value);
            item.Shown = available.LabelFor(option, item.Choice);
            if (item.Reason is not null) width = Math.Max(width, TextRenderer.MeasureText(item.Shown, choice.Font).Width + Px(30));
        }
        choice.DropDownWidth = Math.Clamp(width, 1, Px(900));   // the list is as wide as its longest reason needs
        choice.Invalidate();
    }

    private static int NextChoice(ComboBox choice, int step, bool wrap) => OptionAvailability.NextIndex(choice.Items.Count, choice.SelectedIndex, step,
        index => choice.Items[index] is not OptionItem { Reason: not null }, wrap);

    /// <summary>Saves the picked choice. One that cannot be picked is refused; the arrow keys and the wheel pass over it.</summary>
    private void WatchChoice(OptionDefinition option, ComboBox choice)
    {
        choice.SelectedIndexChanged += (_, _) =>
        {
            if (revertingChoice || choice.SelectedItem is not OptionItem item) return;
            var saved = CurrentValue(option).GetString();
            if (item.Reason is { } reason && item.Choice.Value != saved)
            {
                revertingChoice = true;
                try { choice.SelectedIndex = choice.Items.Cast<OptionItem>().ToList().FindIndex(other => other.Choice.Value == saved); }
                finally { revertingChoice = false; }
                sounds.Play(UiSound.Error);
                Notify(TrF($"{item.Choice.Label} is not available: {reason}"), true);
                return;
            }
            CommitOption(option, JsonSerializer.SerializeToElement(item.Choice.Value));
        };
        bool Step(int step)
        {
            if (!choice.Items.OfType<OptionItem>().Any(item => item.Reason is not null)) return false;   // the usual handling
            choice.SelectedIndex = NextChoice(choice, step, wrap: false);
            return true;
        }
        choice.KeyDown += (_, args) =>
        {
            if (args.Modifiers == Keys.None && args.KeyCode is Keys.Up or Keys.Down or Keys.Left or Keys.Right && !args.Alt)
                args.Handled = Step(args.KeyCode is Keys.Down or Keys.Right ? 1 : -1);
        };
        choice.MouseWheel += (_, args) =>
        {
            if (!choice.DroppedDown && args is HandledMouseEventArgs wheel) wheel.Handled = Step(args.Delta < 0 ? 1 : -1);
        };
    }
}

/// <summary>
/// The line under a greyed-out option that says why. Tab and the controller stop on it, so the reason can be read and
/// scrolled to although the greyed control itself is passed over.
/// </summary>
internal sealed class AvailabilityNote : Control
{
    private readonly LauncherPalette palette;

    public AvailabilityNote(LauncherPalette palette)
    {
        this.palette = palette;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Font = LauncherPalette.Font(10.5f);
        AccessibleRole = AccessibleRole.StaticText;
        Margin = Pad(3, 8, 3, 4);   // room for the controller's focus ring
        TabStop = false;
    }

    public void Explain(string option, string? text, bool disabled)
    {
        TabStop = disabled;
        AccessibleName = text is null ? "" : disabled ? TrF($"{option} is not available. {text}") : $"{option}. {text}";
        Visible = text is not null;
        Text = text ?? "";
        Invalidate();
    }

    /// <summary>The row height that shows every word at this width, margins included.</summary>
    public int HeightFor(int width) => TextRenderer.MeasureText(Text, Font, new Size(Math.Max(Px(100), width - Margin.Horizontal), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Px(4) + Margin.Vertical;

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor is { A: > 0 } back ? back : palette.Surface);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, palette.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, palette.Text, palette.Surface);
    }
}
