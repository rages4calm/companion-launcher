using Avalonia.Media;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Companion.Launcher.Avalonia;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.Music;
using Companion.Launcher.RetroAchievements;
using Companion.Launcher.Updates;
using System.IO.Compression;
using System.Security.Cryptography;

internal static class Program
{
    /// <summary>
    /// 0.22.0: every page in Portuguese and in "marked", where a text that did not come through Tr or GameText stands out;
    /// the picker in the sidebar and, on a narrow window, on the Play page.
    /// </summary>
    static int LanguageTests(string output)
    {
        var checks = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); checks++; }
        var found = new List<string>();
        var games = new IGameAdapter[]
        {
            new KitAdapter(Path.Combine(output, "language-kit")), new ProbeAdapter(Path.Combine(output, "language-probe")),
            new CreditsAdapter(Path.Combine(output, "language-credits")), new JukeboxAdapter(Path.Combine(output, "language-jukebox")),
        };
        foreach (var game in games)
        {
            var view = new CompanionView(new LauncherController(game), new DesktopLaunchService(), null, new SimulatedControllerBackend());
            var window = new Window { Width = 1120, Height = 800, Content = view };
            window.Show(); Pump();
            string[] fixedNames = [game.Definition.Title, "C O M P A N I O N", string.Join("\u2009", "COMPANION".ToCharArray()), "English", "Português (Brasil)", "Line up", "Line down", "Page up", "Page down", "Position",   // the scroll bars' own
                .. Enumerable.Range(1, 40).SelectMany(n => new[] { "Artist_" + n, "Song " + n })];
            view.ShowLanguage("marked"); Pump();
            foreach (var page in view.PageIds)
            {
                view.Navigate(page); Pump();
                foreach (var text in window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && !text.GetVisualAncestors().OfType<TextBox>().Any()).Select(text => text.Text ?? "")
                    .Concat(window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible).Select(control => Avalonia.Automation.AutomationProperties.GetName(control) ?? "")))
                    if (text.Any(char.IsLetter) && !text.Contains(UiText.MarkStart) && !fixedNames.Contains(text)) found.Add($"{game.Definition.Title} / {page}: \"{text}\"");
            }
            view.Navigate("play");
            view.ShowLanguage("en"); Pump();
            if (game is KitAdapter)
            {
                ComboBox Picker(string name) => window.GetVisualDescendants().OfType<ComboBox>().Single(control => control.Name == name);
                string Link() => (string)window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "nav:play").Content!;
                Check(Link() == "Play" && Picker("rail.language").ItemCount == 2, "English is there to go back to");
                Picker("rail.language").SelectedIndex = 1; Pump();
                Check(Link() == "Jogar" && UiText.Code == "pt-BR", "the sidebar's picker changes the language at once");
                foreach (var page in view.PageIds)
                {
                    view.Navigate(page); Pump();
                    using var image = window.CaptureRenderedFrame()!;
                    image.Save(Path.Combine(output, "pt-BR-" + page.Replace(':', '-') + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }
                window.Width = 390; view.Navigate("play"); Pump();
                Check(Picker("play.language").IsEffectivelyVisible && Picker("play.language").SelectedIndex == 1, "a narrow window has the picker on the Play page");
                using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "pt-BR-phone.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                Picker("play.language").SelectedIndex = 0; Pump();
                Check(UiText.Code == "en" && Picker("play.language").SelectedIndex == 0 && Picker("play.language").IsEffectivelyVisible, "and it changes the language too");
            }
            window.Close(); view.Shutdown();
        }
        if (found.Count > 0) throw new Exception($"FAIL: {found.Distinct().Count()} texts cannot be translated:\n" + string.Join("\n", found.Distinct().Take(80)));
        return checks + 1;
    }

    [STAThread]
    static int Main(string[] args)
    {
        AppBuilder.Configure<ProbeApp>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var output = Path.GetFullPath(args.Length >= 2 && args[0] == "--output" ? args[1] : Path.Combine("build", "portable-smoke", Guid.NewGuid().ToString("N")));
        if (Directory.Exists(output)) throw new IOException("Use a fresh output directory.");
        Environment.SetEnvironmentVariable(CompanionView.SilentVariable, "1");   // never play sounds on the machine running the tests
        CompanionView.ReduceMotion = true;   // headless time does not run transitions; capture the settled stage
        Directory.CreateDirectory(output);
        if (args.Contains("--only-check")) { Console.WriteLine("Background checks passed: " + CheckProbe(output)); return 0; }
        if (args.Contains("--tools-only")) { Console.WriteLine($"Tool checks passed: {SectionToolsProbe(output) + LongToolProbe(output)}"); return 0; }
        var languageChecks = LanguageTests(output);
        if (args.Contains("--language-only")) { Console.WriteLine($"Language checks passed: {languageChecks}"); return 0; }
        var adapter = new ProbeAdapter(Path.Combine(output, "data"));
        var controller = new LauncherController(adapter);
        var view = new CompanionView(controller, new DesktopLaunchService());
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); Pump();
        var checks = languageChecks;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); checks++; }
        T Control<T>(string name) where T : Avalonia.Controls.Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        void Click(string name) { Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }

        Check(!Control<Button>("play").IsEnabled, "Play disabled before setup");
        // 0.9.0: switches save at once, Undo takes a change back, a refusal explains itself beside the option.
        Check(Control<TextBlock>("rail.version").Text!.StartsWith("Version ", StringComparison.Ordinal), "the rail shows the launcher version");
        Check(!Control<Button>("undo").IsEnabled, "nothing to undo at first");
        view.Navigate("section:Display"); Pump();
        Control<ToggleSwitch>("option:display.integer").IsChecked = false; Pump();
        Check(!controller.HasChanges && !new LauncherController(adapter).Snapshot.Values["display.integer"].GetBoolean(), "a switch saves at once (read back by a new controller)");
        Check(Control<Button>("undo").IsEnabled, "a saved change can be undone");
        Click("undo");
        Check(new LauncherController(adapter).Snapshot.Values["display.integer"].GetBoolean() && Control<ToggleSwitch>("option:display.integer").IsChecked == true, "Undo saves the previous value and shows it");
        Control<ComboBox>("profiles").SelectedIndex = 1; Pump();
        Check(controller.Profile.Id == "challenge", "profiles switch freely: nothing is ever unsaved");
        Control<ComboBox>("profiles").SelectedIndex = 0; Pump();
        Check(controller.Profile.Id == "original", "and back");
        view.Navigate("section:Audio"); Pump(); Control<NumericUpDown>("option:volume").Value = null; Pump();
        Check(Control<TextBlock>("option-error:volume").IsVisible && controller.Snapshot.Values["volume"].GetInt32() == 80, "an invalid number explains itself and saves nothing");
        var other = new LauncherController(adapter);
        other.Commit("volume", OptionValue.From(22));
        view.Navigate("section:Display"); Pump();
        Control<ToggleSwitch>("option:display.integer").IsChecked = false; Pump();
        Check(!controller.HasChanges && controller.Snapshot.Values["volume"].GetInt32() == 22 && !controller.Snapshot.Values["display.integer"].GetBoolean(), "a change after an outside edit keeps both");
        adapter.RefuseWith = "Close the game first.";
        Control<ToggleSwitch>("option:display.integer").IsChecked = true; Pump(); Pump();
        Check(Control<TextBlock>("option-error:display.integer").IsVisible && Control<TextBlock>("option-error:display.integer").Text!.Contains("Close the game")
            && Control<ToggleSwitch>("option:display.integer").IsChecked == false, "a refused change shows its reason beside the option and keeps the saved value");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "desktop-refused.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        adapter.RefuseWith = null;

        view.Navigate("setup"); Pump(); Click("setup-start");
        Check(view.IsBusy && !Control<ComboBox>("profiles").IsEnabled, "setup locks profiles");
        Click("setup-cancel"); Until(() => !view.IsBusy);
        Check(!File.Exists(adapter.Marker) && controller.Snapshot.Values["volume"].GetInt32() == 22, "cancel leaves authoritative data intact");
        adapter.FastSetup = true; Click("setup-start"); Until(() => !view.IsBusy);
        Check(File.Exists(adapter.Marker) && controller.Snapshot.Values["volume"].GetInt32() == 42, "successful setup refreshes native settings");
        view.Navigate("play"); Pump(); Check(Control<Button>("play").IsEnabled, "setup refreshes readiness");
        Click("play"); Until(() => !view.IsBusy);
        using (var receipt = JsonDocument.Parse(File.ReadAllText(adapter.Receipt)))
            Check(receipt.RootElement.GetProperty("arguments").EnumerateArray().Any(value => value.GetString() == "--new"), "Play runs actual process with structured arguments");
        Click("resume"); Until(() => !view.IsBusy);
        using (var receipt = JsonDocument.Parse(File.ReadAllText(adapter.Receipt)))
            Check(receipt.RootElement.GetProperty("arguments").EnumerateArray().Any(value => value.GetString() == "--resume"), "Resume reaches actual process");
        Check(!view.PageIds.Contains("achievements"), "the retired Achievements page is not offered");
        view.Navigate("section:Audio"); Pump();
        window.Width = 390; window.Height = 760; Pump();
        Check(Control<ComboBox>("navigation").IsVisible, "compact touch navigation shown");
        Check(Control<ComboBox>("navigation").SelectedIndex == view.PageIds.ToList().IndexOf("section:Audio"), "compact navigation tracks the displayed page");
        view.Navigate("section:Display"); Pump();
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "mobile-options.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Check(Control<StackPanel>("footer").IsVisible && Control<TextBlock>("footer.version").Text!.StartsWith("Version ", StringComparison.Ordinal), "compact layout keeps the version in view");
        Control<ToggleSwitch>("option:display.integer").IsChecked = true; Pump();
        Check(view.CanClose && !controller.HasChanges, "changes are already saved, so the view can close");
        window.Close();
        checks += PlayChoicesProbe(output);
        checks += PadProbe(output);
        checks += AndroidInputProbe(output);
        checks += SectionToolsProbe(output);
        checks += LongToolProbe(output);
        checks += CreditsProbe(output);
        checks += ConflictsProbe(output);
        checks += ShortScreenProbe(output);
        checks += CheckProbe(output);
        checks += KeyProbe(output);
        checks += JukeboxProbe(output);
        checks += KitProbe(output);
        checks += UpdatesProbe(output);
        checks += ContentPickProbe.Run(output, Pump, Until);
        var result = new { passed = true, checks, platform = System.Runtime.InteropServices.RuntimeInformation.OSDescription, output, syntheticOnly = true };
        File.WriteAllText(Path.Combine(output, "verification.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(result)); return 0;
    }
    /// <summary>
    /// 0.11.0: a SIMULATED controller (no hardware) drives the portable view: the prompt bar shows that controller's own
    /// labels, the D-pad moves focus, R1 turns the page, East backs out, Start on a game that is not ready refuses, and
    /// each moment plays its interface sound (recorded, not played).
    /// </summary>
    /// <summary>0.12.0: press-a-key options in the Avalonia shell, keys sent through the routed key events.</summary>
    static int KeyProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var adapter = new KeysAdapter(Path.Combine(output, "keys", "data"));
        var controller = new LauncherController(adapter);
        var view = new CompanionView(controller, new DesktopLaunchService());
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); Pump();
        view.Navigate("section:Keyboard"); Pump();
        KeyCaptureButton Box(string id) => window.GetLogicalDescendants().OfType<KeyCaptureButton>().Single(box => box.Name == "option:" + id);
        TextBlock Conflict(string id) => window.GetLogicalDescendants().OfType<TextBlock>().Single(block => block.Name == "option-conflict:" + id);
        string Saved(string id) => controller.Snapshot.Values[id].GetString()!;
        void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None, bool up = false)
        {
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = up ? InputElement.KeyUpEvent : InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });
            Pump();
        }
        Check(Box("keys.select").Content as string == "Right Shift" && Box("hotkeys.save1").Content as string == "Shift+F1", "keys show readably");
        var a = Box("keys.a");
        a.Begin(); Pump();
        Check(a.Capturing && a.Content as string == "Press a key…", "listening says so");
        Press(a, Key.Escape);
        Check(!a.Capturing && Saved("keys.a") == "X", "Escape cancels");
        a.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, a)); Pump();
        Check(a.Capturing, "a click (or South) starts listening");
        Press(a, Key.Tab);
        Check(Saved("keys.a") == "Tab" && window.FocusManager?.GetFocusedElement() == a, "Tab binds instead of moving focus");
        a.Begin(); Pump();
        Press(a, Key.Z);
        Check(Saved("keys.a") == "Z" && Conflict("keys.a").IsVisible && Conflict("keys.b").Text == "Also used by A button." && a.Clashes, "a shared key is flagged on both");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "desktop-key-bindings.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        a.Begin(); Pump();
        Press(a, Key.RightShift, KeyModifiers.Shift);
        Check(Saved("keys.a") == "Right Shift" && Conflict("keys.select").IsVisible && !Conflict("keys.b").IsVisible, "a modifier binds alone and conflicts follow");
        Press(a, Key.Delete);
        Check(Saved("keys.a") == "None" && a.Content as string == "None", "Delete clears when not listening");
        // The numpad's Enter, and its digits while Num Lock is off, arrive as the keys beside it: the key's place tells them apart.
        string Typed(Key key, PhysicalKey place)
        {
            a.Begin(); Pump();
            a.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, PhysicalKey = place, Source = a });
            Pump();
            return Saved("keys.a");
        }
        Check(Typed(Key.Enter, PhysicalKey.NumPadEnter) == "Keypad Enter" && Typed(Key.Enter, PhysicalKey.Enter) == "Return", "the two Enter keys are told apart");
        Check(Typed(Key.Left, PhysicalKey.NumPad4) == "Keypad 4" && Typed(Key.Left, PhysicalKey.ArrowLeft) == "Left", "numpad 4 without Num Lock is not Left");
        Check(Typed(Key.Clear, PhysicalKey.NumPad5) == "Keypad 5" && Typed(Key.Delete, PhysicalKey.NumPadDecimal) == "Keypad ." && Typed(Key.NumPad4, PhysicalKey.NumPad4) == "Keypad 4", "numpad keys keep their own names");
        a.Clear(); Pump();
        var save = Box("hotkeys.save1");
        save.Begin(); Pump();
        Press(save, Key.LeftCtrl, KeyModifiers.Control);
        Check(save.Capturing, "a held modifier waits for the rest of the chord");
        Press(save, Key.R, KeyModifiers.Control | KeyModifiers.Shift);
        Check(Saved("hotkeys.save1") == "Ctrl+Shift+R", "a chord is saved");
        save.Begin(); Pump();
        Press(save, Key.LeftAlt, KeyModifiers.Alt);
        Press(save, Key.LeftAlt, up: true);
        Check(Saved("hotkeys.save1") == "Left Alt", "a modifier pressed and released alone binds itself");
        window.Close();
        return count;
    }

    static int PadProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var root = Path.Combine(output, "pad");
        var adapter = new ChoosingAdapter(Path.Combine(root, "data"), null);
        var controller = new LauncherController(adapter);
        var backend = new SimulatedControllerBackend();
        var view = new CompanionView(controller, new DesktopLaunchService(), null, backend);
        var heard = new RecordingSounds();
        view.UseSoundOutput(heard);
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); Pump();
        var clock = TimeSpan.Zero;
        IReadOnlyList<UiCommand> Tick() { clock += TimeSpan.FromMilliseconds(40); var commands = view.PollPad(clock); Pump(); return commands; }
        void Press(PhysicalControl control, ControllerState state) { state.Buttons[(int)control] = true; Tick(); state.Buttons[(int)control] = false; Tick(); }
        Control? Focused() => window.FocusManager?.GetFocusedElement() as Control;

        Tick();
        Check(view.ControllerPrompts.Count == 0, "no prompts without a controller");
        var pad = backend.Connect(new ControllerDeviceInfo("sim-sp", "Nintendo Switch Pro Controller", 0x057e, 0x2009, "030000007e0500000920000000016800", "NINTENDO_SWITCH_PRO", "usb"));
        Tick();
        var prompts = view.ControllerPrompts;
        Check(prompts.Count >= 2 && prompts[0].Glyph == "B" && prompts[0].Action == "Select" && prompts.Any(prompt => prompt.Glyph == "L R"),
            "the prompt bar shows the Switch Pro's own labels (South is B there)");
        Check(!prompts.Any(prompt => prompt.Action == "Play"), "Start is not offered while the game is not ready");
        Press(PhysicalControl.DpadDown, pad);
        Check(Focused() is Button && heard.Played.Contains(UiSound.Move), "the D-pad focuses a control with a move sound");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "desktop-controller-prompts.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Press(PhysicalControl.Start, pad);
        Check(heard.Played[^1] == UiSound.Error, "Start refuses (with a sound) while the game is not ready");
        Press(PhysicalControl.RightShoulder, pad);
        Check(view.CurrentPage != "play" && heard.Played[^1] == UiSound.Page, "R turns the page with a page sound");
        Press(PhysicalControl.East, pad);
        Press(PhysicalControl.East, pad);
        Check(view.CurrentPage == "play", "East from the sidebar goes home to Play");
        pad.Buttons[(int)PhysicalControl.DpadDown] = true;
        var repeats = 0;
        for (var i = 0; i < 20; i++) repeats += Tick().Count(command => command == UiCommand.Down);
        pad.Buttons[(int)PhysicalControl.DpadDown] = false; Tick();
        Check(repeats >= 4, "a held direction repeats");
        window.Close();
        return count;
    }

    /// <summary>
    /// 0.14.0: the path an Android host takes, run anywhere. Android key codes and axis values go through
    /// AndroidGamepad into a FedControllerBackend; the view gets that backend and a sound output through its
    /// constructor (as CompanionApp's factories pass them), with no test hooks.
    /// </summary>
    static int AndroidInputProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var clock = TimeSpan.Zero;
        var backend = new FedControllerBackend("Android", () => clock);   // the backend's minimum hold runs on the probe's time
        var heard = new RecordingSounds();
        // The silent switch (set for this whole run) rightly mutes a host's output too; this output only records.
        Environment.SetEnvironmentVariable(CompanionView.SilentVariable, null);
        CompanionView view;
        try { view = new CompanionView(new LauncherController(new ChoosingAdapter(Path.Combine(output, "android-input", "data"), null)), new DesktopLaunchService(), null, backend, heard); }
        finally { Environment.SetEnvironmentVariable(CompanionView.SilentVariable, "1"); }
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); Pump();
        void Tick() { clock += TimeSpan.FromMilliseconds(40); view.PollPad(clock); Pump(); }
        void Key(int keyCode, bool down) => backend.SetButton("7", AndroidGamepad.Button(keyCode)!.Value, down);
        void Tap(int keyCode) { Key(keyCode, true); Tick(); Key(keyCode, false); Tick(); Tick(); }
        Control? Focused() => window.FocusManager?.GetFocusedElement() as Control;

        Tick();
        Check(view.ControllerPrompts.Count == 0, "no prompts before a controller connects");
        backend.Connect(new ControllerDeviceInfo("7", "Wireless Controller", 0x054c, 0x0ce6, AndroidGamepad.Guid(0x054c, 0x0ce6, false), "UNKNOWN", Api: "Android"));
        Tick();
        Check(view.ControllerPrompts.FirstOrDefault()?.Glyph == "✕", "a DualSense seen through Android input shows PlayStation prompts (identified by its USB ids)");
        Tap(AndroidGamepad.KeyDpadDown);
        Check(Focused() is Button && heard.Played.Contains(UiSound.Move), $"D-pad down from Android moves focus, with the move sound through the host's output");
        Tap(AndroidGamepad.KeyButtonR1);
        Check(view.CurrentPage != "play" && heard.Played[^1] == UiSound.Page, "R1 turns the page");
        Tap(AndroidGamepad.KeyButtonB);
        Tap(AndroidGamepad.KeyButtonB);
        Check(view.CurrentPage == "play" && heard.Played.Contains(UiSound.Back), "B (East) backs out to Play");
        // A hat-switch D-pad (many Bluetooth pads) and the left stick both navigate.
        var layout = AndroidGamepad.Layout(new[] { AndroidGamepad.AxisX, AndroidGamepad.AxisY, AndroidGamepad.AxisZ, AndroidGamepad.AxisRz, AndroidGamepad.AxisHatX, AndroidGamepad.AxisHatY, AndroidGamepad.AxisLTrigger, AndroidGamepad.AxisRTrigger });
        var moves = heard.Played.Count(sound => sound == UiSound.Move);
        AndroidGamepad.ApplyMotion(backend, "7", layout, axis => axis == AndroidGamepad.AxisHatY ? 1f : 0f); Tick();
        AndroidGamepad.ApplyMotion(backend, "7", layout, _ => 0f); Tick();
        Check(heard.Played.Count(sound => sound == UiSound.Move) == moves + 1, "a hat D-pad moves focus once");
        AndroidGamepad.ApplyMotion(backend, "7", layout, axis => axis == AndroidGamepad.AxisY ? 0.9f : 0f); Tick();
        AndroidGamepad.ApplyMotion(backend, "7", layout, _ => 0f); Tick();
        Check(heard.Played.Count(sound => sound == UiSound.Move) == moves + 2, "the left stick moves focus too");
        // The narrow layout (a phone): no sidebar, so B goes to the page picker, then home.
        window.Width = 600; Pump(); Tick();
        Tap(AndroidGamepad.KeyButtonR1);
        Tap(AndroidGamepad.KeyDpadDown);
        Tap(AndroidGamepad.KeyButtonB);
        Check(Focused()?.Name == "navigation" && view.CurrentPage != "play", "narrow: B from a page focuses the page picker");
        Tap(AndroidGamepad.KeyButtonB);
        Check(view.CurrentPage == "play" && Focused()?.Name == "navigation", "narrow: B again goes home to Play");
        var switches = view.GetVisualDescendants().OfType<ToggleSwitch>().Where(toggle => toggle.Name is "rail.sounds-switch" or "footer.sounds-switch").ToList();
        var footerSwitch = switches.SingleOrDefault(toggle => toggle.Name == "footer.sounds-switch");
        Check(footerSwitch is { IsEffectivelyVisible: true } && switches.Count == 2, "narrow: the Sounds switch is in the footer, since the sidebar is hidden");
        footerSwitch!.IsChecked = false; Pump();
        Check(switches.All(toggle => toggle.IsChecked == false), "the sidebar's copy follows the footer's");
        footerSwitch.IsChecked = true; Pump();
        window.Width = 1120; Pump(); Tick();
        // An instant tap (down and up in the same moment, as `adb shell input gamepad keyevent` sends) still counts once.
        var pages = heard.Played.Count(sound => sound == UiSound.Page);
        Key(AndroidGamepad.KeyButtonR1, true); Key(AndroidGamepad.KeyButtonR1, false); Tick(); Tick(); Tick();
        Check(heard.Played.Count(sound => sound == UiSound.Page) == pages + 1, "an instant tap is held long enough to be read, once");
        backend.Disconnect("7"); Tick();
        Check(view.ControllerPrompts.Count == 0, "unplugging the controller hides its prompts");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "android-input-path.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        window.Close();
        view.Shutdown();
        return count;
    }

    /// <summary>0.18.0: the Credits page shows every name, opens its links, and scrolls with a controller.</summary>
    static int CreditsProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var adapter = new CreditsAdapter(Path.Combine(output, "credits"));
        var backend = new SimulatedControllerBackend();
        var opened = new List<Uri>();
        var view = new CompanionView(new LauncherController(adapter), new DesktopLaunchService(), null, backend) { OpenWebPage = opened.Add };
        view.UseSoundOutput(new RecordingSounds());
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); Pump();
        view.Navigate("credits"); Pump();
        var shown = view.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToHashSet();
        Check(adapter.Credits.Groups.All(group => shown.Contains(group.Title) && (group.Note is null || shown.Contains(group.Note))
            && group.Entries.All(entry => shown.Contains(entry.Name) && (entry.Role is null || shown.Contains(entry.Role)))) && shown.Contains("Thank you."), "every credited name, role and note is shown");
        var link = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "credits.link:0");
        link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, link)); Pump();
        Check(opened.SequenceEqual(new[] { adapter.Credits.Links[0].Address }), "a credits link opens its page");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "desktop-credits.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        var scroller = view.GetVisualDescendants().OfType<ScrollViewer>().Single(viewer => viewer.IsVisualAncestorOf(link));
        var clock = TimeSpan.Zero;
        void Tick() { clock += TimeSpan.FromMilliseconds(40); view.PollPad(clock); Pump(); }
        void Press(PhysicalControl control, ControllerState state) { state.Buttons[(int)control] = true; Tick(); state.Buttons[(int)control] = false; Tick(); }
        var pad = backend.Connect(new ControllerDeviceInfo("sim-sp", "Nintendo Switch Pro Controller", 0x057e, 0x2009, "030000007e0500000920000000016800", "NINTENDO_SWITCH_PRO", "usb"));
        Tick();
        for (var i = 0; i < 60; i++) Press(PhysicalControl.DpadDown, pad);
        Check(scroller.Offset.Y > 0 && scroller.Offset.Y >= scroller.Extent.Height - scroller.Viewport.Height - 1, "the D-pad reaches the end of the credits");
        window.Close();
        return count;
    }

    /// <summary>0.20.1: on phones held sideways the status line and Play are on screen without scrolling.</summary>
    static int ShortScreenProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        // A plain tall picture stands in for a game's logo: its height is what used to push Play down.
        var logo = Path.Combine(output, "short-logo.png");
        using (var drawn = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(600, 300)))
        {
            using (var context = drawn.CreateDrawingContext()) context.FillRectangle(Avalonia.Media.Brushes.SteelBlue, new Rect(0, 0, 600, 300));
            drawn.Save(logo, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        foreach (var withLogo in new[] { true, false })
        {
            var adapter = new ShortScreenAdapter(Path.Combine(output, "short-" + withLogo), withLogo ? logo : null);
            var clock = TimeSpan.Zero;
            var backend = new FedControllerBackend("Android", () => clock);
            // As on a phone, with sound: the "Sounds" switch takes room in the bars. This output only records.
            Environment.SetEnvironmentVariable(CompanionView.SilentVariable, null);
            CompanionView view;
            try { view = new CompanionView(new LauncherController(adapter), new DesktopLaunchService(), null, backend, new RecordingSounds()); }
            finally { Environment.SetEnvironmentVariable(CompanionView.SilentVariable, "1"); }
            var window = new Window { Width = 1120, Height = 800, Content = view };
            window.Show(); Pump();
            T Find<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
            void Fits(string size)
            {
                Pump();
                var scroll = Find<Grid>("play.stage").FindAncestorOfType<ScrollViewer>()!;
                foreach (var control in new Control[] { Find<Button>("play"), view.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == ShortScreenAdapter.Summary && block.IsEffectivelyVisible) })
                {
                    var at = control.TranslatePoint(default, scroll)!.Value;
                    Check(scroll.Offset.Y == 0 && at.Y >= 0 && at.Y + control.Bounds.Height <= scroll.Bounds.Height, $"{control.Name ?? "status line"} is on screen at {size}, logo {withLogo}");
                }
                var bar = view.Bounds.Width < 700 ? "footer" : "rail";
                foreach (var name in new[] { "undo", "status", "profiles", bar + ".sounds-switch", bar + ".version", bar + ".check-updates" })
                {
                    var control = Find<Control>(name); var at = control.TranslatePoint(default, view)!.Value;
                    Check(at.X >= 0 && at.Y >= 0 && at.X + control.Bounds.Width <= view.Bounds.Width && at.Y + control.Bounds.Height <= view.Bounds.Height, $"{name} is inside the window at {size}");
                }
                if (bar == "footer")
                {
                    var undo = Find<Button>("undo"); var block = Find<StackPanel>("footer");
                    Check(undo.TranslatePoint(new Point(undo.Bounds.Width, 0), view)!.Value.X <= block.TranslatePoint(default, view)!.Value.X, $"undo and the version block do not overlap at {size}");
                }
            }
            var sizes = new[] { (640, 360), (800, 360), (915, 412), (1067, 576), (690, 600), (1280, 679) };
            foreach (var (width, height) in sizes)
            {
                window.Width = width; window.Height = height;
                Fits($"{width}x{height}");
                using var image = window.CaptureRenderedFrame()!; image.Save(Path.Combine(output, $"short-{width}x{height}-{(withLogo ? "logo" : "title")}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            backend.Connect(new ControllerDeviceInfo("7", "Wireless Controller", 0x054c, 0x0ce6, AndroidGamepad.Guid(0x054c, 0x0ce6, false), "UNKNOWN", Api: "Android"));
            clock += TimeSpan.FromMilliseconds(40); view.PollPad(clock); Pump();
            Check(view.ControllerPrompts.Count > 0, "a controller shows its prompts");
            foreach (var (width, height) in sizes) { window.Width = width; window.Height = height; Fits($"{width}x{height} with a controller"); }
            window.Width = 640; window.Height = 360; Pump();
            using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, $"short-controller-{withLogo}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            view.Navigate("section:General"); Pump();
            using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, $"short-options-{withLogo}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            window.Width = 1120; window.Height = 800; view.Navigate("play"); Pump();
            Check(view.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == ShortScreenAdapter.Words && block.IsEffectivelyVisible) && Find<TextBlock>("play.profile").IsVisible, "a tall window gets the full stage back");
            if (withLogo) Check(Find<Image>("play.logo").Bounds.Height == 150, "and the logo its full height");
            window.Close(); view.Shutdown();
        }
        return count;
    }

    /// <summary>0.19.0: settings the game rules out are greyed with their reason, at once, and keep their values.</summary>
    static int CheckProbe(string output)
    {
        var checks = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); checks++; }
        var adapter = new CheckAdapter(Path.Combine(output, "check"));
        var controller = new LauncherController(adapter);
        var view = new CompanionView(controller, new DesktopLaunchService());
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); Pump();
        bool Says(string text) => window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsVisible && block.Text?.Contains(text) == true);
        void Until(Func<bool> done, string name) { for (var n = 0; n < 400 && !done(); n++) { Pump(); Thread.Sleep(5); } Check(done(), name); }
        Check(adapter.Runs == 0 && Says("Choose your disc."), "no check with nothing to check");
        controller.Commit("disc", OptionValue.From("a.cue"));
        view.Navigate("play");
        Until(() => Says("Checking your disc… 40%"), "the Play page shows how far the check is");
        view.Navigate("section:Game"); Pump();
        adapter.Go.Release();
        Until(() => Says("Checked: it is the right one."), "the settings page follows the result");
        view.Navigate("play"); Pump();
        Check(window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "play").IsEnabled && adapter.Runs == 1, "and so does Play");
        window.Close();
        return checks;
    }

    static int ConflictsProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var adapter = new ConflictsAdapter(Path.Combine(output, "conflicts"));
        var controller = new LauncherController(adapter);
        var backend = new SimulatedControllerBackend();
        var view = new CompanionView(controller, new DesktopLaunchService(), null, backend);
        view.UseSoundOutput(new RecordingSounds());
        var window = new Window { Width = 1120, Height = 760, Content = view };
        window.Show(); Pump();
        T Find<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        TextBlock Note(string id) => view.GetLogicalDescendants().OfType<TextBlock>().Single(block => block.Name == "option-note:" + id);
        string Saved(string id) => controller.Snapshot.Values[id].GetRawText();
        bool Says(string words) => view.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text?.Contains(words) == true);
        void Shot(string name) { using var image = window.CaptureRenderedFrame()!; image.Save(Path.Combine(output, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); }

        view.Navigate("retroachievements"); Pump();
        Check(Find<TextBlock>("section-intro").Text == "Achievements need the original script.", "the RetroAchievements page shows its intro");
        view.Navigate("section:Mods"); Pump();
        var asked = adapter.Asked;
        var script = Find<ComboBox>("option:script");
        Check(script.IsEnabled && script.Items[1] is ComboBoxItem { IsEnabled: false, Content: "Definitive script (needs its .ips file)" } && !Note("script").IsVisible, "the choice without its file is greyed in the list and says why");
        script.SelectedIndex = 1; Pump();
        Check(script.SelectedIndex == 0 && Saved("script") == "\"original\"" && Says("is not available: needs its .ips file") && adapter.Asked == asked, "a ruled-out choice cannot be picked");
        script.Focus(); Pump();
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None); Pump();
        Check(script.SelectedIndex == 2 && Saved("script") == "\"short\"" && adapter.Asked == asked + 1, "the Down key passes over it, and the game is asked once per change");
        Find<ToggleSwitch>("option:mod.dash").IsChecked = true; Pump();
        Check(Note("mod.file").IsVisible && Note("mod.file").Text == ConflictsAdapter.FileNote && !Note("mod.file").Focusable && Find<Control>("option:mod.file").IsEnabled && Find<Button>("browse:mod.file").IsEnabled,
            "a note shows under a Browse row that stays usable");
        Note("mod.file").BringIntoView(); Pump();
        Shot("conflicts-note.png");
        Find<ToggleSwitch>("option:mod.dash").IsChecked = false; Pump();
        Check(!Note("mod.file").IsVisible, "the note goes away with its cause");
        view.Navigate("language"); Pump();
        Check(Find<TextBlock>("section-intro").Text == "Some mods only work in English.", "the Language page shows its intro");
        var names = Find<ToggleSwitch>("option:lang.names");
        Check(names.IsEnabled && !Note("lang.names").IsVisible, "nothing is greyed too early");
        asked = adapter.Asked;
        Find<ComboBox>("option:language").SelectedIndex = 1; Pump();
        Check(adapter.Asked == asked + 1 && !names.IsEnabled && names.IsChecked == true && Note("lang.names").IsVisible && Note("lang.names").Text == ConflictsAdapter.FontReason, "choosing German greys the option at once, with its reason");
        Check(Avalonia.Automation.AutomationProperties.GetHelpText(names)!.Contains(ConflictsAdapter.FontReason), "screen readers get the reason");
        Check(Says("German (chosen)") && !Says("English (chosen)"), "the Language page marks the new language as chosen");
        Shot("conflicts-language.png");

        controller.Commit("script", OptionValue.From("definitive"));
        view.Navigate("section:Mods"); Pump();
        var before = File.ReadAllText(Directory.GetFiles(adapter.DataRoot, "settings.json", SearchOption.AllDirectories).Single());
        Check(new[] { "mod.font", "mod.speed", "mod.file", "mod.key", "mod.name" }.All(id => !Find<Control>("option:" + id).IsEnabled && Note(id).IsVisible) && !Find<Button>("browse:mod.file").IsEnabled
            && Find<Control>("option:mod.dash").IsEnabled, "every kind of option greys out; others stay");
        script = Find<ComboBox>("option:script");
        Check(script.SelectedIndex == 1 && script.IsEnabled && Note("script").Text == "Definitive script: needs its .ips file", "a ruled-out current choice stays and is explained");
        Shot("conflicts-mods.png");
        var clock = TimeSpan.Zero;
        void Tick() { clock += TimeSpan.FromMilliseconds(40); view.PollPad(clock); Pump(); }
        var pad = backend.Connect(new ControllerDeviceInfo("sim-sp", "Nintendo Switch Pro Controller", 0x057e, 0x2009, "030000007e0500000920000000016800", "NINTENDO_SWITCH_PRO", "usb"));
        void Press(PhysicalControl control) { pad.Buttons[(int)control] = true; Tick(); pad.Buttons[(int)control] = false; Tick(); }
        Tick();
        script.Focus(); Pump();
        for (var i = 0; i < 12 && !Note("mod.name").IsFocused; i++) Press(PhysicalControl.DpadDown);
        Check(Note("mod.name").IsFocused, "the controller reaches the last reason");
        Press(PhysicalControl.South);
        Check(File.ReadAllText(Directory.GetFiles(adapter.DataRoot, "settings.json", SearchOption.AllDirectories).Single()) == before, "stored values are untouched");
        Shot("conflicts-mods-end.png");
        window.Width = 420; Pump();
        Shot("conflicts-phone.png");
        window.Width = 1120; Pump();

        File.WriteAllText(adapter.ScriptPatch, "synthetic");
        controller.Commit("language", OptionValue.From("en"));
        view.Navigate("section:Mods"); Pump();
        script = Find<ComboBox>("option:script");
        Check(script.Items[1] is ComboBoxItem { IsEnabled: true, Content: "Definitive script" } && Find<Control>("option:mod.font").IsEnabled && !Note("mod.font").IsVisible, "everything comes back when nothing rules it out");
        adapter.Fails = true;
        view.Navigate("section:Mods"); Pump();
        Check(Find<Control>("option:mod.font").IsEnabled && Says("synthetic disk error"), "a failing check leaves the page working and is reported");
        window.Close();
        view.Shutdown();
        return count;
    }

    /// <summary>0.15.0: a section's intro, tools placed within it, and tools that report their own result.</summary>
    static int SectionToolsProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var adapter = new SectionToolsAdapter(Path.Combine(output, "section-tools"));
        var view = new CompanionView(new LauncherController(adapter), new DesktopLaunchService(), null, new SimulatedControllerBackend());
        var window = new Window { Width = 1120, Height = 900, Content = view };
        window.Show(); Pump();
        T Find<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        bool Has(string name) => view.GetVisualDescendants().OfType<Control>().Any(control => control.Name == name);
        view.Navigate("tools"); Pump();
        Check(Has("tool:loose") && !Has("tool:install") && !Has("tool:test"), "the Tools page lists only the tools not placed in a section");
        view.Navigate("section:Multiworld"); Pump();
        var intro = Find<TextBlock>("section-intro");
        var children = ((Panel)intro.Parent!).Children.ToList();
        int At(string name) => children.FindIndex(child => child.Name == name || child.GetVisualDescendants().OfType<Control>().Any(inner => inner.Name == name));
        Check(intro.Text!.StartsWith("1. Install", StringComparison.Ordinal) && At("section-intro") < At("tool:install") && At("tool:install") < At("tool:long"),
            "the intro comes first, then the top tools in order");
        Check(At("tool:test") == At("option:mw.host") + 1, "\"Test the connection\" is right after the Server option");
        Check(Find<Control>("tool:long").Bounds.Height > Find<Control>("tool:install").Bounds.Height, "a long description makes its card taller");
        Find<Button>("tool-run:install").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 1000 && !Has("tool-result:install"); i++) { Thread.Sleep(10); Pump(); }
        Check(Has("tool-result:install") && Find<TextBlock>("tool-result:install").Text == "Installed to " + adapter.InstallTarget, "the tool's own result is on its card");
        Find<Button>("tool-run:test").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 1000 && !Has("tool-result:test"); i++) { Thread.Sleep(10); Pump(); }
        Check(Has("tool-result:test") && Find<TextBlock>("tool-result:test").Text == "Could not connect: wrong password"
            && !Equals(Find<TextBlock>("tool-result:test").Foreground, Find<TextBlock>("tool-result:install").Foreground), "a failure shows, in its own colour, and the earlier result stays");
        Check(view.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "Could not connect: wrong password" && block.Name != "tool-result:test"),
            "the status line keeps the result (a text box that nobody edited is not \"saved\" over it)");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "section-tools.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        window.Close();
        view.Shutdown();
        return count;
    }

    /// <summary>0.30.0: a page opens at its top and one built again stays where it was; a tool that reports its progress can be stopped.</summary>
    static int LongToolProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var adapter = new SectionToolsAdapter(Path.Combine(output, "long-tool"));
        var view = new CompanionView(new LauncherController(adapter), new DesktopLaunchService(), null, new SimulatedControllerBackend());
        var window = new Window { Width = 412, Height = 360, Content = view };   // a phone, and short: both pages have to scroll
        window.Show(); Pump();
        T Find<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        void Press(string name) { Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
        void Wait(Func<bool> done, string name) { for (var i = 0; i < 1000 && !done(); i++) { Thread.Sleep(10); Pump(); } Check(done(), name); }
        bool Says(string text) => view.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text);

        view.Navigate("section:Multiworld"); Pump();
        var scroll = Find<Control>("tool:long").GetVisualAncestors().OfType<ScrollViewer>().First();
        scroll.Offset = new Vector(0, 240); Pump();
        Check(scroll.Offset.Y == 240, "the page scrolls");
        view.Navigate("section:Multiworld"); Pump();
        Check(scroll.Offset.Y == 240, "a page that is built again stays where it was");
        view.Navigate("tools"); Pump();
        Check(scroll.Extent.Height > scroll.Viewport.Height + 40, "the other page is long enough to be scrolled too");
        Check(scroll.Offset.Y == 0, "another page opens at its top");

        Check(!Find<Button>("tool-stop:make").IsVisible, "no Stop button while nothing runs");
        window.Height = 760; Find<Button>("tool-run:make").Focus(); Pump();
        Press("tool-run:make");
        Check(!Find<Button>("tool-stop:make").IsVisible && !Find<Button>("tool-run:loose").IsEnabled, "one tool at a time, and no Stop button for one that says nothing about its progress");
        adapter.Report.SetResult();
        Wait(() => Find<Button>("tool-stop:make").IsVisible, "a tool that reports its progress can be stopped");
        Check(!Find<Button>("tool-run:make").IsEnabled && !Find<Button>("tool-stop:loose").IsVisible, "only the tool at work has the button");
        Check(Find<Button>("tool-stop:make").IsFocused, "a controller that was on Open is on Stop now");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "tool-stop.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        view.Navigate("section:Multiworld"); Pump(); view.Navigate("tools"); Pump();
        Check(Find<Button>("tool-stop:make") is { IsVisible: true, IsEnabled: true }, "the button is still there after looking at another page");
        Press("tool-stop:make");
        Check(adapter.Stopped && !Find<Button>("tool-stop:make").IsEnabled && (string?)Find<Button>("tool-stop:make").Content == "Stopping…", "it is asked to stop once, and the button says so");
        adapter.End.SetResult();
        Wait(() => Says("Make the pictures was cancelled."), "the launcher says that it was stopped");
        Check(!Find<Button>("tool-stop:make").IsVisible && Find<Button>("tool-run:make").IsEnabled && Find<Button>("tool-run:loose").IsEnabled, "it can be started again");
        window.Close();
        view.Shutdown();
        return count;
    }

    /// <summary>0.15.0 fixture: a "Multiworld" section with an intro and placed tools that report results. Synthetic only.</summary>
    sealed class SectionToolsAdapter(string dataRoot) : JsonGameAdapterBase(
        new GameDefinition("section-tools", "Section Tools Probe", "Synthetic.", new[]
        {
            new OptionDefinition("mw.slot", "Multiworld", "Slot name", OptionKind.Text, OptionValue.From("Player"), "Your name in the room."),
            new OptionDefinition("mw.host", "Multiworld", "Server", OptionKind.Text, OptionValue.From("localhost"), "The room's address."),
            new OptionDefinition("mw.password", "Multiworld", "Password", OptionKind.Text, OptionValue.From(""), "Leave empty if the room has none."),
        }) { SectionIntros = new Dictionary<string, string> { ["Multiworld"] = "1. Install the world.\n2. Save your player file.\n3. Test the connection, then press Play." } },
        new[] { new ProfileDescriptor("original", "Original", "original") }, dataRoot), IGameTools
    {
        public string InstallTarget => Path.Combine(DataRoot, "custom_worlds");
        public IReadOnlyList<LauncherTool> Tools => new[]
        {
            new LauncherTool("install", "Install the world", "Copies the world file.", Install, RequiresCleanDraft: false, Section: "Multiworld"),
            new LauncherTool("long", "Explain everything", "This tool has a long description. " + string.Concat(Enumerable.Repeat("It keeps going, so the card has to grow to show every word of it. ", 8)),
                _ => Task.FromResult(LauncherToolResult.Success("Explained.")), RequiresCleanDraft: false, Section: "Multiworld"),
            new LauncherTool("test", "Test the connection", "Tries the room now.", async _ => { await Task.Yield(); return LauncherToolResult.Failure("Could not connect: wrong password"); },
                RequiresCleanDraft: false, Section: "Multiworld") { After = "mw.host" },
            new LauncherTool("loose", "Loose tool", "No section, no result.", _ => Task.CompletedTask),
            new LauncherTool("make", "Make the pictures", "Takes long.", Make),
        };
        public TaskCompletionSource Report { get; } = new();
        public TaskCompletionSource End { get; } = new();
        public bool Stopped { get; private set; }
        async Task<LauncherToolResult> Make(LauncherToolContext context)
        {
            using var stop = context.CancellationToken.Register(() => Stopped = true);
            await Report.Task;
            context.Progress?.Report(new OperationProgress("1 of 9", 0.1));
            await End.Task;
            context.CancellationToken.ThrowIfCancellationRequested();
            return LauncherToolResult.Success("Made.");
        }
        async Task<LauncherToolResult> Install(LauncherToolContext context)
        {
            await Task.Run(() => { Directory.CreateDirectory(InstallTarget); File.WriteAllText(Path.Combine(InstallTarget, "synthetic.world"), "synthetic"); }, context.CancellationToken);
            return LauncherToolResult.Success("Installed to " + InstallTarget);
        }
        public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(false, "Synthetic probe.");
        public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => new("none", ProfileDirectory(profile), Array.Empty<string>());
    }

    sealed class RecordingSounds : IUiSoundOutput
    {
        public List<UiSound> Played { get; } = new();
        public void Play(UiSound sound, UiSoundClip clip) { if (clip.Samples.Length > 0) Played.Add(sound); }
        public void Dispose() { }
    }

    /// <summary>0.9.1: the portable Play page offers Browse for what the game still needs.</summary>
    static int PlayChoicesProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var root = Path.Combine(output, "play-choices");
        Directory.CreateDirectory(root);
        var rom = Path.Combine(root, "synthetic.sfc");
        File.WriteAllBytes(rom, new byte[512]);
        // The display face is read from a font file at run time: check Avalonia really resolves it (a different width than Inter).
        var fontFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "bahnschrift.ttf");
        if (File.Exists(fontFile))
        {
            Check(CompanionView.FontFamilyName(File.ReadAllBytes(fontFile)) == "Bahnschrift", "the family name is read from the font file");
            var family = CompanionView.LoadFamily(fontFile) ?? throw new Exception("FAIL: font file not loaded");
            var custom = new TextBlock { Text = "Companion Launcher WWW", FontSize = 40, FontFamily = family };
            var plain = new TextBlock { Text = "Companion Launcher WWW", FontSize = 40 };
            custom.Measure(Size.Infinity); plain.Measure(Size.Infinity);
            var resolved = FontManager.Current.TryGetGlyphTypeface(new Typeface(family), out var face) ? face.FamilyName : "(none)";
            Check(resolved == "Bahnschrift" && custom.DesiredSize.Width > 0, "the display face from a file resolves to that face, not a fallback");
        }
        var adapter = new ChoosingAdapter(Path.Combine(root, "data"), File.Exists(fontFile) ? fontFile : null);
        var controller = new LauncherController(adapter);
        var view = new CompanionView(controller, new DesktopLaunchService()) { PickPath = _ => rom };
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); Pump();
        T Control<T>(string name) where T : Avalonia.Controls.Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        bool Has(string name) => window.GetVisualDescendants().OfType<Avalonia.Controls.Control>().Any(control => control.Name == name);
        Check(Has("play.browse:game.rom") && !Control<Button>("play").IsEnabled, "Play page offers Browse and Play waits");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "desktop-play-choose.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Control<Button>("play.browse:game.rom").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(() => !Has("play.browse:game.rom"));
        Check(controller.Snapshot.Values["game.rom"].GetString() == rom && Control<Button>("play").IsEnabled, "Browse on the Play page saved the ROM and enabled Play");
        // On its own page the box shows the pick; it must also be saved then, not when the player leaves the page.
        var section = "section:" + controller.Definition.Options.Single(option => option.Id == "game.rom").Section;
        var second = Path.Combine(root, "second.sfc");
        File.WriteAllBytes(second, new byte[512]);
        view.PickPath = _ => second;
        view.Navigate(section); Pump();
        Control<Button>("browse:game.rom").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        Check(Control<TextBox>("option:game.rom").Text == second && new LauncherController(adapter).Snapshot.Values["game.rom"].GetString() == second, "Browse on a settings page saves the pick at once");
        Check(view.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text?.StartsWith("Saved: ", StringComparison.Ordinal) == true), "and says so");
        // Typing the path the page opened with is a change too, once another one was saved.
        view.Navigate(section); Pump();
        foreach (var typed in new[] { rom, second })
        {
            Control<TextBox>("option:game.rom").Text = typed; Pump();
            view.FlushPendingEdit(); Pump();
            Check(controller.Snapshot.Values["game.rom"].GetString() == typed, "a typed path is saved, also when it goes back to the first one");
        }
        window.Close();
        return count;
    }

    /// <summary>The portable Updates page against a local file feed: announce, notes, opt-out, install, restart offer, data untouched.</summary>
    static int UpdatesProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var root = Path.Combine(output, "updates");
        var install = Path.Combine(root, "Games", "Probe", "v1.0.0");
        var userData = Path.Combine(root, "UserData");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "probe-launcher"), "old launcher");
        var save = Path.Combine(userData, "example-trail", "saves", "slot1.sav");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        File.WriteAllBytes(save, RandomNumberGenerator.GetBytes(2048));
        var saveHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(save)));
        var zip = Path.Combine(root, "probe.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("probe-launcher").Open())) writer.Write("new launcher");
        var platform = UpdatePlatform.Current ?? throw new Exception("Unsupported test platform.");
        var feed = Path.Combine(root, "feed.json");
        File.WriteAllText(feed, JsonSerializer.Serialize(new[] { new Dictionary<string, object> {
            ["tag_name"] = "v1.1.0", ["name"] = "Probe 1.1.0", ["body"] = "Synthetic portable notes",
            ["assets"] = new[] { new Dictionary<string, object> { ["name"] = $"probe-1.1.0-{platform}.zip", ["size"] = new FileInfo(zip).Length,
                ["browser_download_url"] = new Uri(zip).AbsoluteUri, ["digest"] = "sha256:" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))).ToLowerInvariant() } } } }));
        var source = new UpdateSource("owner", "probe", new Dictionary<string, string> { [platform] = "probe-{version}-" + platform + ".zip" }, "probe-launcher") { FeedOverride = new Uri(feed) };
        var adapter = new UpdatableProbe(Path.Combine(userData, "settings"), source, Path.Combine(userData, "example-trail"), install);
        var clock = DateTimeOffset.Now;
        using var service = new UpdateService(adapter, null, platform) { InstallOptions = new() { ShortcutDirectories = Array.Empty<string>() }, Now = () => clock };
        File.Move(feed, feed + ".away");   // the first check fails, as before the network is up
        var view = new CompanionView(new LauncherController(adapter), new DesktopLaunchService(), service);
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); Pump();
        T Control<T>(string name) where T : Avalonia.Controls.Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        bool Has(string name) => window.GetVisualDescendants().OfType<Avalonia.Controls.Control>().Any(control => control.Name == name);
        void Click(string name) { Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
        Until(() => service.LastAutomaticCheck?.Error is not null);
        Check(!Control<Button>("play.update").IsVisible, "no update button before one is found");
        File.Move(feed + ".away", feed);
        view.CheckForUpdatesWhenDue(); Pump();
        Check(service.LastAutomaticCheck!.Check is null, "not asked again at once");
        clock = clock.AddSeconds(20);
        view.CheckForUpdatesWhenDue();
        Until(() => Control<Button>("nav:updates").Content?.ToString()?.Contains("1.1.0") == true);
        Check(Control<Button>("play.update") is { IsVisible: true } offer && offer.Content?.ToString() == "Version 1.1.0 is available", "the Play page offers the version the second try found");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "desktop-play-update.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Click("play.update");
        Check(view.CurrentPage == "updates" && Control<TextBlock>("update-automatic").Text!.Contains("found version 1.1.0"), "the button opens Updates, which says when the launcher checked");
        view.Navigate("play"); Pump();
        Check(Control<Button>("play.update").IsVisible, "the button is still there after leaving the page");
        Check(view.PageIds.Contains("updates"), "opted-in game shows the Updates page");
        view.Navigate("updates"); Pump();
        Check(Control<TextBlock>("update-notes").Text == "Synthetic portable notes", "release notes shown");
        Control<ToggleSwitch>("update-check-on-start").IsChecked = false; Pump();
        Check(!UpdatePreferences.Load(adapter.UpdateDataDirectory).CheckOnStart, "opt-out stored under the data root");
        Click("update-skip");
        Check(service.Preferences.SkippedVersion == "1.1.0" && !Has("update-skip"), "skip stored and the skip action withdrawn");
        view.Navigate("play"); Pump();
        Check(!Control<Button>("play.update").IsVisible, "a skipped version leaves the Play page");
        view.Navigate("updates"); Pump();
        Click("update-install");
        Until(() => Has("update-restart"));
        var target = Path.Combine(root, "Games", "Probe", "v1.1.0");
        Check(File.ReadAllText(Path.Combine(target, "probe-launcher")) == "new launcher" && view.InstalledUpdate?.NewDirectory == target, "installed side by side from the portable page");
        Check(File.ReadAllText(Path.Combine(install, "probe-launcher")) == "old launcher" && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(save))) == saveHash, "previous version and player data untouched");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "desktop-updates.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        window.Close();
        PhoneUpdates();
        var plain = new CompanionView(new LauncherController(new ProbeAdapter(Path.Combine(root, "plain"))), new DesktopLaunchService());
        Check(!plain.PageIds.Contains("updates") && plain.Updates is null, "a game that does not opt in sees no Updates page");
        return count;

        // 0.28.0: the same page as an Android phone gets it. The platform is passed in; no phone is involved.
        void PhoneUpdates()
        {
            var phoneFeed = Path.Combine(root, "phone.json");
            File.WriteAllText(phoneFeed, JsonSerializer.Serialize(new[] { new Dictionary<string, object> {
                ["tag_name"] = "v1.1.0", ["name"] = "Probe 1.1.0", ["body"] = "Synthetic phone notes", ["html_url"] = "https://github.com/owner/probe/releases/tag/v1.1.0",
                ["assets"] = new[] { new Dictionary<string, object> { ["name"] = "probe-1.1.0-android-arm64.apk", ["size"] = 1, ["browser_download_url"] = "https://github.com/owner/probe/releases/download/v1.1.0/probe-1.1.0-android-arm64.apk" } } } }));
            foreach (var declared in new[] { true, false })
            {
                var phoneSource = new UpdateSource("owner", "probe", declared ? new Dictionary<string, string> { ["android-arm64"] = "probe-{version}-android-arm64.apk" }
                    : new Dictionary<string, string> { ["windows-x64"] = "probe-{version}-windows-x64.zip" }, "probe-launcher") { FeedOverride = new Uri(phoneFeed) };
                var data = Path.Combine(root, "phone-" + declared);
                using var phone = new UpdateService(new UpdatableProbe(Path.Combine(data, "settings"), phoneSource, data, install), null, "android-arm64");
                var opened = new List<Uri>();
                view = new CompanionView(new LauncherController((UpdatableProbe)phone.Game), new DesktopLaunchService(), phone) { OpenWebPage = opened.Add };
                window = new Window { Width = 412, Height = 1100, Content = view };
                window.Show(); Pump();
                bool Says(string words) => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains(words, StringComparison.Ordinal) == true);
                if (declared)
                {
                    Until(() => Control<Button>("play.update").IsVisible);
                    using var play = window.CaptureRenderedFrame()!;
                    play.Save(Path.Combine(output, "android-play-update.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }
                view.Navigate("updates"); Pump();
                if (!declared) { Click("update-check"); Until(() => Has("update-page")); }
                Check(!Has("update-install") && !Says("beside this folder") && Says("installs it over this app"), "a phone is not told about version folders");
                if (declared)
                {
                    Check(Control<TextBlock>("update-notes").Text == "Synthetic phone notes", "release notes shown on the phone");
                    Click("update-download");
                    Check(opened.Single().AbsolutePath.EndsWith("/probe-1.1.0-android-arm64.apk", StringComparison.Ordinal), "the browser downloads the .apk");
                    using var image = window.CaptureRenderedFrame()!;
                    image.Save(Path.Combine(output, "android-updates.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }
                else Check(!Has("update-download") && Says("does not know which download is for Android") && !Says("No release for this computer"), "a game without an .apk name says where new versions are");
                Click("update-page");
                Check(opened[^1].AbsoluteUri == "https://github.com/owner/probe/releases" + (declared ? "/tag/v1.1.0" : ""), "the release page opens in the browser");
                window.Close();
            }
        }
    }

    /// <summary>
    /// The 0.4.0 portable pages: Controller (simulated SN30 Pro USB, manual layout, diagram hit test at two sizes,
    /// Remap with the inline Swap prompt, capture, Apply writes the runtime file) and RetroAchievements against an
    /// in-process synthetic server. Controllers are simulated, not hardware.
    /// </summary>
    static int KitProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var root = Path.Combine(output, "kit");
        var adapter = new KitAdapter(root);
        var backend = new SimulatedControllerBackend();
        var controller = new LauncherController(adapter);
        var view = new CompanionView(controller, new DesktopLaunchService(), null, backend);
        var window = new Window { Width = 1120, Height = 900, Content = view };
        window.Show(); Pump();
        var session = view.ControllerSession ?? throw new Exception("FAIL: no controller session");
        T Control<T>(string name) where T : Avalonia.Controls.Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        bool Has(string name) => window.GetVisualDescendants().OfType<Avalonia.Controls.Control>().Any(control => control.Name == name);
        bool Says(string words) => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains(words, StringComparison.Ordinal) == true);
        void Click(string name) { Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
        // The page polls on a DispatcherTimer; headless time does not advance it, so the test polls the same session.
        void Settle(Func<bool> condition) => Until(() => { session.Poll(); Pump(); return condition(); });
        void Save(string name) { using var image = window.CaptureRenderedFrame()!; image.Save(Path.Combine(output, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); }

        Check(new[] { "controller", "retroachievements", "saves" }.All(view.PageIds.Contains) && !view.PageIds.Contains("achievements"), "0.4.0 pages offered, retired page absent");
        view.Navigate("controller"); Pump();
        Check(Says("SIMULATED CONTROLLERS") && Says("No controller detected"), "empty state and simulated label");
        // 0.20.6: a real Valve controller while Steam runs is explained, and nothing else is.
        Check(!Has("controller.steam"), "no Steam note without a Valve controller");
        view.SteamIsRunning = () => true;
        backend.Connect(new ControllerDeviceInfo("sim-steam", "Synthetic Steam Controller", 0x28de, 0x1142, "03000000de2800004211000000000000", "Standard"));
        Settle(() => session.Devices.Count == 1 && Has("controller.steam"));
        backend.Disconnect("sim-steam");
        Settle(() => session.Devices.Count == 0 && !Has("controller.steam"));
        view.SteamIsRunning = () => false;
        var pad = backend.Connect(new ControllerDeviceInfo("sim-1", "Xbox 360 Controller", 0x045e, 0x028e, "0300fa675e0400008e02000014017801", "XBOX360", "usb", Rumble: true));
        Settle(() => session.SelectedDevice is not null && Says("Uncertain"));
        pad.Buttons[(int)PhysicalControl.South] = true;
        Settle(() => session.Pressed.Contains(PhysicalControl.South));
        Check(session.Label(PhysicalControl.South) == "A", "shared Xbox 360 ID starts with Xbox labels");
        var layout = Control<ComboBox>("controller.layout");
        layout.SelectedIndex = layout.Items.Cast<object>().ToList().FindIndex(item => item!.ToString()!.Contains("SN30 Pro USB"));
        Settle(() => session.Layout.Id == "8bitdo-sn30pro-usb" && Says("Your choice"));
        Check(session.Label(PhysicalControl.South) == "B" && session.Profile.BindingsFor("snes.b")[0].Control == PhysicalControl.South, "manual layout relabels only");
        pad.Buttons[(int)PhysicalControl.South] = false; pad.LeftX = 0.7; pad.RightTrigger = 1;
        Settle(() => session.ProcessedStick(AnalogStick.Left).X > 0.5);
        Save("portable-controller-sn30.png");
        pad.LeftX = 0; pad.RightTrigger = 0;

        foreach (var (width, height) in new[] { (900.0, 800.0), (1500.0, 1000.0) })
        {
            window.Width = width; window.Height = height; Pump();
            Settle(() => view.Diagram is { Bounds.Width: > 100 });
            var diagram = view.Diagram!;
            var east = diagram.CenterOf(PhysicalControl.East) ?? throw new Exception("FAIL: East not drawn");
            Check(diagram.ClickAt(east) == PhysicalControl.East, $"diagram hit test at {width}x{height}");
            Settle(() => Has("controller.editor"));
        }

        Check(!Control<ComboBox>("binding-choice:snes.a").IsEnabled, "Test mode never edits");
        Control<RadioButton>("controller.mode.remap").IsChecked = true;
        Settle(() => Has("binding-choice:snes.a") && Control<ComboBox>("binding-choice:snes.a").IsEnabled);
        var choice = Control<ComboBox>("binding-choice:snes.a");
        choice.SelectedIndex = choice.Items.Cast<object>().ToList().FindIndex(item => item!.ToString()!.EndsWith("Bottom face button", StringComparison.Ordinal));
        Settle(() => Has("conflict.swap"));
        Save("portable-controller-conflict.png");
        Click("conflict.swap");
        Settle(() => session.Profile.BindingsFor("snes.a")[0].Control == PhysicalControl.South);
        Check(session.Profile.BindingsFor("snes.b")[0].Control == PhysicalControl.East, "inline Swap moved the other action");
        Click("binding-capture:snes.y");
        Settle(() => session.Capturing is not null);
        pad.Buttons[(int)PhysicalControl.RightStickPress] = true;
        Settle(() => session.Capturing is null && session.Profile.BindingsFor("snes.y")[0].Control == PhysicalControl.RightStickPress);
        pad.Buttons[(int)PhysicalControl.RightStickPress] = false;
        Settle(() => !controller.HasChanges);
        var runtime = File.ReadAllText(Path.Combine(adapter.ProfileDirectory(controller.Profile), "companion-input.ini"));
        Check(runtime.Contains("device=045e:028e:xbox-360-controller") && runtime.Contains("action.snes.y=right-stick"), "the edit saved companion-input.ini at once");

        // 0.16.0: a plain joystick (no SDL gamepad mapping) is listed, labelled by raw number and explained.
        var raw = backend.Connect(new ControllerDeviceInfo("sim-raw", "Synthetic Plain Joystick", 0x1209, 0x7000, "03000000091200000070000000000000", Sdl3ControllerBackend.RawJoystickType)
            { RawCounts = new RawJoystickCounts(16, 6, 1) });
        Settle(() => session.Devices.Any(device => device.InstanceId == "sim-raw"));
        session.SelectDevice("sim-raw");
        Settle(() => session.Layout.Id == ControllerLayouts.RawJoystick && Says("plain joystick"));
        raw.Buttons[3] = true;
        Settle(() => session.Pressed.Contains(PhysicalControl.North));
        Check(session.Label(PhysicalControl.North) == "Button 3" && session.Label(PhysicalControl.LeftStickLeft) == "Axis 0−" && Says("does not read button 15, its hat"),
            "a plain joystick is labelled by raw number, and the controls the game cannot read are named");

        // 0.20.0: a handheld's back buttons (Android's C and Z) are drawn, listed and picked.
        var handheld = backend.Connect(AndroidGamepad.WithExtraButtons(new ControllerDeviceInfo("sim-handheld", "Synthetic Handheld", 0x1209, 0x7001, "", "UNKNOWN", Api: "Android")));
        Settle(() => session.Devices.Any(device => device.InstanceId == "sim-handheld"));
        session.SelectDevice("sim-handheld");
        Settle(() => session.SelectedDevice?.InstanceId == "sim-handheld" && Has("binding-choice:snes.x") && Control<ComboBox>("binding-choice:snes.x").IsEnabled);
        handheld.Buttons[(int)PhysicalControl.LeftPaddle1] = true;
        Settle(() => session.Pressed.Contains(PhysicalControl.LeftPaddle1));
        Check(view.Diagram!.CenterOf(PhysicalControl.LeftPaddle1) is not null && view.Diagram.CenterOf(PhysicalControl.LeftPaddle2) is null, "the back buttons are drawn, without a second pair");
        Save("portable-controller-back-buttons.png");
        handheld.Buttons[(int)PhysicalControl.LeftPaddle1] = false;
        var backChoice = Control<ComboBox>("binding-choice:snes.x");
        backChoice.SelectedIndex = backChoice.Items.Cast<object>().ToList().FindIndex(item => item!.ToString() == "Z  ·  Extra button Z");
        Settle(() => session.Profile.BindingsFor("snes.x").FirstOrDefault()?.Control == PhysicalControl.RightPaddle1);
        Check(session.Profile.DeviceKey is not null, "picking one binds it for this controller");
        backend.Disconnect("sim-handheld");
        session.SelectDevice("sim-raw");
        Settle(() => session.Layout.Id == ControllerLayouts.RawJoystick);
        Save("portable-controller-plain-joystick.png");
        raw.Buttons[3] = false;

        // 0.24.0: a capture answers at its row, and ends when the game cannot read the control or nothing comes.
        string? SaidAtRow() => window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Name == "capture-note")?.Text;
        var rawInput = backend.SetRaw("sim-raw", new RawJoystickState(new bool[16], new double[6], new int[1]));
        var time = TimeSpan.Zero;
        session.Clock = () => time;
        Click("binding-capture:snes.y");
        Settle(() => session.Capturing is not null && SaidAtRow()?.StartsWith("Press the controller button", StringComparison.Ordinal) == true);
        rawInput.Buttons[15] = true;
        Settle(() => session.Capturing is null && SaidAtRow()?.StartsWith("The game does not read that control", StringComparison.Ordinal) == true);
        rawInput.Buttons[15] = false;
        Click("binding-capture:snes.y");
        Settle(() => session.Capturing is not null);
        time += ControllerSession.CaptureLimit;
        Settle(() => session.Capturing is null && SaidAtRow()?.StartsWith("No button was noticed", StringComparison.Ordinal) == true);
        Check(!Has("setup.begin"), "a capture says at its row why it ended; no setup is offered when the game loads no mappings");

        // 0.24.0: the guided setup, for a game that loads the mappings.
        adapter.LoadsMappings = true;
        session.SelectDevice("sim-raw");
        Settle(() => Has("setup.begin") && Says("does not know this controller yet"));
        Click("setup.begin");
        Settle(() => Has("setup.prompt") && Says("Press the bottom face button"));
        void Step() { time += TimeSpan.FromMilliseconds(200); session.Poll(); }
        Step(); Step(); rawInput.Hats[0] = 0; rawInput.Buttons[15] = true; Step(); rawInput.Buttons[15] = false; Step();
        Settle(() => session.Setup?.Current?.Target == "b" && Says("Press the right face button"));
        Save("portable-controller-setup.png");
        view.ShowLanguage("marked"); Pump();
        for (var guard = 0; session.Setup is not null && guard < 30; guard++)
        {
            Settle(() => Has("setup.prompt"));
            foreach (var text in window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && text.Name is "setup.prompt" or "setup.count")) Check(text.Text!.Contains(UiText.MarkStart), "a setup question can be translated: " + text.Text);
            Click("setup.skip");
        }
        view.ShowLanguage("en"); Pump();
        Settle(() => session.SelectedDevice is { IsRawJoystick: false } && Has("setup.remove"));
        Check(File.ReadAllText(adapter.GamepadMappingsPath(controller.Profile)!) == "03000000091200000070000000000000,Synthetic Plain Joystick,a:b15,platform:Simulated,\n", "the setup writes SDL's mapping line, with a button above 14");
        Click("setup.remove");
        Settle(() => session.NeedsSetup && !Has("setup.remove"));
        adapter.LoadsMappings = false;
        session.SelectDevice("sim-raw");
        session.Mode = ControllerMode.Remap;
        session.SelectDevice("sim-1");
        backend.Disconnect("sim-raw");
        Settle(() => session.Devices.All(device => device.InstanceId != "sim-raw"));
        Check(session.SelectedDevice?.InstanceId == "sim-1", "unplugging it leaves the other controller selected");

        view.Navigate("retroachievements"); Pump();
        Check(Control<TextBox>("ra.password").PasswordChar == '•', "password is masked");
        Control<TextBox>("ra.user").Text = "player";
        Control<TextBox>("ra.password").Text = "correct horse";
        Click("ra.sign-in");
        Until(() => Has("ra.account"));
        Check(File.ReadAllText(adapter.TokenPath) == "player\nsynthetic-token\n", "only the token is stored");
        Click("ra.refresh");
        Until(() => Has("ra.progress") && Control<TextBlock>("ra.progress").Text!.Contains("1 of 2 earned"));
        Save("portable-retroachievements.png");
        Click("ra.sign-out");
        Check(!File.Exists(adapter.TokenPath) && Has("ra.sign-in"), "sign out removes the token");

        // 0.8.0: Music and Language pages, with silent synthetic tracks and a made-up patch.
        Check(view.PageIds.Contains("music") && view.PageIds.Contains("language") && !view.PageIds.Contains("section:Music") && !view.PageIds.Contains("section:Language"), "music and language pages replace their sections");
        var pack = Path.Combine(root, "pack");
        Directory.CreateDirectory(pack);
        foreach (var n in new[] { 1, 2, 3, 5 }) { var track = new byte[64]; "MSU1"u8.CopyTo(track); File.WriteAllBytes(Path.Combine(pack, $"track{n:00}.pcm"), track); }
        File.WriteAllText(Path.Combine(root, "example.ips"), "PATCHEXAMPLE");
        Uri? opened = null;
        view.PickPath = kind => kind == "music-folder" ? pack : kind == "language-patch" ? Path.Combine(root, "example.ips") : null;
        view.OpenWebPage = page => opened = page;
        view.Navigate("music"); Pump();
        Check(Says("No music pack") && Says("No music packs are known"), "empty music page");
        Click("music.import-folder");
        Until(() => Says("4 of 5 tracks"));
        Check(File.Exists(Path.Combine(adapter.MusicDirectory(controller.Profile), "example-5.pcm")) && Says("4 Victory"), "folder import names the missing track");
        Save("portable-music.png");
        Click("music.remove"); Click("music.remove");
        Check(!Directory.Exists(adapter.MusicDirectory(controller.Profile)) && Says("No music pack"), "remove asks twice, then removes");
        view.Navigate("language"); Pump();
        Check(Says("Needs its patch") && Says("RetroAchievements are off"), "language list");
        Click("language.add-patch");
        Until(() => Says("Example translation is ready"));
        Check(File.Exists(Path.Combine(adapter.DataRoot, "languages", "example.ips")), "patch added to the game's folder");
        Save("portable-language.png");
        window.Close();
        view.Shutdown();
        return count;
    }

    /// <summary>0.13.0: the Jukebox page streams the synthetic engine's tone through a test output (no SDL, no music).</summary>
    static int JukeboxProbe(string output)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var adapter = new JukeboxAdapter(Path.Combine(output, "jukebox", "data"));
        var view = new CompanionView(new LauncherController(adapter), new DesktopLaunchService());
        var sound = new PortablePcmOutput();
        view.UseMusicOutput(sound);
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); Pump();
        Check(view.PageIds.Contains("jukebox"), "a jukebox game gets a Jukebox page");
        view.Navigate("jukebox"); Pump();
        T Named<T>(string name) where T : Control => window.GetLogicalDescendants().OfType<T>().Single(control => control.Name == name);
        Check(Named<TextBlock>("jukebox.title").Text == "Nothing playing", "the jukebox starts idle");
        var row = Named<Button>("jukebox.track:2");
        row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, row));
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 1200) { Pump(); Thread.Sleep(15); }
        Check(view.Jukebox?.State == JukeboxState.Playing && view.Jukebox.Current?.Number == 2 && sound.Total > 32000 * 4 / 2, "clicking a track streams it");
        Check(Named<TextBlock>("jukebox.title").Text == "Town at dusk" && Named<TextBlock>("jukebox.detail").Text!.StartsWith("Track 2 · 0:0", StringComparison.Ordinal), "now playing shows the track and its time");
        Check(Named<Button>("jukebox.play").Content as string == "Stop" && row.Background is not null, "Play offers Stop and the row is marked");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "portable-jukebox.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        var play = Named<Button>("jukebox.play");
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, play)); Pump();
        Check(view.Jukebox.State == JukeboxState.Stopped && Named<Button>("jukebox.play").Content as string == "Play", "Stop stops it");
        Named<ComboBox>("jukebox.mode").SelectedIndex = 3; Pump();
        Check(view.Jukebox.Mode == JukeboxMode.Shuffle, "the play order reaches the player");
        window.Close();
        view.Shutdown();
        return count;
    }

    static void Pump() => Dispatcher.UIThread.RunJobs();
    static void Until(Func<bool> condition)
    {
        var time = Stopwatch.StartNew();
        while (!condition()) { if (time.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Portable UI action did not finish."); Pump(); Thread.Sleep(10); }
        Pump();
    }
}

public sealed class ProbeApp : Application
{
    public override void Initialize() { RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark; Styles.Add(new FluentTheme()); }
}

sealed class ProbeAdapter(string root) : JsonGameAdapterBase(Game, Profiles2, root)
{
    /// <summary>When set, saving is refused with this message (like a game that is running).</summary>
    public string? RefuseWith { get; set; }
    public override void ApplySettings(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, string expectedRevision)
    {
        if (RefuseWith is not null) throw new IOException(RefuseWith);
        base.ApplySettings(profile, values, expectedRevision);
    }
    public static readonly GameDefinition Game = new("example-trail", "Companion Template", "Synthetic portable probe", new[] {
        new OptionDefinition("display.integer", "Display", "Integer scaling", OptionKind.Boolean, OptionValue.From(true)),
        new OptionDefinition("volume", "Audio", "Music volume", OptionKind.Integer, OptionValue.From(80), Minimum: 0, Maximum: 100) }, HasSetup: true, CanResume: true);
    public static readonly ProfileDescriptor[] Profiles2 = { new("original", "Original", "original"), new("challenge", "Challenge", "challenge") };
    public bool FastSetup { get; set; }
    public string Marker => Path.Combine(ProfileDirectory(Profiles[0]), "ready.txt");
    public string Receipt => Path.Combine(ProfileDirectory(Profiles[0]), "process.json");
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(File.Exists(Marker), File.Exists(Marker) ? "Ready." : "Run setup.");
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => new(
        Path.Combine(AppContext.BaseDirectory, "Engine", OperatingSystem.IsWindows() ? "SampleEngine.exe" : "SampleEngine"), ProfileDirectory(profile), new[] { "--receipt", Receipt, resume ? "--resume" : "--new" });
    public override async Task SetupAsync(ProfileDescriptor profile, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        await Task.Delay(FastSetup ? 20 : 5000, cancellationToken);
        var state = ReadSettings(profile);
        state.Values["volume"] = OptionValue.From(42);
        foreach (var option in Definition.Options) state.Values.TryAdd(option.Id, option.DefaultValue.Clone());
        ApplySettings(profile, state.Values, state.Revision);
        File.WriteAllText(Marker, "synthetic-ready");
    }
}

sealed class KeysAdapter(string root) : JsonGameAdapterBase(new GameDefinition("keys", "Keys Probe", "Synthetic keyboard and hotkey options.", new[] {
    OptionDefinition.KeyBinding("keys.a", "Keyboard", "A button", "X", "Confirm and talk."),
    OptionDefinition.KeyBinding("keys.b", "Keyboard", "B button", "Z", "Cancel and run."),
    OptionDefinition.KeyBinding("keys.select", "Keyboard", "Select", "Right Shift", "Opens the map."),
    OptionDefinition.KeyBinding("hotkeys.save1", "Keyboard", "Save state 1", "Shift+F1", "Saves to slot 1.", chords: true) }),
    new[] { new ProfileDescriptor("original", "Original", "original") }, root)
{
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(true, "Ready.");
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) =>
        new(Path.Combine(AppContext.BaseDirectory, "Engine", OperatingSystem.IsWindows() ? "SampleEngine.exe" : "SampleEngine"), ProfileDirectory(profile), Array.Empty<string>());
}

sealed class CreditsAdapter(string root) : JsonGameAdapterBase(new GameDefinition("credits", "Credits Probe", "Synthetic credits.", Array.Empty<OptionDefinition>()),
    new[] { new ProfileDescriptor("original", "Original", "original") }, root), IGameCredits
{
    public GameCredits Credits { get; } = new("This synthetic game was made by nobody.", [new CreditLink("Their website", new Uri("https://example.invalid/site"))],
        [CreditGroup.Of("Graphics", "Artist_1", "Artist_2") with { Note = "In no order" }, CreditGroup.WithRoles("Soundtrack", Enumerable.Range(1, 40).Select(n => ("Song " + n, "Arranger " + n)).ToArray())], "Thank you.");
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(true, "Ready.");
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => throw new NotSupportedException();
}

sealed class JukeboxAdapter(string root) : JsonGameAdapterBase(new GameDefinition("jukebox", "Jukebox Probe", "Synthetic jukebox tracks.", Array.Empty<OptionDefinition>()),
    new[] { new ProfileDescriptor("original", "Original", "original") }, root), Companion.Launcher.Music.IJukeboxGame
{
    static string Engine => Path.Combine(AppContext.BaseDirectory, "Engine", OperatingSystem.IsWindows() ? "SampleEngine.exe" : "SampleEngine");
    public IReadOnlyList<Companion.Launcher.Music.MusicTrack> JukeboxTracks { get; } = [new(1, "Opening theme", "Title"), new(2, "Town at dusk", "Towns"), new(3, "Ending")];
    public ProcessStartInfo? JukeboxProcess(ProfileDescriptor profile) => new(Engine) { ArgumentList = { "--jukebox" } };
    public int JukeboxLoops => 100;
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(true, "Ready.");
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => new(Engine, ProfileDirectory(profile), Array.Empty<string>());
}

/// <summary>A sound device that hears what it is given in real time.</summary>
sealed class PortablePcmOutput : IPcmStreamOutput
{
    readonly object gate = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    long queued, total;
    double heardAt;
    int bytesPerSecond = 128000;
    public long Total { get { lock (gate) return total; } }
    public bool Open(int sampleRate, int channels) { bytesPerSecond = sampleRate * channels * 2; return true; }
    void Hear() { var now = clock.Elapsed.TotalSeconds; queued = Math.Max(0, queued - (long)((now - heardAt) * bytesPerSecond)); heardAt = now; }
    public int QueuedBytes { get { lock (gate) { Hear(); return (int)queued; } } }
    public void Put(ReadOnlySpan<byte> pcm) { lock (gate) { Hear(); queued += pcm.Length; total += pcm.Length; } }
    public void Clear() { lock (gate) { Hear(); queued = 0; } }
    public void Dispose() { }
}

sealed class ChoosingAdapter(string root, string? font) : JsonGameAdapterBase(new GameDefinition("choosing", "Choosing Probe", "Synthetic Play-page choices with the demo's synthetic key art.", new[] {
    OptionDefinition.FilePath("game.rom", "Game", "Game ROM", "", PathPicker.File("SNES ROMs", "sfc"), "The ROM the game reads.") },
    Branding: new LauncherTheme("#0B1316", "#16242A", "#F2B544", "#EEF2EE", "#93A7A6")
    {
        HeroImage = Path.Combine(AppContext.BaseDirectory, "Assets", "keyart.jpg"), Kicker = "Synthetic demo · Recompiled", TitleColor = "#FFF1D6", DisplayFont = font
    }), new[] { new ProfileDescriptor("original", "Original", "original") }, root)
{
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
        File.Exists(values["game.rom"].GetString() ?? "") ? new(true, "Ready.") : new(false, "Choose your ROM.") { Choose = ["game.rom"] };
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) =>
        new(Path.Combine(AppContext.BaseDirectory, "Engine", OperatingSystem.IsWindows() ? "SampleEngine.exe" : "SampleEngine"), ProfileDirectory(profile), Array.Empty<string>());
}

/// <summary>A game with a logo, an updater and long words on its Play page, for the short-screen layout.</summary>
sealed class ShortScreenAdapter(string root, string? logo) : JsonGameAdapterBase(new GameDefinition("short-screen", "Short Screen Probe", Words,
    new[] { new OptionDefinition("fullscreen", "General", "Fullscreen", OptionKind.Boolean, OptionValue.From(true), "Fill the screen.") })
    { Branding = LauncherTheme.Default with { Logo = logo } }, new[] { new ProfileDescriptor("original", "Original", "original") }, root), IUpdatableGame
{
    public const string Words = "A synthetic game whose description takes up a line or two above the Play button.";
    public const string Summary = "Ready to play. Everything the game needs was found.";
    public UpdateSource UpdateSource
    {
        get
        {
            // An empty local feed: the updater's button is there and nothing is asked of the network.
            Directory.CreateDirectory(DataRoot);
            var feed = Path.Combine(DataRoot, "feed.json");
            if (!File.Exists(feed)) File.WriteAllText(feed, "[]");
            var platform = UpdatePlatform.Current ?? "win-x64";
            return new UpdateSource("owner", "probe", new Dictionary<string, string> { [platform] = "probe-{version}-" + platform + ".zip" }, "probe-launcher") { FeedOverride = new Uri(Path.GetFullPath(feed)) };
        }
    }
    public string UpdateDataDirectory => Path.Combine(DataRoot, "short-screen");
    public string? CurrentVersion => "1.0.0";
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(true, Summary);
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => throw new NotSupportedException();
}

sealed class UpdatableProbe(string root, UpdateSource source, string updateData, string install) : JsonGameAdapterBase(ProbeAdapter.Game, ProbeAdapter.Profiles2, root), IUpdatableGame
{
    public UpdateSource UpdateSource => source;
    public string UpdateDataDirectory => updateData;
    public string? CurrentVersion => "1.0.0";
    public string InstallDirectory => install;
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(true, "Ready.");
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => throw new NotSupportedException();
}

/// <summary>Synthetic adapter for the 0.4.0 pages. All data lives under the test's own output folder.</summary>
sealed class KitAdapter : JsonGameAdapterBase, IRetroAchievementsGame, IControllerAwareGame, IGameSaves,
    Companion.Launcher.Music.IMusicPackGame, Companion.Launcher.Languages.ILanguageGame
{
    public IReadOnlyList<Companion.Launcher.Music.MusicTrack> Tracks => Companion.Template.TemplateFeatures.MusicTracks;
    public string MusicDirectory(ProfileDescriptor profile) => Companion.Template.TemplateFeatures.MusicDirectory(ProfileDirectory(profile));
    public string TrackFileName(int number) => Companion.Template.TemplateFeatures.TrackFileName(number);
    public string LanguageOptionId => "language";
    public IReadOnlyList<Companion.Launcher.Languages.LanguageInfo> Languages(ProfileDescriptor profile) => Companion.Template.TemplateFeatures.Languages(DataRoot);
    public string? PatchDirectory(ProfileDescriptor profile) => Path.Combine(DataRoot, "languages");
    public Companion.Launcher.Languages.LanguagePatchMatch IdentifyPatch(ProfileDescriptor profile, string path) => Companion.Template.TemplateFeatures.IdentifyPatch(path);
    public static readonly GameDefinition KitGame = new("example-trail", "Companion Template", "Synthetic portable kit probe", new[] {
        new OptionDefinition("display.integer", "Display", "Integer scaling", OptionKind.Boolean, OptionValue.From(true)),
        new OptionDefinition("retroachievements.enabled", "RetroAchievements", "Use RetroAchievements", OptionKind.Boolean, OptionValue.From(false)),
        Companion.Template.TemplateFeatures.MusicOption, Companion.Template.TemplateFeatures.LanguageOption });
    public KitAdapter(string root) : base(KitGame, new[] { new ProfileDescriptor("original", "Original", "original") }, root)
    {
        Directory.CreateDirectory(ProfileDirectory(Profiles[0]));
        File.WriteAllText(Path.Combine(ProfileDirectory(Profiles[0]), "config.ini"), "[GamepadMap]\nControls = DpadUp, DpadDown, DpadLeft, DpadRight, Back, Start, B, A, Y, X, L1, R1\n");
    }
    public string TokenPath => Path.Combine(DataRoot, "retroachievements.token");
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(true, "Ready.");
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => throw new NotSupportedException();

    public string RaClientName => "PortableProbe";
    public IRaCredentialStore CredentialStore(ProfileDescriptor profile) => new TokenFileStore(TokenPath);
    public RaGameReference? GameFor(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new("Synthetic", GameId: 7);
    public HttpMessageHandler? RaHttpHandler { get; } = new SyntheticRa();
    public Uri? RaEndpoint => new("https://ra.synthetic.invalid/dorequest.php");

    public IReadOnlyList<InputActionDefinition> InputActions { get; } = SnesRecompGamepadMap.SnesActions();
    public string ControllerConfigurationPath(ProfileDescriptor profile) => Path.Combine(DataRoot, "controllers.json");
    public bool LoadsMappings { get; set; }
    public string? GamepadMappingsPath(ProfileDescriptor profile) => LoadsMappings ? Path.Combine(DataRoot, "controller-mappings.txt") : null;
    public ControllerConfiguration? ImportExisting(ProfileDescriptor profile) => null;
    public void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration) =>
        CompanionInputIni.WriteFile(Path.Combine(ProfileDirectory(profile), "companion-input.ini"), configuration, InputActions);
    public ControllerRuntimeFeatures RuntimeFeatures => new(Vibration: true, StickInversion: true, Sensitivity: true, TriggerDeadzone: true);

    public IReadOnlyList<string> SaveSources(ProfileDescriptor profile) => new[] { Path.Combine(ProfileDirectory(profile), "saves") };
    public string BackupDirectory(ProfileDescriptor profile) => Path.Combine(ProfileDirectory(profile), "save-backups");
    public bool BackupBeforePlay => false;
}

/// <summary>In-process stand-in for retroachievements.org. Nothing leaves the machine.</summary>
sealed class SyntheticRa : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var form = (await request.Content!.ReadAsStringAsync(cancellationToken)).Split('&').Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => System.Net.WebUtility.UrlDecode(pair[1]));
        object reply = form["r"] switch
        {
            "login2" when form.GetValueOrDefault("p") == "correct horse" => new { Success = true, User = "player", Token = "synthetic-token", Score = 1, SoftcoreScore = 2 },
            "login2" => new { Success = false, Error = "Invalid user/password combination." },
            "patch" => new { Success = true, PatchData = new { ID = 7, Title = "Synthetic", Achievements = new object[] {
                new { ID = 1, Title = "One", Description = "Synthetic", Points = 5, BadgeName = "1", Flags = 3 },
                new { ID = 2, Title = "Two", Description = "Synthetic", Points = 5, BadgeName = "2", Flags = 3 } } } },
            "unlocks" => new { Success = true, UserUnlocks = form["h"] == "1" ? Array.Empty<int>() : new[] { 2 } },
            _ => new { Success = false, Error = "unknown" },
        };
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(reply)) };
    }
}
