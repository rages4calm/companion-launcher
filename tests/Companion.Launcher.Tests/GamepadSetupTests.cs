using Companion.Launcher.Core;
using Companion.Launcher.Input;

/// <summary>0.24.0: the guided controller setup and the ends of a capture, on made-up joysticks. Proves logic, not hardware.</summary>
static class GamepadSetupTests
{
    public static int Run()
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }

        var time = TimeSpan.Zero;
        GamepadSetup setup = null!;
        RawJoystickState pad = null!;
        void Feed(int times = 1) { for (; times > 0; times--) { time += TimeSpan.FromMilliseconds(33); setup.Update(pad, time); } }
        void Start(int buttons, double[] axes, int hats, bool seen = true) { pad = new(new bool[buttons], axes, new int[hats], axes.Select(_ => seen).ToArray()); setup = new("Synthetic"); Feed(10); }
        void Press(int button) { Feed(8); pad.Buttons[button] = true; Feed(3); pad.Buttons[button] = false; Feed(3); }
        void Move(int axis, params double[] through) { Feed(8); foreach (var value in through) { if (pad.Axes[axis] != value) pad.AxisSeen![axis] = true; pad.Axes[axis] = value; Feed(6); } }
        void To(string target) { while (setup.Current!.Target != target) setup.Skip(); }
        string Got(string target) => setup.Answers.TryGetValue(target, out var value) ? value : "";

        // A button still held when the setup starts is no answer; one that is stuck does not block the others.
        Start(16, new double[6], 1);
        pad.Buttons[7] = true; Feed(60);
        Check(setup.Answers.Count == 0, "nothing answers by itself");
        setup = new("Synthetic"); Feed(60);
        Press(3);
        Check(Got("a") == "b3" && setup.Current!.Target == "b", "a button is an answer when it is let go, beside one that is stuck");
        Press(3);
        Check(setup.Current!.Target == "b" && setup.Hint!.Contains("Bottom face button"), "one button cannot be two controls");
        Press(15);
        Check(Got("b") == "b15" && setup.Hint is null, "buttons above 14 count");
        setup.Back();
        Check(setup.Current!.Target == "b" && Got("b") == "" && Got("a") == "b3", "the previous question can be asked again");

        // Triggers: resting at -1, at 0, at +1, both on one axis, and as a button and an axis together.
        Start(12, new[] { 0, 0, -1.0, 0, 0, 1.0 }, 1);
        To("lefttrigger"); Move(2, 0.2, 1, -1); Check(Got("lefttrigger") == "a2", "a trigger that rests at -1: " + Got("lefttrigger"));
        Move(5, 0, -1, 1); Check(Got("righttrigger") == "a5~", "a trigger that rests at +1: " + Got("righttrigger"));
        Start(12, new double[5], 1);
        To("lefttrigger"); Move(2, 1, 0); Move(2, -1, 0);
        Check(Got("lefttrigger") == "+a2" && Got("righttrigger") == "-a2", "two triggers on the halves of one axis");
        Start(12, new[] { 0, 0, 0, 0, -1.0, -1.0 }, 1);
        To("lefttrigger"); Feed(8); pad.Buttons[6] = true; Feed(2); pad.Axes[4] = 1; Feed(6); pad.Buttons[6] = false; pad.Axes[4] = -1; Feed(8);
        Check(Got("lefttrigger") == "a4", "a trigger that is a button and an axis at once is taken as the axis");

        // A driver that reports 0 until an axis first moves: the resting place shows only once the trigger is let go.
        Start(12, new double[6], 1, seen: false);
        To("lefttrigger"); Move(4, -0.9, 1); Check(Got("lefttrigger") == "", "a held trigger is not let go yet");
        Move(4, -1); Check(Got("lefttrigger") == "a4", "a trigger whose rest was not known: " + Got("lefttrigger"));

        // Sticks, one of them upside down; a D-pad that is an axis; a joystick with nothing more to ask.
        Start(4, new double[4], 0);
        for (var button = 0; button < 4; button++) Press(button);
        Move(1, -1, 0); Move(1, 1, 0); Move(0, -1, 0); Move(0, 1, 0);
        Check(Got("dpup") == "-a1" && Got("dpdown") == "+a1" && Got("dpleft") == "-a0" && Got("dpright") == "+a0", "a D-pad that arrives as two axes");
        Check(setup.Current!.Target == "lefttrigger", "a pad without free buttons is not asked for more of them");
        setup.Skip(); setup.Skip();
        Press(0); Check(setup.Hint!.StartsWith("That was a button", StringComparison.Ordinal), "a button is no stick");
        Move(2, 1, 0); Move(3, -1, 0);
        Check(Got("leftx") == "a2" && Got("lefty") == "a3~" && setup.Finished, "sticks, one upside down, and then nothing is left to ask");

        // The file keeps what others wrote, and replaces only this controller on this platform.
        var folder = Directory.CreateTempSubdirectory("companion-setup-").FullName;
        var path = Path.Combine(folder, "controller-mappings.txt");
        const string guid = "0300a1b2791200001170000000000000", other = "03000000791200009999000000000000";
        File.WriteAllText(path, "# mine\n0300000079120000" + "1170000000000000,Old,a:b9,platform:Linux,\n" + other + ",Other,a:b1,platform:Windows,\n");
        for (var round = 0; round < 2; round++)
            GamepadMappingFile.Set(path, guid, "Windows", GamepadMappingFile.Compose(guid, "Pad, cheap", "Windows", new Dictionary<string, string> { ["a"] = "b" + round }));
        var lines = File.ReadAllLines(path);
        Check(lines.Length == 4 && lines[0] == "# mine" && lines[1].Contains("Linux") && lines[2].StartsWith(other) && lines[3] == "03000000791200001170000000000000,Pad  cheap,a:b1,crc:b2a1,platform:Windows,", "the mapping file: " + string.Join(" | ", lines));
        Check(GamepadMappingFile.Has(path, guid, "Windows") && !GamepadMappingFile.Has(path, guid, "macOS"), "a set-up controller is recognised in it");
        GamepadMappingFile.Remove(path, guid, "Windows");
        Check(File.ReadAllLines(path).Length == 3 && !GamepadMappingFile.Has(path, guid, "Windows"), "and can be taken out");

        // The session: a capture ends by itself, and a trembling axis does not answer it.
        var game = new Game(folder);
        var backend = new SimulatedControllerBackend();
        var state = backend.Connect(new ControllerDeviceInfo("raw", "Synthetic Joystick", 0x1209, 0x7000, "03000000091200000070000000000000", Sdl3ControllerBackend.RawJoystickType));
        var raw = backend.SetRaw("raw", new RawJoystickState(new bool[16], new double[6], new int[1]));
        using var session = new ControllerSession(game, new("original", "Original", "original"), backend) { Clock = () => time };
        PadBinding? captured = null;
        string? failed = null;
        session.Captured += (_, _, binding) => captured = binding;
        session.CaptureFailed += why => failed = why;
        session.Poll();
        session.Mode = ControllerMode.Remap;
        state.RightX = -0.52;
        session.Poll();
        session.BeginCapture("jump", 0);
        for (var round = 0; round < 40; round++) { state.RightX = round % 2 == 0 ? -0.48 : -0.52; time += TimeSpan.FromMilliseconds(33); session.Poll(); }
        Check(captured is null && session.Capturing is not null, "an axis that rests half way and trembles does not answer a capture");
        state.Buttons[2] = true; session.Poll(); state.Buttons[2] = false;
        Check(captured == new PadBinding(PhysicalControl.West), "a real press still does");
        session.BeginCapture("jump", 0);
        raw.Hats[0] = 4; session.Poll();
        Check(session.Capturing is null && failed!.Contains("does not read that control") && !failed.Contains("Set up"), "a hat ends the capture with the reason");
        raw.Hats[0] = 0; failed = null;
        session.BeginCapture("jump", 0);
        time += ControllerSession.CaptureLimit - TimeSpan.FromMilliseconds(1); session.Poll();
        Check(session.Capturing is not null, "a capture waits its full time");
        time += TimeSpan.FromMilliseconds(1); session.Poll();
        Check(session.Capturing is null && failed!.StartsWith("No button was noticed", StringComparison.Ordinal), "and then gives up");
        Check(!session.CanSetUp, "no setup for a game that does not load mappings");

        game.Loads = true;
        var ended = "";
        session.SetupEnded += why => ended = why;
        Check(session.NeedsSetup && !session.WasSetUp, "a joystick SDL does not know needs the setup");
        session.Assign("jump", new PadBinding(PhysicalControl.North), 0, ConflictPolicy.Replace);
        session.BeginSetup();
        void Poll(int times) { for (; times > 0; times--) { time += TimeSpan.FromMilliseconds(33); session.Poll(); } }
        Poll(10); raw.Buttons[9] = true; Poll(2);
        Check(session.State is null && session.Selected == PhysicalControl.South, "while it asks, the page shows where the control is and no presses");
        raw.Buttons[9] = false; Poll(2);
        while (session.Setup is not null) session.SkipSetupStep();
        Check(ended.StartsWith("Your controller is set up", StringComparison.Ordinal) && session.WasSetUp && !session.NeedsSetup && backend.Mappings.Single().Contains("a:b9,"), "the finished setup is saved and used at once");
        Check(session.Profile.BindingsFor("jump")[0].Control == PhysicalControl.South, "bindings made with the old button numbers start from the defaults");
        using (var next = new ControllerSession(game, new("original", "Original", "original"), backend)) { next.Poll(); Check(next.WasSetUp && backend.Mappings.Count == 1, "the next start loads it"); }
        session.RemoveSetup();
        Check(session.NeedsSetup && backend.Mappings.Count == 0, "removing it goes back");
        session.BeginSetup(); backend.Disconnect("raw"); session.Poll(); session.Poll();
        Check(session.Setup is null, "unplugging the controller ends the setup");

        // A plain joystick whose first axis rests at the end must not walk through the page for ever.
        var navigator = new PadNavigator();
        var idle = new ControllerState();
        var stick = new ControllerDeviceInfo("raw", "Synthetic Joystick", 0, 0, "", Sdl3ControllerBackend.RawJoystickType);
        navigator.Update([(stick, idle)], TimeSpan.Zero);
        idle.LeftY = -1;
        var moves = 0;
        for (var ms = 33; ms < 20000; ms += 33) moves += navigator.Update([(stick, idle)], TimeSpan.FromMilliseconds(ms)).Count;
        Check(moves is > 5 and < 60, $"a resting axis stops moving the focus ({moves} moves in 20 s)");
        idle.LeftY = 0; navigator.Update([(stick, idle)], TimeSpan.FromSeconds(21)); idle.LeftY = -1;
        Check(navigator.Update([(stick, idle)], TimeSpan.FromSeconds(22)).Count == 1, "and moves it again after it was centred");
        Directory.Delete(folder, recursive: true);
        return checks;
    }

    sealed class Game(string root) : IControllerAwareGame
    {
        public bool Loads { get; set; }
        public IReadOnlyList<InputActionDefinition> InputActions { get; } = new[] { new InputActionDefinition("jump", "Jump", "Move", new[] { new PadBinding(PhysicalControl.South) }) };
        public string ControllerConfigurationPath(ProfileDescriptor profile) => Path.Combine(root, "controllers.json");
        public string? GamepadMappingsPath(ProfileDescriptor profile) => Loads ? Path.Combine(root, "own", "mappings.txt") : null;
        public void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration) { }
    }
}
