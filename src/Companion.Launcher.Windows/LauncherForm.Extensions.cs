using System.Diagnostics;
using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.RetroAchievements;

namespace Companion.Launcher.Windows;

/// <summary>Pages added in 0.4.0: Controller, RetroAchievements, Saves and Tools, plus presets and run diagnostics.</summary>
public sealed partial class LauncherForm
{
    private ControllerSession? controllerSession;
    private RetroAchievementsService? retro;
    private readonly System.Windows.Forms.Timer inputTimer = new() { Interval = 33 };
    private ControllerDiagramView? diagramView;
    private Label? stickReadout;
    private int? lastExitCode;
    private bool rebuildPending, quietEdit, rebuilding;
    private string? controllerNote;
    private bool controllerNoteError;
    private string? captureRow;   // the row whose "Press…" was used: what happened is said right under it (0.24.0)
    private CancellationTokenSource? raOperation;
    private CancellationTokenSource? toolOperation;

    /// <summary>Test hook: chooses how a binding conflict is resolved. Null asks the player.</summary>
    public Func<BindingConflict, ConflictPolicy?>? ResolveConflict { get; set; }
    /// <summary>Test hook: confirms destructive actions (restore a backup). Null asks the player.</summary>
    public Func<string, bool>? Confirm { get; set; }
    public ControllerSession? ControllerSession => controllerSession;
    public RetroAchievementsService? RetroAchievements => retro;
    public string CurrentPage => currentPage;
    internal ControllerDiagramView? DiagramView => diagramView;
    public void Navigate(string key) => ShowPage(key);

    private void InitializeExtensions(IControllerBackend? backend)
    {
        if (controller.Adapter is IRetroAchievementsGame game) retro = new RetroAchievementsService(game);
        if (controller.Adapter is IControllerAwareGame input)
        {
            backend ??= new Sdl3ControllerBackend(input.Sdl3SearchDirectories);
            controllerSession = new ControllerSession(input, controller.Profile, backend);
            controller.AddExtension(controllerSession);
            controllerSession.Changed += () => { if (!quietEdit) ScheduleControllerRebuild(); };
            controllerSession.Captured += (action, slot, binding) => AssignWithPrompt(action, binding, slot);
            controllerSession.CaptureFailed += why => { controllerNote = why; controllerNoteError = false; };
            controllerSession.SetupEnded += why => { controllerNote = why; captureRow = null; controllerNoteError = false; };
            inputTimer.Tick += (_, _) => PollInput();
            KeyPreview = true;
            KeyDown += (_, args) =>
            {
                if (args.KeyCode == Keys.Escape && controllerSession.Setup is not null) { controllerSession.CancelSetup(); controllerNote = Tr("Setup cancelled. Nothing changed."); args.Handled = true; }
                else if (args.KeyCode == Keys.Escape && controllerSession.Capturing is not null) { controllerSession.CancelCapture(); controllerNote = Tr("Capture cancelled."); args.Handled = true; }
            };
        }
    }

    private readonly FormSynchronizationContext uiContext;

    /// <summary>Starts async UI work so that all of its continuations come back to this form's thread.</summary>
    private void StartOnUi(Func<Task> work)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(uiContext);
        try { _ = work(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private void DisposeExtensions()
    {
        inputTimer.Stop();
        inputTimer.Dispose();
        raOperation?.Cancel();
        toolOperation?.Cancel();
        musicOperation?.Cancel();
        retro?.Dispose();
        controllerSession?.Dispose();
    }

    private void LeavingPage()
    {
        diagramView = null;
        toolCards.Clear();
        steamNote = null;
        stickReadout = null;
        inputTimer.Stop();
        // A re-render of the Controller page keeps an in-progress capture; leaving the page cancels it.
        if (!rebuilding && controllerSession?.Capturing is not null) controllerSession.CancelCapture();
        if (!rebuilding && currentPage != "controller") { captureRow = null; controllerSession?.CancelSetup(); }
    }

    private bool IsOwnSection(string section) => (retro is not null && section == "RetroAchievements") || IsMediaSection(section);

    // ---------- play page extras ----------

    private void AddPlayExtras()
    {
        if (lastExitCode is { } code)
        {
            page.Controls.Add(palette.Label(TrF($"The last session ended unexpectedly (exit code {code})."), 11, palette.Error));
            if (DiagnosticsDirectory() is { } logs) Actions().Controls.Add(palette.Button(Tr("Open logs"), () => OpenFolder(logs), width: 140));
        }
        if (retro is not null) page.Controls.Add(palette.Label(TrF($"RetroAchievements: {retro.SessionSummary(controller.Profile, controller.Snapshot.Values)}"), 10, palette.Muted));
        var presets = controller.Presets;
        if (presets.Count == 0) return;
        page.Controls.Add(new Panel { Height = Px(12), Margin = Padding.Empty });
        page.Controls.Add(palette.Label(Tr("Quick setup"), 14));
        var row = Actions();
        var matching = controller.MatchingPreset();
        foreach (var preset in presets)
        {
            var button = palette.Button(GameText(preset.Title) + (matching?.Id == preset.Id ? " ✓" : ""), () =>
            {
                ApplyPresetNow(preset);
            }, primary: false, width: 168);
            button.Name = "preset:" + preset.Id;
            help.SetToolTip(button, GameText(preset.Description));
            button.AccessibleDescription = GameText(preset.Description);
            row.Controls.Add(button);
        }
    }

    private string? DiagnosticsDirectory()
    {
        try { return controller.Adapter is IGameDiagnostics diagnostics && diagnostics.LogDirectory(controller.Profile) is { } path && Directory.Exists(path) ? path : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private string BackupBeforePlay()
    {
        if (controller.Adapter is not IGameSaves saves || !saves.BackupBeforePlay) return "";
        try
        {
            var entry = SaveBackups.Create(saves.SaveSources(controller.Profile), saves.BackupDirectory(controller.Profile), automatic: true, saves.KeepBackups);
            return entry is null ? "" : Tr(" Your saves were backed up first.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return TrF($" (The save backup failed: {error.Message})"); }
    }

    private static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); } catch (Exception) { }
    }

    private void ReloadAfterExternalChange()
    {
        if (runningGames.Count > 0) RefreshActions();   // the timer leaves the game's files alone while it runs
        if (runningGames.Count > 0 || setupCancellation is not null || updateOperation is not null || controller.HasChanges) return;
        var before = controller.Snapshot.Revision;
        try
        {
            if (controller.ReloadIfClean() && controller.Snapshot.Revision != before && currentPage.StartsWith("section:", StringComparison.Ordinal)) ShowPage(currentPage);
        }
        catch (Exception error) { Notify(error.Message, true); }
    }

    // ---------- controller page ----------

    private void ScheduleControllerRebuild()
    {
        if (currentPage != "controller" || rebuildPending || IsDisposed || !IsHandleCreated) { RefreshActions(); return; }
        rebuildPending = true;
        BeginInvoke(() =>
        {
            rebuildPending = false;
            if (currentPage != "controller" || IsDisposed) return;
            var scroll = page.VerticalScroll.Value;
            var hadFocus = diagramView?.Focused == true;
            rebuilding = true;
            try { HoldPage(() => { ShowPage("controller"); page.AutoScrollPosition = new Point(0, scroll); }); } finally { rebuilding = false; }
            if (hadFocus) diagramView?.Focus();
            if (controllerSession?.Setup is not null) page.Controls.Find("setup.skip", true).FirstOrDefault()?.Focus();
        });
    }

    private void PollInput()
    {
        if (controllerSession is null || currentPage != "controller" || runningGames.Count > 0) return;
        try { controllerSession.Poll(); } catch (Exception error) { controllerNote = TrF($"Controller input stopped: {error.Message}"); inputTimer.Stop(); return; }
        ShowSteamNote();
        diagramView?.Invalidate();
        if (stickReadout is not null && controllerSession.State is not null)
        {
            var (lx, ly) = controllerSession.ProcessedStick(AnalogStick.Left);
            var (rx, ry) = controllerSession.ProcessedStick(AnalogStick.Right);
            var pressed = controllerSession.Pressed.Select(control => controllerSession.Label(control)).ToArray();
            stickReadout.Text = TrF($"Live: left stick {lx:+0.00;-0.00;0.00}, {ly:+0.00;-0.00;0.00} · right stick {rx:+0.00;-0.00;0.00}, {ry:+0.00;-0.00;0.00}{(pressed.Length > 0 ? TrF($" · pressed: {string.Join(", ", pressed)}") : "")}");
        }
    }

    /// <summary>Test hook: whether Steam runs. Null looks for its process.</summary>
    public Func<bool>? SteamIsRunning { get; set; }
    private Label? steamNote;
    private DateTime? steamAsked;

    /// <summary>Shows or hides the note about Steam using the same controller (0.20.6); looks at most every two seconds.</summary>
    private void ShowSteamNote()
    {
        if (steamNote is not { IsDisposed: false } note || controllerSession is null) return;
        if (steamAsked is { } last && DateTime.UtcNow - last < TimeSpan.FromSeconds(2)) return;
        steamAsked = DateTime.UtcNow;
        note.Visible = SteamOverlap.Applies(controllerSession.Devices, SteamIsRunning ?? SteamOverlap.SteamIsRunning);
    }

    private void BuildControllerPage()
    {
        var session = controllerSession!;
        if (runningGames.Count == 0) { try { session.Poll(); } catch (Exception error) { controllerNote = error.Message; } }
        if (session.Setup is { } setup) { BuildSetup(session, setup); return; }
        Heading(Tr("Controller"), Tr("Press buttons to see them light up. Click a control to change what it does. Choosing a layout or button labels never changes your bindings."));
        var backend = session.Backend;
        var status = backend is null ? Tr("Live controller testing is not available.") : !backend.Available ? backend.UnavailableReason ?? Tr("Live controller testing is not available.")
            : session.Devices.Count == 0 ? Tr("No controller detected. Connect one to test it, or edit the default profile below.") : null;
        if (backend?.IsSimulated == true) page.Controls.Add(palette.Label(Tr("SIMULATED CONTROLLERS (test fixture, not hardware)"), 9, palette.Accent));
        if (status is not null) page.Controls.Add(palette.Label(status, 10, palette.Muted));
        if (session.Problem is { } problem) page.Controls.Add(palette.Label(problem, 10, palette.Error));
        steamNote = palette.Label(Tr(SteamOverlap.Note), 11, palette.Accent);
        steamNote.Name = "controller.steam";
        page.Controls.Add(steamNote);
        steamAsked = null;
        ShowSteamNote();

        var bar = Actions();
        bar.Controls.Add(Choice(Tr("Controller"), "controller.device",
            new[] { (Value: "", Text: Tr("No controller · default profile")) }.Concat(session.Devices.Select(device => (Value: device.InstanceId, Text: device.Name + (device.PlayerIndex >= 0 ? TrF($" (player {device.PlayerIndex + 1})") : "")))).ToArray(),
            session.SelectedDeviceId ?? "", value => session.SelectDevice(value.Length == 0 ? null : value), 260));
        bar.Controls.Add(Choice(Tr("Layout"), "controller.layout", ControllerLayouts.Menu.Select(item => (item.Id, Tr(item.Title))).ToArray(), session.Profile.Layout,
            value => session.SetLayout(value), 230));
        if (session.Profile.Layout == "custom")
            bar.Controls.Add(Choice(Tr("Diagram"), "controller.custom-diagram", ControllerLayouts.All.Select(layout => (layout.Id, Tr(layout.Title))).ToArray(),
                session.Profile.CustomDiagramLayout ?? "generic", value => session.SetLayout("custom", value), 230));
        bar.Controls.Add(Choice(Tr("Button labels"), "controller.prompts", Enum.GetValues<PromptStyle>().Select(style => (style.ToString(), style == PromptStyle.Auto ? Tr("Match layout") : style == PromptStyle.Snes ? "SNES" : style == PromptStyle.Generic ? Tr("Generic") : style.ToString())).ToArray(),
            session.Profile.Prompts.ToString(), value => session.SetPrompts(Enum.Parse<PromptStyle>(value)), 170));
        if (session.MaxPlayers > 1)
            bar.Controls.Add(Choice(Tr("Player"), "controller.seat", Enumerable.Range(1, session.MaxPlayers).Select(seat => (seat.ToString(), TrF($"Player {seat}"))).ToArray(),
                session.Seat.ToString(), value => { session.Seat = int.Parse(value); ScheduleControllerRebuild(); }, 120));

        if (session.SelectedDevice is { } device && session.Identification is { } identification)
        {
            page.Controls.Add(palette.Label(TrF($"{device.Name} · {device.Api} ({device.BackendType}) · {device.Connection} · USB ID {device.HardwareId}{(device.Rumble ? Tr(" · vibration") : "")} · GUID {device.Guid}"), 10, palette.Muted));
            var confidence = identification.Confidence switch
            {
                IdentificationConfidence.Exact => Tr("Identified"), IdentificationConfidence.Manual => Tr("Your choice"), IdentificationConfidence.Likely => Tr("Probably"),
                IdentificationConfidence.Ambiguous => Tr("Uncertain"), _ => Tr("Unknown"),
            };
            page.Controls.Add(palette.Label($"{confidence}: {Tr(identification.Layout.Title)}. {(session.NeedsSetup ? Tr(NeedsSetupNote) : identification.Reason)}", session.NeedsSetup ? 12 : 10,
                session.NeedsSetup || identification.Confidence is IdentificationConfidence.Ambiguous or IdentificationConfidence.Unknown ? palette.Accent : palette.Muted));
            if (session.CanSetUp)
            {
                var row = Actions();
                var begin = palette.Button(session.NeedsSetup ? Tr("Set up this controller") : Tr("Buttons mixed up? Set it up"), session.BeginSetup, primary: session.NeedsSetup, width: 260);
                begin.Name = "setup.begin";
                row.Controls.Add(begin);
                if (session.WasSetUp)
                {
                    var remove = palette.Button(Tr("Remove its setup"), session.RemoveSetup, width: 190);
                    remove.Name = "setup.remove";
                    row.Controls.Add(remove);
                }
            }
            if (session.MaxPlayers > 1)
                Actions().Controls.Add(palette.Button(TrF($"Use for player {session.Seat}"), () => session.AssignSeat(session.Seat, device.ProfileKey), width: 200));
        }
        page.Controls.Add(palette.Label(session.EditingDeviceProfile ? TrF($"Editing the saved profile for {session.Profile.Name}. Other controllers keep their own settings.")
            : session.SelectedDevice is null ? Tr("Editing the default profile, used by controllers without their own.") : Tr("This controller uses the default profile. Your first change creates its own profile."), 10, palette.Muted));

        var modes = Actions();
        var test = new RadioButton { Name = "controller.mode.test", Text = Tr("Test buttons"), Checked = session.Mode == ControllerMode.Test, AutoSize = true, ForeColor = palette.Text, Margin = Pad(0, 10, 18, 0) };
        var remap = new RadioButton { Name = "controller.mode.remap", Text = Tr("Remap"), Checked = session.Mode == ControllerMode.Remap, AutoSize = true, ForeColor = palette.Text, Margin = Pad(0, 10, 18, 0) };
        test.CheckedChanged += (_, _) => { if (test.Checked) { session.Mode = ControllerMode.Test; session.CancelCapture(); ScheduleControllerRebuild(); } };
        remap.CheckedChanged += (_, _) => { if (remap.Checked) { session.Mode = ControllerMode.Remap; ScheduleControllerRebuild(); } };
        modes.Controls.Add(test);
        modes.Controls.Add(remap);
        modes.Controls.Add(LabeledSwitch("controller.show-actions", Tr("Show actions on the diagram"), diagramShowsActions,
            on => { diagramShowsActions = on; if (diagramView is not null) { diagramView.ShowActions = on; diagramView.Invalidate(); } }, Pad(0, 6, 0, 0)));

        if (session.Capturing is { } capture)
            page.Controls.Add(palette.Label(TrF($"Press the controller button for “{session.Actions.First(action => action.Id == capture.ActionId).Label}”. Esc cancels."), 12, palette.Accent));
        if (controllerNote is not null) page.Controls.Add(palette.Label(controllerNote, 10, controllerNoteError ? palette.Error : palette.Muted));

        diagramView = new ControllerDiagramView(session, palette) { Name = "controller.diagram", Height = Px(420), Margin = Pad(0, 6, 0, 8), ShowActions = diagramShowsActions };
        diagramView.SizeChanged += (_, _) => { if (diagramView is { } view) { var height = Math.Clamp((int)(view.Width * 0.62), Px(300), Px(720)); if (view.Height != height) view.Height = height; } };
        diagramView.ControlActivated += control => { controllerNote = null; ScheduleControllerRebuild(); };
        page.Controls.Add(diagramView);
        stickReadout = palette.Label(session.State is null ? "" : Tr("Live:"), 10, palette.Muted);
        stickReadout.Name = "controller.live";
        page.Controls.Add(stickReadout);

        if (session.Selected is { } selected) BuildControlEditor(session, selected);
        BuildAnalogSettings(session);
        BuildBindingList(session);
        var footer = Actions();
        footer.Controls.Add(palette.Button(Tr("Restore default controls"), () => { session.RestoreDefaults(); controllerNote = Tr("Default controls restored."); }, width: 240));
        if (session.EditingDeviceProfile)
            footer.Controls.Add(palette.Button(Tr("Use the default profile"), () => { session.ForgetDeviceProfile(); controllerNote = Tr("This controller now uses the default profile."); }, width: 230));
        page.Controls.Add(palette.Label(TrF($"Saved to {session.StorePath}. The game reads its own copy; the launcher does not need to stay open."), 9, palette.Muted));
        if (session.Migrated) page.Controls.Add(palette.Label(Tr("These controls were read from the game's existing settings. Nothing has been rewritten yet."), 9, palette.Muted));
        if (runningGames.Count == 0) inputTimer.Start();
    }

    private const string NeedsSetupNote = /*tr*/ "The game does not know this controller yet. Set it up once: its buttons, D-pad and sticks then work here and in the game.";

    /// <summary>The guided setup (0.24.0): one control at a time, large enough to read from where the controller is held.</summary>
    private void BuildSetup(ControllerSession session, GamepadSetup setup)
    {
        Heading(Tr("Set up this controller"), TrF($"{setup.DeviceName}. Do what the line below says, one control at a time. At the end the controls of this controller start from the defaults."));
        var count = palette.Label(TrF($"{setup.Index + 1} of {GamepadSetup.Steps.Count}"), 11, palette.Muted);
        count.Name = "setup.count";
        page.Controls.Add(count);
        var prompt = palette.Label(setup.Current!.Prompt, 18, palette.Accent);
        prompt.Name = "setup.prompt";
        page.Controls.Add(prompt);
        if (setup.Hint is { } hint) page.Controls.Add(palette.Label(hint, 12));
        var row = Actions();
        var skip = palette.Button(Tr("My controller does not have it"), session.SkipSetupStep, width: 280);
        skip.Name = "setup.skip";
        row.Controls.Add(skip);
        var back = palette.Button(Tr("Previous one"), session.UndoSetupStep, width: 160);
        back.Name = "setup.back";
        back.Enabled = setup.CanGoBack;
        row.Controls.Add(back);
        var cancel = palette.Button(Tr("Cancel"), () => { controllerNote = Tr("Setup cancelled. Nothing changed."); session.CancelSetup(); }, width: 120);
        cancel.Name = "setup.cancel";
        row.Controls.Add(cancel);
        diagramView = new ControllerDiagramView(session, palette) { Name = "controller.diagram", Height = Px(420), Margin = Pad(0, 6, 0, 8), ShowActions = false, Enabled = false };
        diagramView.SizeChanged += (_, _) => { if (diagramView is { } view) { var height = Math.Clamp((int)(view.Width * 0.62), Px(300), Px(620)); if (view.Height != height) view.Height = height; } };
        page.Controls.Add(diagramView);
        if (runningGames.Count == 0) inputTimer.Start();
    }

    private bool diagramShowsActions = true;

    private void BuildControlEditor(ControllerSession session, PhysicalControl selected)
    {
        var panel = new FlowLayoutPanel { Name = "controller.editor", FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = palette.Surface, Padding = Pad(16, 12, 16, 12), Margin = Pad(0, 0, 0, 12) };
        var label = session.Label(selected);
        var title = palette.Label($"{label}  ·  {session.PositionName(selected)}", 13);
        title.Font = LauncherPalette.Font(13, FontStyle.Bold);
        panel.Controls.Add(title);
        var on = BindingEditor.ActionsOn(session.Profile, session.Actions, selected);
        if (on.Count == 0) panel.Controls.Add(palette.Label(Tr("Nothing is bound here."), 10, palette.Muted));
        foreach (var (action, binding) in on)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            row.Controls.Add(palette.Label($"{action.Label}{(action.OriginalButton is { } original ? " (" + GameText(original) + ")" : "")}{(binding.Modifier is { } m ? TrF($" · with {session.Label(m)}") : "")}", 11));
            if (session.Mode == ControllerMode.Remap)
            {
                var slot = session.Profile.BindingsFor(action.Id).ToList().IndexOf(binding);
                row.Controls.Add(palette.Button(Tr("Remove"), () => { session.ClearBinding(action.Id, slot); controllerNote = TrF($"{action.Label} removed from {label}."); }, width: 110));
            }
            panel.Controls.Add(row);
        }
        if (session.Mode == ControllerMode.Test)
            panel.Controls.Add(palette.Label(Tr("Testing: presses only light up. Choose Remap to change bindings."), 10, palette.Muted));
        else
        {
            var assignable = session.Actions.Where(action => !on.Any(pair => pair.Action.Id == action.Id)).ToArray();
            if (assignable.Length > 0)
            {
                var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = Pad(0, 6, 0, 0) };
                var pick = new ComboBox { Name = "controller.editor.action", Width = Px(260) };
                ConfigureChoice(pick);
                foreach (var action in assignable) pick.Items.Add(new ActionItem(action));
                pick.SelectedIndex = 0;
                pick.AccessibleName = TrF($"Action to put on {PromptSets.Spoken(label)}");
                row.Controls.Add(pick);
                row.Controls.Add(palette.Button(TrF($"Put on {label}"), () =>
                {
                    if (pick.SelectedItem is ActionItem item)
                    {
                        var slot = Math.Min(session.Profile.BindingsFor(item.Action.Id).Count, item.Action.MaximumBindings - 1);
                        AssignWithPrompt(item.Action.Id, new PadBinding(selected), slot);
                    }
                }, primary: true, width: 170));
                panel.Controls.Add(row);
            }
            panel.Controls.Add(palette.Button(Tr("Close"), () => { session.Selected = null; ScheduleControllerRebuild(); }, width: 110));
        }
        page.Controls.Add(panel);
    }

    private void BuildAnalogSettings(ControllerSession session)
    {
        var features = session.Features;
        var caps = session.Capabilities;
        var profile = session.Profile;
        var panel = new FlowLayoutPanel { Name = "controller.analog", FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Pad(0, 0, 0, 10) };
        void Slider(string name, string text, int min, int max, int value, Func<int, string> format, Action<int> set)
        {
            var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Pad(0, 0, 22, 6) };
            var caption = palette.Label(text + ": " + format(value), 10, palette.Muted);
            var bar = new TrackBar { Name = name, Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), TickStyle = TickStyle.None, Width = Px(220), AccessibleName = text };
            bar.ValueChanged += (_, _) =>
            {
                caption.Text = text + ": " + format(bar.Value);
                quietEdit = true;
                try { set(bar.Value); } catch (Exception error) { Notify(error.Message, true); }
                finally { quietEdit = false; }
                RefreshActions();
                diagramView?.Invalidate();
            };
            box.Controls.Add(caption);
            box.Controls.Add(bar);
            panel.Controls.Add(box);
        }
        void Toggle(string name, string text, bool value, Action<bool> set)
        {
            panel.Controls.Add(LabeledSwitch(name, text, value, on => { quietEdit = true; try { set(on); } finally { quietEdit = false; } RefreshActions(); }, Pad(0, 10, 22, 6)));
        }
        string Percent(int value) => value + "%";
        if (features.StickShaping && caps.LeftStick)
            Slider("controller.left-deadzone", features.OneDeadzone ? Tr("Stick deadzone") : Tr("Left stick deadzone"), 0, 60, (int)Math.Round(profile.LeftStick.InnerDeadzone * 100), Percent, value => session.SetLeftStick(session.Profile.LeftStick with { InnerDeadzone = value / 100.0 }));
        if (features.StickShaping && caps.RightStick && !features.OneDeadzone)
            Slider("controller.right-deadzone", Tr("Right stick deadzone"), 0, 60, (int)Math.Round(profile.RightStick.InnerDeadzone * 100), Percent, value => session.SetRightStick(session.Profile.RightStick with { InnerDeadzone = value / 100.0 }));
        if (features.Sensitivity && caps.LeftStick)
            Slider("controller.left-sensitivity", Tr("Left stick sensitivity"), 25, 300, (int)Math.Round(profile.LeftStick.Sensitivity * 100), Percent, value => session.SetLeftStick(session.Profile.LeftStick with { Sensitivity = value / 100.0 }));
        if (features.Sensitivity && caps.RightStick)
            Slider("controller.right-sensitivity", Tr("Right stick sensitivity"), 25, 300, (int)Math.Round(profile.RightStick.Sensitivity * 100), Percent, value => session.SetRightStick(session.Profile.RightStick with { Sensitivity = value / 100.0 }));
        if (features.TriggerDeadzone && caps.AnalogTriggers)
        {
            Slider("controller.trigger-deadzone", Tr("Trigger deadzone"), 0, 40, (int)Math.Round(profile.Triggers.Deadzone * 100), Percent, value => session.SetTriggers(session.Profile.Triggers with { Deadzone = value / 100.0 }));
            Slider("controller.trigger-press", Tr("Trigger press point"), 10, 95, (int)Math.Round(profile.Triggers.PressThreshold * 100), Percent, value => session.SetTriggers(session.Profile.Triggers with { PressThreshold = value / 100.0 }));
        }
        if (features.StickInversion && caps.LeftStick)
        {
            Toggle("controller.left-invert-x", Tr("Invert left stick X"), profile.LeftStick.InvertX, value => session.SetLeftStick(session.Profile.LeftStick with { InvertX = value }));
            Toggle("controller.left-invert-y", Tr("Invert left stick Y"), profile.LeftStick.InvertY, value => session.SetLeftStick(session.Profile.LeftStick with { InvertY = value }));
        }
        if (features.StickInversion && caps.RightStick)
        {
            Toggle("controller.right-invert-x", Tr("Invert right stick X"), profile.RightStick.InvertX, value => session.SetRightStick(session.Profile.RightStick with { InvertX = value }));
            Toggle("controller.right-invert-y", Tr("Invert right stick Y"), profile.RightStick.InvertY, value => session.SetRightStick(session.Profile.RightStick with { InvertY = value }));
        }
        if (features.SwapSticks && caps.LeftStick && caps.RightStick)
            Toggle("controller.swap-sticks", Tr("Swap left and right sticks"), profile.SwapSticks, value => session.SetSwapSticks(value));
        if (features.Vibration)
        {
            Toggle("controller.vibration", Tr("Vibration"), profile.Vibration.Enabled, value => session.SetVibration(session.Profile.Vibration with { Enabled = value }));
            Slider("controller.vibration-strength", Tr("Vibration strength"), 0, 100, profile.Vibration.Strength, Percent, value => session.SetVibration(session.Profile.Vibration with { Strength = value }));
            var testButton = palette.Button(Tr("Test vibration"), () => Notify(session.TestVibration() ? Tr("Vibration sent to the controller.") : Tr("This controller did not accept vibration (or vibration is off)."), false), width: 170);
            testButton.Name = "controller.vibration-test";
            testButton.Enabled = session.SelectedDevice?.Rumble == true && profile.Vibration.Enabled;
            panel.Controls.Add(testButton);
            if (session.SelectedDevice is { Rumble: false }) panel.Controls.Add(palette.Label(Tr("This controller does not report vibration support."), 9, palette.Muted));
        }
        if (panel.Controls.Count == 0) { panel.Dispose(); return; }
        var heading = palette.Label(Tr("Sticks, triggers and vibration"), 14);
        page.Controls.Add(heading);
        page.Controls.Add(panel);
    }

    private void BuildBindingList(ControllerSession session)
    {
        page.Controls.Add(palette.Label(Tr("All controls"), 14));
        page.Controls.Add(palette.Label(Tr("The same bindings as the diagram, as a list. The original button is what the console called it."), 10, palette.Muted));
        var conflicts = BindingEditor.AllConflicts(session.Profile, session.Actions);
        foreach (var (a, b, binding) in conflicts)
            page.Controls.Add(palette.Label(TrF($"Note: {session.Actions.First(x => x.Id == a).Label} and {session.Actions.First(x => x.Id == b).Label} share {binding.Describe(session.Layout)}."), 10, palette.Accent));
        var controls = session.BindableControls;
        foreach (var group in session.Actions.GroupBy(action => action.Group))
        {
            var groupLabel = palette.Label(group.Key.ToUpperInvariant(), 9, palette.Muted);
            groupLabel.Margin = Pad(0, 8, 0, 4);
            page.Controls.Add(groupLabel);
            foreach (var action in group)
            {
                var row = new TableLayoutPanel { Name = "binding:" + action.Id, Height = Px(52), ColumnCount = 5, BackColor = palette.Surface, Margin = Pad(0, 0, 0, 6), Padding = Pad(12, 6, 8, 6) };
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(112)));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(92)));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(100)));
                var name = palette.Label(action.Label + (action.OriginalButton is { } original ? "  ·  " + GameText(original) : ""), 11);
                name.Margin = Pad(0, 8, 0, 0);
                row.Controls.Add(name, 0, 0);
                var bindings = session.Profile.BindingsFor(action.Id);
                var choice = new ComboBox { Name = "binding-choice:" + action.Id, Dock = DockStyle.Fill, AccessibleName = TrF($"{action.Label} controller binding") };
                ConfigureChoice(choice);
                choice.Items.Add(new ControlItem(null, Tr("Not bound")));
                foreach (var control in controls) choice.Items.Add(new ControlItem(new PadBinding(control), session.Label(control) + "  ·  " + session.PositionName(control)));
                var current = bindings.FirstOrDefault();
                if (current is not null && choice.Items.Cast<ControlItem>().All(item => item.Binding != current)) choice.Items.Add(new ControlItem(current, current.Describe(session.Layout)));
                choice.SelectedIndex = Math.Max(0, choice.Items.Cast<ControlItem>().ToList().FindIndex(item => item.Binding == current));
                choice.Enabled = session.Mode == ControllerMode.Remap;
                choice.SelectedIndexChanged += (_, _) =>
                {
                    if (choice.SelectedItem is not ControlItem item || item.Binding == current) return;
                    if (item.Binding is null) session.ClearBinding(action.Id, 0);
                    else AssignWithPrompt(action.Id, item.Binding, 0);
                };
                row.Controls.Add(choice, 1, 0);
                var extra = bindings.Count > 1 ? " +" + (bindings.Count - 1) : "";
                var waiting = session.Capturing?.ActionId == action.Id;
                var capture = palette.Button(waiting ? Tr("Cancel") : TrF($"Press…{extra}"), () =>
                {
                    if (session.Capturing?.ActionId == action.Id) { controllerNote = Tr("Capture cancelled."); session.CancelCapture(); return; }
                    captureRow = action.Id;
                    try { session.BeginCapture(action.Id, 0); controllerNote = null; }
                    catch (InvalidOperationException error) { controllerNote = error.Message; controllerNoteError = true; ScheduleControllerRebuild(); }
                }, width: 104);
                capture.Name = "binding-capture:" + action.Id;
                capture.Enabled = session.Mode == ControllerMode.Remap;
                capture.Margin = Pad(6, 0, 0, 0);
                row.Controls.Add(capture, 2, 0);
                var clear = palette.Button(Tr("Clear"), () => session.ClearBinding(action.Id, 0), width: 84);
                clear.Name = "binding-clear:" + action.Id;
                clear.Enabled = session.Mode == ControllerMode.Remap && bindings.Count > 0;
                clear.Margin = Pad(6, 0, 0, 0);
                row.Controls.Add(clear, 3, 0);
                var restore = palette.Button(Tr("Default"), () => session.RestoreBinding(action.Id), width: 92);
                restore.Name = "binding-default:" + action.Id;
                restore.Enabled = session.Mode == ControllerMode.Remap;
                restore.Margin = Pad(6, 0, 0, 0);
                row.Controls.Add(restore, 4, 0);
                foreach (Control child in row.Controls) child.Height = Px(38);
                row.SizeChanged += (_, _) =>
                {
                    var width = Math.Max(Px(60), row.GetColumnWidths()[0] - name.Margin.Horizontal);
                    name.MaximumSize = new Size(width, 0);
                    row.Height = Math.Max(Px(52), LauncherPalette.HeightOf(name, width) + name.Margin.Vertical + row.Padding.Vertical);
                };
                page.Controls.Add(row);
                // The click was here, so what to do and what came of it is said here too, not only at the top of the page.
                if (captureRow == action.Id && (waiting ? TrF($"Press the controller button for “{action.Label}”. Esc cancels.") : controllerNote) is { } said)
                {
                    var below = palette.Label(said, 11, palette.Accent);
                    below.Name = "capture-note";
                    page.Controls.Add(below);
                }
            }
        }
    }

    /// <summary>Assigns a binding, asking how to resolve a conflict (swap, replace or cancel).</summary>
    private void AssignWithPrompt(string actionId, PadBinding binding, int slot)
    {
        var session = controllerSession!;
        try
        {
            var conflict = BindingEditor.FindConflicts(session.Profile, session.Actions, actionId, binding).FirstOrDefault();
            var policy = ConflictPolicy.Replace;
            if (conflict is not null)
            {
                var action = session.Actions.First(value => value.Id == actionId);
                ConflictPolicy? chosen;
                if (ResolveConflict is not null) chosen = ResolveConflict(conflict);
                else
                {
                    var answer = MessageBox.Show(this, TrF($"{binding.Describe(session.Layout)} on the controller is already used for “{conflict.ActionLabel}”.\n\nYes: swap (“{conflict.ActionLabel}” takes {action.Label}'s old button)\nNo: replace (“{conflict.ActionLabel}” loses it)\nCancel: keep things as they are"),
                        Tr("Button already in use"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    chosen = answer == DialogResult.Yes ? ConflictPolicy.Swap : answer == DialogResult.No ? ConflictPolicy.Replace : null;
                }
                if (chosen is null) { controllerNote = Tr("Nothing changed."); ScheduleControllerRebuild(); return; }
                policy = chosen.Value;
            }
            var change = session.Assign(actionId, binding, slot, policy);
            controllerNoteError = false;
            controllerNote = $"{session.Actions.First(value => value.Id == actionId).Label} → {binding.Describe(session.Layout)}" +
                (change.Conflict is { } c ? policy == ConflictPolicy.Swap && change.DisplacedTo is not null ? TrF($"; {c.ActionLabel} moved to {PadBinding.Parse(change.DisplacedTo).Describe(session.Layout)}") : TrF($"; {c.ActionLabel} is now unbound") : "") + Tr(". Saved.");
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or FormatException)
        {
            controllerNote = error.Message;
            controllerNoteError = true;
            ScheduleControllerRebuild();
        }
    }

    private Control Choice(string caption, string name, IReadOnlyList<(string Value, string Text)> items, string selected, Action<string> changed, int width)
    {
        var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Pad(0, 0, 16, 6) };
        box.Controls.Add(palette.Label(caption.ToUpperInvariant(), 8, palette.Muted));
        var combo = new ComboBox { Name = name, Width = Px(width), AccessibleName = caption };
        ConfigureChoice(combo);
        foreach (var item in items) combo.Items.Add(new ValueItem(item.Value, item.Text));
        combo.SelectedIndex = Math.Max(0, items.ToList().FindIndex(item => item.Value == selected));
        // Subscribed after the initial selection, so only a real change (by the player or a test) acts.
        combo.SelectedIndexChanged += (_, _) =>
        {
            if (combo.SelectedItem is ValueItem item && item.Value != selected)
            {
                try { changed(item.Value); } catch (Exception error) { Notify(error.Message, true); }
                RefreshActions();
            }
        };
        box.Controls.Add(combo);
        return box;
    }

    // ---------- RetroAchievements ----------

    private void BuildRetroAchievementsPage()
    {
        var service = retro!;
        var profile = controller.Profile;
        Heading(Tr("RetroAchievements"), Tr("Earn achievements on retroachievements.org. The game awards them while you play; this page signs you in and shows your progress."));
        AddSectionIntro(Tr("RetroAchievements"));
        foreach (var option in controller.Definition.Options.Where(option => option.Section == "RetroAchievements")) AddOptionControl(option);
        var summary = palette.Label(service.SessionSummary(profile, controller.Snapshot.Values), 12, palette.Accent);
        summary.Name = "ra.summary";
        page.Controls.Add(summary);
        if (!service.Game.HardcoreSupported)
            page.Controls.Add(palette.Label(Tr("This game supports Casual (softcore) mode only. Hardcore is not offered because the runtime does not enforce its rules."), 10, palette.Muted));
        if (service.Game.BlockedReason(profile, controller.Snapshot.Values) is { } blocked) page.Controls.Add(palette.Label(blocked, 10, palette.Accent));

        var account = service.Account(profile);
        page.Controls.Add(new Panel { Height = Px(8), Margin = Padding.Empty });
        if (account is not null)
        {
            var who = palette.Label(TrF($"Signed in as {account.User}"), 14);
            who.Name = "ra.account";
            page.Controls.Add(who);
            var actions = Actions();
            actions.Controls.Add(palette.Button(Tr("Refresh progress"), () => StartOnUi(RefreshRetroAsync), primary: true, width: 190));
            var signOut = palette.Button(Tr("Sign out"), () =>
            {
                try { service.SignOut(profile); Notify(Tr("Signed out. The sign-in token was removed.")); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify(error.Message, true); }
                ShowPage("retroachievements");
            }, width: 120);
            signOut.Name = "ra.sign-out";
            actions.Controls.Add(signOut);
            BuildRetroProgress(service);
        }
        else
        {
            page.Controls.Add(palette.Label(Tr("Sign in"), 14));
            var user = new TextBox { Name = "ra.user", Width = Px(280), BackColor = palette.Surface, ForeColor = palette.Text, BorderStyle = BorderStyle.FixedSingle, AccessibleName = Tr("RetroAchievements user name"), PlaceholderText = Tr("User name") };
            var password = new TextBox { Name = "ra.password", Width = Px(280), UseSystemPasswordChar = true, BackColor = palette.Surface, ForeColor = palette.Text, BorderStyle = BorderStyle.FixedSingle, AccessibleName = Tr("RetroAchievements password"), PlaceholderText = Tr("Password") };
            var fields = Actions();
            fields.Controls.Add(user);
            fields.Controls.Add(password);
            var signIn = palette.Button(Tr("Sign in"), () => StartOnUi(() => SignInRetroAsync(user, password)), primary: true, width: 140);
            signIn.Name = "ra.sign-in";
            fields.Controls.Add(signIn);
            password.KeyDown += (_, args) => { if (args.KeyCode == Keys.Enter) { args.SuppressKeyPress = true; StartOnUi(() => SignInRetroAsync(user, password)); } };
            var create = new LinkLabel { Text = Tr("No account? Create one at retroachievements.org"), AutoSize = true, LinkColor = palette.Accent, ActiveLinkColor = palette.Text, Margin = Pad(0, 4, 0, 8) };
            create.LinkClicked += (_, _) => { try { Process.Start(new ProcessStartInfo { FileName = RetroAchievementsClient.SignUpPage.AbsoluteUri, UseShellExecute = true }); } catch (Exception) { } };
            page.Controls.Add(create);
            string where;
            try { where = service.Game.CredentialStore(profile).Description; } catch (Exception error) { where = error.Message; }
            page.Controls.Add(palette.Label(TrF($"Your password goes to RetroAchievements once and is never saved. Only the sign-in token it returns is kept, at {where}, for the game to use."), 10, palette.Muted));
        }
        if (service.LastError is { } errorText) page.Controls.Add(palette.Label(errorText, 10, palette.Error));
    }

    private void BuildRetroProgress(RetroAchievementsService service)
    {
        if (service.LastProgress is not { } progress)
        {
            page.Controls.Add(palette.Label(service.Game.GameFor(controller.Profile, controller.Snapshot.Values) is null
                ? Tr("This profile's content has no RetroAchievements set.") : Tr("Choose Refresh progress to load this game's achievements."), 10, palette.Muted));
            return;
        }
        var heading = palette.Label(TrF($"{progress.Title}: {progress.Earned} of {progress.Official.Count()} earned · {progress.PointsEarned} of {progress.PointsTotal} points"), 13, palette.Accent);
        heading.Name = "ra.progress";
        page.Controls.Add(heading);
        foreach (var achievement in progress.Official.OrderByDescending(value => value.Unlocked || value.UnlockedHardcore).ThenBy(value => value.Id))
        {
            var earned = achievement.Unlocked || achievement.UnlockedHardcore;
            var row = new TableLayoutPanel { Height = Px(82), ColumnCount = 2, BackColor = palette.Surface, Margin = Pad(0, 0, 0, 8), Padding = Pad(14, 10, 14, 10) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(44)));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.Controls.Add(palette.Label(earned ? "★" : "○", 20, earned ? palette.Accent : palette.Muted), 0, 0);
            var words = palette.Label(TrF($"{achievement.Title} · {achievement.Points} pts{(achievement.UnlockedHardcore ? Tr(" · Hardcore") : earned ? Tr(" · earned") : "")}\n{achievement.Description}"), 10, earned ? palette.Text : palette.Muted);
            row.Controls.Add(words, 1, 0);
            row.SizeChanged += (_, _) =>
            {
                var width = Math.Max(Px(100), row.Width - row.Padding.Horizontal - Px(56));
                words.MaximumSize = new Size(width, 0);
                row.Height = Math.Max(Px(70), LauncherPalette.HeightOf(words, width) + Px(26));
            };
            page.Controls.Add(row);
        }
    }

    private async Task SignInRetroAsync(TextBox user, TextBox password)
    {
        if (raOperation is not null) return;
        var name = user.Text;
        var secret = password.Text;
        password.Clear();
        raOperation = new CancellationTokenSource();
        Notify(Tr("Signing in to RetroAchievements…"));
        try
        {
            var account = await retro!.SignInAsync(controller.Profile, name, secret, raOperation.Token);
            Notify(TrF($"Signed in as {account.User}. The game will use this account next time it starts."));
        }
        catch (RetroAchievementsException error) { Notify(error.Message, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { Notify(TrF($"Signed in, but the token could not be saved: {error.Message}"), true); }
        finally
        {
            secret = "";
            raOperation.Dispose();
            raOperation = null;
            if (!IsDisposed && currentPage == "retroachievements") ShowPage("retroachievements");
        }
    }

    private async Task RefreshRetroAsync()
    {
        if (raOperation is not null) return;
        raOperation = new CancellationTokenSource();
        Notify(Tr("Loading achievements from RetroAchievements…"));
        try
        {
            var progress = await retro!.RefreshAsync(controller.Profile, controller.Snapshot.Values, raOperation.Token);
            Notify(progress is null ? Tr("This profile has no RetroAchievements set.") : TrF($"{progress.Earned} of {progress.Official.Count()} achievements earned."));
        }
        catch (RetroAchievementsException error) { Notify(error.Message, true); }
        finally
        {
            raOperation.Dispose();
            raOperation = null;
            if (!IsDisposed && currentPage == "retroachievements") ShowPage("retroachievements");
        }
    }

    // ---------- saves ----------

    private void BuildSavesPage()
    {
        var saves = (IGameSaves)controller.Adapter;
        var profile = controller.Profile;
        Heading(Tr("Saves"), saves.BackupBeforePlay ? Tr("Your saves are backed up automatically before each session. Restoring first backs up what you have now.") : Tr("Back up and restore this profile's saves."));
        var directory = saves.BackupDirectory(profile);
        var busy = runningGames.Count > 0;
        var actions = Actions();
        var now = palette.Button(Tr("Back up now"), () =>
        {
            try { Notify(SaveBackups.Create(saves.SaveSources(profile), directory, automatic: false) is null ? Tr("There are no save files yet.") : Tr("Backup created.")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { Notify(error.Message, true); }
            ShowPage("saves");
        }, primary: true, width: 170);
        now.Name = "saves.backup";
        now.Enabled = !busy;
        actions.Controls.Add(now);
        actions.Controls.Add(palette.Button(Tr("Open backup folder"), () => { Directory.CreateDirectory(directory); OpenFolder(directory); }, width: 200));
        if (busy) page.Controls.Add(palette.Label(Tr("Close the game before restoring a backup."), 10, palette.Muted));
        var list = SaveBackups.List(directory);
        if (list.Count == 0) page.Controls.Add(palette.Label(Tr("No backups yet."), 10, palette.Muted));
        foreach (var entry in list)
        {
            var row = new TableLayoutPanel { Name = "backup:" + entry.Name, Height = Px(60), ColumnCount = 2, BackColor = palette.Surface, Margin = Pad(0, 0, 0, 6), Padding = Pad(14, 8, 10, 8) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(130)));
            row.Controls.Add(palette.Label($"{entry.Created.LocalDateTime:g} · {(entry.Automatic ? Tr("before playing") : Tr("manual"))} · {(entry.FileCount == 1 ? Tr("1 file") : TrF($"{entry.FileCount} files"))} · {Megabytes(entry.Size)}", 10), 0, 0);
            var restore = palette.Button(Tr("Restore"), () =>
            {
                var ok = Confirm?.Invoke(entry.Name) ?? MessageBox.Show(this, TrF($"Restore the saves from {entry.Created.LocalDateTime:g}? Your current saves are backed up first."), Tr("Restore saves"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                if (!ok) return;
                try { SaveBackups.Restore(entry, saves.SaveSources(profile), directory); Notify(Tr("Saves restored. Your previous saves were backed up first.")); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { Notify(error.Message, true); }
                ShowPage("saves");
            }, width: 120);
            restore.Enabled = !busy;
            restore.Name = "backup-restore:" + entry.Name;
            row.Controls.Add(restore, 1, 0);
            page.Controls.Add(row);
        }
    }

    // ---------- tools ----------

    private void BuildToolsPage()
    {
        Heading(Tr("Tools"), Tr("Extra tasks this game provides."));
        foreach (var tool in LauncherToolLayout.ForToolsPage((IGameTools)controller.Adapter, sections)) AddToolCard(tool);
        if (controller.HasChanges) page.Controls.Add(palette.Label(Tr("Some changes are not saved yet. Use tools that change game files once they are."), 10, palette.Muted));
    }

    /// <summary>The tools at the top of an option section's page (<see cref="LauncherTool.Section"/> without <see cref="LauncherTool.After"/>).</summary>
    private void AddSectionTools(string section)
    {
        if (controller.Adapter is not IGameTools tools) return;
        var placed = LauncherToolLayout.AtTop(controller.Definition, tools, section);
        if (placed.Count == 0) return;
        foreach (var tool in placed) AddToolCard(tool);
        page.Controls.Add(new Panel { Height = Px(8), Margin = Padding.Empty });   /* the page's tools come first, then its settings */
    }

    /// <summary>The last result of each tool, shown on its card until the launcher closes (0.15.0).</summary>
    private readonly Dictionary<string, LauncherToolResult> toolResults = new(StringComparer.Ordinal);

    /// <summary>The tool at work, and the same once it has reported progress: then it takes long, and its card gets a Stop button (0.30.0).</summary>
    private string? toolRunning, toolStops;
    /// <summary>Brings the buttons of each card on view up to date with the tool at work.</summary>
    private readonly List<Action> toolCards = new();
    private void RefreshTools() { foreach (var show in toolCards.ToArray()) show(); }

    private void AddToolCard(LauncherTool tool)
    {
        // The card grows to fit its title, description and last result (0.15.0; it was a fixed 92 pixels).
        var card = new TableLayoutPanel { Name = "tool:" + tool.Id, Height = Px(92), ColumnCount = 2, RowCount = 3, BackColor = palette.Surface, Margin = Pad(0, 0, 0, 10), Padding = Pad(16, 12, 12, 12) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(150)));
        for (var i = 0; i < 3; i++) card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var title = palette.Label(GameText(tool.Title), 11);
        title.Font = LauncherPalette.Font(11, FontStyle.Bold);
        title.Margin = Pad(0, 0, 0, 4);
        var description = palette.Label(GameText(tool.Description), 10, palette.Muted);
        description.Margin = Padding.Empty;
        toolResults.TryGetValue(tool.Id, out var result);
        var outcome = palette.Label(result?.Message ?? "", 10, result is { Succeeded: false } ? palette.Error : palette.Success);
        outcome.Name = "tool-result:" + tool.Id;
        outcome.Margin = Pad(0, 8, 0, 0);
        outcome.Visible = result is not null;
        card.Controls.Add(title, 0, 0);
        card.Controls.Add(description, 0, 1);
        card.Controls.Add(outcome, 0, 2);
        var run = palette.Button(Tr("Open"), () => StartOnUi(() => RunToolAsync(tool)), width: 130);
        run.Name = "tool-run:" + tool.Id;
        run.AccessibleName = GameText(tool.Title);
        // Under "Open", so that a double click on that one can never stop what it has just started.
        var stop = palette.Button(Tr("Stop"), () => { toolOperation?.Cancel(); RefreshTools(); }, width: 130);
        stop.Name = "tool-stop:" + tool.Id;
        stop.AccessibleName = TrF($"Stop: {GameText(tool.Title)}");
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, BackColor = palette.Surface, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        buttons.Controls.Add(run);
        buttons.Controls.Add(stop);
        card.Controls.Add(buttons, 1, 0);
        card.SetRowSpan(buttons, 3);
        var stops = false;
        void Show()
        {
            stops = toolStops == tool.Id && toolOperation is not null;
            var held = stops && !stop.Visible && run.Focused;   // the controller goes on to the new button
            stop.Visible = stops;
            stop.Enabled = toolOperation is not { IsCancellationRequested: true };
            stop.Text = stop.Enabled ? Tr("Stop") : Tr("Stopping…");
            if (held) stop.Focus();
            run.Enabled = !stops && (toolOperation is null || toolRunning == tool.Id) && runningGames.Count == 0 && !(tool.RequiresCleanDraft && controller.HasChanges);
        }
        Show();
        toolCards.Add(() => { Show(); Fit(); });
        void Fit()
        {
            var width = Math.Max(Px(100), card.ClientSize.Width - card.Padding.Horizontal - Px(150 + 8));
            title.MaximumSize = description.MaximumSize = outcome.MaximumSize = new Size(width, 0);
            // The label's own wrapped size: it also breaks a long path that has no spaces, which a word-break measure misses.
            int Measure(Label label) => LauncherPalette.HeightOf(label, width) + label.Margin.Vertical;
            var words = Measure(title) + Measure(description) + (outcome.Visible ? Measure(outcome) : 0);
            card.Height = Math.Max(Px(92), Math.Max(words, run.Height + (stops ? stop.Height + stop.Margin.Vertical + run.Margin.Vertical : 0)) + card.Padding.Vertical + Px(6));
        }
        card.SizeChanged += (_, _) => Fit();
        Fit();
        page.Controls.Add(card);
    }

    private async Task RunToolAsync(LauncherTool tool)
    {
        if (toolOperation is not null || (tool.RequiresCleanDraft && controller.HasChanges)) return;
        toolOperation = new CancellationTokenSource();
        // Progress<T> posts each report; the gate drops the ones still queued when the tool ends, so a late
        // status line can never replace the outcome below.
        toolRunning = tool.Id;
        RefreshTools();
        var gate = new ProgressGate<OperationProgress>(value =>
        {
            Notify(value.Detail);
            if (toolStops is null && !IsDisposed) { toolStops = tool.Id; RefreshTools(); }
        });
        var progress = new Progress<OperationProgress>(gate.Report);
        try
        {
            var result = await tool.RunForResultAsync(new LauncherToolContext(controller.Profile, controller.Snapshot.Values, this, progress, toolOperation.Token));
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
        finally
        {
            gate.Close();
            toolOperation.Dispose();
            toolOperation = null;
            toolRunning = toolStops = null;
            if (!IsDisposed) ShowPage(currentPage);
        }
    }

    private sealed record ActionItem(InputActionDefinition Action) { public override string ToString() => Action.Label + (Action.OriginalButton is { } original ? " (" + GameText(original) + ")" : ""); }
    private sealed record ControlItem(PadBinding? Binding, string Text) { public override string ToString() => Text; }
    private sealed record ValueItem(string Value, string Text) { public override string ToString() => Text; }
}
