using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Companion.Launcher.Core;
using Companion.Launcher.Updates;

namespace Companion.Launcher.Avalonia;

/// <summary>
/// Settings that save the moment they change (0.9.0): switches, Browse buttons, a per-option refusal message,
/// "Undo last change", and the version + "Check for updates" shown on every page.
/// </summary>
public sealed partial class CompanionView
{
    (string Id, Action Save)? pendingEdit;
    bool committingExtensions;
    Button? undo;
    readonly List<Button> checkButtons = new();

    void AddOptionCard(OptionDefinition option)
    {
        var value = controller.Snapshot.Values[option.Id];
        var card = new StackPanel { Spacing = 8 };
        var label = Text(option.Label, 16);
        label.Name = "option-label:" + option.Id;
        card.Children.Add(label);
        if (option.Help.Length > 0) card.Children.Add(Text(option.Help, 13, muted));
        Control input;
        Control named;
        if (option.Kind == OptionKind.Boolean || option.IsOnOffChoice(out _, out _))
        {
            option.IsOnOffChoice(out var onValue, out var offValue);
            var on = option.Kind == OptionKind.Boolean ? value.ValueKind == JsonValueKind.True : value.GetString() == onValue;
            var toggle = new ToggleSwitch { IsChecked = on, OnContent = Tr("On"), OffContent = Tr("Off") };
            toggle.IsCheckedChanged += (_, _) => CommitOption(option, option.Kind == OptionKind.Boolean
                ? OptionValue.From(toggle.IsChecked == true)
                : OptionValue.From(toggle.IsChecked == true ? onValue : offValue));
            input = named = toggle;
        }
        else if (option.Kind == OptionKind.Integer)
        {
            var control = new NumericUpDown { Minimum = option.Minimum ?? int.MinValue, Maximum = option.Maximum ?? int.MaxValue, Value = value.GetInt32(), Increment = option.Step ?? 1, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };
            control.ValueChanged += (_, _) =>
            {
                if (control.Value is not { } number || decimal.Truncate(number) != number) ShowOptionError(option.Id, TrF($"{option.Label}: enter a whole number."));
                else CommitOption(option, OptionValue.From((int)number));
            };
            input = named = control;
        }
        else if (option.Kind == OptionKind.Choice)
        {
            input = named = ChoiceBox(option, value.GetString());
        }
        else if (option.Kind == OptionKind.Path)
        {
            var box = TypedText(option, value.GetString() ?? "");
            var browse = Button(Tr("Browse…"), "browse:" + option.Id, () => _ = BrowseAsync(option, box));
            browse.Margin = new Thickness(8, 0, 0, 0);
            var row = new DockPanel();
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
            row.Children.Add(box);
            editControls.Add(browse);
            input = row; named = box;
        }
        else if (option.Kind == OptionKind.Key)
        {
            var key = new KeyCaptureButton(value.GetString() ?? KeyNames.None, option.KeyChords) { ClashBrush = errorBrush, Sound = sound => sounds.Play(sound) };
            key.Bound += bound => { CommitOption(option, OptionValue.From(bound)); RefreshKeyConflicts(); };
            input = named = key;
        }
        else input = named = TypedText(option, value.GetString() ?? "");
        named.Name = "option:" + option.Id;
        editControls.Add(named);
        card.Children.Add(input);
        // Why the option is greyed out (0.19.0): Tab and the controller can reach it, since they pass the greyed control.
        var note = new AvailabilityNote { Name = "option-note:" + option.Id, FontSize = 14, Foreground = foreground, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap, IsVisible = false, Padding = new Thickness(6, 4), Margin = new Thickness(-6, -4) };
        card.Children.Add(note);
        // A refused change explains itself here, beside the option, which keeps its saved value.
        var error = Text(editErrors.TryGetValue(option.Id, out var refused) ? refused : "", 13, errorBrush);
        error.Name = "option-error:" + option.Id;
        error.IsVisible = refused is not null;
        card.Children.Add(error);
        if (option.Kind == OptionKind.Key)
        {
            // "Also used by …" when another key option on this page has the same key (filled by RefreshKeyConflicts).
            var conflict = Text("", 13, errorBrush);
            conflict.Name = "option-conflict:" + option.Id;
            conflict.IsVisible = false;
            card.Children.Add(conflict);
        }
        page.Children.Add(new Border { Background = surface, Padding = new Thickness(16), CornerRadius = new CornerRadius(4), Child = card });
        ShowAvailability(option, named);
    }

    /// <summary>Marks Key options on this page bound to the same key (0.12.0): the box edged, and "Also used by …" below it.</summary>
    void RefreshKeyConflicts()
    {
        var keys = page.GetLogicalDescendants().OfType<KeyCaptureButton>().ToList();
        if (keys.Count == 0) return;
        var ids = keys.Select(key => key.Name!["option:".Length..]).ToHashSet(StringComparer.Ordinal);
        var conflicts = KeyNames.Conflicts(controller.Definition.Options.Where(option => ids.Contains(option.Id)), controller.Snapshot.Values);
        foreach (var key in keys)
        {
            var id = key.Name!["option:".Length..];
            conflicts.TryGetValue(id, out var others);
            key.Clashes = others is not null;
            foreach (var block in page.GetLogicalDescendants().OfType<TextBlock>().Where(block => block.Name == "option-conflict:" + id))
            {
                block.Text = KeyNames.ConflictText(others) ?? "";
                block.IsVisible = others is not null;
            }
        }
    }

    /// <summary>A text box that saves when the player leaves it or presses Enter (not on every keystroke).</summary>
    TextBox TypedText(OptionDefinition option, string text)
    {
        var box = new TextBox { Text = text, MaxLength = 16384 };
        // Only a real change is pending: the box also reports a change when it is first shown, and saving that
        // "edit" on the next redraw printed "Saved: …" over the status line (e.g. over a tool's result).
        // TextChanging, not TextChanged: that one comes later, so what Browse filled in was not saved until the player left the page.
        box.TextChanging += (_, _) =>
        {
            if ((box.Text ?? "") == (controller.Snapshot.Values.TryGetValue(option.Id, out var saved) ? saved.GetString() ?? "" : text)) { if (pendingEdit?.Id == option.Id) pendingEdit = null; }
            else pendingEdit = (option.Id, () => CommitOption(option, OptionValue.From(box.Text ?? "")));
        };
        box.LostFocus += (_, _) => FlushPendingEdit();
        box.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; FlushPendingEdit(); } };
        return box;
    }

    async Task BrowseAsync(OptionDefinition option, TextBox box)
    {
        if (await PickForAsync(option) is not { } chosen) return;
        box.Text = chosen;
        FlushPendingEdit();
    }

    /// <summary>
    /// Opens the system file or folder picker for a path option; null when cancelled. A pick with no local path
    /// (Android's content:// documents) is copied into <see cref="ImportDirectory"/> and the copy's path returned (0.17.0).
    /// </summary>
    async Task<string?> PickForAsync(OptionDefinition option)
    {
        if (PickPath is not null) return PickPath("option:" + option.Id);
        PickedItem? item;
        if (PickItem is not null) item = PickItem("option:" + option.Id);
        else
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null) { Notify(Tr("This device has no file picker. Type the path instead.")); return null; }
            if (option.Picker?.Target == PathTarget.Folder)
                item = PickedItem.From((await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = option.Label })).FirstOrDefault());
            else
            {
                var extensions = option.Picker?.Extensions;
                var filter = extensions is { Count: > 0 }
                    ? new[] { new FilePickerFileType(string.IsNullOrWhiteSpace(option.Picker!.FilterName) ? Tr("Supported files") : option.Picker.FilterName) { Patterns = extensions.Select(extension => "*." + extension).ToArray() }, FilePickerFileTypes.All }
                    : new[] { FilePickerFileTypes.All };
                item = PickedItem.From((await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = option.Label, AllowMultiple = false, FileTypeFilter = filter })).FirstOrDefault());
            }
        }
        if (item is null) return null;
        try { return (await ResolvePickedAsync(item))?.Path; }
        finally { item.Dispose(); }
    }

    string playChooseKey = "";

    /// <summary>The Play page's "before you play" list (0.9.1): Browse right there for each path the adapter names in Readiness.Choose.</summary>
    void AddPlayChoices(Readiness readiness)
    {
        var wanted = readiness.Choose.Select(id => controller.Definition.Options.FirstOrDefault(option => option.Id == id)).OfType<OptionDefinition>().ToList();
        playChooseKey = string.Join("|", wanted.Select(option => option.Id));
        foreach (var option in wanted)
        {
            var value = controller.Snapshot.Values.TryGetValue(option.Id, out var saved) && saved.ValueKind == System.Text.Json.JsonValueKind.String ? saved.GetString() ?? "" : "";
            var words = new StackPanel { Spacing = 4 };
            words.Children.Add(Text(TrF($"Choose {LowerFirst(option.Label)}"), 16, accent));
            var detail = Text(editErrors.TryGetValue(option.Id, out var refused) ? refused : value.Length > 0 ? option.Choices?.FirstOrDefault(choice => choice.Value == value)?.Label ?? value : option.Help, 13, refused is null ? muted : errorBrush);
            detail.Name = "option-error:" + option.Id;
            detail.TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis;
            detail.TextWrapping = global::Avalonia.Media.TextWrapping.NoWrap;
            words.Children.Add(detail);
            Button action = option.Kind == OptionKind.Path
                ? Button(Tr("Browse…"), "play.browse:" + option.Id, async () =>
                {
                    if (await PickForAsync(option) is not { } chosen) return;
                    CommitOption(option, OptionValue.From(chosen));
                    Navigate(current);
                })
                : Button(TrF($"Open {GameText(option.Section)}"), "play.open:" + option.Id, () => Navigate("section:" + option.Section));
            if (option.Kind == OptionKind.Path) { action.Background = accent; action.Foreground = background; }
            action.VerticalAlignment = VerticalAlignment.Center;
            action.Margin = new Thickness(12, 0, 0, 0);
            var row = new DockPanel();
            DockPanel.SetDock(action, Dock.Right);
            row.Children.Add(action);
            row.Children.Add(words);
            page.Children.Add(new Border { Name = "play.choose:" + option.Id, Background = surface, Padding = new Thickness(16), CornerRadius = new CornerRadius(4), Child = row });
        }
    }

    static string LowerFirst(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;

    /// <summary>Saves a typed path or text that is still waiting for Enter or focus loss.</summary>
    public void FlushPendingEdit()
    {
        var edit = pendingEdit;
        pendingEdit = null;
        edit?.Save();
    }

    /// <summary>Saves one option now. A refusal shows next to the option, which goes back to its saved value.</summary>
    void CommitOption(OptionDefinition option, JsonElement value)
    {
        // A value still being typed in another box is saved first; this option's own pending text is superseded.
        if (pendingEdit is { } other && other.Id != option.Id) FlushPendingEdit();
        pendingEdit = null;
        try
        {
            controller.Commit(option.Id, value);
            editErrors.Remove(option.Id);
            ShowOptionError(option.Id, null);
            Notify(TrF($"Saved: {option.Label}."));
            RefreshAvailability();
            languageShown?.Invoke();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException)
        {
            editErrors[option.Id] = error.Message;
            Notify(TrF($"{option.Label} was not changed: {error.Message}"), true);
            // Rebuild after this event: the control is replaced, showing the saved value and the message.
            Dispatcher.UIThread.Post(() => Navigate(current));
        }
        Refresh();
    }

    void ShowOptionError(string id, string? message)
    {
        if (message is null) editErrors.Remove(id); else editErrors[id] = message;
        foreach (var block in page.GetLogicalDescendants().OfType<TextBlock>().Where(block => block.Name == "option-error:" + id))
        {
            block.Text = message ?? "";
            block.IsVisible = message is not null;
        }
        if (message is not null) Notify(message, true);
    }

    /// <summary>Saves extension drafts (controller bindings, sticks, vibration) as soon as an edit lands.</summary>
    void CommitExtensionsNow()
    {
        if (committingExtensions || controllerSession?.Capturing is not null || !controller.Extensions.Any(extension => extension.HasChanges)) return;
        committingExtensions = true;
        var quiet = quietEdit;
        quietEdit = true;
        Exception? failure = null;
        try { controller.CommitExtensions(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { failure = error; }
        finally { quietEdit = quiet; committingExtensions = false; }
        if (failure is null) { Notify(Tr("Saved: controller settings.")); return; }
        controllerNote = TrF($"That change was not saved: {failure.Message}");
        Notify(controllerNote, true);
        ScheduleControllerRebuild();
    }

    void UndoLastChange()
    {
        FlushPendingEdit();
        var what = controller.UndoDescription;
        try
        {
            controller.Undo();
            editErrors.Clear();
            Navigate(current);
            Notify(TrF($"Undone: {what}."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Notify(TrF($"Could not undo {what}: {error.Message}"), true);
        }
        Refresh();
    }

    void ApplyPresetNow(OptionPreset preset)
    {
        FlushPendingEdit();
        try { controller.CommitPreset(preset.Id); editErrors.Clear(); Navigate("play"); Notify(TrF($"{GameText(preset.Title)} is on. Undo last change takes it back.")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { Notify(TrF($"{GameText(preset.Title)} was not applied: {error.Message}"), true); }
        Refresh();
    }

    /// <summary>A caption with an on/off switch beside it, for switches outside option cards (controller, updates).</summary>
    Control LabeledSwitch(string name, string text, bool value, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { Name = name, IsChecked = value, OnContent = Tr("On"), OffContent = Tr("Off"), VerticalAlignment = VerticalAlignment.Center };
        toggle.IsCheckedChanged += (_, _) => changed(toggle.IsChecked == true);
        var caption = Text(text);
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.Margin = new Thickness(0, 0, 12, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 20, 8) };
        row.Children.Add(caption);
        row.Children.Add(toggle);
        return row;
    }

    // ---------- version and updates, on every page ----------

    /// <summary>The version shown at all times: the game's own, else its update version, else the launcher's assembly.</summary>
    string LauncherVersion()
    {
        try
        {
            if (controller.Adapter is IGameVersion own && !string.IsNullOrWhiteSpace(own.DisplayVersion)) return own.DisplayVersion.Trim();
            if (controller.Adapter is IUpdatableGame updatable && !string.IsNullOrWhiteSpace(updatable.CurrentVersion)) return updatable.CurrentVersion!.Trim().Split('+')[0];   // drop "+commit" build metadata
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or IOException) { }
        var entry = Assembly.GetEntryAssembly();
        var informational = entry?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational)) return informational.Split('+')[0];
        return entry?.GetName().Version?.ToString(3) ?? "unknown";
    }

    /// <summary>The version line and "Check for updates" button; one copy sits in the rail, one in the compact footer.</summary>
    StackPanel VersionBlock(string name)
    {
        var block = new StackPanel { Name = name, Spacing = 6 };
        if (SoundSwitch(name) is { } soundSwitch) block.Children.Add(soundSwitch);
        var version = Text("", 13, muted);
        Live(() => version.Text = TrF($"Version {LauncherVersion()}"));
        version.Name = name + ".version";
        block.Children.Add(version);
        if (updates is not null)
        {
            var check = Button("", name + ".check-updates", () =>
            {
                Navigate("updates");
                if (updateOperation is null && updateInstalled is null && !updates.ManagedByRecompLauncher) _ = CheckUpdatesAsync();
            });
            Live(() => check.Content = Tr("Check for updates"));
            checkButtons.Add(check);
            block.Children.Add(check);
        }
        if (name == "rail") block.Children.Add(LanguagePicker("rail.language"));   // the narrow layout has it on the Play page
        return block;
    }

    string UpdateSummary(UpdateCheck check) =>
        check.IsNewer ? TrF($"Version {check.Latest!.Version} is available")
        : check.Latest is not null ? TrF($"You have the latest version ({check.Current?.ToString() ?? LauncherVersion()}).")
        : check.PublishedReleases == 0 ? Tr("No releases published yet.")
        : updates?.OpensInBrowser != true ? Tr("No release for this computer has been published yet.")
        : updates.PlatformPublished ? Tr("No Android version has been published yet.")
        : Tr("This app does not know which download is for Android. New versions are on its release page.");
}
