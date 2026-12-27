using Companion.Launcher.Core;
using Companion.Launcher.Input;

/// <summary>0.11.0: interface sounds, controller navigation and the RecompLauncher environment, all synthetic.</summary>
static class PadSoundTests
{
    /// <summary>--play backs the saves up first, like Play in the window. The synthetic game overwrites its save when it runs.</summary>
    static int DirectPlayBackups(string root)
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        (SavingGame Game, string Save, string Log) Play(string name, bool backup = true, bool blocked = false)
        {
            var folder = Path.Combine(root, name);
            var game = new SavingGame(folder) { BackupBeforePlay = backup };
            var save = Path.Combine(game.Saves, "slot1.sav");
            Directory.CreateDirectory(game.Saves);
            File.WriteAllText(save, "before playing");
            if (blocked) File.WriteAllText(game.Backups, "a file where the backup folder should be");
            var log = new StringWriter();
            Check(DirectPlay.Run(new LauncherController(game), log) == 0 && File.ReadAllText(save) != "before playing", $"--play runs the game ({name})");
            return (game, save, log.ToString());
        }
        var played = Play("backed-up");
        var made = SaveBackups.List(played.Game.Backups);
        Check(made.Count == 1 && made[0].Automatic, "--play makes an automatic save backup");
        SaveBackups.Restore(made[0], new[] { played.Game.Saves }, played.Game.Backups);
        Check(File.ReadAllText(played.Save) == "before playing", "--play backs up before the game starts, not after");
        Check(!Directory.Exists(Play("opted-out", backup: false).Game.Backups), "--play makes no backup for a game that opted out");
        Check(Play("blocked", blocked: true).Log.Contains("save backup failed"), "a failed backup is logged and the game still starts");
        return checks;
    }

    sealed class SavingGame(string root) : TestAdapter(root), IGameSaves
    {
        public string Saves => Path.Combine(DataRoot, "saves");
        public string Backups => Path.Combine(DataRoot, "save-backups");
        public bool BackupBeforePlay { get; init; } = true;
        public IReadOnlyList<string> SaveSources(ProfileDescriptor profile) => new[] { Saves };
        public string BackupDirectory(ProfileDescriptor profile) => Backups;
        public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, System.Text.Json.JsonElement> values, bool resume) =>
            new(Path.Combine(AppContext.BaseDirectory, "Engine", OperatingSystem.IsWindows() ? "SampleEngine.exe" : "SampleEngine"), DataRoot, new[] { "--receipt", Path.Combine(Saves, "slot1.sav") });
    }

    public static int Run(string temporary)
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }

        // ---- Sounds: built in, from a WAV, silenced, scaled.
        foreach (var sound in Enum.GetValues<UiSound>())
        {
            var clip = UiSoundBank.Synthesize(sound);
            Check(clip.Channels == 1 && clip.SampleRate == 44100 && clip.Duration > TimeSpan.FromMilliseconds(30) && clip.Duration < TimeSpan.FromMilliseconds(800),
                $"built-in {sound} is a short mono clip");
            Check(clip.Samples.Max(sample => Math.Abs((int)sample)) > 1000 && Math.Abs((int)clip.Samples[0]) < 200 && Math.Abs((int)clip.Samples[^1]) < 200,
                $"built-in {sound} is audible and starts and ends near silence (no click)");
        }
        Check(UiSoundBank.Synthesize(UiSound.Launch).Duration > UiSoundBank.Synthesize(UiSound.Move).Duration * 4, "Play's sound is the big one, a move's the smallest");
        var tone = new UiSoundClip(Enumerable.Range(0, 4410).Select(i => (short)(Math.Sin(i / 10.0) * 20000)).ToArray(), 2, 22050);
        var wave = tone.ToWave();
        var read = UiSoundBank.ReadWave(wave);
        Check(read is not null && read.Channels == 2 && read.SampleRate == 22050 && read.Samples.SequenceEqual(tone.Samples), "a 16-bit WAV round-trips");
        var custom = Path.Combine(temporary, "synthetic-accept.wav");
        File.WriteAllBytes(custom, wave);
        var files = new UiSoundFiles { Accept = custom, Back = UiSoundFiles.Silent };
        var scaled = UiSoundBank.Clip(UiSound.Accept, files, 0.5)!;
        Check(scaled.SampleRate == 22050 && scaled.Samples.Max() <= tone.Samples.Max() / 2 + 1, "the game's WAV is used, at the theme's volume");
        Check(UiSoundBank.Clip(UiSound.Back, files, 1) is null, "a moment set to Silent makes no sound");
        Check(UiSoundBank.Clip(UiSound.Move, files, 1)!.SampleRate == 44100, "a moment the game left out uses the built-in sound");
        Check(UiSoundBank.Clip(UiSound.Move, null, 0) is null, "volume 0 is silent");
        var eightBit = (byte[])wave.Clone();
        BitConverter.GetBytes((short)8).CopyTo(eightBit, 34);
        Check(UiSoundBank.ReadWave(eightBit) is null, "a WAV that is not 16-bit PCM is not used (falls back)");
        var heard = new List<UiSound>();
        var player = new UiSoundPlayer(new Recorder(heard), null, 0.5, enabled: false);
        player.Play(UiSound.Accept);
        player.Enabled = true;
        player.Play(UiSound.Page);
        Check(heard.SequenceEqual(new[] { UiSound.Page }), "the player's Sounds switch is honoured");
        new UiSoundPlayer(new Throwing(), null, 1, true).Play(UiSound.Move);   // must not throw
        checks++;
        var prefs = Path.Combine(temporary, "prefs");
        new LauncherPreferences { Sounds = false }.Save(prefs);
        Check(!LauncherPreferences.Load(prefs).Sounds && LauncherPreferences.Load(Path.Combine(temporary, "nowhere")).Sounds, "the Sounds choice is saved; sounds default on");

        // ---- Navigation: press once, repeat when held, stick like the D-pad, the launch press is ignored.
        var navigator = new PadNavigator();
        var device = new ControllerDeviceInfo("1", "Xbox Wireless Controller", 0x045e, 0x0b13, "x", "XBOXONE", "usb");
        var state = new ControllerState();
        var time = TimeSpan.Zero;
        IReadOnlyList<UiCommand> Step(int milliseconds = 30) { time += TimeSpan.FromMilliseconds(milliseconds); return navigator.Update(new[] { (device, state) }, time); }
        state.Buttons[(int)PhysicalControl.South] = true;
        Check(Step().Count == 0, "a button already held when the launcher opens does nothing");
        Check(Step().Count == 0, "until it is released");
        state.Buttons[(int)PhysicalControl.South] = false; Step();
        state.Buttons[(int)PhysicalControl.South] = true;
        Check(Step().SequenceEqual(new[] { UiCommand.Accept }) && Step().Count == 0, "a press acts once");
        state.Buttons[(int)PhysicalControl.South] = false; Step();
        state.Buttons[(int)PhysicalControl.DpadDown] = true;
        Check(Step().SequenceEqual(new[] { UiCommand.Down }), "a direction acts at once");
        Check(Step(300).Count == 0, "then waits before repeating");
        Check(Step(100).SequenceEqual(new[] { UiCommand.Down }) && Step(100).SequenceEqual(new[] { UiCommand.Down }), "then repeats");
        state.Buttons[(int)PhysicalControl.DpadDown] = false; Step();
        state.LeftX = 0.7;
        Check(Step().SequenceEqual(new[] { UiCommand.Right }), "the left stick moves like the D-pad");
        state.LeftX = 0.5;
        Check(Step().Count == 0, "with hysteresis: easing off a little does not re-press");
        state.LeftX = 0.2; Step();
        state.LeftX = 0.5;
        Check(Step().Count == 0, "and a half-push from rest does not count");
        state.LeftX = 0;
        Step();
        navigator.ButtonsInUse = true;
        state.Buttons[(int)PhysicalControl.East] = true;
        Check(Step().Count == 0 && navigator.HoldProgress < 0.1, "on a page that uses the buttons, East does nothing at first");
        var left = Enumerable.Range(0, 40).SelectMany(_ => Step()).ToList();
        Check(left.SequenceEqual(new[] { UiCommand.Back }), "holding East leaves, once");
        state.Buttons[(int)PhysicalControl.East] = false; Step();
        Check(navigator.HoldProgress == 0, "releasing resets the hold");

        // ---- Prompts in the controller's own labels, and RecompLauncher's pad hint for unknown controllers.
        string Glyph(ControllerDeviceInfo pad, Func<string, string?>? environment = null) =>
            ControllerPrompts.Footer(pad, true, false, false, environment: environment)[0].Glyph;
        Check(Glyph(device) == "A", "Xbox: South reads A");
        Check(Glyph(new ControllerDeviceInfo("2", "DualSense Wireless Controller", 0x054c, 0x0ce6, "x", "PS5", "usb")) == "✕", "DualSense: South reads ✕");
        Check(Glyph(new ControllerDeviceInfo("3", "Pro Controller", 0x057e, 0x2009, "x", "NINTENDO_SWITCH_PRO", "usb")) == "B", "Switch Pro: South reads B");
        var unknown = new ControllerDeviceInfo("4", "Mystery Pad", 0x1234, 0x5678, "x", "STANDARD", "usb");
        Check(Glyph(unknown) == "1", "an unknown pad gets generic labels");
        Func<string, string?> underRecompLauncher = name => name switch { "RECOMPLAUNCHER" => "1", "RECOMPLAUNCHER_PAD" => "playstation", _ => null };
        Check(Glyph(unknown, underRecompLauncher) == "✕", "under RecompLauncher an unknown pad follows RECOMPLAUNCHER_PAD");
        Check(Glyph(device, underRecompLauncher) == "A", "a recognised pad keeps its own labels");
        var footer = ControllerPrompts.Footer(device, canPlay: true, buttonsInUse: false, onFirstPage: false);
        Check(footer.Select(prompt => prompt.Action).SequenceEqual(new[] { "Select", "Back", "Pages", "Play" }) && footer[0].Colour == "#6CC04A", "the footer lists Select, Back, Pages, Play with Xbox colours");
        Check(ControllerPrompts.Footer(device, true, buttonsInUse: true, false).Single().Action == "Hold to leave", "the Controller page shows only how to leave");
        Check(footer[2].Glyph == "LB RB" && footer[2].Keys.SequenceEqual(new[] { "LB", "RB" }) && footer[0].Round && !footer[2].Round, "Pages is two keys, Select one round key");
        // 0.24.1: a label with a space ("Button 9") was split into two keys, or squeezed into a circle.
        var plain = ControllerPrompts.Footer(new ControllerDeviceInfo("5", "Synthetic Joystick", 0x1209, 0x7000, "x", Sdl3ControllerBackend.RawJoystickType), true, false, false);
        Check(plain[0].Glyph == "Button 0" && plain.Select(prompt => string.Join("|", prompt.Keys)).SequenceEqual(new[] { "0", "1", "9|10", "6" }), "a plain joystick's keys show their numbers, one key per button: " + string.Join(" ", plain.Select(prompt => string.Join("|", prompt.Keys))));
        Check(!new ControllerPrompt(PhysicalControl.South, "Left thumb", "Select", PromptStyle.Generic).Round && new ControllerPrompt(PhysicalControl.South, "Left thumb", "Select", PromptStyle.Generic).Keys.Count == 1, "a long label is one wide key");

        // ---- RecompLauncher's environment.
        Func<string, string?> Env(params (string, string)[] values) => name => values.FirstOrDefault(pair => pair.Item1 == name).Item2;
        var data = Path.Combine(temporary, "Recomp Library", "game", "recompdata");
        Check(RecompLauncherEnvironment.DataDirectory(Env(("RECOMPLAUNCHER", "1"), ("RECOMPLAUNCHER_DATA", data))) == Path.GetFullPath(data), "RECOMPLAUNCHER_DATA is the data root");
        Check(RecompLauncherEnvironment.DataDirectory(Env(("RECOMPLAUNCHER_DATA", data))) is null, "only when RecompLauncher started the game");
        Check(RecompLauncherEnvironment.DataDirectory(Env(("RECOMPLAUNCHER", "1"), ("RECOMPLAUNCHER_DATA", "relative"))) is null, "a relative path is ignored");
        Check(RecompLauncherEnvironment.BigPicture(Env(("RECOMPLAUNCHER", "1"), ("RECOMPLAUNCHER_MODE", "bigpicture"))) &&
              !RecompLauncherEnvironment.BigPicture(Env(("RECOMPLAUNCHER", "1"), ("RECOMPLAUNCHER_MODE", "desktop"))), "Big Picture mode is recognised");
        var none = Env();
        Check(DirectPlay.IsRequested(new[] { "--play" }, none) && !DirectPlay.IsRequested(Array.Empty<string>(), none), "--play asks for direct play");
        Check(DirectPlay.IsRequested(Array.Empty<string>(), Env(("RECOMPLAUNCHER", "1"), ("RECOMPLAUNCHER_MODE", "bigpicture"))), "Big Picture asks for direct play");
        Check(!DirectPlay.IsRequested(new[] { "--play", "--smoke-test" }, none) && !DirectPlay.IsRequested(new[] { "--launcher" }, Env(("RECOMPLAUNCHER", "1"), ("RECOMPLAUNCHER_MODE", "bigpicture"))),
            "a smoke test, or --launcher, always opens the window");
        checks += DirectPlayBackups(Path.Combine(temporary, "direct-play"));
        // A player who set the game up before installing it through RecompLauncher keeps their files (copied, not moved).
        var oldRoot = Path.Combine(temporary, "user-root");
        Directory.CreateDirectory(Path.Combine(oldRoot, "adopt-game", "original", "saves"));
        File.WriteAllText(Path.Combine(oldRoot, "adopt-game", "original", "saves", "slot1.sav"), "synthetic save");
        var managed = Env(("RECOMPLAUNCHER", "1"), ("RECOMPLAUNCHER_DATA", data));
        CompanionDataPaths.AdoptUserData("adopt-game", data, oldRoot, managed);
        Check(File.ReadAllText(Path.Combine(data, "adopt-game", "original", "saves", "slot1.sav")) == "synthetic save" &&
              File.Exists(Path.Combine(oldRoot, "adopt-game", "original", "saves", "slot1.sav")), "old data is copied into RecompLauncher's folder and left where it was");
        File.WriteAllText(Path.Combine(oldRoot, "adopt-game", "original", "saves", "slot1.sav"), "changed later outside");
        CompanionDataPaths.AdoptUserData("adopt-game", data, oldRoot, managed);
        Check(File.ReadAllText(Path.Combine(data, "adopt-game", "original", "saves", "slot1.sav")) == "synthetic save", "only the first time: RecompLauncher's copy is never overwritten");
        CompanionDataPaths.AdoptUserData("other-game", Path.Combine(temporary, "elsewhere"), oldRoot, managed);
        Check(!Directory.Exists(Path.Combine(temporary, "elsewhere")), "a game not using RecompLauncher's folder is left alone");
        // ---- Keyboard keys and hotkeys (0.12.0), in the names SDL and snesrecomp read.
        Check(KeyNames.Normalize("shift+f1") == "Shift+F1" && KeyNames.Normalize("Ctrl+r") == "Ctrl+R" && KeyNames.Normalize("alt+return") == "Alt+Return", "chords normalise to SDL spelling");
        Check(KeyNames.Normalize("shift+ctrl+alt+x") == "Ctrl+Shift+Alt+X", "modifiers come out in one order");
        Check(KeyNames.Normalize("") == "None" && KeyNames.Normalize("none") == "None" && KeyNames.Normalize("Enter") == "Return" && KeyNames.Normalize("right shift") == "Right Shift", "empty, None and other spellings");
        Check(KeyNames.Normalize("Shift+F1", chords: false) is null && KeyNames.Normalize("Banana") is null && KeyNames.Normalize("Shift+Left Shift") is null, "unknown keys and refused chords");
        Check(KeyNames.Display("Return") == "Enter" && KeyNames.Display("Keypad 4") == "Numpad 4" && KeyNames.Display("Shift+PageUp") == "Shift+Page Up" &&
              KeyNames.Display("Z") == "Z" && KeyNames.Display("Keypad +") == "Numpad +" && KeyNames.Display("Shift+=") == "Shift+=", "readable names");
        Check(KeyNames.Same("ctrl+r", "Ctrl+R") && !KeyNames.Same("None", "None"), "same key, case aside; None matches nothing");
        Check(KeyNames.SplitList("Shift+F1, ,Shift+F3").SequenceEqual(new[] { "Shift+F1", "None", "Shift+F3" }) && KeyNames.JoinList(new[] { "A", "B" }) == "A,B", "comma lists");
        foreach (var comma in new[] { ",", "Shift+," })
        {
            var refusal = "";
            try { KeyNames.JoinList(new[] { "F1", comma, "F3" }); } catch (InvalidOperationException error) { refusal = error.Message; }
            Check(refusal.Contains(comma), $"{comma} is refused in a comma list: it would move every key after it");
        }
        var single = new KeyCapture(chords: false);
        Check(single.Down("Escape", false, false, false).Outcome == KeyCaptureOutcome.Cancelled, "Escape cancels");
        Check(single.Down("Right Shift", false, true, false) == new KeyCaptureResult(KeyCaptureOutcome.Bound, "Right Shift"), "a single key takes a modifier at once");
        Check(single.Down("Z", true, false, false) == new KeyCaptureResult(KeyCaptureOutcome.Bound, "Z"), "a single key ignores held modifiers");
        Check(single.Down("Backspace", false, false, false).Value == "Backspace", "Backspace binds while listening");
        var chord = new KeyCapture(chords: true);
        Check(chord.Down("Left Shift", false, true, false).Outcome == KeyCaptureOutcome.Waiting && chord.Down("F1", false, true, false).Value == "Shift+F1", "a chord");
        Check(chord.Down("Right Ctrl", true, false, false).Outcome == KeyCaptureOutcome.Waiting && chord.Up("Left Ctrl").Value == "Right Ctrl", "a modifier alone binds itself on release (either side reported)");
        Check(chord.Up("Left Shift").Outcome == KeyCaptureOutcome.Waiting, "a stray release does nothing");
        var jump = OptionDefinition.KeyBinding("k.jump", "Keyboard", "Jump", "x");
        var run = OptionDefinition.KeyBinding("k.run", "Keyboard", "Run", "X");
        var hot = OptionDefinition.KeyBinding("k.turbo", "Keyboard", "Turbo", "shift+tab", chords: true);
        Check(jump.DefaultValue.GetString() == "X" && hot.DefaultValue.GetString() == "Shift+Tab", "defaults are stored canonically");
        Check(OptionValidation.ValidateValue(jump, OptionValue.From("Right Shift")) is null && OptionValidation.ValidateValue(jump, OptionValue.From("Shift+F1")) is not null &&
              OptionValidation.ValidateValue(hot, OptionValue.From("Shift+F1")) is null && OptionValidation.ValidateValue(hot, OptionValue.From("Hyper+Q")) is not null, "validation");
        var conflicts = KeyNames.Conflicts(new[] { jump, run, hot }, new Dictionary<string, System.Text.Json.JsonElement>
            { ["k.jump"] = OptionValue.From("X"), ["k.run"] = OptionValue.From("x"), ["k.turbo"] = OptionValue.From("None") });
        Check(conflicts.Count == 2 && KeyNames.ConflictText(conflicts["k.jump"]) == "Also used by Run." && !conflicts.ContainsKey("k.turbo"), "conflicts");
        Check(KeyNames.ConflictText(new[] { "A", "B", "C" }) == "Also used by A, B and C.", "conflict wording");
        return checks;
    }

    /// <summary>0.14.0: Android input as numbers, and the event-fed backend.</summary>
    public static int AndroidInput()
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        Check(AndroidGamepad.Button(AndroidGamepad.KeyButtonA) == PhysicalControl.South && AndroidGamepad.Button(AndroidGamepad.KeyButtonB) == PhysicalControl.East
            && AndroidGamepad.Button(AndroidGamepad.KeyButtonX) == PhysicalControl.West && AndroidGamepad.Button(AndroidGamepad.KeyButtonY) == PhysicalControl.North,
            "Android's A/B/X/Y are the bottom/right/left/top face buttons");
        Check(AndroidGamepad.Button(AndroidGamepad.KeyButtonStart) == PhysicalControl.Start && AndroidGamepad.Button(AndroidGamepad.KeyMenu) == PhysicalControl.Start
            && AndroidGamepad.Button(AndroidGamepad.KeyButtonSelect) == PhysicalControl.Back && AndroidGamepad.Button(AndroidGamepad.KeyBack) == PhysicalControl.Back
            && AndroidGamepad.Button(AndroidGamepad.KeyButtonMode) == PhysicalControl.Guide, "Start/Menu, Select/Back and Mode (Home) map to the centre buttons");
        Check(AndroidGamepad.Button(AndroidGamepad.KeyButtonL2) == PhysicalControl.LeftTrigger && AndroidGamepad.Button(AndroidGamepad.KeyThumbR) == PhysicalControl.RightStickPress
            && AndroidGamepad.Button(AndroidGamepad.KeyDpadLeft) == PhysicalControl.DpadLeft && AndroidGamepad.Button(29) is null,
            "shoulders, sticks and D-pad map; letter keys do not");
        Check(AndroidGamepad.IsControllerSource(AndroidGamepad.SourceGamepad | 0x101) && AndroidGamepad.IsControllerSource(AndroidGamepad.SourceJoystick)
            && !AndroidGamepad.IsControllerSource(0x101) && !AndroidGamepad.IsControllerSource(0x1002), "only gamepad and joystick sources count (not a keyboard or touch)");
        var standard = AndroidGamepad.Layout(new[] { 0, 1, 11, 14, 15, 16, 17, 18 });
        Check(standard is { RightX: 11, RightY: 14, LeftTrigger: 17, RightTrigger: 18, Hat: true }, "the standard layout: right stick on Z/RZ, triggers on LTRIGGER/RTRIGGER, hat D-pad");
        var racing = AndroidGamepad.Layout(new[] { 0, 1, 11, 14, 22, 23 });
        Check(racing is { LeftTrigger: 23, RightTrigger: 22, Hat: false }, "triggers on BRAKE/GAS when a pad has no trigger axes");
        var older = AndroidGamepad.Layout(new[] { 0, 1, 11, 12, 13, 14 });
        Check(older is { RightX: 11, RightY: 14, LeftTrigger: 12, RightTrigger: 13 }, "with Z/RZ for the stick, RX/RY are the triggers");
        var alt = AndroidGamepad.Layout(new[] { 0, 1, 12, 13 });
        Check(alt is { RightX: 12, RightY: 13, LeftTrigger: -1 } && !alt.HasAnalogTriggers, "without Z/RZ, the right stick is on RX/RY");
        Check(!AndroidGamepad.Layout(new[] { 0, 1 }).HasRightStick, "a pad with one stick has no right stick");
        Check(AndroidGamepad.Guid(0x054c, 0x0ce6, false) == "030000004c050000e60c000000000000", "the GUID has SDL's shape, so profiles read the same as on desktop");

        var backend = new FedControllerBackend("Android");
        var rumbled = new List<(string, double, double, int)>();
        backend.RumbleHandler = (id, low, high, ms) => { rumbled.Add((id, low, high, ms)); return true; };
        Check(backend.Available && !backend.IsSimulated && backend.Poll().Count == 0, "the fed backend starts empty and is real hardware, not simulated");
        backend.SetButton("3", PhysicalControl.South, true);
        backend.Connect(new ControllerDeviceInfo("3", "Pad", 1, 2, "", "UNKNOWN", Rumble: true));
        backend.Connect(new ControllerDeviceInfo("9", "Second", 3, 4, "", "UNKNOWN"));
        Check(backend.State("3")!.Buttons.All(down => !down), "events for an unknown controller are ignored");
        backend.SetButton("3", PhysicalControl.South, true);
        backend.SetButton("3", PhysicalControl.RightTrigger, true);
        AndroidGamepad.ApplyMotion(backend, "3", standard, axis => axis switch { 0 => -1.4f, 14 => 0.6f, 17 => 0.3f, 15 => 1f, _ => 0f });
        var state = backend.State("3")!;
        Check(state.IsPressed(PhysicalControl.South) && state.LeftX == -1 && state.RightY == 0.6f && Math.Abs(state.LeftTrigger - 0.3) < 1e-6 && state.RightTrigger == 0,
            "buttons and axes arrive (clamped); the analog axis then overrides the digital trigger");
        Check(state.IsPressed(PhysicalControl.DpadRight) && !state.IsPressed(PhysicalControl.DpadLeft), "the hat sets D-pad buttons");
        Check(backend.Poll().Select(device => device.InstanceId).SequenceEqual(new[] { "3", "9" }), "controllers are listed in the order they connected");
        Check(backend.Rumble("3", 2, 0.5, 9000) && rumbled[0] == ("3", 1, 0.5, 5000) && !backend.Rumble("9", 1, 1, 100) && rumbled.Count == 1,
            "rumble reaches the host, clamped, and only for a controller that has a motor");
        backend.Connect(new ControllerDeviceInfo("3", "Pad (renamed)", 1, 2, "", "UNKNOWN", Rumble: true));
        Check(backend.State("3")!.IsPressed(PhysicalControl.South) && backend.Poll()[0].Name == "Pad (renamed)", "a changed description keeps the state");
        backend.Suspend();
        backend.SetButton("3", PhysicalControl.North, true);
        Check(!backend.State("3")!.Pressed().Any(), "while the game runs every button reads released and events are ignored");
        backend.Poll();
        backend.SetButton("3", PhysicalControl.North, true);
        Check(backend.State("3")!.IsPressed(PhysicalControl.North), "the next poll resumes");
        backend.Disconnect("3");
        Check(backend.State("3") is null && backend.Poll().Count == 1, "a disconnected controller is gone");

        var time = TimeSpan.Zero;
        var timed = new FedControllerBackend("Android", () => time);
        timed.Connect(new ControllerDeviceInfo("1", "Pad", 1, 2, "", "UNKNOWN"));
        timed.SetButton("1", PhysicalControl.South, true);
        timed.SetButton("1", PhysicalControl.South, false);   // an instant tap
        Check(timed.State("1")!.IsPressed(PhysicalControl.South), "an instant tap reads as pressed");
        time = TimeSpan.FromMilliseconds(79);
        Check(timed.State("1")!.IsPressed(PhysicalControl.South), "for the minimum hold");
        time = TimeSpan.FromMilliseconds(80);
        Check(!timed.State("1")!.IsPressed(PhysicalControl.South), "then it is released");
        timed.SetButton("1", PhysicalControl.East, true);
        time = TimeSpan.FromMilliseconds(300);
        timed.SetButton("1", PhysicalControl.East, false);
        Check(!timed.State("1")!.IsPressed(PhysicalControl.East), "a press longer than the hold is released at once");
        timed.SetButton("1", PhysicalControl.North, true);
        timed.SetButton("1", PhysicalControl.North, false);
        timed.SetButton("1", PhysicalControl.North, true);   // pressed again before the hold ran out
        time = TimeSpan.FromMilliseconds(500);
        Check(timed.State("1")!.IsPressed(PhysicalControl.North), "a new press cancels the pending release");
        return checks;
    }

    /// <summary>0.20.0: C and Z, which handhelds send for their back buttons.</summary>
    public static int BackButtons(string temporary)
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        var left = PhysicalControl.LeftPaddle1;
        var right = PhysicalControl.RightPaddle1;
        Check(AndroidGamepad.Button(AndroidGamepad.KeyButtonC) == left && AndroidGamepad.Button(AndroidGamepad.KeyButtonZ) == right, "C and Z are buttons of their own");

        ControllerDeviceInfo Pad(string id, ushort vendor, ushort product, string? model, bool extra)
        {
            var info = new ControllerDeviceInfo(id, "Pad " + id, vendor, product, "", "UNKNOWN", Api: "Android", Reported: new ControllerCapabilities()) { HostModel = model };
            return extra ? AndroidGamepad.WithExtraButtons(info) : info;
        }
        ControllerSession Session(FedControllerBackend backend, string name) =>
            new(new BackButtonGame(Path.Combine(temporary, "back-buttons", name)), new ProfileDescriptor("original", "Original", "original"), backend) { Mode = ControllerMode.Remap };
        var time = TimeSpan.Zero;
        FedControllerBackend Backend() => new("Android", () => time);

        // An unknown pad that reports them.
        var backend = Backend();
        var session = Session(backend, "unknown");
        var captured = new List<PadBinding>();
        session.Captured += (_, _, binding) => captured.Add(binding);
        backend.Connect(Pad("1", 0x1234, 0x5678, "SomeHandheld", true));
        session.Poll();
        Check(session.Layout.Id == "generic" && session.Capabilities.Has(left) && session.Capabilities.Has(right) && !session.Capabilities.Has(PhysicalControl.LeftPaddle2),
            "an unknown pad with C and Z shows two extra buttons, not four");
        Check(session.Label(left) == "C" && session.PositionName(left) == "Extra button C" && session.PositionName(right) == "Extra button Z", "they are called C and Z, with no claim about where they are");
        Check(session.BindableControls.Contains(left) && session.BindableControls.Contains(right), "and can be picked from the list");
        session.BeginCapture("test.action", 0);
        AndroidGamepad.ApplyKey(backend, "1", AndroidGamepad.KeyButtonZ, true);
        session.Poll();
        Check(captured.SequenceEqual(new[] { new PadBinding(right) }), "a press is captured");
        session.Assign("test.action", captured[0], 0, ConflictPolicy.Allow);
        session.Apply();
        Check(Session(Backend(), "unknown").Draft.Profiles.Any(value => value.BindingsFor("test.action").FirstOrDefault()?.Control == right), "and kept");
        // Every layout the player can choose keeps them, also those whose drawing has no place for them.
        foreach (var layout in ControllerLayouts.All)
        {
            session.SetLayout(layout.Id);
            Check(session.Capabilities.Has(left) && session.BindableControls.Count(control => control == left) == 1, layout.Id + " still offers the extra buttons");
        }
        session.SetLayout("8bitdo-sn30pro");
        session.SetPrompts(PromptStyle.Xbox);
        Check(session.Label(left) == "C" && session.Label(PhysicalControl.South) == "A", "another label style does not rename them");

        // A pad that did not report them, until one is pressed.
        backend = Backend();
        session = Session(backend, "silent");
        captured.Clear();
        session.Captured += (_, _, binding) => captured.Add(binding);
        backend.Connect(Pad("2", 0x1234, 0x5679, null, false));
        session.Poll();
        Check(!session.Capabilities.Has(left) && !session.BindableControls.Contains(left), "a pad without C and Z shows no extra buttons");
        var changes = 0;
        session.Changed += () => changes++;
        session.BeginCapture("test.action", 0);
        changes = 0;
        AndroidGamepad.ApplyKey(backend, "2", AndroidGamepad.KeyButtonC, true);
        session.Poll();
        Check(captured.SequenceEqual(new[] { new PadBinding(left) }) && session.Capabilities.Has(left) && changes > 0, "the first press shows them, refreshes the page and is captured");
        Check(!AndroidGamepad.ApplyKey(backend, "2", 29, true), "a letter key is not a controller button");

        // Only an Odin 3 is an Odin 3: other handhelds share its USB ids, with the two buttons the other way round.
        foreach (var product in new ushort[] { 0x0111, 0x0112 })
        {
            var odin = ControllerIdentifier.Identify(Pad("3", 0x2020, product, "Odin3", true));
            Check(odin.LayoutId == ControllerLayouts.Odin3 && odin.Layout.Label(left) == "M1" && odin.Layout.Label(right) == "M2" && odin.Layout.PositionName(left) == "Left rear button", "an Odin 3 has M1 and M2");
            foreach (var model in new[] { "AYN Thor", "Odin2 Portal", "Odin3 Portal", null })
                Check(ControllerIdentifier.Identify(Pad("4", 0x2020, product, model, true)).LayoutId == "generic", "the same ids on another model are not an Odin 3: " + model);
        }
        backend = Backend();
        session = Session(backend, "odin");
        backend.Connect(Pad("5", 0x2020, 0x0111, "Odin3", true));
        session.Poll();
        Check(session.Label(left) == "M1" && session.PositionName(right) == "Right rear button" && !session.Capabilities.Has(PhysicalControl.RightPaddle2), "the page shows M1 and M2 and no second pair");

        // The same rule on desktop: a pad with one pair does not show two.
        session = Session(backend = Backend(), "edge");
        backend.Connect(new ControllerDeviceInfo("6", "DualSense Edge", 0x054c, 0x0df2, "", "PS5", Reported: new ControllerCapabilities(Paddles: true)));
        session.Poll();
        Check(session.Capabilities.Has(left) && !session.Capabilities.Has(PhysicalControl.LeftPaddle2), "a DualSense Edge shows two rear buttons");
        return checks;
    }

    sealed class BackButtonGame(string root) : IControllerAwareGame
    {
        public IReadOnlyList<InputActionDefinition> InputActions { get; } = new InputActionDefinition[] { new("test.action", "Action", "Shortcuts", new[] { new PadBinding(PhysicalControl.South) }) };
        public string ControllerConfigurationPath(ProfileDescriptor profile) => Path.Combine(root, "controllers.json");
        public void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration) { }
    }

    sealed class Recorder(List<UiSound> heard) : IUiSoundOutput
    {
        public void Play(UiSound sound, UiSoundClip clip) => heard.Add(sound);
        public void Dispose() { }
    }

    sealed class Throwing : IUiSoundOutput
    {
        public void Play(UiSound sound, UiSoundClip clip) => throw new InvalidOperationException("synthetic broken audio device");
        public void Dispose() { }
    }
}
