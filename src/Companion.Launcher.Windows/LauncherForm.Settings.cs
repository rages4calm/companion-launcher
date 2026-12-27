using System.Drawing.Drawing2D;
using System.Reflection;
using System.Text.Json;
using Companion.Launcher.Core;

namespace Companion.Launcher.Windows;

/// <summary>
/// Settings that save the moment they change (0.9.0): switches, Browse buttons, a per-option refusal message,
/// "Undo last change", and the version + "Check for updates" footer in the sidebar.
/// </summary>
public sealed partial class LauncherForm
{
    private readonly Dictionary<string, string> optionErrors = new(StringComparer.Ordinal);
    private (string Id, Action Save)? pendingEdit;
    private bool committingExtensions;

    private void AddOptionControl(OptionDefinition option)
    {
        var value = controller.Snapshot.Values.TryGetValue(option.Id, out var saved) ? saved : option.DefaultValue;
        Control input;
        Control? named = null;
        if (option.Kind == OptionKind.Boolean || option.IsOnOffChoice(out _, out _))
        {
            option.IsOnOffChoice(out var onValue, out var offValue);
            var on = option.Kind == OptionKind.Boolean ? value.ValueKind == JsonValueKind.True : value.GetString() == onValue;
            var toggle = new OnOffSwitch(palette) { Checked = on };
            toggle.CheckedChanged += (_, _) => CommitOption(option, option.Kind == OptionKind.Boolean
                ? JsonSerializer.SerializeToElement(toggle.Checked)
                : JsonSerializer.SerializeToElement(toggle.Checked ? onValue : offValue));
            input = toggle;
        }
        else switch (option.Kind)
        {
            case OptionKind.Integer:
                var number = new NumericUpDown { Minimum = option.Minimum ?? int.MinValue, Maximum = option.Maximum ?? int.MaxValue, Increment = option.Step ?? 1, BackColor = palette.Surface, ForeColor = palette.Text, BorderStyle = BorderStyle.FixedSingle };
                number.Value = Math.Clamp(value.GetInt32(), number.Minimum, number.Maximum);
                number.ValueChanged += (_, _) => CommitOption(option, JsonSerializer.SerializeToElement((int)number.Value));
                input = number;
                break;
            case OptionKind.Choice:
                var choice = new ComboBox();
                ConfigureChoice(choice);
                var choices = option.Choices ?? throw new InvalidOperationException("This choice has no values: " + option.Label);
                foreach (var item in choices) choice.Items.Add(new OptionItem(item));
                var selected = choices.Select((item, index) => (item, index)).FirstOrDefault(pair => pair.item.Value == value.GetString());
                choice.SelectedIndex = selected.item is null ? -1 : selected.index;
                WatchChoice(option, choice);
                input = choice;
                break;
            case OptionKind.Text:
                input = TypedText(option, value.GetString() ?? "");
                break;
            case OptionKind.Path:
                var path = TypedText(option, value.GetString() ?? "");
                named = path;
                var browse = palette.Button(Tr("Browse…"), () => Browse(option, path), width: 112);
                browse.Name = "browse:" + option.Id;
                browse.AccessibleName = TrF($"Browse for {option.Label}");
                browse.Dock = DockStyle.Right;
                browse.Margin = Padding.Empty;
                browse.Height = Px(34);
                path.Dock = DockStyle.Fill;
                var holder = new Panel { Height = Px(36), Padding = Padding.Empty };
                holder.Controls.Add(path);
                holder.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Px(8) });
                holder.Controls.Add(browse);
                input = holder;
                break;
            case OptionKind.Key:
                var key = new KeyCaptureBox(palette, value.GetString() ?? KeyNames.None, option.KeyChords);
                key.Bound += bound =>
                {
                    CommitOption(option, JsonSerializer.SerializeToElement(bound));
                    RefreshKeyConflicts();
                };
                input = key;
                break;
            default: throw new InvalidOperationException("Unsupported option type: " + option.Kind);
        }
        named ??= input;
        named.Name = "option:" + option.Id;
        named.AccessibleName = option.Label;
        named.AccessibleDescription = option.Help;
        AddOptionRow(option, input);
        ShowAvailability(option, named);
    }

    /// <summary>Marks Key options on this page bound to the same key (0.12.0): the box edged, and "Also used by …" below it.</summary>
    private void RefreshKeyConflicts()
    {
        var keys = Descendants(page).OfType<KeyCaptureBox>().ToList();
        if (keys.Count == 0) return;
        var ids = keys.Select(box => box.Name["option:".Length..]).ToHashSet(StringComparer.Ordinal);
        var conflicts = KeyNames.Conflicts(controller.Definition.Options.Where(option => ids.Contains(option.Id)), controller.Snapshot.Values);
        foreach (var box in keys)
        {
            var id = box.Name["option:".Length..];
            conflicts.TryGetValue(id, out var others);
            box.Clashes = others is not null;
            if (page.Controls.Find("option-conflict:" + id, true).FirstOrDefault() is Label label)
            {
                label.Text = KeyNames.ConflictText(others) ?? "";
                label.Visible = others is not null;
            }
        }
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    /// <summary>A text box that saves when the player leaves it or presses Enter (not on every keystroke).</summary>
    private TextBox TypedText(OptionDefinition option, string text)
    {
        var box = new TextBox { Text = text, BackColor = palette.Surface, ForeColor = palette.Text, BorderStyle = BorderStyle.FixedSingle, Font = LauncherPalette.Font(11) };
        box.TextChanged += (_, _) => pendingEdit = (option.Id, () => CommitOption(option, JsonSerializer.SerializeToElement(box.Text)));
        box.Leave += (_, _) => FlushPendingEdit();
        box.KeyDown += (_, args) =>
        {
            if (args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            FlushPendingEdit();
        };
        return box;
    }

    private void Browse(OptionDefinition option, TextBox box)
    {
        if (PickFor(option, box.Text) is not { } chosen) return;
        box.Text = chosen;
        FlushPendingEdit();
    }

    /// <summary>Opens the native file or folder picker for a path option; null when the player cancels.</summary>
    private string? PickFor(OptionDefinition option, string current)
    {
        if (PickPath is not null) return PickPath("option:" + option.Id);   // test hook (see the Music page)
        if (option.Picker?.Target == PathTarget.Folder)
        {
            using var dialog = new FolderBrowserDialog { Description = option.Label, UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(current)) dialog.InitialDirectory = current;
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
        }
        using var files = new OpenFileDialog { Title = option.Label, CheckFileExists = true, Filter = FileFilterFor(option.Picker) };
        try
        {
            var folder = Path.GetDirectoryName(current);
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) files.InitialDirectory = folder;
        }
        catch (ArgumentException) { }
        return files.ShowDialog(this) == DialogResult.OK ? files.FileName : null;
    }

    private string playChooseKey = "";

    /// <summary>
    /// The Play page's "before you play" list (0.9.1): each option the adapter names in <see cref="Readiness.Choose"/>, with a
    /// Browse button for a path and a way to its page for anything else, so setting up never sends the player hunting.
    /// </summary>
    private void AddPlayChoices(Readiness readiness)
    {
        var wanted = readiness.Choose.Select(id => controller.Definition.Options.FirstOrDefault(option => option.Id == id)).OfType<OptionDefinition>().ToList();
        playChooseKey = string.Join("|", wanted.Select(option => option.Id));
        foreach (var option in wanted)
        {
            var value = controller.Snapshot.Values.TryGetValue(option.Id, out var saved) && saved.ValueKind == JsonValueKind.String ? saved.GetString() ?? "" : "";
            var card = new TableLayoutPanel { Name = "play.choose:" + option.Id, ColumnCount = 2, RowCount = 2, Height = Px(78), Margin = Pad(0, 0, 0, 10), Padding = Pad(18, 12, 18, 12), BackColor = palette.Surface };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(150)));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(26)));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var name = palette.Label(TrF($"Choose {LowerFirst(option.Label)}"), 12, palette.Accent);
            name.Font = LauncherPalette.Font(12, FontStyle.Bold);
            name.Margin = Padding.Empty;
            card.Controls.Add(name, 0, 0);
            optionErrors.TryGetValue(option.Id, out var refused);
            var detail = palette.Label(refused ?? (value.Length > 0 ? option.Choices?.FirstOrDefault(choice => choice.Value == value)?.Label ?? value : option.Help), 10, refused is null ? palette.Muted : palette.Error);
            detail.Name = "option-error:" + option.Id;
            detail.AutoSize = false;
            detail.AutoEllipsis = true;
            detail.Dock = DockStyle.Fill;
            detail.Margin = Padding.Empty;
            card.Controls.Add(detail, 0, 1);
            Button action;
            if (option.Kind == OptionKind.Path)
            {
                action = palette.Button(Tr("Browse…"), () =>
                {
                    if (PickFor(option, value) is not { } chosen) return;
                    CommitOption(option, JsonSerializer.SerializeToElement(chosen));
                    if (IsHandleCreated) BeginInvoke(RebuildPage); else RebuildPage();
                }, primary: true, width: 140);
                action.Name = "play.browse:" + option.Id;
                action.AccessibleName = TrF($"Browse for {option.Label}");
            }
            else
            {
                action = palette.Button(TrF($"Open {GameText(option.Section)}"), () => ShowPage("section:" + option.Section), width: 140);
                action.Name = "play.open:" + option.Id;
            }
            card.ColumnStyles[1].Width = Math.Max(Px(150), action.Width + Px(12));   // a long page name keeps its whole word
            action.Dock = DockStyle.Fill;
            action.Margin = Pad(12, 6, 0, 6);
            card.Controls.Add(action, 1, 0);
            card.SetRowSpan(action, 2);
            page.Controls.Add(card);
        }
    }

    private static string LowerFirst(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;

    internal static string FileFilterFor(PathPicker? picker)
    {
        if (picker?.Extensions is not { Count: > 0 } extensions) return Tr("All files") + " (*.*)|*.*";
        var patterns = string.Join(";", extensions.Select(extension => "*." + extension));
        var name = string.IsNullOrWhiteSpace(picker.FilterName) ? Tr("Supported files") : picker.FilterName;
        return $"{name} ({patterns})|{patterns}|{Tr("All files")} (*.*)|*.*";
    }

    /// <summary>Saves a typed path or text that is still waiting for Enter or focus loss.</summary>
    private void FlushPendingEdit()
    {
        var edit = pendingEdit;
        pendingEdit = null;
        edit?.Save();
    }

    /// <summary>Saves one option now. A refusal shows next to the option, which goes back to its saved value.</summary>
    private void CommitOption(OptionDefinition option, JsonElement value)
    {
        // A value still being typed in another box is saved first; this option's own pending text is superseded.
        if (pendingEdit is { } other && other.Id != option.Id) FlushPendingEdit();
        pendingEdit = null;
        try
        {
            controller.Commit(option.Id, value);
            optionErrors.Remove(option.Id);
            ShowOptionError(option.Id, null);
            Notify(TrF($"Saved: {option.Label}."));
            RefreshAvailability();
            languageShown?.Invoke();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException)
        {
            optionErrors[option.Id] = error.Message;
            Notify(TrF($"{option.Label} was not changed: {error.Message}"), true);
            // Rebuild after this event finishes: the control that raised it is replaced, showing the saved value and the message.
            if (IsHandleCreated) BeginInvoke(RebuildPage); else RebuildPage();
        }
        RefreshActions();
    }

    private void ShowOptionError(string id, string? message)
    {
        if (page.Controls.Find("option-error:" + id, true).FirstOrDefault() is not Label label) return;
        label.Text = message ?? "";
        label.Visible = message is not null;
    }

    /// <summary>Re-renders the current page in place (same scroll position), e.g. to show saved values again.</summary>
    private void RebuildPage()
    {
        if (IsDisposed) return;
        var scroll = page.VerticalScroll.Value;
        HoldPage(() =>
        {
            ShowPage(currentPage);
            page.AutoScrollPosition = new Point(0, scroll);
        });
    }

    /// <summary>Saves extension drafts (controller bindings, sticks, vibration) as soon as an edit lands.</summary>
    private void CommitExtensionsNow()
    {
        if (committingExtensions || controllerSession?.Capturing is not null || !controller.Extensions.Any(extension => extension.HasChanges)) return;
        committingExtensions = true;
        var quiet = quietEdit;
        quietEdit = true;
        Exception? failure = null;
        try { controller.CommitExtensions(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { failure = error; }
        finally { quietEdit = quiet; committingExtensions = false; }
        if (failure is null) { if (status.ForeColor != palette.Error || currentPage == "controller") Notify(Tr("Saved: controller settings.")); return; }
        controllerNote = TrF($"That change was not saved: {failure.Message}");
        controllerNoteError = true;
        Notify(controllerNote, true);
        ScheduleControllerRebuild();
    }

    private void UndoLastChange()
    {
        FlushPendingEdit();
        var what = controller.UndoDescription;
        try
        {
            controller.Undo();
            optionErrors.Clear();
            RebuildPage();
            Notify(TrF($"Undone: {what}."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Notify(TrF($"Could not undo {what}: {error.Message}"), true);
        }
        RefreshActions();
    }

    private void ApplyPresetNow(OptionPreset preset)
    {
        FlushPendingEdit();
        try { controller.CommitPreset(preset.Id); optionErrors.Clear(); ShowPage("play"); Notify(TrF($"{GameText(preset.Title)} is on. Undo last change takes it back.")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { Notify(TrF($"{GameText(preset.Title)} was not applied: {error.Message}"), true); }
        RefreshActions();
    }

    /// <summary>A caption with an on/off switch beside it, for switches outside option rows (controller, updates).</summary>
    private Control LabeledSwitch(string name, string text, bool value, Action<bool> changed, Padding margin)
    {
        var box = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = margin };
        var caption = palette.Label(text, 10);
        caption.Margin = Pad(0, 8, 10, 0);
        var toggle = new OnOffSwitch(palette) { Name = name, Checked = value, AccessibleName = text, Margin = Padding.Empty };
        toggle.CheckedChanged += (_, _) => changed(toggle.Checked);
        box.Controls.Add(caption);
        box.Controls.Add(toggle);
        return box;
    }

    // ---------- version and updates in the sidebar ----------

    /// <summary>The version shown at all times: the game's own, else its update version, else the launcher exe's.</summary>
    private static string LauncherVersion(object adapter)
    {
        if (DisplayVersion(adapter) is { } shown) return shown;
        var entry = Assembly.GetEntryAssembly();
        var informational = entry?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational)) return informational.Split('+')[0];
        return entry?.GetName().Version?.ToString(3) ?? "unknown";
    }

    private Control BuildRailFooter()
    {
        var footer = new FlowLayoutPanel
        {
            Name = "rail.footer", Dock = DockStyle.Bottom, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = palette.Rail, Padding = Pad(22, 8, 14, 16)
        };
        var version = palette.Label("", 10, palette.Muted);
        Live(() => version.Text = TrF($"Version {LauncherVersion(controller.Adapter)}"));
        version.Name = "launcher.version";
        version.MaximumSize = new Size(Px(172), 0);
        footer.Controls.Add(version);
        if (updates is not null)
        {
            var check = palette.Button(Tr("Check for updates"), () =>
            {
                ShowPage("updates");
                if (updateOperation is null && updateInstalled is null && !updates.ManagedByRecompLauncher) StartOnUi(CheckUpdatesAsync);
            }, width: 172);
            check.Name = "rail.check-updates";
            check.Height = Px(40);
            check.Font = LauncherPalette.Font(10, FontStyle.Bold);
            check.Margin = Pad(0, 2, 0, 0);
            Live(() => { palette.Relabel(check, Tr("Check for updates"), 172); check.AccessibleName = check.Text; });
            footer.Controls.Add(check);
            railCheckButton = check;
        }
        return footer;
    }

    private Button? railCheckButton;
}

/// <summary>A Boolean as one on/off switch with its state written beside it. Still a CheckBox for keyboard and screen readers.</summary>
internal sealed class OnOffSwitch : CheckBox
{
    private readonly LauncherPalette palette;

    public OnOffSwitch(LauncherPalette palette)
    {
        this.palette = palette;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        Size = Px(120, 34);
        Cursor = Cursors.Hand;
        Font = LauncherPalette.Font(11, FontStyle.Bold);
        AccessibleRole = AccessibleRole.CheckButton;
        FitWords();
    }

    /// <summary>Wide enough for "On" and "Off" in the language in use.</summary>
    internal void FitWords()
    {
        int Of(string word) => TextRenderer.MeasureText(word, Font, Size.Empty, TextFormatFlags.NoPrefix).Width;
        Width = Math.Max(Px(120), Px(64) + Math.Max(Of(Tr("On")), Of(Tr("Off"))));
        Invalidate();
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        Invalidate();
        base.OnCheckedChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor is { A: > 0 } back ? back : palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new Rectangle(1, (Height - Px(26)) / 2, Px(50), Px(26));
        using (var path = Pill(track))
        using (var fill = new SolidBrush(!Enabled ? palette.Line : Checked ? palette.Accent : palette.Line))
            g.FillPath(fill, path);
        var knob = new Rectangle(Checked ? track.Right - Px(23) : track.Left + Px(3), track.Top + Px(3), Px(20), Px(20));
        using (var brush = new SolidBrush(Checked ? palette.Rail : palette.Text)) g.FillEllipse(brush, knob);
        g.SmoothingMode = SmoothingMode.None;
        TextRenderer.DrawText(g, Checked ? Tr("On") : Tr("Off"), Font, new Rectangle(track.Right + Px(10), 0, Width - track.Right - Px(10), Height),
            !Enabled ? palette.Muted : Checked ? palette.Text : palette.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, new Rectangle(0, 0, Math.Min(Width, track.Right + Px(46)), Height));
    }

    private static GraphicsPath Pill(Rectangle bounds)
    {
        var path = new GraphicsPath();
        var d = bounds.Height;
        path.AddArc(bounds.Left, bounds.Top, d, d, 90, 180);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 180);
        path.CloseFigure();
        return path;
    }
}
