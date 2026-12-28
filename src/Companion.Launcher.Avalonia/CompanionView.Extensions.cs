using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.RetroAchievements;

namespace Companion.Launcher.Avalonia;

/// <summary>Pages added in 0.4.0: Controller, RetroAchievements, Saves and Tools, plus presets and run diagnostics.</summary>
public sealed partial class CompanionView
{
    ControllerSession? controllerSession;
    RetroAchievementsService? retro;
    readonly DispatcherTimer inputTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    ControllerDiagramControl? diagram;
    TextBlock? liveReadout;
    string? controllerNote;
    string? captureRow;   // the row whose "Press…" was used: what happened is said right under it (0.24.0)
    bool diagramShowsActions = true, rebuildPending, quietEdit, rebuilding;
    (string ActionId, PadBinding Binding, int Slot, BindingConflict Conflict)? pendingConflict;
    string? confirmRestore;
    CancellationTokenSource? raOperation, toolOperation;
    string? lastRunError;

    /// <summary>Test hook: chooses how a binding conflict is resolved. Null shows Swap/Replace/Cancel on the page.</summary>
    public Func<BindingConflict, ConflictPolicy?>? ResolveConflict { get; set; }
    public ControllerSession? ControllerSession => controllerSession;
    public RetroAchievementsService? RetroAchievements => retro;
    internal ControllerDiagramControl? Diagram => diagram;

    void InitializeExtensions(IControllerBackend? backend)
    {
        if (controller.Adapter is IRetroAchievementsGame game) retro = new RetroAchievementsService(game);
        if (controller.Adapter is not IControllerAwareGame input) return;
        // Android has no SDL3 in the launcher process; the game reads the same profile file at start-up.
        if (backend is null && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS()) backend = new Sdl3ControllerBackend(input.Sdl3SearchDirectories);
        controllerSession = new ControllerSession(input, controller.Profile, backend);
        controller.AddExtension(controllerSession);
        controllerSession.Changed += () => { if (!quietEdit) ScheduleControllerRebuild(); };
        controllerSession.Captured += (action, slot, binding) => AssignWithPrompt(action, binding, slot);
        controllerSession.CaptureFailed += why => { controllerNote = why; };
        controllerSession.SetupEnded += why => { controllerNote = why; captureRow = null; };
        inputTimer.Tick += (_, _) => PollInput();
        KeyDown += (_, args) => { if (args.Key == Key.Escape && controllerSession.Setup is not null) { controllerSession.CancelSetup(); controllerNote = Tr("Setup cancelled. Nothing changed."); args.Handled = true; }
            else if (args.Key == Key.Escape && controllerSession.Capturing is not null) { controllerSession.CancelCapture(); controllerNote = Tr("Capture cancelled."); args.Handled = true; } };
        DetachedFromVisualTree += (_, _) => inputTimer.Stop();
    }

    void AddExtensionPages()
    {
        if (controllerSession is not null) pages.Add("controller", Tr("Controller"));
        if (retro is not null) pages.Add("retroachievements", Tr("RetroAchievements"));
        if (controller.Adapter is IGameSaves) pages.Add("saves", Tr("Saves"));
        if (controller.Adapter is IGameTools tools && LauncherToolLayout.ForToolsPage(tools, SectionPages()).Count > 0) pages.Add("tools", Tr("Tools"));
        AddMediaPages();
    }

    /// <summary>The sections shown as a plain settings page (where placed tools appear).</summary>
    IEnumerable<string> SectionPages() => controller.Definition.Options.Select(option => option.Section).Distinct(StringComparer.Ordinal).Where(section => !IsOwnSection(section));

    bool IsOwnSection(string section) => (retro is not null && section == "RetroAchievements") || IsMediaSection(section);

    void LeavingPage(string next)
    {
        inputTimer.Stop();
        diagram = null; liveReadout = null;
        toolCards.Clear();
        // A redraw of the same page keeps a pending "press again to confirm"; going elsewhere drops it.
        if (next != current) { confirmRestore = null; confirmMusicRemove = false; }
        // A re-render of the Controller page keeps an in-progress capture; leaving the page cancels it.
        if (!rebuilding && controllerSession?.Capturing is not null) controllerSession.CancelCapture();
        if (!rebuilding && next != current) { captureRow = null; controllerSession?.CancelSetup(); }
    }

    bool BuildExtensionPage(string id)
    {
        switch (id)
        {
            case "controller": BuildController(); return true;
            case "credits": BuildCredits(); return true;
            case "retroachievements": BuildRetro(); return true;
            case "saves": BuildSaves(); return true;
            case "tools": BuildTools(); return true;
            case "music": BuildMusic(); return true;
            case "jukebox": BuildJukebox(); return true;
            case "language": BuildLanguage(); return true;
            default: return false;
        }
    }

    Border Card(Control child) => new() { Background = surface, Padding = new Thickness(16), CornerRadius = new CornerRadius(4), Child = child };
    Button Primary(string text, string name, Action click) { var button = Button(text, name, click); button.Background = accent; button.Foreground = background; return button; }

    // ---------- play extras ----------

    void AddPlayExtras()
    {
        if (lastRunError is { } failure)
        {
            page.Children.Add(Text(TrF($"The last session ended unexpectedly: {failure}"), 14, accent));
            if (DiagnosticsDirectory() is { } logs) page.Children.Add(Text(TrF($"Logs: {logs}"), 12, muted));
        }
        if (retro is not null) page.Children.Add(Text(TrF($"RetroAchievements: {retro.SessionSummary(controller.Profile, controller.Snapshot.Values)}"), 13, muted));
        if (controller.Presets.Count == 0) return;
        page.Children.Add(Text(Tr("Quick setup"), 18));
        var row = new WrapPanel();
        var matching = controller.MatchingPreset();
        foreach (var preset in controller.Presets)
        {
            var button = Button(GameText(preset.Title) + (matching?.Id == preset.Id ? " ✓" : ""), "preset:" + preset.Id, () => ApplyPresetNow(preset));
            ToolTip.SetTip(button, GameText(preset.Description));
            row.Children.Add(button);
        }
        page.Children.Add(row);
    }

    string? DiagnosticsDirectory()
    {
        try { return controller.Adapter is IGameDiagnostics diagnostics && diagnostics.LogDirectory(controller.Profile) is { } path && Directory.Exists(path) ? path : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    string BackupBeforePlay()
    {
        if (controller.Adapter is not IGameSaves saves || !saves.BackupBeforePlay) return "";
        try { return SaveBackups.Create(saves.SaveSources(controller.Profile), saves.BackupDirectory(controller.Profile), automatic: true, saves.KeepBackups) is null ? "" : Tr(" Your saves were backed up first."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return TrF($" (The save backup failed: {error.Message})"); }
    }

    // ---------- controller ----------

    void ScheduleControllerRebuild()
    {
        if (current != "controller" || rebuildPending) { Refresh(); return; }
        rebuildPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            rebuildPending = false;
            if (current != "controller") return;
            rebuilding = true;
            try { Navigate("controller"); } finally { rebuilding = false; }
            if (controllerSession?.Setup is not null) page.Children.OfType<WrapPanel>().SelectMany(row => row.Children).OfType<Button>().FirstOrDefault(button => button.Name == "setup.skip")?.Focus();
        });
    }

    void PollInput()
    {
        if (controllerSession is null || current != "controller" || busy) return;
        try { controllerSession.Poll(); }
        catch (Exception error) { controllerNote = TrF($"Controller input stopped: {error.Message}"); inputTimer.Stop(); return; }
        diagram?.InvalidateVisual();
        if (liveReadout is not null && controllerSession.State is not null)
        {
            var (lx, ly) = controllerSession.ProcessedStick(AnalogStick.Left);
            var (rx, ry) = controllerSession.ProcessedStick(AnalogStick.Right);
            var pressed = controllerSession.Pressed.Select(controllerSession.Label).ToArray();
            liveReadout.Text = TrF($"Live: left {lx:+0.00;-0.00;0.00}, {ly:+0.00;-0.00;0.00} · right {rx:+0.00;-0.00;0.00}, {ry:+0.00;-0.00;0.00}{(pressed.Length > 0 ? TrF($" · pressed: {string.Join(", ", pressed)}") : "")}");
        }
    }

    ComboBox Choice(string caption, string name, IReadOnlyList<(string Value, string Text)> items, string selected, Action<string> changed, StackPanel into)
    {
        var box = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 12, 6), MinWidth = 180 };
        box.Children.Add(Text(caption.ToUpperInvariant(), 11, muted));
        var values = items.Select(item => new ValueDisplay(item.Value, item.Text)).ToArray();
        var combo = new ComboBox { Name = name, ItemsSource = values, SelectedIndex = Math.Max(0, Array.FindIndex(values, item => item.Value == selected)), HorizontalAlignment = HorizontalAlignment.Stretch };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ValueDisplay item && item.Value != selected) Try(() => changed(item.Value)); };
        box.Children.Add(combo);
        into.Children.Add(box);
        return combo;
    }

    void BuildController()
    {
        var session = controllerSession!;
        if (!busy) { try { session.Poll(); } catch (Exception error) { controllerNote = error.Message; } }
        if (session.Setup is { } setup) { BuildSetup(session, setup); return; }
        page.Children.Add(Text(Tr("Controller"), 26));
        page.Children.Add(Text(Tr("Press buttons to see them light up. Tap a control to change what it does. Choosing a layout or button labels never changes your bindings."), 14, muted));
        var backend = session.Backend;
        if (backend?.IsSimulated == true) page.Children.Add(Text(Tr("SIMULATED CONTROLLERS (test fixture, not hardware)"), 11, accent));
        var status = backend is null ? Tr("Live controller testing is not available here. Your choices still apply when the game starts.")
            : !backend.Available ? backend.UnavailableReason ?? Tr("Live controller testing is not available.")
            : session.Devices.Count == 0 ? Tr("No controller detected. Connect one to test it, or edit the default profile below.") : null;
        if (status is not null) page.Children.Add(Text(status, 13, muted));
        if (session.Problem is { } problem) page.Children.Add(Text(problem, 13, accent));

        var wrap = new WrapPanel();
        void Add(Func<StackPanel, ComboBox> make) { var holder = new StackPanel(); make(holder); wrap.Children.Add(holder); }
        Add(holder => Choice(Tr("Controller"), "controller.device",
            new[] { ("", Tr("No controller · default profile")) }.Concat(session.Devices.Select(device => (device.InstanceId, device.Name))).ToArray(),
            session.SelectedDeviceId ?? "", value => session.SelectDevice(value.Length == 0 ? null : value), holder));
        Add(holder => Choice(Tr("Layout"), "controller.layout", ControllerLayouts.Menu.Select(item => (item.Id, Tr(item.Title))).ToArray(), session.Profile.Layout, value => session.SetLayout(value), holder));
        if (session.Profile.Layout == "custom")
            Add(holder => Choice(Tr("Diagram"), "controller.custom-diagram", ControllerLayouts.All.Select(layout => (layout.Id, Tr(layout.Title))).ToArray(), session.Profile.CustomDiagramLayout ?? "generic", value => session.SetLayout("custom", value), holder));
        Add(holder => Choice(Tr("Button labels"), "controller.prompts", Enum.GetValues<PromptStyle>().Select(style => (style.ToString(), style == PromptStyle.Auto ? Tr("Match layout") : style == PromptStyle.Snes ? "SNES" : style == PromptStyle.Generic ? Tr("Generic") : style.ToString())).ToArray(),
            session.Profile.Prompts.ToString(), value => session.SetPrompts(Enum.Parse<PromptStyle>(value)), holder));
        if (session.MaxPlayers > 1)
            Add(holder => Choice(Tr("Player"), "controller.seat", Enumerable.Range(1, session.MaxPlayers).Select(seat => (seat.ToString(), TrF($"Player {seat}"))).ToArray(), session.Seat.ToString(), value => { session.Seat = int.Parse(value); ScheduleControllerRebuild(); }, holder));
        page.Children.Add(wrap);

        if (SteamOverlap.Applies(session.Devices, SteamIsRunning ?? SteamOverlap.SteamIsRunning))
        {
            var steam = Text(Tr(SteamOverlap.Note), 13, accent);
            steam.Name = "controller.steam";
            page.Children.Add(steam);
        }
        if (session.SelectedDevice is { } device && session.Identification is { } identification)
        {
            page.Children.Add(Text(TrF($"{device.Name} · {device.Api} ({device.BackendType}) · {device.Connection} · USB ID {device.HardwareId}{(device.Rumble ? Tr(" · vibration") : "")}"), 12, muted));
            var confidence = identification.Confidence switch { IdentificationConfidence.Exact => Tr("Identified"), IdentificationConfidence.Manual => Tr("Your choice"), IdentificationConfidence.Likely => Tr("Probably"), IdentificationConfidence.Ambiguous => Tr("Uncertain"), _ => Tr("Unknown") };
            page.Children.Add(Text($"{confidence}: {Tr(identification.Layout.Title)}. {(session.NeedsSetup ? Tr(NeedsSetupNote) : identification.Reason)}", session.NeedsSetup ? 15 : 12,
                session.NeedsSetup || identification.Confidence is IdentificationConfidence.Ambiguous or IdentificationConfidence.Unknown ? accent : muted));
            if (session.CanSetUp)
            {
                var row = new WrapPanel();
                row.Children.Add(session.NeedsSetup ? Primary(Tr("Set up this controller"), "setup.begin", session.BeginSetup) : Button(Tr("Buttons mixed up? Set it up"), "setup.begin", session.BeginSetup));
                if (session.WasSetUp) row.Children.Add(Button(Tr("Remove its setup"), "setup.remove", () => Try(session.RemoveSetup)));
                page.Children.Add(row);
            }
            if (session.MaxPlayers > 1) page.Children.Add(Button(TrF($"Use for player {session.Seat}"), "controller.assign-seat", () => Try(() => session.AssignSeat(session.Seat, device.ProfileKey))));
        }
        page.Children.Add(Text(session.EditingDeviceProfile ? TrF($"Editing the saved profile for {session.Profile.Name}. Other controllers keep their own settings.")
            : session.SelectedDevice is null ? Tr("Editing the default profile, used by controllers without their own.") : Tr("This controller uses the default profile. Your first change creates its own profile."), 12, muted));

        var modes = new WrapPanel();
        var test = new RadioButton { Name = "controller.mode.test", Content = Tr("Test buttons"), GroupName = "controller-mode", IsChecked = session.Mode == ControllerMode.Test, Margin = new Thickness(0, 0, 16, 0) };
        var remap = new RadioButton { Name = "controller.mode.remap", Content = Tr("Remap"), GroupName = "controller-mode", IsChecked = session.Mode == ControllerMode.Remap, Margin = new Thickness(0, 0, 16, 0) };
        test.IsCheckedChanged += (_, _) => { if (test.IsChecked == true && session.Mode != ControllerMode.Test) { session.Mode = ControllerMode.Test; session.CancelCapture(); ScheduleControllerRebuild(); } };
        remap.IsCheckedChanged += (_, _) => { if (remap.IsChecked == true && session.Mode != ControllerMode.Remap) { session.Mode = ControllerMode.Remap; ScheduleControllerRebuild(); } };
        var showActions = LabeledSwitch("controller.show-actions", Tr("Show actions on the diagram"), diagramShowsActions,
            on => { diagramShowsActions = on; if (diagram is not null) { diagram.ShowActions = on; diagram.InvalidateVisual(); } });
        modes.Children.Add(test); modes.Children.Add(remap); modes.Children.Add(showActions);
        page.Children.Add(modes);

        if (session.Capturing is { } capture)
            page.Children.Add(Text(TrF($"Press the controller button for “{session.Actions.First(action => action.Id == capture.ActionId).Label}”. Esc cancels."), 16, accent));
        if (pendingConflict is { } pending) BuildConflictPrompt(session, pending);
        if (controllerNote is not null) page.Children.Add(Text(controllerNote, 13, muted));

        diagram = new ControllerDiagramControl(session, background, surface, foreground, muted, accent) { Name = "controller.diagram", ShowActions = diagramShowsActions, MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Left };
        diagram.ControlActivated += _ => { controllerNote = null; ScheduleControllerRebuild(); };
        page.Children.Add(diagram);
        liveReadout = Text(session.State is null ? "" : Tr("Live:"), 12, muted);
        liveReadout.Name = "controller.live";
        page.Children.Add(liveReadout);

        if (session.Selected is { } selected) BuildControlEditor(session, selected);
        BuildAnalog(session);
        BuildBindingList(session);
        var footerRow = new WrapPanel();
        footerRow.Children.Add(Button(Tr("Restore default controls"), "controller.restore-defaults", () => Try(() => { session.RestoreDefaults(); controllerNote = Tr("Default controls restored."); })));
        if (session.EditingDeviceProfile) footerRow.Children.Add(Button(Tr("Use the default profile"), "controller.forget-device", () => Try(() => { session.ForgetDeviceProfile(); controllerNote = Tr("This controller now uses the default profile."); })));
        page.Children.Add(footerRow);
        page.Children.Add(Text(TrF($"Saved to {session.StorePath}. The game reads its own copy; the launcher does not need to stay open."), 11, muted));
        if (session.Migrated) page.Children.Add(Text(Tr("These controls were read from the game's existing settings. Nothing has been rewritten yet."), 11, muted));
        if (!busy && session.Backend is { Available: true }) inputTimer.Start();
    }

    const string NeedsSetupNote = /*tr*/ "The game does not know this controller yet. Set it up once: its buttons, D-pad and sticks then work here and in the game.";

    /// <summary>The guided setup (0.24.0): one control at a time, large enough to read from where the controller is held.</summary>
    void BuildSetup(ControllerSession session, GamepadSetup setup)
    {
        page.Children.Add(Text(Tr("Set up this controller"), 26));
        page.Children.Add(Text(TrF($"{setup.DeviceName}. Do what the line below says, one control at a time. At the end the controls of this controller start from the defaults."), 14, muted));
        var count = Text(TrF($"{setup.Index + 1} of {GamepadSetup.Steps.Count}"), 13, muted);
        count.Name = "setup.count";
        page.Children.Add(count);
        var prompt = Text(setup.Current!.Prompt, 24, accent);
        prompt.Name = "setup.prompt";
        page.Children.Add(prompt);
        if (setup.Hint is { } hint) page.Children.Add(Text(hint, 15));
        var row = new WrapPanel();
        row.Children.Add(Button(Tr("My controller does not have it"), "setup.skip", () => Try(session.SkipSetupStep)));
        var back = Button(Tr("Previous one"), "setup.back", () => Try(session.UndoSetupStep));
        back.IsEnabled = setup.CanGoBack;
        row.Children.Add(back);
        row.Children.Add(Button(Tr("Cancel"), "setup.cancel", () => { controllerNote = Tr("Setup cancelled. Nothing changed."); session.CancelSetup(); }));
        page.Children.Add(row);
        diagram = new ControllerDiagramControl(session, background, surface, foreground, muted, accent) { Name = "controller.diagram", ShowActions = false, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, Focusable = false };
        page.Children.Add(diagram);
        if (!busy && session.Backend is { Available: true }) inputTimer.Start();
    }

    void BuildConflictPrompt(ControllerSession session, (string ActionId, PadBinding Binding, int Slot, BindingConflict Conflict) pending)
    {
        var words = new StackPanel { Spacing = 8 };
        var action = session.Actions.First(value => value.Id == pending.ActionId);
        words.Children.Add(Text(TrF($"{pending.Binding.Describe(session.Layout)} on the controller is already used for “{pending.Conflict.ActionLabel}”."), 15, accent));
        var row = new WrapPanel();
        row.Children.Add(Primary(Tr("Swap"), "conflict.swap", () => FinishConflict(ConflictPolicy.Swap)));
        row.Children.Add(Button(TrF($"Replace ({pending.Conflict.ActionLabel} loses it)"), "conflict.replace", () => FinishConflict(ConflictPolicy.Replace)));
        row.Children.Add(Button(Tr("Cancel"), "conflict.cancel", () => FinishConflict(null)));
        words.Children.Add(Text(TrF($"Swap gives “{pending.Conflict.ActionLabel}” {action.Label}'s old button."), 12, muted));
        words.Children.Add(row);
        page.Children.Add(Card(words));
    }

    void FinishConflict(ConflictPolicy? policy)
    {
        if (pendingConflict is not { } pending) return;
        pendingConflict = null;
        if (policy is null) { controllerNote = Tr("Nothing changed."); ScheduleControllerRebuild(); return; }
        Commit(pending.ActionId, pending.Binding, pending.Slot, policy.Value);
    }

    void AssignWithPrompt(string actionId, PadBinding binding, int slot)
    {
        var session = controllerSession!;
        try
        {
            var conflict = BindingEditor.FindConflicts(session.Profile, session.Actions, actionId, binding).FirstOrDefault();
            if (conflict is null) { Commit(actionId, binding, slot, ConflictPolicy.Replace); return; }
            if (ResolveConflict is not null)
            {
                if (ResolveConflict(conflict) is { } chosen) Commit(actionId, binding, slot, chosen);
                else { controllerNote = Tr("Nothing changed."); ScheduleControllerRebuild(); }
                return;
            }
            pendingConflict = (actionId, binding, slot, conflict);
            ScheduleControllerRebuild();
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or FormatException) { controllerNote = error.Message; ScheduleControllerRebuild(); }
    }

    void Commit(string actionId, PadBinding binding, int slot, ConflictPolicy policy)
    {
        var session = controllerSession!;
        try
        {
            var change = session.Assign(actionId, binding, slot, policy);
            controllerNote = $"{session.Actions.First(value => value.Id == actionId).Label} → {binding.Describe(session.Layout)}" +
                (change.Conflict is { } c ? policy == ConflictPolicy.Swap && change.DisplacedTo is not null ? TrF($"; {c.ActionLabel} moved to {PadBinding.Parse(change.DisplacedTo).Describe(session.Layout)}") : TrF($"; {c.ActionLabel} is now unbound") : "") + Tr(". Saved.");
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or FormatException) { controllerNote = error.Message; ScheduleControllerRebuild(); }
    }

    void BuildControlEditor(ControllerSession session, PhysicalControl selected)
    {
        var panel = new StackPanel { Name = "controller.editor", Spacing = 8 };
        var label = session.Label(selected);
        panel.Children.Add(Text($"{label}  ·  {session.PositionName(selected)}", 18));
        var on = BindingEditor.ActionsOn(session.Profile, session.Actions, selected);
        if (on.Count == 0) panel.Children.Add(Text(Tr("Nothing is bound here."), 13, muted));
        foreach (var (action, binding) in on)
        {
            var row = new WrapPanel();
            row.Children.Add(new TextBlock { Text = $"{action.Label}{(action.OriginalButton is { } original ? " (" + GameText(original) + ")" : "")}{(binding.Modifier is { } m ? TrF($" · with {session.Label(m)}") : "")}", Foreground = foreground, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            if (session.Mode == ControllerMode.Remap)
            {
                var slot = session.Profile.BindingsFor(action.Id).ToList().IndexOf(binding);
                row.Children.Add(Button(Tr("Remove"), "editor.remove:" + action.Id, () => Try(() => { session.ClearBinding(action.Id, slot); controllerNote = TrF($"{action.Label} removed from {label}."); })));
            }
            panel.Children.Add(row);
        }
        if (session.Mode == ControllerMode.Test) panel.Children.Add(Text(Tr("Testing: presses only light up. Choose Remap to change bindings."), 12, muted));
        else
        {
            var assignable = session.Actions.Where(action => !on.Any(pair => pair.Action.Id == action.Id)).Select(action => new ActionDisplay(action)).ToArray();
            if (assignable.Length > 0)
            {
                var pick = new ComboBox { Name = "controller.editor.action", ItemsSource = assignable, SelectedIndex = 0, MinWidth = 240 };
                var row = new WrapPanel();
                row.Children.Add(pick);
                row.Children.Add(Primary(TrF($"Put on {label}"), "controller.editor.assign", () =>
                {
                    if (pick.SelectedItem is ActionDisplay item) AssignWithPrompt(item.Action.Id, new PadBinding(selected), Math.Min(session.Profile.BindingsFor(item.Action.Id).Count, item.Action.MaximumBindings - 1));
                }));
                panel.Children.Add(row);
            }
            panel.Children.Add(Button(Tr("Close"), "controller.editor.close", () => { session.Selected = null; ScheduleControllerRebuild(); }));
        }
        page.Children.Add(Card(panel));
    }

    void BuildAnalog(ControllerSession session)
    {
        var features = session.Features;
        var caps = session.Capabilities;
        var profile = session.Profile;
        var panel = new WrapPanel { Name = "controller.analog" };
        void Slider(string name, string text, int min, int max, int value, Action<int> set)
        {
            var box = new StackPanel { Spacing = 2, Width = 240, Margin = new Thickness(0, 0, 20, 8) };
            var caption = Text($"{text}: {value}%", 12, muted);
            var slider = new Slider { Name = name, Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), IsSnapToTickEnabled = true, TickFrequency = 1 };
            AutomationProperties2.SetName(slider, text);
            slider.ValueChanged += (_, _) =>
            {
                var v = (int)Math.Round(slider.Value);
                caption.Text = $"{text}: {v}%";
                quietEdit = true;
                try { set(v); } catch (Exception error) { Notify(error.Message, true); } finally { quietEdit = false; }
                Refresh(); diagram?.InvalidateVisual();
            };
            box.Children.Add(caption); box.Children.Add(slider); panel.Children.Add(box);
        }
        void Toggle(string name, string text, bool value, Action<bool> set)
        {
            panel.Children.Add(LabeledSwitch(name, text, value, on => { quietEdit = true; try { set(on); } finally { quietEdit = false; } Refresh(); }));
        }
        if (features.StickShaping && caps.LeftStick) Slider("controller.left-deadzone", features.OneDeadzone ? Tr("Stick deadzone") : Tr("Left stick deadzone"), 0, 60, (int)Math.Round(profile.LeftStick.InnerDeadzone * 100), v => session.SetLeftStick(session.Profile.LeftStick with { InnerDeadzone = v / 100.0 }));
        if (features.StickShaping && caps.RightStick && !features.OneDeadzone) Slider("controller.right-deadzone", Tr("Right stick deadzone"), 0, 60, (int)Math.Round(profile.RightStick.InnerDeadzone * 100), v => session.SetRightStick(session.Profile.RightStick with { InnerDeadzone = v / 100.0 }));
        if (features.Sensitivity && caps.LeftStick) Slider("controller.left-sensitivity", Tr("Left stick sensitivity"), 25, 300, (int)Math.Round(profile.LeftStick.Sensitivity * 100), v => session.SetLeftStick(session.Profile.LeftStick with { Sensitivity = v / 100.0 }));
        if (features.Sensitivity && caps.RightStick) Slider("controller.right-sensitivity", Tr("Right stick sensitivity"), 25, 300, (int)Math.Round(profile.RightStick.Sensitivity * 100), v => session.SetRightStick(session.Profile.RightStick with { Sensitivity = v / 100.0 }));
        if (features.TriggerDeadzone && caps.AnalogTriggers)
        {
            Slider("controller.trigger-deadzone", Tr("Trigger deadzone"), 0, 40, (int)Math.Round(profile.Triggers.Deadzone * 100), v => session.SetTriggers(session.Profile.Triggers with { Deadzone = v / 100.0 }));
            Slider("controller.trigger-press", Tr("Trigger press point"), 10, 95, (int)Math.Round(profile.Triggers.PressThreshold * 100), v => session.SetTriggers(session.Profile.Triggers with { PressThreshold = v / 100.0 }));
        }
        if (features.StickInversion && caps.LeftStick)
        {
            Toggle("controller.left-invert-x", Tr("Invert left stick X"), profile.LeftStick.InvertX, v => session.SetLeftStick(session.Profile.LeftStick with { InvertX = v }));
            Toggle("controller.left-invert-y", Tr("Invert left stick Y"), profile.LeftStick.InvertY, v => session.SetLeftStick(session.Profile.LeftStick with { InvertY = v }));
        }
        if (features.StickInversion && caps.RightStick)
        {
            Toggle("controller.right-invert-x", Tr("Invert right stick X"), profile.RightStick.InvertX, v => session.SetRightStick(session.Profile.RightStick with { InvertX = v }));
            Toggle("controller.right-invert-y", Tr("Invert right stick Y"), profile.RightStick.InvertY, v => session.SetRightStick(session.Profile.RightStick with { InvertY = v }));
        }
        if (features.SwapSticks && caps.LeftStick && caps.RightStick) Toggle("controller.swap-sticks", Tr("Swap left and right sticks"), profile.SwapSticks, session.SetSwapSticks);
        if (features.Vibration)
        {
            Toggle("controller.vibration", Tr("Vibration"), profile.Vibration.Enabled, v => session.SetVibration(session.Profile.Vibration with { Enabled = v }));
            Slider("controller.vibration-strength", Tr("Vibration strength"), 0, 100, profile.Vibration.Strength, v => session.SetVibration(session.Profile.Vibration with { Strength = v }));
            var testButton = Button(Tr("Test vibration"), "controller.vibration-test", () => Notify(session.TestVibration() ? Tr("Vibration sent to the controller.") : Tr("This controller did not accept vibration (or vibration is off).")));
            testButton.IsEnabled = session.SelectedDevice?.Rumble == true && profile.Vibration.Enabled;
            panel.Children.Add(testButton);
        }
        if (panel.Children.Count == 0) return;
        page.Children.Add(Text(Tr("Sticks, triggers and vibration"), 18));
        page.Children.Add(panel);
    }

    void BuildBindingList(ControllerSession session)
    {
        page.Children.Add(Text(Tr("All controls"), 18));
        page.Children.Add(Text(Tr("The same bindings as the diagram, as a list. The original button is what the console called it."), 12, muted));
        foreach (var (a, b, binding) in BindingEditor.AllConflicts(session.Profile, session.Actions))
            page.Children.Add(Text(TrF($"Note: {session.Actions.First(x => x.Id == a).Label} and {session.Actions.First(x => x.Id == b).Label} share {binding.Describe(session.Layout)}."), 12, accent));
        var controls = session.BindableControls;
        var remap = session.Mode == ControllerMode.Remap;
        foreach (var group in session.Actions.GroupBy(action => action.Group))
        {
            page.Children.Add(Text(group.Key.ToUpperInvariant(), 11, muted));
            foreach (var action in group)
            {
                var bindings = session.Profile.BindingsFor(action.Id);
                var current = bindings.FirstOrDefault();
                var items = new List<ControlDisplay> { new(null, Tr("Not bound")) };
                items.AddRange(controls.Select(control => new ControlDisplay(new PadBinding(control), session.Label(control) + "  ·  " + session.PositionName(control))));
                if (current is not null && items.All(item => item.Binding != current)) items.Add(new ControlDisplay(current, current.Describe(session.Layout)));
                var choice = new ComboBox { Name = "binding-choice:" + action.Id, ItemsSource = items, SelectedIndex = Math.Max(0, items.FindIndex(item => item.Binding == current)), IsEnabled = remap, MinWidth = 220 };
                AutomationProperties2.SetName(choice, TrF($"{action.Label} controller binding"));
                choice.SelectionChanged += (_, _) =>
                {
                    if (choice.SelectedItem is not ControlDisplay item || item.Binding == current) return;
                    if (item.Binding is null) Try(() => session.ClearBinding(action.Id, 0)); else AssignWithPrompt(action.Id, item.Binding, 0);
                };
                var row = new WrapPanel();
                row.Children.Add(new TextBlock { Text = action.Label + (action.OriginalButton is { } original ? "  ·  " + GameText(original) : ""), Foreground = foreground, Width = 220, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(choice);
                var waiting = session.Capturing?.ActionId == action.Id;
                var press = Button(waiting ? Tr("Cancel") : TrF($"Press…{(bindings.Count > 1 ? " +" + (bindings.Count - 1) : "")}"), "binding-capture:" + action.Id, () => Try(() =>
                {
                    if (session.Capturing?.ActionId == action.Id) { controllerNote = Tr("Capture cancelled."); session.CancelCapture(); return; }
                    captureRow = action.Id;
                    session.BeginCapture(action.Id, 0);
                    controllerNote = null;
                }));
                press.IsEnabled = remap && session.Backend is { Available: true };
                row.Children.Add(press);
                var clear = Button(Tr("Clear"), "binding-clear:" + action.Id, () => Try(() => session.ClearBinding(action.Id, 0)));
                clear.IsEnabled = remap && bindings.Count > 0;
                row.Children.Add(clear);
                var restore = Button(Tr("Default"), "binding-default:" + action.Id, () => Try(() => session.RestoreBinding(action.Id)));
                restore.IsEnabled = remap;
                row.Children.Add(restore);
                page.Children.Add(new Border { Name = "binding:" + action.Id, Background = surface, Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(4), Child = row });
                // The tap was here, so what to do and what came of it is said here too, not only at the top of the page.
                if (captureRow == action.Id && (waiting ? TrF($"Press the controller button for “{action.Label}”. Esc cancels.") : controllerNote) is { } said)
                {
                    var below = Text(said, 14, accent);
                    below.Name = "capture-note";
                    page.Children.Add(below);
                }
            }
        }
    }

    // ---------- RetroAchievements ----------

    void BuildRetro()
    {
        var service = retro!;
        var profile = controller.Profile;
        page.Children.Add(Text(Tr("RetroAchievements"), 26));
        page.Children.Add(Text(Tr("Earn achievements on retroachievements.org. The game awards them while you play; this page signs you in and shows your progress."), 14, muted));
        AddSectionIntro(Tr("RetroAchievements"));
        foreach (var option in controller.Definition.Options.Where(option => option.Section == "RetroAchievements")) AddOptionCard(option);
        var summary = Text(service.SessionSummary(profile, controller.Snapshot.Values), 16, accent);
        summary.Name = "ra.summary";
        page.Children.Add(summary);
        if (!service.Game.HardcoreSupported) page.Children.Add(Text(Tr("This game supports Casual (softcore) mode only. Hardcore is not offered because the runtime does not enforce its rules."), 12, muted));
        if (service.Game.BlockedReason(profile, controller.Snapshot.Values) is { } blocked) page.Children.Add(Text(blocked, 13, accent));
        if (service.Account(profile) is { } account)
        {
            var who = Text(TrF($"Signed in as {account.User}"), 18);
            who.Name = "ra.account";
            page.Children.Add(who);
            var row = new WrapPanel();
            row.Children.Add(Primary(Tr("Refresh progress"), "ra.refresh", () => _ = RefreshRetroAsync()));
            row.Children.Add(Button(Tr("Sign out"), "ra.sign-out", () => Try(() => { service.SignOut(profile); Notify(Tr("Signed out. The sign-in token was removed.")); Navigate("retroachievements"); })));
            page.Children.Add(row);
            BuildRetroProgress(service);
        }
        else
        {
            page.Children.Add(Text(Tr("Sign in"), 18));
            var user = new TextBox { Name = "ra.user", PlaceholderText = Tr("User name"), MaxLength = 64 };
            var password = new TextBox { Name = "ra.password", PlaceholderText = Tr("Password"), PasswordChar = '•', MaxLength = 256 };
            password.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; _ = SignInRetroAsync(user, password); } };
            page.Children.Add(user); page.Children.Add(password);
            page.Children.Add(Primary(Tr("Sign in"), "ra.sign-in", () => _ = SignInRetroAsync(user, password)));
            string where;
            try { where = service.Game.CredentialStore(profile).Description; } catch (Exception error) { where = error.Message; }
            page.Children.Add(Text(TrF($"No account? Create one at {RetroAchievementsClient.SignUpPage.AbsoluteUri}"), 12, muted));
            page.Children.Add(Text(TrF($"Your password goes to RetroAchievements once and is never saved. Only the sign-in token it returns is kept, at {where}, for the game to use."), 12, muted));
        }
        if (service.LastError is { } lastError) page.Children.Add(Text(lastError, 13, accent));
    }

    void BuildRetroProgress(RetroAchievementsService service)
    {
        if (service.LastProgress is not { } progress)
        {
            page.Children.Add(Text(service.Game.GameFor(controller.Profile, controller.Snapshot.Values) is null ? Tr("This profile's content has no RetroAchievements set.") : Tr("Choose Refresh progress to load this game's achievements."), 13, muted));
            return;
        }
        var heading = Text(TrF($"{progress.Title}: {progress.Earned} of {progress.Official.Count()} earned · {progress.PointsEarned} of {progress.PointsTotal} points"), 16, accent);
        heading.Name = "ra.progress";
        page.Children.Add(heading);
        foreach (var achievement in progress.Official.OrderByDescending(value => value.Unlocked || value.UnlockedHardcore).ThenBy(value => value.Id))
        {
            var earned = achievement.Unlocked || achievement.UnlockedHardcore;
            var words = new StackPanel { Spacing = 4 };
            words.Children.Add(Text(TrF($"{(earned ? "★  " : "○  ")}{achievement.Title} · {achievement.Points} pts{(achievement.UnlockedHardcore ? Tr(" · Hardcore") : "")}"), 16, earned ? accent : foreground));
            words.Children.Add(Text(achievement.Description, 13, muted));
            page.Children.Add(Card(words));
        }
    }

    async Task SignInRetroAsync(TextBox user, TextBox password)
    {
        if (raOperation is not null) return;
        var name = user.Text ?? "";
        var secret = password.Text ?? "";
        password.Text = "";
        raOperation = new CancellationTokenSource();
        Notify(Tr("Signing in to RetroAchievements…"));
        try { var account = await retro!.SignInAsync(controller.Profile, name, secret, raOperation.Token); Notify(TrF($"Signed in as {account.User}. The game will use this account next time it starts.")); }
        catch (RetroAchievementsException error) { Notify(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { Notify(TrF($"Signed in, but the token could not be saved: {error.Message}")); }
        finally { raOperation.Dispose(); raOperation = null; if (current == "retroachievements") Navigate("retroachievements"); }
    }

    async Task RefreshRetroAsync()
    {
        if (raOperation is not null) return;
        raOperation = new CancellationTokenSource();
        Notify(Tr("Loading achievements from RetroAchievements…"));
        try { var progress = await retro!.RefreshAsync(controller.Profile, controller.Snapshot.Values, raOperation.Token); Notify(progress is null ? Tr("This profile has no RetroAchievements set.") : TrF($"{progress.Earned} of {progress.Official.Count()} achievements earned.")); }
        catch (RetroAchievementsException error) { Notify(error.Message); }
        finally { raOperation.Dispose(); raOperation = null; if (current == "retroachievements") Navigate("retroachievements"); }
    }

    // ---------- saves ----------

    void BuildSaves()
    {
        var saves = (IGameSaves)controller.Adapter;
        var profile = controller.Profile;
        var directory = saves.BackupDirectory(profile);
        page.Children.Add(Text(Tr("Saves"), 26));
        page.Children.Add(Text(saves.BackupBeforePlay ? Tr("Your saves are backed up automatically before each session. Restoring first backs up what you have now.") : Tr("Back up and restore this profile's saves."), 14, muted));
        var now = Primary(Tr("Back up now"), "saves.backup", () => Try(() => { Notify(SaveBackups.Create(saves.SaveSources(profile), directory, automatic: false) is null ? Tr("There are no save files yet.") : Tr("Backup created.")); Navigate("saves"); }));
        now.IsEnabled = !busy;
        page.Children.Add(now);
        page.Children.Add(Text(TrF($"Backups are kept in {directory}"), 12, muted));
        // 0.17.0: get saves out of the app and back in (on Android, app storage is removed with the app).
        var carry = new WrapPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal };
        var export = Button(Tr("Save a copy elsewhere…"), "saves.export", () => _ = ExportSavesAsync(saves));
        var import = Button(Tr("Add a backup from a file…"), "saves.import", () => _ = ImportBackupAsync(saves));
        export.IsEnabled = import.IsEnabled = !busy;
        export.Margin = new global::Avalonia.Thickness(0, 0, 8, 8);
        carry.Children.Add(export); carry.Children.Add(import);
        page.Children.Add(carry);
        page.Children.Add(Text(Tr("A copy saved elsewhere survives uninstalling the game. Add it back here, then Restore it."), 12, muted));
        var list = SaveBackups.List(directory);
        if (list.Count == 0) page.Children.Add(Text(Tr("No backups yet."), 13, muted));
        foreach (var entry in list)
        {
            var row = new StackPanel { Spacing = 6 };
            row.Children.Add(Text($"{entry.Created.LocalDateTime:g} · {(entry.Name.StartsWith("imported-", StringComparison.Ordinal) ? Tr("added from a file") : entry.Automatic ? Tr("before playing") : Tr("manual"))} · {(entry.FileCount == 1 ? Tr("1 file") : TrF($"{entry.FileCount} files"))}", 14));
            var confirming = confirmRestore == entry.Name;
            var restore = Button(confirming ? Tr("Confirm restore (current saves are backed up first)") : Tr("Restore"), "backup-restore:" + entry.Name, () =>
            {
                if (confirmRestore != entry.Name) { confirmRestore = entry.Name; Navigate("saves"); return; }
                confirmRestore = null;
                Try(() => { SaveBackups.Restore(entry, saves.SaveSources(profile), directory); Notify(Tr("Saves restored. Your previous saves were backed up first.")); });
                Navigate("saves");
            });
            restore.IsEnabled = !busy;
            row.Children.Add(restore);
            page.Children.Add(Card(row));
        }
    }

    // ---------- tools ----------

    void BuildTools()
    {
        page.Children.Add(Text(Tr("Tools"), 26));
        foreach (var tool in LauncherToolLayout.ForToolsPage((IGameTools)controller.Adapter, SectionPages())) AddToolCard(tool);
        if (controller.HasChanges) page.Children.Add(Text(Tr("Some changes are not saved yet. Use tools that change game files once they are."), 12, muted));
    }

    /// <summary>The last result of each tool, shown on its card until the launcher closes (0.15.0).</summary>
    readonly Dictionary<string, LauncherToolResult> toolResults = new(StringComparer.Ordinal);

    /// <summary>The tool at work, and the same once it has reported progress: then it takes long, and its card gets a Stop button (0.30.0).</summary>
    string? toolRunning, toolStops;
    /// <summary>Brings the buttons of each card on view up to date with the tool at work.</summary>
    readonly List<Action> toolCards = new();
    void RefreshTools() { foreach (var show in toolCards.ToArray()) show(); }

    void AddToolCard(LauncherTool tool)
    {
        var words = new StackPanel { Spacing = 6 };
        words.Children.Add(Text(GameText(tool.Title), 16));
        words.Children.Add(Text(GameText(tool.Description), 13, muted));
        if (toolResults.TryGetValue(tool.Id, out var result))
        {
            var outcome = Text(result.Message, 13, result.Succeeded ? successBrush : errorBrush);
            outcome.Name = "tool-result:" + tool.Id;
            words.Children.Add(outcome);
        }
        var run = Button(Tr("Open"), "tool-run:" + tool.Id, () => _ = RunToolAsync(tool));
        global::Avalonia.Automation.AutomationProperties.SetName(run, GameText(tool.Title));
        var stop = Button(Tr("Stop"), "tool-stop:" + tool.Id, () => { toolOperation?.Cancel(); RefreshTools(); });
        void Show()
        {
            var stops = toolStops == tool.Id && toolOperation is not null;
            var held = stops && !stop.IsVisible && run.IsFocused;   // the controller goes on to the new button
            stop.IsVisible = stops;
            stop.IsEnabled = toolOperation is not { IsCancellationRequested: true };
            stop.Content = stop.IsEnabled ? Tr("Stop") : Tr("Stopping…");
            if (held) stop.Focus(NavigationMethod.Directional);
            run.IsEnabled = !stops && (toolOperation is null || toolRunning == tool.Id) && !busy && !(tool.RequiresCleanDraft && controller.HasChanges);
        }
        toolCards.Add(Show); Show();
        var actions = new WrapPanel();
        actions.Children.Add(run); actions.Children.Add(stop);
        words.Children.Add(actions);
        var card = Card(words);
        card.Name = "tool:" + tool.Id;
        page.Children.Add(card);
    }

    async Task RunToolAsync(LauncherTool tool)
    {
        if (toolOperation is not null || (tool.RequiresCleanDraft && controller.HasChanges)) return;
        toolOperation = new CancellationTokenSource();
        toolRunning = tool.Id;
        RefreshTools();
        var gate = new ProgressGate<OperationProgress>(value =>
        {
            Notify(value.Detail);
            if (toolStops is null) { toolStops = tool.Id; RefreshTools(); }
        });
        try
        {
            var result = await tool.RunForResultAsync(new LauncherToolContext(controller.Profile, controller.Snapshot.Values, TopLevel.GetTopLevel(this), new Progress<OperationProgress>(value => Dispatcher.UIThread.Post(() => gate.Report(value))), toolOperation.Token));
            gate.Close();
            if (!controller.HasChanges) controller.Reload();
            if (result is not null && !string.IsNullOrWhiteSpace(result.Message))
            {
                toolResults[tool.Id] = result;
                Notify(result.Message, !result.Succeeded);
            }
            else { toolResults.Remove(tool.Id); Notify(TrF($"{GameText(tool.Title)} finished.")); }
        }
        catch (OperationCanceledException) { gate.Close(); toolResults.Remove(tool.Id); Notify(TrF($"{GameText(tool.Title)} was cancelled.")); }
        catch (Exception error) { gate.Close(); toolResults[tool.Id] = LauncherToolResult.Failure(error.Message); Notify(error.Message, true); }
        finally { gate.Close(); toolOperation.Dispose(); toolOperation = null; toolRunning = toolStops = null; Navigate(current); }
    }

    /// <summary>Releases the controller backend and cancels network work. Hosts call this when the window closes.</summary>
    public void Shutdown() { DisposeExtensions(); DisposePad(); DisposeJukebox(); }

    void DisposeExtensions()
    {
        inputTimer.Stop();
        raOperation?.Cancel(); toolOperation?.Cancel(); musicOperation?.Cancel();
        retro?.Dispose();
        controllerSession?.Dispose();
    }

    record ValueDisplay(string Value, string Text) { public override string ToString() => Text; }
    record ActionDisplay(InputActionDefinition Action) { public override string ToString() => Action.Label + (Action.OriginalButton is { } original ? " (" + GameText(original) + ")" : ""); }
    record ControlDisplay(PadBinding? Binding, string Text) { public override string ToString() => Text; }
}

static class AutomationProperties2
{
    public static void SetName(Control control, string name) => global::Avalonia.Automation.AutomationProperties.SetName(control, name);
}
