using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.IO.Compression;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.Languages;
using Companion.Launcher.Music;
using Companion.Launcher.RetroAchievements;
using Companion.Launcher.Updates;
using Companion.Launcher.Windows;

namespace Companion.Launcher.Windows.Tests;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable(LauncherForm.SilentVariable, "1");   // never play sounds on the machine running the tests
        var taskId = Guid.NewGuid().ToString("N");
        var outputIndex = Array.IndexOf(args, "--output");
        var output = Path.GetFullPath(outputIndex >= 0 && outputIndex + 1 < args.Length ? args[outputIndex + 1] :
            Path.Combine(Path.GetTempPath(), "companion-windows-report-" + taskId));
        var data = Path.Combine(Path.GetTempPath(), "companion-windows-data-" + taskId);
        var results = new List<object>();
        try
        {
            if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Output must be a fresh directory.");
            Directory.CreateDirectory(output);
            Directory.CreateDirectory(data);
            Application.SetHighDpiMode(HighDpiMode.SystemAware);   // as CompanionApplication
            UiScale.FitScreen = false;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Contains("--only-check")) { BackgroundChecks(Path.Combine(data, "check"), output); Console.WriteLine("Background checks passed: " + output); return 0; }
            if (args.Contains("--tools-only"))
            {
                Console.WriteLine(JsonSerializer.Serialize(SectionToolsPage(Path.Combine(data, "section-tools"), output)));
                Console.WriteLine(JsonSerializer.Serialize(LongTool(Path.Combine(data, "long-tool"), output)));
                return 0;
            }
            if (args.Contains("--scaling-only"))
            {
                if (!args.Contains("--language-only")) foreach (var scale in new[] { 1f, 1.25f, 1.5f, 1.75f, 2f, 2.25f, 2.5f })
                    try { Console.WriteLine(JsonSerializer.Serialize(DisplayScaling(Path.Combine(data, "scale-" + (int)(scale * 100)), output, scale))); }
                    catch (InvalidOperationException error) { Console.WriteLine(error.Message); }
                foreach (var (scale, language) in Languages)
                    try { Console.WriteLine(JsonSerializer.Serialize(DisplayScaling(Path.Combine(data, $"scale-{(int)(scale * 100)}-{language}"), output, scale, language))); }
                    catch (InvalidOperationException error) { Console.WriteLine(error.Message); }
                return 0;
            }
            var adapter = new ProbeAdapter(data, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"));
            var controller = new LauncherController(adapter);
            using var form = new LauncherForm(controller)
            {
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-32000, -32000)
            };
            form.Show();
            Application.DoEvents();

            // 0.9.0: a switch saves the moment it changes; Undo takes it back; a refusal shows beside the option.
            Require(Descendants(form).OfType<Label>().Any(label => label.Name == "launcher.version" && label.Text.StartsWith("Version ", StringComparison.Ordinal)), "The sidebar does not show the version.");
            Require(!HasAction(form, "Apply settings") && !HasAction(form, "Revert") && !Action(form, "Undo last change").Enabled, "The footer still has Apply/Revert, or Undo is offered with nothing to undo.");
            Navigation(form, "Display").PerformClick();
            var input = Descendants(form).OfType<CheckBox>().Single(control => control.AccessibleName == "Integer scaling");
            Require(input.GetType().Name == "OnOffSwitch", "A Boolean option is not an on/off switch.");
            input.Checked = false;
            Require(!controller.HasChanges && adapter.ApplyCalls == 1, "The switch did not save at once.");
            var persisted = adapter.ReadSettings(controller.Profile);
            Require(persisted.Values["display.integer"].ValueKind == JsonValueKind.False, "The switched option was not persisted.");
            Require(Action(form, "Undo last change").Enabled && VisibleStatus(form, "Saved: Integer scaling"), "Saving did not offer Undo or say it saved.");
            Capture(form, Path.Combine(output, "settings-saved.png"));
            Action(form, "Undo last change").PerformClick();
            Require(adapter.ReadSettings(controller.Profile).Values["display.integer"].ValueKind == JsonValueKind.True && adapter.ApplyCalls == 2, "Undo did not save the previous value.");
            Require(!Action(form, "Undo last change").Enabled && Descendants(form).OfType<CheckBox>().Single(control => control.AccessibleName == "Integer scaling").Checked, "Undo did not update the switch.");
            adapter.RefuseWith = "Close the game before changing this.";
            Descendants(form).OfType<CheckBox>().Single(control => control.AccessibleName == "Integer scaling").Checked = false;
            PumpUntil(() => Descendants(form).OfType<Label>().Any(label => label.Name == "option-error:display.integer" && label.Visible && label.Text.Contains("Close the game")),
                "A refused change did not explain itself beside the option.");
            Require(Descendants(form).OfType<CheckBox>().Single(control => control.AccessibleName == "Integer scaling").Checked && controller.Snapshot.Values["display.integer"].ValueKind == JsonValueKind.True,
                "A refused change did not return the switch to its saved value.");
            Capture(form, Path.Combine(output, "settings-refused.png"));
            adapter.RefuseWith = null;
            results.Add(new { name = "settings-save-at-once-undo-and-refusal", passed = true, applyCalls = adapter.ApplyCalls });

            Navigation(form, "Play").PerformClick();
            var beforePlans = adapter.PlanCalls.Count;
            Action(form, "Play").PerformClick();
            PumpUntil(() => File.Exists(adapter.NormalReceipt), "The synthetic Play process did not create its receipt.");
            PumpUntil(() => Action(form, "Play").Enabled && VisibleStatus(form, "Game closed"), "The exited process did not release Play and update status.");
            Require(adapter.PlanCalls.Count == beforePlans + 1 && adapter.PlanCalls[^1] == false, "Play did not request a normal launch.");
            CheckReceipt(adapter.NormalReceipt, "normal");
            results.Add(new { name = "play-button-process-and-exit", passed = true, normalReceipt = adapter.NormalReceipt });

            Action(form, "Resume quick save").PerformClick();
            PumpUntil(() => File.Exists(adapter.ResumeReceipt), "The synthetic Resume process did not create its receipt.");
            PumpUntil(() => Action(form, "Play").Enabled && VisibleStatus(form, "Game closed"), "Resume did not return to the launcher after exit.");
            Require(adapter.PlanCalls[^1], "Resume did not pass true to the game adapter.");
            CheckReceipt(adapter.ResumeReceipt, "resume");
            results.Add(new { name = "resume-button-passes-true", passed = true, resumeReceipt = adapter.ResumeReceipt });

            var markerBefore = Hash(adapter.AuthoritativeMarker);
            var settingsBefore = Hash(adapter.SettingsPath(controller.Profile));
            adapter.CancelSetup = true;
            Navigation(form, "Game setup").PerformClick();
            Action(form, "Run setup").PerformClick();
            PumpUntil(() => adapter.SetupStarted == 1 && HasAction(form, "Cancel setup"), "The setup callback did not start.");
            Action(form, "Cancel setup").PerformClick();
            PumpUntil(() => adapter.SetupCancelled == 1 && HasAction(form, "Run setup") && Action(form, "Run setup").Enabled,
                "The setup cancellation did not restore the launcher.");
            Require(Hash(adapter.AuthoritativeMarker) == markerBefore && Hash(adapter.SettingsPath(controller.Profile)) == settingsBefore,
                "Cancellation changed authoritative data or applied settings.");
            Require(VisibleStatus(form, "Setup cancelled"), "Setup cancellation did not display its result.");
            results.Add(new { name = "setup-cancel-preserves-authoritative-data", passed = true, markerBefore, settingsBefore });

            adapter.CancelSetup = false;
            adapter.Ready = false;
            Navigation(form, "Play").PerformClick();
            Require(!Action(form, "Play").Enabled, "Play was enabled before setup made the profile ready.");
            Navigation(form, "Game setup").PerformClick();
            Action(form, "Run setup").PerformClick();
            PumpUntil(() => adapter.SetupSucceeded == 1 && HasAction(form, "Run setup") && Action(form, "Run setup").Enabled,
                "Successful setup did not finish and update the page.");
            Require(controller.GetReadiness().Ready, "Successful setup did not make game data ready.");
            Require(VisibleStatus(form, "Synthetic game data ready"), "Setup did not refresh the visible readiness label.");
            Navigation(form, "Play").PerformClick();
            Require(Action(form, "Play").Enabled, "Successful setup did not enable Play.");
            var setupSettings = adapter.ReadSettings(controller.Profile);
            Require(setupSettings.Values["display.integer"].ValueKind == JsonValueKind.True, "The synthetic setup did not supply its authoritative setting.");
            Require(controller.Snapshot.Values["display.integer"].ValueKind == JsonValueKind.True && controller.Snapshot.Revision == setupSettings.Revision,
                "The launcher did not reload authoritative settings after setup.");
            Require(!controller.HasChanges && adapter.ApplyCalls == 2, "Setup performed an extra UI save or retained a stale draft.");
            results.Add(new { name = "setup-success-updates-readiness", passed = true, setupCalls = adapter.SetupStarted });

            Navigation(form, "Manual & extras").PerformClick();
            Require(VisibleStatus(form, "Synthetic manual") && VisibleStatus(form, "3 pages"), "The library page did not list the synthetic manual with its pages counted.");
            Require(!VisibleStatus(form, "Missing card"), "A document whose pages are all missing was listed.");
            Descendants(form).OfType<Button>().Single(button => button.AccessibleName == "Read Synthetic manual").PerformClick();
            Require(VisibleStatus(form, "Page 1 of 3") && !Action(form, "Previous").Enabled, "Reading did not start on page 1.");
            Action(form, "Next").PerformClick();
            Require(VisibleStatus(form, "Page 2 of 3"), "Next did not turn the page.");
            Capture(form, Path.Combine(output, "library-reader.png"));
            SendKey(form, Keys.End);
            Require(VisibleStatus(form, "Page 3 of 3") && !Action(form, "Next").Enabled, "End did not jump to the last page.");
            SendKey(form, Keys.Left);
            Require(VisibleStatus(form, "Page 2 of 3"), "The Left arrow did not turn back.");
            SendKey(form, Keys.Escape);
            Require(VisibleStatus(form, "Synthetic manual") && !VisibleStatus(form, "Page 2 of 3"), "Escape did not return to the document list.");
            results.Add(new { name = "library-page-lists-and-reads-documents", passed = true, pages = 3 });

            form.Hide();
            foreach (var scale in new[] { 1f, 1.25f, 1.5f, 1.75f, 2f, 2.25f, 2.5f }) results.Add(DisplayScaling(Path.Combine(data, "scale-" + (int)(scale * 100)), output, scale));
            foreach (var (scale, language) in Languages) results.Add(DisplayScaling(Path.Combine(data, $"scale-{(int)(scale * 100)}-{language}"), output, scale, language));
            results.Add(LauncherLanguage(Path.Combine(data, "language")));
            results.Add(PathsAndSwitches(Path.Combine(data, "paths"), output));
            results.Add(NoReleasesYet(Path.Combine(data, "no-releases"), output));
            results.Add(QuietWhilePlaying(Path.Combine(data, "playing")));
            results.Add(PlayPageChoices(Path.Combine(data, "play-choices"), output));
            results.Add(ControllerNavigation(Path.Combine(data, "pad"), output));
            results.Add(NumberSteps(Path.Combine(data, "steps"), output));
            results.Add(KeyBindings(Path.Combine(data, "keys"), output));
            results.Add(ManyPages(Path.Combine(data, "many"), output));
            results.Add(JukeboxPage(Path.Combine(data, "jukebox"), output));
            results.Add(SectionToolsPage(Path.Combine(data, "section-tools"), output));
            results.Add(LongTool(Path.Combine(data, "long-tool"), output));
            results.Add(CreditsPage(Path.Combine(data, "credits"), output));
            results.Add(ConflictingOptions(Path.Combine(data, "conflicts"), output));
            results.Add(BackgroundChecks(Path.Combine(data, "check"), output));
            results.Add(BackdropPage(Path.Combine(data, "backdrop"), output));
            results.Add(UpdatesPage(Path.Combine(data, "updates"), output));
            results.AddRange(KitPages(Path.Combine(data, "kit"), output));
            var report = new { passed = true, cases = results.Count, results, dataRoot = data, noExistingGameData = true };
            File.WriteAllText(Path.Combine(output, "integration.json"), JsonSerializer.Serialize(report, JsonOptions));
            Console.WriteLine(JsonSerializer.Serialize(new { passed = true, cases = results.Count, report = Path.Combine(output, "integration.json") }));
            return 0;
        }
        catch (Exception error)
        {
            if (Directory.Exists(output)) File.WriteAllText(Path.Combine(output, "integration.json"), JsonSerializer.Serialize(new { passed = false, results, error = error.ToString(), dataRoot = data }, JsonOptions));
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    /// <summary>Browse buttons pick a file or folder; a typed path saves on leaving the page; an On/Off choice is a switch.</summary>
    /// <summary>
    /// 0.20.6: every page at a display scale this computer need not run at. Fonts and sizes are laid out as Windows would have them, and
    /// no word may be cut: not by its own box, and not by a box around it.
    /// </summary>
    /// <summary>0.22.0: the same walk in the launcher's other languages, and "marked", where a text that is not translatable stands out.</summary>
    private static readonly (float Scale, string Language)[] Languages = [(1f, "marked"), (1f, "pt-BR"), (1.5f, "pt-BR")];

    private static object DisplayScaling(string root, string output, float scale, string language = "en")
    {
        // Windows keeps a window within the screen: on a small one (a build machine's 1024x768) the larger scales leave less room than any real display.
        var screen = Screen.PrimaryScreen!.WorkingArea;
        if (screen.Width / scale < 760 || screen.Height / scale < 400) return new { name = $"display-scaling-{(int)(scale * 100)}-{language}", passed = true, skipped = $"the screen is only {screen.Width}x{screen.Height}" };
        var engine = Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe");
        const string words = "A description with enough words in it to need a second line on a narrow window, as real games have for most of their settings and tools.";
        var options = new[]
        {
            OptionDefinition.FilePath("files.rom", "Files", "Game ROM", "", PathPicker.File("SNES ROMs", "sfc"), words),
            new OptionDefinition("files.language", "Files", "Picture shape", OptionKind.Choice, OptionValue.From("en"), words, Choices: [new ChoiceItem("en", "English"), new ChoiceItem("fr", "French")]),
            new OptionDefinition("files.hp", "Files", "Hit points", OptionKind.Integer, OptionValue.From(100), words, Minimum: 0, Maximum: 999),
            new OptionDefinition("files.name", "Files", "Hero name", OptionKind.Text, OptionValue.From("Synthetic"), words),
            new OptionDefinition("files.key", "Files", "Attack", OptionKind.Key, OptionValue.From("Z"), "Short."),
            new OptionDefinition("files.key2", "Files", "Defend", OptionKind.Key, OptionValue.From("Z"), words),
            new OptionDefinition("far.a", "Improvements and extra options", "Smooth motion", OptionKind.Boolean, OptionValue.From(true), words),
        };
        Func<string, IGameAdapter>[] games =
        [
            folder => new KitProbeAdapter(folder, engine, new SyntheticRa()),
            folder => new ChoosingProbeAdapter(folder, engine, options),
            folder => new CreditsProbeAdapter(folder, engine),
            folder => new JukeboxProbeAdapter(folder, engine),
            folder => new SectionToolsAdapter(folder),
            folder => new UpdatableProbeAdapter(folder, engine, new UpdateSource("owner", "probe", new Dictionary<string, string> { ["linux-x64"] = "probe-{version}.zip" }, "Probe.Companion.exe"), Path.Combine(folder, "updates"), Path.Combine(folder, "install")),
        ];
        var cut = new List<string>();
        var pages = 0;
        using var simulated = UiScale.Simulate(scale);
        for (var game = 0; game < games.Length; game++)
        {
            var folder = Path.Combine(root, game.ToString());
            Directory.CreateDirectory(folder);
            var backend = new SimulatedControllerBackend();
            backend.Connect(new ControllerDeviceInfo("sim-1", "Synthetic Controller", 0x28de, 0x1142, "0300fa675e0400008e02000014017801", "XBOX360", "usb", Rumble: true));
            var adapter = games[game](folder);
            using var form = new LauncherForm(new LauncherController(adapter), null, backend)
            { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), SteamIsRunning = () => true };
            form.UseMusicOutput(new TestPcmOutput());
            form.Show();
            if (language != "en") form.ShowLanguage(language);
            foreach (var size in language == "marked" ? new[] { form.Size } : new[] { form.Size, form.MinimumSize })
            {
                form.Size = size;
                form.PollPad(TimeSpan.FromSeconds(1));   // the footer then shares its room with the controller prompts
                if (form.ControllerSession is { } input && adapter is KitProbeAdapter probe)
                {
                    // 0.24.0: a controller to set up, every question of the setup, and a capture that found nothing.
                    probe.LoadsMappings = true;
                    backend.Connect(new ControllerDeviceInfo("sim-raw", "Synthetic", 0x1209, 0x7000, "03000000091200000070000000000000", Sdl3ControllerBackend.RawJoystickType));
                    backend.SetRaw("sim-raw", new RawJoystickState(new bool[16], new double[6], new int[1]));
                    form.Navigate("controller");
                    input.Poll();
                    input.SelectDevice("sim-raw");
                    void Look(string where)
                    {
                        Application.DoEvents(); form.PerformLayout(); Application.DoEvents();
                        pages++;
                        foreach (var problem in language == "marked" ? Unmarked(form) : CutText(form)) cut.Add($"{(int)(scale * 100)}% {where} at {size.Width}x{size.Height}: {problem}");
                    }
                    Look("controller to set up");
                    if (language == "pt-BR" && scale == 1f && size == form.Size) Capture(form, Path.Combine(output, "pt-BR-setup-offer.png"));
                    input.BeginSetup();
                    for (var step = 0; input.Setup is not null; step++)
                    {
                        Look("setup " + input.Setup.Current!.Target);
                        if (step == 4 && language == "pt-BR" && size == form.Size) Capture(form, Path.Combine(output, $"pt-BR-setup-{(int)(scale * 100)}.png"));
                        input.SkipSetupStep();
                    }
                    Look("after the setup");
                    input.SelectDevice("sim-1");
                    backend.Disconnect("sim-raw");
                    input.Poll();
                    Application.DoEvents();
                    probe.LoadsMappings = false;
                }
                foreach (var link in Descendants(form).OfType<RailButton>().ToList())
                {
                    link.PerformClick();
                    form.PerformLayout();
                    Application.DoEvents();
                    pages++;
                    foreach (var problem in language == "marked" ? Unmarked(form) : CutText(form)) cut.Add($"{(int)(scale * 100)}% {form.Text} / {link.Text} at {size.Width}x{size.Height}: {problem}");
                    if (language == "pt-BR" && scale == 1f && size == form.Size) Capture(form, Path.Combine(output, $"pt-BR-{game}-{string.Concat(link.Text.Where(char.IsLetterOrDigit))}.png"));
                    if (scale == 2.25f && size == form.MinimumSize) Capture(form, Path.Combine(output, $"scale-225-{game}-{string.Concat(link.Text.Where(char.IsLetterOrDigit))}.png"));
                }
            }
            form.Hide();
        }
        UiLanguages.Use("en", new GameDefinition("none", "None", "", Array.Empty<OptionDefinition>()));
        Require(cut.Count == 0, language == "marked" ? $"{cut.Count} texts cannot be translated:\n" + string.Join("\n", cut.Distinct().Take(80)) : $"{cut.Count} texts are cut in {language} at {(int)(scale * 100)}% display scaling:\n" + string.Join("\n", cut.Take(60)));
        return new { name = $"display-scaling-{(int)(scale * 100)}-{language}", passed = true, pages, simulated = true };
    }

    /// <summary>Every visible text and accessible name that did not come through Tr or GameText.</summary>
    private static IEnumerable<string> Unmarked(Form form)
    {
        // Names that stay as they are: the game's, the brand, languages, products, files, and what the player typed.
        string[] fixedNames = [((LauncherForm)form).GameTitle, "C O M P A N I O N", "Synthetic", "Synthetic Controller", "Xbox", "PlayStation", "Nintendo", "SNES"];
        if (((LauncherForm)form).CurrentPage == "credits") fixedNames = [.. fixedNames, "One", "Two & Three", "Somebody & the synthetic community", "Solo", .. Enumerable.Range(1, 40).SelectMany(n => new[] { "Artist_" + n, "Song " + n })];
        foreach (var control in Descendants(form).Where(control => control.Visible).ToList())
        {
            if (control is TextBox or NumericUpDown or KeyCaptureBox || control.Name is "rail.language") continue;
            var texts = new List<string> { control.AccessibleName ?? "", control.AccessibleDescription ?? "" };
            if (control is ComboBox choice) texts.AddRange(choice.Items.Cast<object>().Select(item => item.ToString() ?? "")); else texts.Add(control.Text);
            foreach (var text in texts)
                if (text.Any(char.IsLetter) && !text.Contains(UiText.MarkStart) && !fixedNames.Contains(text)) yield return $"{control.GetType().Name} {control.Name}: \"{text}\"";
        }
    }

    /// <summary>0.22.0: a game's own translation, the start language, choosing another one while open, and remembering it.</summary>
    private static object LauncherLanguage(string root)
    {
        Directory.CreateDirectory(root);
        var folder = Directory.CreateDirectory(Path.Combine(root, "languages")).FullName;
        File.WriteAllText(Path.Combine(folder, "pt-BR.json"), """{ "language": "pt-BR", "name": "Português (Brasil)", "texts": { "Display": "Imagem", "Integer scaling": "Escala inteira" } }""");
        File.WriteAllText(Path.Combine(folder, "broken.json"), "{ not json");
        LauncherForm Open() => new(new LauncherController(new TranslatedProbeAdapter(root, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"), UiLanguage.Folder(folder))))
            { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        var before = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new("en-US");
            using (var form = Open())
            {
                form.Show();
                Navigation(form, "Display").PerformClick();
                var picker = Descendants(form).OfType<ComboBox>().Single(choice => choice.Name == "rail.language");
                Require(picker.Items.Count == 2 && picker.Text == "English", "The language list is not English and Português (Brasil).");
                picker.SelectedIndex = 1;
                Application.DoEvents();
                Navigation(form, "Imagem");
                Navigation(form, "Jogar");
                Require(Descendants(form).OfType<CheckBox>().Any(control => control.AccessibleName == "Escala inteira"), "The open page did not change to the game's own translation.");
                Action(form, "Desfazer última alteração");
                Require(VisibleStatus(form, "As alterações são salvas na hora."), "The status line kept the old language.");
                form.Hide();
            }
            Require(LauncherPreferences.Load(root).Language == "pt-BR", "The chosen language was not saved.");
            using (var form = Open()) { form.Show(); Navigation(form, "Imagem"); form.Hide(); }
            File.Delete(Path.Combine(root, LauncherPreferences.FileName));
            using (var form = Open()) { form.Show(); Navigation(form, "Display"); form.Hide(); }
            System.Globalization.CultureInfo.CurrentUICulture = new("pt-PT");   // the game has a translation for the system's language family
            using (var form = Open()) { form.Show(); Navigation(form, "Imagem"); form.Hide(); }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = before;
            UiLanguages.Use("en", new GameDefinition("none", "None", "", Array.Empty<OptionDefinition>()));
        }
        return new { name = "launcher-language", passed = true };
    }

    /// <summary>Every visible text that its own box, or a box around it, does not show whole.</summary>
    private static IEnumerable<string> CutText(Form form)
    {
        foreach (var control in Descendants(form).Where(control => control.Visible && control.Name != "rail.scroll").ToList())
        {
            var line = control.Font.Height;
            Size needed;
            switch (control)
            {
                case Label { Text.Length: > 0 } label:
                    // One that may end in "…" needs its height; the others every word, and no word broken in the middle.
                    var longest = label.AutoEllipsis ? 0 : label.Text.Split(' ', '\n').Where(word => !word.Contains('\\')).Select(word => TextRenderer.MeasureText(word, label.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width).DefaultIfEmpty().Max();
                    needed = new Size(longest, label.AutoEllipsis ? line : label.Text.Contains('\\') ? line : TextRenderer.MeasureText(label.Text.TrimEnd(), label.Font, new Size(label.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height - 2);
                    break;
                case RailButton link: needed = new Size(RailButton.WidthFor(link), line); break;
                case Button { TextAlign: ContentAlignment.MiddleLeft } row: needed = new Size(0, line); break;
                case Button button: needed = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty, TextFormatFlags.NoPrefix); break;
                case OnOffSwitch toggle: needed = new Size(UiScale.Px(60) + TextRenderer.MeasureText(UiText.Tr("Off"), toggle.Font).Width, line); break;
                case ComboBox choice: needed = new Size(0, line + 2); if (choice.ItemHeight < line) yield return $"the list of {choice.Name} has rows of {choice.ItemHeight} for text of {line}"; break;
                case TextBox or NumericUpDown or RadioButton or KeyCaptureBox or PromptStrip or AvailabilityNote: needed = new Size(0, Math.Min(control.Height, line)); if (control.Height < line) yield return $"{control.Name} is {control.Height} high for text of {line}"; break;
                default: continue;
            }
            // What the boxes around it leave of it. A page or the page list scrolls, so there only its width counts.
            var shown = control.ClientRectangle;
            if (control is ComboBox) shown = new Rectangle(Point.Empty, control.Size);
            for (Control child = control; child.Parent is { } parent && child is not Form; child = parent)
            {
                shown.Offset(child.Left, child.Top);
                var room = parent.ClientRectangle;
                var scrolls = parent is ScrollableControl { AutoScroll: true } || parent.Name == "rail.pages";
                if (scrolls) { room.Y = shown.Y; room.Height = shown.Height; }
                shown.Intersect(room);
                if (scrolls) break;   // further out, it is only scrolled away
            }
            if (shown.Width < needed.Width || shown.Height < needed.Height)
                yield return $"{control.GetType().Name} \"{(control.Text.Length > 0 ? control.Text[..Math.Min(40, control.Text.Length)] : control.Name)}\" needs {needed.Width}x{needed.Height}, shows {shown.Width}x{shown.Height} (its own size {control.Width}x{control.Height}, in {control.Parent!.Parent!.Name} {control.Parent.Width}x{control.Parent.Height})";
        }
        // Two texts in one place: the status line and the controller prompts under it.
        if (Descendants(form).OfType<PromptStrip>().SingleOrDefault() is { Visible: true } strip && strip.Parent!.Controls.OfType<Label>().Single() is { } status && status.Bottom > strip.Top)
            yield return "the controller prompts cover the status line";
    }

    private static object PathsAndSwitches(string root, string output)
    {
        Directory.CreateDirectory(root);
        var rom = Path.Combine(root, "synthetic.sfc");
        File.WriteAllBytes(rom, new byte[1024]);
        var folder = Directory.CreateDirectory(Path.Combine(root, "msu")).FullName;
        var adapter = new ProbeAdapter(root, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"),
            OptionDefinition.FilePath("files.rom", "Files", "Game ROM", "", PathPicker.File("SNES ROMs", "sfc", "smc"), "The ROM the game reads."),
            OptionDefinition.FolderPath("files.msu", "Files", "MSU-1 folder", "", "Where the music pack lives."),
            new OptionDefinition("files.vsync", "Files", "VSync", OptionKind.Choice, OptionValue.From("on"), "Two choices labelled On and Off.", Choices: new[] { new ChoiceItem("on", "On"), new ChoiceItem("off", "Off") }));
        var controller = new LauncherController(adapter);
        using var form = new LauncherForm(controller) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        form.PickPath = kind => kind == "option:files.rom" ? rom : null;
        Navigation(form, "Files").PerformClick();
        Require(LauncherForm.FileFilterFor(PathPicker.File("SNES ROMs", "sfc", "smc")) == "SNES ROMs (*.sfc;*.smc)|*.sfc;*.smc|All files (*.*)|*.*", "The file picker filter is wrong.");
        Descendants(form).OfType<Button>().Single(button => button.Name == "browse:files.rom").PerformClick();
        Require(adapter.ReadSettings(controller.Profile).Values["files.rom"].GetString() == rom && Descendants(form).OfType<TextBox>().Single(box => box.Name == "option:files.rom").Text == rom,
            "Browse did not fill in and save the chosen file.");
        Descendants(form).OfType<Button>().Single(button => button.Name == "browse:files.msu").PerformClick();   // cancelled picker: nothing changes
        Require(adapter.ReadSettings(controller.Profile).Values["files.msu"].GetString() == "", "A cancelled picker changed the setting.");
        Descendants(form).OfType<TextBox>().Single(box => box.Name == "option:files.msu").Text = folder;
        Require(adapter.ReadSettings(controller.Profile).Values["files.msu"].GetString() == "", "A path was saved while still being typed.");
        var vsync = Descendants(form).OfType<CheckBox>().Single(box => box.AccessibleName == "VSync");
        Require(vsync.GetType().Name == "OnOffSwitch" && vsync.Checked, "An On/Off choice is not a switch showing its saved value.");
        vsync.Checked = false;
        Require(adapter.ReadSettings(controller.Profile).Values["files.vsync"].GetString() == "off", "The On/Off switch did not save its choice value.");
        Require(adapter.ReadSettings(controller.Profile).Values["files.msu"].GetString() == folder, "The typed path was not saved when another setting changed.");
        Descendants(form).OfType<TextBox>().Single(box => box.Name == "option:files.msu").Text = folder + "2";
        Navigation(form, "Play").PerformClick();
        Require(adapter.ReadSettings(controller.Profile).Values["files.msu"].GetString() == folder + "2", "A typed path was not saved on leaving the page.");
        // The picture uses made-up paths so it shows no real folder names.
        controller.Commit("files.rom", OptionValue.From(@"D:\Games\Synthetic\synthetic.sfc"));
        controller.Commit("files.msu", OptionValue.From(@"D:\Games\Synthetic\msu"));
        Navigation(form, "Files").PerformClick();
        Capture(form, Path.Combine(output, "settings-paths-switches.png"));
        form.Hide();
        return new { name = "path-browse-typed-path-and-on-off-choice", passed = true };
    }

    /// <summary>0.9.1: the Play page offers Browse for what the game still needs, and Play enables once it is chosen.</summary>
    /// <summary>
    /// 0.11.0: a SIMULATED controller drives the launcher (no hardware): the prompt footer appears with the labels printed
    /// on that controller, the D-pad moves focus, the shoulders turn pages, East backs out to the sidebar, Start plays,
    /// and each moment plays its interface sound (recorded, not played).
    /// </summary>
    private static object ControllerNavigation(string root, string output)
    {
        Directory.CreateDirectory(root);
        var adapter = new ProbeAdapter(root, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"));
        var controller = new LauncherController(adapter);
        var backend = new SimulatedControllerBackend();
        using var form = new LauncherForm(controller, null, backend) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        var heard = new RecordingSounds();
        form.UseSoundOutput(heard);
        form.Show();
        Application.DoEvents();
        var clock = TimeSpan.Zero;
        IReadOnlyList<UiCommand> Tick() { clock += TimeSpan.FromMilliseconds(40); var commands = form.PollPad(clock); Application.DoEvents(); return commands; }
        void Press(PhysicalControl control, ControllerState state) { state.Buttons[(int)control] = true; Tick(); state.Buttons[(int)control] = false; Tick(); }

        Tick();
        Require(form.ControllerPrompts.Count == 0, "Prompts showed with no controller connected.");
        // 0.24.1: a plain joystick's keys show their numbers ("Button 9" was cut in two).
        var plain = new ControllerDeviceInfo("sim-plain", "Synthetic Plain Joystick", 0x1209, 0x7000, "03000000091200000070000000000000", Sdl3ControllerBackend.RawJoystickType);
        backend.Connect(plain);
        Tick();
        Require(form.ControllerPrompts.Any(prompt => prompt.Keys.SequenceEqual(new[] { "9", "10" })), "A plain joystick's page buttons are not two numbered keys.");
        Capture(form, Path.Combine(output, "controller-prompts-plain.png"));
        backend.Disconnect(plain.InstanceId);
        Tick();
        PagesAppearWhole(form);
        var pad = backend.Connect(new ControllerDeviceInfo("sim-ds", "DualSense Wireless Controller", 0x054c, 0x0ce6, "030000004c050000e60c000000016800", "PS5", "usb"));
        Tick();
        var prompts = form.ControllerPrompts;
        Require(prompts.Count >= 3 && prompts[0].Glyph == "✕" && prompts[0].Action == "Select" && prompts.Any(prompt => prompt.Glyph == "L1 R1" && prompt.Action == "Pages"),
            "The footer does not show the DualSense's own labels: " + string.Join(", ", prompts.Select(prompt => prompt.Glyph + " " + prompt.Action)));
        Require(prompts.Any(prompt => prompt.Glyph == "Options" && prompt.Action == "Play"), "A ready game does not offer Start (Options) to play.");

        Press(PhysicalControl.DpadDown, pad);
        Require(form.ActiveControl is not ComboBox { Name: "rail.language" }, "Down from the page went into the sidebar.");
        Press(PhysicalControl.DpadRight, pad);
        Require(form.ActiveControl is Button && heard.Played.Contains(UiSound.Move), "The D-pad did not focus a control with a move sound.");
        Capture(form, Path.Combine(output, "controller-prompts.png"));

        Press(PhysicalControl.RightShoulder, pad);
        Require(form.CurrentPage != "play" && heard.Played[^1] == UiSound.Page, "R1 did not turn the page with a page sound.");
        var turnedTo = form.CurrentPage;
        Press(PhysicalControl.DpadRight, pad);   // into the page
        Press(PhysicalControl.East, pad);        // back out to its sidebar link
        Require(form.ActiveControl is { AccessibleName: { } name } && form.CurrentPage == turnedTo && heard.Played[^1] == UiSound.Back, "Circle did not return focus to the sidebar.");
        Press(PhysicalControl.East, pad);        // and from the sidebar, home to Play
        Require(form.CurrentPage == "play", "Circle from the sidebar did not go back to Play.");
        Press(PhysicalControl.LeftShoulder, pad);
        Press(PhysicalControl.RightShoulder, pad);
        Require(form.CurrentPage == "play", "L1 then R1 did not come back to the same page.");

        // Held directions repeat after a pause, like a console menu.
        pad.Buttons[(int)PhysicalControl.DpadDown] = true;
        var repeats = 0;
        for (var i = 0; i < 20; i++) repeats += Tick().Count(command => command == UiCommand.Down);
        pad.Buttons[(int)PhysicalControl.DpadDown] = false; Tick();
        Require(repeats >= 4, "A held direction did not repeat (" + repeats + " moves in 800 ms).");

        var before = adapter.PlanCalls.Count;
        Press(PhysicalControl.Start, pad);
        PumpUntil(() => adapter.PlanCalls.Count == before + 1 && File.Exists(adapter.NormalReceipt), "Options (Start) did not play.");
        Require(heard.Played.Contains(UiSound.Launch), "Play did not make its launch sound.");
        PumpUntil(() => Action(form, "Play").Enabled && VisibleStatus(form, "Game closed"), "The game started from the controller did not hand back.");
        return new { name = "controller-navigation-prompts-and-sounds", passed = true, sounds = heard.Played.Select(sound => sound.ToString()).ToArray() };
    }

    /// <summary>
    /// Asked for by Final Fantasy Mystic Quest, whose Enemy HP % goes in steps of 25: one press of the D-pad or of the
    /// box's arrows moves a number by its own step, so a player with a controller can change it. Simulated controller.
    /// </summary>
    private static object NumberSteps(string root, string output)
    {
        Directory.CreateDirectory(root);
        var adapter = new ProbeAdapter(root, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"),
            new OptionDefinition("game.hp", "Game", "Enemy HP %", OptionKind.Integer, OptionValue.From(200), "In steps of 25.", Minimum: 25, Maximum: 400) { Step = 25 },
            new OptionDefinition("game.speed", "Game", "Speed", OptionKind.Integer, OptionValue.From(3), Minimum: 1, Maximum: 9));
        var controller = new LauncherController(adapter);
        var backend = new SimulatedControllerBackend();
        using var form = new LauncherForm(controller, null, backend) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        Application.DoEvents();
        var clock = TimeSpan.Zero;
        void Tick() { clock += TimeSpan.FromMilliseconds(40); form.PollPad(clock); Application.DoEvents(); }
        void Press(PhysicalControl control, ControllerState state) { state.Buttons[(int)control] = true; Tick(); state.Buttons[(int)control] = false; Tick(); }
        var pad = backend.Connect(new ControllerDeviceInfo("sim-steps", "Xbox 360 Controller", 0x045e, 0x028e, "0300fa675e0400008e02000014017801", "XBOX360", "usb"));
        Tick();
        Navigation(form, "Game").PerformClick();
        NumericUpDown Box(string id) => Descendants(form).OfType<NumericUpDown>().Single(box => box.Name == "option:" + id);
        int Saved(string id) => adapter.ReadSettings(controller.Profile).Values[id].GetInt32();

        Box("game.hp").Select();
        Press(PhysicalControl.DpadRight, pad);
        Require(Saved("game.hp") == 225, $"One press right moved a number with steps of 25 from 200 to {Saved("game.hp")}.");
        Box("game.hp").DownButton();
        Require(Saved("game.hp") == 200, $"The box's down arrow moved a number with steps of 25 from 225 to {Saved("game.hp")}.");
        for (var i = 0; i < 12; i++) { Box("game.hp").Select(); Press(PhysicalControl.DpadRight, pad); }
        Require(Saved("game.hp") == 400, $"A number with steps of 25 did not stop at its maximum of 400, but at {Saved("game.hp")}.");
        Box("game.speed").Select();
        Press(PhysicalControl.DpadRight, pad);
        Require(Saved("game.speed") == 4, $"One press right moved a number with no step from 3 to {Saved("game.speed")}.");
        return new { name = "number-steps-with-controller-and-arrows", passed = true, simulated = true };
    }

    /// <summary>0.20.4: while a game runs the launcher does not keep looking at its files; it does when the window is used and when the game ends.</summary>
    private static object QuietWhilePlaying(string root)
    {
        Directory.CreateDirectory(root);
        var adapter = new ProbeAdapter(root, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe")) { WaitFile = Path.Combine(root, "running.txt") };
        using var form = new LauncherForm(new LauncherController(adapter)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        Action(form, "Play").PerformClick();
        var id = 0;
        PumpUntil(() => File.Exists(adapter.WaitFile) && int.TryParse(File.ReadAllText(adapter.WaitFile), out id), "The synthetic game did not start.");
        using var game = Process.GetProcessById(id);
        try
        {
            var before = adapter.ReadyCalls;
            var timer = Stopwatch.StartNew();
            PumpUntil(() => timer.Elapsed > TimeSpan.FromSeconds(1.7), "");
            Require(adapter.ReadyCalls == before && !Action(form, "Play").Enabled, $"The game's files were looked at {adapter.ReadyCalls - before} times while it ran.");
        }
        finally { game.Kill(); }
        PumpUntil(() => Action(form, "Play").Enabled && VisibleStatus(form, "The game closed"), "The launcher did not notice that the game ended.");
        return new { name = "quiet-while-a-game-runs", passed = true };
    }

    /// <summary>0.18.0: the Credits page shows every name whole, opens its links, and scrolls with a controller and the keyboard.</summary>
    private static object CreditsPage(string root, string output)
    {
        Directory.CreateDirectory(root);
        var engine = Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe");
        using (var without = new LauncherForm(new LauncherController(new ProbeAdapter(Path.Combine(root, "without"), engine)), null, new SimulatedControllerBackend()))
            Require(!Descendants(without).OfType<Button>().Any(button => button.AccessibleName == "Credits"), "A game without credits got a Credits page.");
        var adapter = new CreditsProbeAdapter(Path.Combine(root, "with"), engine);
        var backend = new SimulatedControllerBackend();
        var opened = new List<Uri>();
        using var form = new LauncherForm(new LauncherController(adapter), null, backend)
            { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), OpenWebPage = opened.Add };
        form.UseSoundOutput(new RecordingSounds());
        form.Show();
        Navigation(form, "Credits").PerformClick();
        Application.DoEvents();
        var labels = Descendants(form).OfType<Label>().ToList();
        foreach (var group in adapter.Credits.Groups)
            foreach (var text in group.Entries.SelectMany(entry => new[] { entry.Name, entry.Role }).Append(group.Title).Append(group.Note).OfType<string>())
            {
                var shown = labels.Where(label => label.Text == text).ToList();
                Require(shown.Count > 0, "The Credits page does not show: " + text);
                Require(shown.All(label => TextRenderer.MeasureText(text, label.Font, new Size(label.Width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height <= label.Height + 2), "Cut off on the Credits page: " + text);
            }
        Require(VisibleStatus(form, adapter.Credits.Intro) && VisibleStatus(form, "Thank you."), "The Credits page lacks its intro or closing line.");
        Capture(form, Path.Combine(output, "credits-page.png"));
        Action(form, "Their website").PerformClick();
        Require(opened.SequenceEqual(new[] { adapter.Credits.Links[0].Address }), "The credits link did not open its page.");

        var scroller = (ScrollableControl)labels.Single(label => label.Name == "credits.intro").Parent!;
        int Offset() => -scroller.AutoScrollPosition.Y;
        SendKey(form, Keys.PageDown);
        Require(Offset() > 0, "Page Down did not scroll the credits.");
        SendKey(form, Keys.Home);
        Require(Offset() == 0, "Home did not return to the top of the credits.");
        var clock = TimeSpan.Zero;
        void Tick() { clock += TimeSpan.FromMilliseconds(40); form.PollPad(clock); Application.DoEvents(); }
        void Press(PhysicalControl control, ControllerState state) { state.Buttons[(int)control] = true; Tick(); state.Buttons[(int)control] = false; Tick(); }
        var pad = backend.Connect(new ControllerDeviceInfo("sim-ds", "DualSense Wireless Controller", 0x054c, 0x0ce6, "030000004c050000e60c000000016800", "PS5", "usb"));
        Tick();
        Press(PhysicalControl.DpadRight, pad);   // from the sidebar into the page
        var steps = 0;
        for (var last = -1; last != Offset() && steps < 60; steps++) { last = Offset(); Press(PhysicalControl.DpadDown, pad); }
        Require(Offset() + scroller.ClientSize.Height >= scroller.DisplayRectangle.Height - 2, "The D-pad did not reach the end of the credits.");
        var closing = labels.Single(label => label.Name == "credits.closing");
        Require(closing.Bottom <= scroller.ClientSize.Height, $"The last line of the credits is cut off at the end: it ends at {closing.Bottom} of {scroller.ClientSize.Height}; scrolled {Offset()} of {scroller.DisplayRectangle.Height}, range {scroller.VerticalScroll.Maximum}, page {scroller.VerticalScroll.LargeChange}, steps {steps}.");
        Capture(form, Path.Combine(output, "credits-page-end.png"));
        for (var i = 0; i < 60 && Offset() > 0; i++) Press(PhysicalControl.DpadUp, pad);
        Require(Offset() == 0, "The D-pad did not return to the top of the credits.");
        return new { name = "credits-page-names-links-and-scrolling", passed = true, dpadSteps = steps };
    }

    private sealed class RecordingSounds : IUiSoundOutput
    {
        public List<UiSound> Played { get; } = new();
        public void Play(UiSound sound, UiSoundClip clip) { if (clip.Samples.Length > 0) Played.Add(sound); }
        public void Dispose() { }
    }

    /// <summary>0.21.0: a long check runs by itself, shows its progress, and the page follows its result. A smoke render starts none and stays off every screen.</summary>
    private static object BackgroundChecks(string root, string output)
    {
        var adapter = new CheckAdapter(root);
        var controller = new LauncherController(adapter);
        using (var form = new LauncherForm(controller, null, new SimulatedControllerBackend()) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) })
        {
            form.Show();
            void Until(Func<bool> done, string what) { for (var n = 0; n < 400 && !done(); n++) { Application.DoEvents(); Thread.Sleep(5); } Require(done(), what); }
            Application.DoEvents();
            Require(adapter.Runs == 0 && VisibleStatus(form, "Choose your disc."), "A check ran with nothing to check.");
            controller.Commit("disc", OptionValue.From("a.cue"));
            form.Navigate("play");
            Until(() => VisibleStatus(form, "Checking your disc… 40%"), "The Play page does not show how far the check is.");
            Require(!Action(form, "Play").Enabled, "Play is on before the check ends.");
            Capture(form, Path.Combine(output, "check-running.png"));
            form.Navigate("section:Game");
            controller.Commit("disc", OptionValue.From("b.cue"));
            form.Navigate("section:Game");
            Until(() => adapter.Runs == 2, "Another file did not start the check over.");
            adapter.Go.Release();
            Until(() => Descendants(form).Any(control => control.Visible && control.Text == "Checked: it is the right one."), "The settings page does not follow the result.");
            form.Navigate("play");
            Require(Action(form, "Play").Enabled && VisibleStatus(form, "Your disc is right.") && adapter.Runs == 2, "The Play page does not follow the result.");
        }
        controller.Commit("disc", OptionValue.From("c.cue"));
        using (var form = new LauncherForm(controller, null, new SimulatedControllerBackend()))
        {
            var seen = new List<Rectangle>();
            form.VisibleChanged += (_, _) => { if (form.Visible) seen.Add(form.Bounds); };
            form.Move += (_, _) => { if (form.Visible) seen.Add(form.Bounds); };
            form.RenderSmokeTest(Path.Combine(output, "check-smoke"));
            Require(seen.Count > 0 && seen.All(bounds => Screen.AllScreens.All(screen => !screen.Bounds.IntersectsWith(bounds))), "The smoke render was on a screen.");
            Require(adapter.Runs == 2, "The smoke render started a check.");
        }
        return new { name = "background-check-and-unseen-smoke-render", passed = true };
    }

    /// <summary>0.19.0: settings the game rules out are greyed with their reason, at once, and keep their values.</summary>
    private static object ConflictingOptions(string root, string output)
    {
        var adapter = new ConflictsAdapter(root);
        var controller = new LauncherController(adapter);
        var backend = new SimulatedControllerBackend();
        using var form = new LauncherForm(controller, null, backend)
            { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Width = 1100, Height = 760 };
        form.UseSoundOutput(new RecordingSounds());
        form.Show();
        T Find<T>(string name) where T : Control => Descendants(form).OfType<T>().Single(control => control.Name == name);
        AvailabilityNote Note(string id) => Find<AvailabilityNote>("option-note:" + id);
        string Saved(string id) => controller.Snapshot.Values[id].GetRawText();

        Navigation(form, "RetroAchievements").PerformClick();
        Require(Find<Label>("section-intro").Text == "Achievements need the original script.", "The RetroAchievements page lacks its intro.");
        Navigation(form, "Mods").PerformClick();
        Application.DoEvents();
        var asked = adapter.Asked;
        var script = Find<ComboBox>("option:script");
        Require(script.Enabled && script.GetItemText(script.Items[1]) == "Definitive script (needs its .ips file)" && !Note("script").Visible, "The choice without its file does not say why.");
        script.SelectedIndex = 1;
        Require(script.SelectedIndex == 0 && Saved("script") == "\"original\"" && VisibleStatus(form, "needs its .ips file") && adapter.Asked == asked, "A ruled-out choice could be picked.");
        script.Focus();
        SendKeyTo(script, Keys.Down);
        Require(script.SelectedIndex == 2 && Saved("script") == "\"short\"" && adapter.Asked == asked + 1, "The Down key did not pass over the ruled-out choice, or the game was asked more than once.");
        SendKeyTo(script, Keys.Up);
        Require(script.SelectedIndex == 0, "The Up key did not pass back over it.");
        Find<CheckBox>("option:mod.dash").Checked = true;
        var partial = Note("mod.file");
        Require(partial.Text == ConflictsAdapter.FileNote && partial.Visible && !partial.TabStop && partial.Height + partial.Margin.Vertical >= partial.HeightFor(partial.Width + partial.Margin.Horizontal)
            && Find<Control>("option:mod.file").Enabled && Find<Button>("browse:mod.file").Enabled && Find<Control>("option:mod.file").AccessibleDescription!.StartsWith(ConflictsAdapter.FileNote, StringComparison.Ordinal), "A note is not shown under a Browse row that stays usable.");
        partial.Parent!.Parent!.Select();
        ((ScrollableControl)partial.Parent.Parent).ScrollControlIntoView(partial.Parent);
        Capture(form, Path.Combine(output, "conflicts-note.png"));
        Find<CheckBox>("option:mod.dash").Checked = false;
        Require(!partial.Visible, "The note stayed after its cause went away.");
        Require(Find<Control>("option:mod.font").Enabled, "An option is greyed out with nothing ruling it out.");

        Navigation(form, "Language").PerformClick();
        Application.DoEvents();
        Require(Find<Label>("section-intro").Text == "Some mods only work in English.", "The Language page lacks its intro.");
        var names = Find<CheckBox>("option:lang.names");
        Require(names.Enabled && !Note("lang.names").Visible, "Greyed out too early.");
        asked = adapter.Asked;
        Find<ComboBox>("option:language").SelectedIndex = 1;
        Require(adapter.Asked == asked + 1 && !names.Enabled && names.Checked && Note("lang.names").Visible && Note("lang.names").Text == ConflictsAdapter.FontReason, "Choosing German did not grey out the option at once, with its reason.");
        Require(names.AccessibleDescription!.Contains(ConflictsAdapter.FontReason) && Note("lang.names").AccessibleName == "Original names is not available. " + ConflictsAdapter.FontReason, "The reason is not there for screen readers.");
        Require(VisibleStatus(form, "German (chosen)") && !VisibleStatus(form, "English (chosen)"), "The Language page still marks the old language as chosen.");
        Capture(form, Path.Combine(output, "conflicts-language.png"));

        controller.Commit("script", OptionValue.From("definitive"));
        Navigation(form, "Mods").PerformClick();
        Application.DoEvents();
        var before = File.ReadAllText(Directory.GetFiles(root, "settings.json", SearchOption.AllDirectories).Single());
        foreach (var id in new[] { "mod.font", "mod.speed", "mod.file", "mod.key", "mod.name" })
        {
            var note = Note(id);
            Require(!Find<Control>("option:" + id).Enabled && note.Visible && note.Height + note.Margin.Vertical >= note.HeightFor(note.Width + note.Margin.Horizontal) && note.Bottom <= note.Parent!.ClientSize.Height, id + " is not greyed out with its whole reason.");
        }
        Require(!Find<Button>("browse:mod.file").Enabled && Find<Control>("option:mod.dash").Enabled, "Browse stayed on, or an unrelated option went off.");
        script = Find<ComboBox>("option:script");
        Require(script.SelectedIndex == 1 && script.Enabled && Note("script").Text == "Definitive script: needs its .ips file", "A ruled-out current choice is not kept and explained.");
        Capture(form, Path.Combine(output, "conflicts-mods.png"));

        var clock = TimeSpan.Zero;
        void Tick() { clock += TimeSpan.FromMilliseconds(40); form.PollPad(clock); Application.DoEvents(); }
        var pad = backend.Connect(new ControllerDeviceInfo("sim-ds", "DualSense Wireless Controller", 0x054c, 0x0ce6, "030000004c050000e60c000000016800", "PS5", "usb"));
        void Press(PhysicalControl control) { pad.Buttons[(int)control] = true; Tick(); pad.Buttons[(int)control] = false; Tick(); }
        Tick();
        script.Focus();
        for (var i = 0; i < 12 && !Note("mod.name").Focused; i++) Press(PhysicalControl.DpadDown);
        var last = Note("mod.name");
        Require(form.ActiveControl == last && last.Parent!.Bottom <= last.Parent.Parent!.ClientSize.Height, $"The controller cannot reach the last reason: on {form.ActiveControl?.Name}, row {last.Parent.Top}-{last.Parent.Bottom}, note {last.Top}-{last.Bottom}, page {last.Parent.Parent!.ClientSize.Height}");
        Press(PhysicalControl.South);
        Require(File.ReadAllText(Directory.GetFiles(root, "settings.json", SearchOption.AllDirectories).Single()) == before, "A stored value changed.");
        Capture(form, Path.Combine(output, "conflicts-mods-end.png"));

        adapter.Fails = true;
        Navigation(form, "Mods").PerformClick();
        Application.DoEvents();
        Require(Find<Control>("option:mod.font").Enabled && VisibleStatus(form, "synthetic disk error"), "A failing check broke the page or was not reported.");
        form.Hide();
        return new { name = "conflicting-options-greyed-with-reasons", passed = true };
    }

    private static void SendKeyTo(Control control, Keys key)
    {
        typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(control, [new KeyEventArgs(key)]);
        Application.DoEvents();
    }

    private static object PlayPageChoices(string root, string output)
    {
        Directory.CreateDirectory(root);
        var rom = Path.Combine(root, "synthetic.sfc");
        File.WriteAllBytes(rom, new byte[1024]);
        var adapter = new ChoosingProbeAdapter(root, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"),
            OptionDefinition.FilePath("files.rom", "Files", "Game ROM", "", PathPicker.File("SNES ROMs", "sfc"), "The ROM the game reads."),
            new OptionDefinition("files.language", "Files", "Language", OptionKind.Text, OptionValue.From(""), "Which language to play in."));
        var controller = new LauncherController(adapter);
        using var form = new LauncherForm(controller) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        Require(!Action(form, "Play").Enabled, "Play was enabled before the ROM was chosen.");
        Require(Descendants(form).OfType<Button>().Any(button => button.Name == "play.browse:files.rom" && button.Text == "Browse…"), "The Play page does not offer Browse for the ROM.");
        Require(Descendants(form).OfType<Button>().Any(button => button.Name == "play.open:files.language" && button.Text == "Open Files"), "A non-path choice does not lead to its page.");
        Capture(form, Path.Combine(output, "play-choose.png"));
        form.PickPath = _ => null;
        Descendants(form).OfType<Button>().Single(button => button.Name == "play.browse:files.rom").PerformClick();
        Require(adapter.ApplyCalls == 0, "A cancelled picker on the Play page saved something.");
        form.PickPath = kind => kind == "option:files.rom" ? rom : null;
        Descendants(form).OfType<Button>().Single(button => button.Name == "play.browse:files.rom").PerformClick();
        PumpUntil(() => !Descendants(form).OfType<Control>().Any(control => control.Name == "play.choose:files.rom"), "The ROM choice did not leave the Play page once chosen.");
        Require(adapter.ReadSettings(controller.Profile).Values["files.rom"].GetString() == rom && Action(form, "Play").Enabled, "Choosing the ROM on the Play page did not save it and enable Play.");
        form.Hide();
        return new { name = "play-page-browse", passed = true };
    }

    /// <summary>A game with many pages (Breath of Fire has 14): at the default window size every sidebar link stays clear
    /// of the version and update button at the foot, and the list scrolls to its last link.</summary>
    private static object ManyPages(string root, string output)
    {
        Directory.CreateDirectory(root);
        var names = new[] { "Display", "Audio", "Keyboard", "Hotkeys", "Save states", "Gameplay", "Enhancements", "Video filters", "Cheats", "Accessibility", "Network", "Advanced" };
        var adapter = new UpdatableProbeAdapter(Path.Combine(root, "settings"), Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"),
            new UpdateSource("owner", "probe", new Dictionary<string, string> { ["linux-x64"] = "probe-{version}-linux-x64.zip" }, "Probe.Companion.exe") { FeedOverride = new Uri(Path.Combine(root, "feed.json")) },
            Path.Combine(root, "update-data"), Path.Combine(root, "install"),
            names.Select((name, index) => new OptionDefinition("page" + index + ".flag", name, name + " switch", OptionKind.Boolean, OptionValue.From(false), "Synthetic.")).ToArray());
        File.WriteAllText(Path.Combine(root, "feed.json"), "[]");
        using var form = new LauncherForm(new LauncherController(adapter)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        Application.DoEvents();
        var links = Descendants(form).OfType<RailButton>().ToList();
        var foot = Descendants(form).Single(control => control.Name == "rail.footer");
        var viewport = Descendants(form).Single(control => control.Name == "rail.pages");
        var footTop = foot.RectangleToScreen(foot.ClientRectangle).Top;
        var view = viewport.RectangleToScreen(viewport.ClientRectangle);
        Require(links.Count >= 14, "The probe does not have 14 pages.");
        Require(view.Bottom <= footTop, "The page list runs under the sidebar foot.");
        Require(!Descendants(viewport).OfType<ScrollableControl>().Any(control => control.AutoScroll), "The sidebar uses system scrollbars.");
        Require(links.All(link => link.Height >= 32), "Sidebar links were squeezed below a comfortable height.");
        Capture(form, Path.Combine(output, "many-pages-top.png"));
        foreach (var link in links)
        {
            link.Focus();
            Application.DoEvents();
            var box = link.RectangleToScreen(link.ClientRectangle);
            Require(box.Top >= view.Top && box.Bottom <= view.Bottom && box.Bottom <= footTop, $"The \"{link.Text}\" link is not fully shown when it has focus.");
        }
        // The default size depends on the screen (CI's is smaller): the thumb shows exactly when the list outgrows its space.
        var list = links[0].Parent!;
        Require(Descendants(form).Single(control => control.Name == "rail.scroll").Visible == (list.Height > viewport.ClientSize.Height),
            "The scroll thumb does not match whether the links overflow.");
        // A short window: the list scrolls (a thumb, never system bars), and the focused link is always fully shown.
        form.Height = 560;
        Application.DoEvents();
        view = viewport.RectangleToScreen(viewport.ClientRectangle);
        footTop = foot.RectangleToScreen(foot.ClientRectangle).Top;
        Require(Descendants(form).Single(control => control.Name == "rail.scroll").Visible, "A list too long for the window shows no scroll thumb.");
        foreach (var link in links)
        {
            link.Focus();
            Application.DoEvents();
            var box = link.RectangleToScreen(link.ClientRectangle);
            Require(box.Top >= view.Top && box.Bottom <= view.Bottom && box.Bottom <= footTop, $"In a short window the \"{link.Text}\" link is not fully shown when it has focus.");
        }
        Capture(form, Path.Combine(output, "many-pages-short.png"));
        Navigation(form, "Play").PerformClick();
        Application.DoEvents();
        var play = links[0].RectangleToScreen(links[0].ClientRectangle);
        Require(play.Top >= view.Top, "Going to Play did not bring its link back into view.");
        Capture(form, Path.Combine(output, "many-pages.png"));
        form.Hide();
        return new { name = "many-pages", passed = true };
    }

    /// <summary>0.15.0: a section's intro, tools placed within it, cards that fit their text, and tools that report results.</summary>
    private static object SectionToolsPage(string root, string output)
    {
        Directory.CreateDirectory(root);
        var adapter = new SectionToolsAdapter(root);
        using var form = new LauncherForm(new LauncherController(adapter)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Width = 1100, Height = 900 };
        form.Show();
        Application.DoEvents();
        Navigation(form, "Tools").PerformClick();
        Application.DoEvents();
        Require(Descendants(form).Any(control => control.Name == "tool:loose") && !Descendants(form).Any(control => control.Name is "tool:install" or "tool:test"),
            "The Tools page should list only the tools that are not placed in a section.");
        Navigation(form, "Multiworld").PerformClick();
        Application.DoEvents();
        var shown = Descendants(form).Where(control => control.Parent?.Name == "page" || control.Parent is FlowLayoutPanel).Select(control => control.Name).Where(name => name.Length > 0).ToList();
        int At(string name) { var index = shown.IndexOf(name); Require(index >= 0, $"\"{name}\" is not on the Multiworld page."); return index; }
        Require(At("section-intro") < At("tool:install") && At("tool:install") < At("tool:long"), "The intro and the top tools do not come first, in order.");
        var intro = Descendants(form).OfType<Label>().Single(label => label.Name == "section-intro");
        Require(intro.Text.StartsWith("1. Install", StringComparison.Ordinal) && intro.Text.Contains('\n'), "The section intro lost its text or line breaks.");
        var testCard = Descendants(form).Single(control => control.Name == "tool:test");
        Control hostRow = Descendants(form).Single(control => control.Name == "option:mw.host");
        while (hostRow.Parent is { } up && up != testCard.Parent) hostRow = up;
        var rows = testCard.Parent!.Controls.Cast<Control>().ToList();
        Require(rows.IndexOf(testCard) == rows.IndexOf(hostRow) + 1, "\"Test the connection\" is not right after the Server option.");
        var longCard = Descendants(form).Single(control => control.Name == "tool:long");
        var longText = Descendants(longCard).OfType<Label>().Single(label => label.Text.StartsWith("This tool", StringComparison.Ordinal));
        Require(longCard.Height >= 92 && longText.Bottom <= longCard.ClientSize.Height - 4 && longCard.Height > Descendants(form).Single(control => control.Name == "tool:install").Height,
            "The tool card with a long description does not grow to fit it.");
        Descendants(form).OfType<Button>().Single(button => button.Name == "tool-run:install").PerformClick();
        PumpUntil(() => VisibleStatus(form, "Installed to"), "The install tool's own result is not shown.");
        var installed = Descendants(form).OfType<Label>().Single(label => label.Name == "tool-result:install");
        Require(installed.Visible && installed.Text == "Installed to " + adapter.InstallTarget && !VisibleStatus(form, "finished."), "The result is not on the tool's card (or \"finished.\" replaced it).");
        Descendants(form).OfType<Button>().Single(button => button.Name == "tool-run:test").PerformClick();
        PumpUntil(() => VisibleStatus(form, "wrong password"), "A failed result is not shown.");
        var failed = Descendants(form).OfType<Label>().Single(label => label.Name == "tool-result:test");
        Require(failed.Visible && failed.ForeColor != installed.ForeColor && Descendants(form).OfType<Label>().Single(label => label.Name == "tool-result:install").Visible,
            "A failure is not shown as one, or the earlier result was lost.");
        foreach (var card in Descendants(form).Where(control => control.Name.StartsWith("tool:", StringComparison.Ordinal)))
            foreach (var label in Descendants(card).OfType<Label>().Where(label => label.Visible))
                Require(label.Bottom <= card.ClientSize.Height - card.Padding.Bottom + 2 && label.Right <= card.ClientSize.Width, $"\"{label.Text[..Math.Min(30, label.Text.Length)]}\" is cut off on {card.Name}.");
        Capture(form, Path.Combine(output, "section-tools.png"));
        Navigation(form, "Tools").PerformClick();
        Descendants(form).OfType<Button>().Single(button => button.Name == "tool-run:loose").PerformClick();
        PumpUntil(() => VisibleStatus(form, "Loose tool finished."), "A tool without a result no longer says it finished.");
        form.Hide();
        return new { name = "section-tools", passed = true };
    }

    /// <summary>0.30.0: a tool that reports its progress takes long, so its card gets a Stop button.</summary>
    private static object LongTool(string root, string output)
    {
        Directory.CreateDirectory(root);
        var adapter = new SectionToolsAdapter(root);
        using var form = new LauncherForm(new LauncherController(adapter)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Width = 1100, Height = 700 };
        form.Show();
        Application.DoEvents();
        void Go(string page) { Navigation(form, page).PerformClick(); Application.DoEvents(); }
        Button Find(string name) => Descendants(form).OfType<Button>().Single(button => button.Name == name);
        Go("Tools");
        Require(!Find("tool-stop:make").Visible, "There is a Stop button while nothing runs.");
        Find("tool-run:make").Focus();
        Find("tool-run:make").PerformClick();
        Application.DoEvents();
        Require(!Find("tool-stop:make").Visible && !Find("tool-run:loose").Enabled, "A second tool can be opened, or a tool that says nothing about its progress has a Stop button.");
        adapter.Report.SetResult();
        PumpUntil(() => Find("tool-stop:make").Visible, "A tool that reports its progress cannot be stopped.");
        Require(!Find("tool-run:make").Enabled && !Find("tool-stop:loose").Visible, "Not only the tool at work has the Stop button.");
        Require(form.ActiveControl == Find("tool-stop:make"), "A controller that was on Open is not on Stop now.");
        Application.DoEvents();
        var card = Descendants(form).Single(control => control.Name == "tool:make");
        var stop = Find("tool-stop:make");
        var place = card.RectangleToClient(stop.RectangleToScreen(stop.ClientRectangle));
        Require(place.Top >= 0 && place.Left >= 0 && place.Bottom <= card.ClientSize.Height && place.Right <= card.ClientSize.Width, $"The Stop button is cut off on its card: {place} in {card.ClientSize}.");
        Capture(form, Path.Combine(output, "tool-stop.png"));
        Go("Multiworld");
        Go("Tools");
        Require(Find("tool-stop:make") is { Visible: true, Enabled: true }, "The Stop button is gone after looking at another page.");
        Find("tool-stop:make").PerformClick();
        Require(adapter.Stopped && !Find("tool-stop:make").Enabled && Find("tool-stop:make").Text == "Stopping…", "Stop does not stop the tool, or does not say so.");
        adapter.End.SetResult();
        PumpUntil(() => VisibleStatus(form, "was cancelled."), "The launcher does not say that the tool was stopped.");
        Require(!Find("tool-stop:make").Visible && Find("tool-run:make").Enabled && Find("tool-run:loose").Enabled, "The tool cannot be started again.");
        form.Hide();
        return new { name = "long-tool", passed = true };
    }

    /// <summary>0.13.0: the Jukebox page plays the synthetic engine's tone stream (no music, no SDL: a test output).</summary>
    private static object JukeboxPage(string root, string output)
    {
        Directory.CreateDirectory(root);
        var engine = Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe");
        var adapter = new JukeboxProbeAdapter(root, engine);
        var sound = new TestPcmOutput();
        var enginesBefore = System.Diagnostics.Process.GetProcessesByName("SampleEngine").Length;
        using (var form = new LauncherForm(new LauncherController(adapter)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) })
        {
            form.UseMusicOutput(sound);
            form.Show();
            Application.DoEvents();
            Navigation(form, "Jukebox").PerformClick();
            Application.DoEvents();
            var deck = Descendants(form).OfType<JukeboxDeck>().Single();
            Require(deck.Title == "Nothing playing", "The jukebox does not start idle.");
            var rows = Descendants(form).OfType<Button>().Where(button => button.Name.StartsWith("jukebox.track:", StringComparison.Ordinal)).ToList();
            Require(rows.Count == 4 && rows[1].Text.Contains("Town at dusk"), "The track list does not show the adapter's tracks.");
            Require(rows.All(row => row.Width > 600), "Track rows do not fill the page width.");
            rows[1].PerformClick();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 1500) { Application.DoEvents(); Thread.Sleep(15); }
            Require(form.Jukebox?.State == JukeboxState.Playing && form.Jukebox.Current?.Number == 2, $"Clicking a track did not play it ({form.Jukebox?.State}, {form.Jukebox?.Current?.Number}, {form.Jukebox?.Problem}).");
            Require(sound.Total > 32000 * 4 / 2, "The page did not stream the game's sound.");
            Require(deck.Title == "Town at dusk" && deck.Detail.StartsWith("Track 2 · 0:0", StringComparison.Ordinal), "Now playing does not show the track and its time: " + deck.Detail);
            Require(Descendants(form).Single(control => control.Name == "jukebox.play").Text == "Stop", "The Play button does not offer Stop while music plays.");
            Require(rows[1].BackColor != rows[0].BackColor, "The playing track is not marked in the list.");
            Capture(form, Path.Combine(output, "jukebox-playing.png"));
            ((Button)Descendants(form).Single(control => control.Name == "jukebox.play")).PerformClick();
            Application.DoEvents();
            Require(form.Jukebox!.State == JukeboxState.Stopped && sound.Queued == 0, "Stop did not stop the music.");
            Require(Descendants(form).Single(control => control.Name == "jukebox.play").Text == "Play", "Stop did not turn the button back to Play.");
            var mode = (ComboBox)Descendants(form).Single(control => control.Name == "jukebox.mode");
            mode.SelectedIndex = 3;
            Require(form.Jukebox.Mode == JukeboxMode.Shuffle, "The play order choice does not reach the player.");
            ((Button)Descendants(form).Single(control => control.Name == "jukebox.play")).PerformClick();
            clock.Restart();
            while (clock.ElapsedMilliseconds < 600) { Application.DoEvents(); Thread.Sleep(15); }
            Require(form.Jukebox.State == JukeboxState.Playing, "Play did not start the shuffle.");
            form.Close();
        }
        var settle = System.Diagnostics.Stopwatch.StartNew();
        while (settle.ElapsedMilliseconds < 1500) { Application.DoEvents(); Thread.Sleep(15); }
        Require(System.Diagnostics.Process.GetProcessesByName("SampleEngine").Length <= enginesBefore, "Closing the launcher left the jukebox's game process running.");

        var unready = new JukeboxProbeAdapter(Path.Combine(root, "unready"), null);
        using (var form = new LauncherForm(new LauncherController(unready)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) })
        {
            form.UseMusicOutput(new TestPcmOutput());
            form.Show();
            Application.DoEvents();
            Navigation(form, "Jukebox").PerformClick();
            Application.DoEvents();
            Require(VisibleStatus(form, "Choose the game file to hear its music."), "An unready jukebox does not say why.");
            Require(!Descendants(form).OfType<JukeboxDeck>().Any(), "An unready jukebox still shows a player.");
            form.Hide();
        }
        return new { name = "jukebox-page", passed = true };
    }

    /// <summary>0.12.0: press-a-key options. Single keys (a player's controls) and chords (hotkeys), Escape cancels,
    /// Delete clears, and two keys on one page bound alike are flagged until one changes.</summary>
    private static object KeyBindings(string root, string output)
    {
        Directory.CreateDirectory(root);
        var adapter = new ProbeAdapter(root, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"),
            OptionDefinition.KeyBinding("keys.a", "Keyboard", "A button", "X", "Confirm and talk."),
            OptionDefinition.KeyBinding("keys.b", "Keyboard", "B button", "Z", "Cancel and run."),
            OptionDefinition.KeyBinding("keys.select", "Keyboard", "Select", "Right Shift", "Opens the map."),
            OptionDefinition.KeyBinding("hotkeys.turbo", "Keyboard", "Turbo", "Tab", "Hold to fast-forward.", chords: true),
            OptionDefinition.KeyBinding("hotkeys.save1", "Keyboard", "Save state 1", "shift+f1", "Saves to slot 1.", chords: true));
        var controller = new LauncherController(adapter);
        using var form = new LauncherForm(controller) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Size = new Size(1120, 900) };
        form.Show();
        Navigation(form, "Keyboard").PerformClick();
        Application.DoEvents();
        KeyCaptureBox Box(string id) => Descendants(form).OfType<KeyCaptureBox>().Single(box => box.Name == "option:" + id);
        string Saved(string id) => (adapter.ReadSettings(controller.Profile).Values.TryGetValue(id, out var saved) ? saved : controller.Snapshot.Values[id]).GetString()!;
        Label Conflict(string id) => Descendants(form).OfType<Label>().Single(label => label.Name == "option-conflict:" + id);
        void Press(Control control, Keys key, bool up = false)
        {
            var method = typeof(Control).GetMethod(up ? "OnKeyUp" : "OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            method.Invoke(control, [new KeyEventArgs(key)]);
            Application.DoEvents();
        }
        Require(Box("keys.select").Text == "Right Shift" && Box("hotkeys.save1").Text == "Shift+F1" && Box("hotkeys.save1").Value == "Shift+F1",
            "Key options do not show their keys readably.");
        Require(!Conflict("keys.a").Visible, "A key with no clash was flagged.");

        var a = Box("keys.a");
        a.Focus();
        Press(a, Keys.Enter);
        Require(a.Capturing && a.Text == "Press a key…", "Enter did not start listening.");
        Press(a, Keys.Escape);
        Require(!a.Capturing && Saved("keys.a") == "X", "Escape did not cancel.");
        a.Begin();
        Press(a, Keys.Z);
        Require(Saved("keys.a") == "Z" && a.Text == "Z", "A pressed key was not saved.");
        Require(Conflict("keys.a").Visible && Conflict("keys.a").Text == "Also used by B button." && Conflict("keys.b").Text == "Also used by A button." && a.Clashes,
            "Two buttons on one key were not flagged.");
        Capture(form, Path.Combine(output, "key-bindings.png"));
        a.Begin();
        Press(a, Keys.RShiftKey);
        Require(Saved("keys.a") == "Right Shift", "A single-key option did not take a modifier key on its own.");
        Require(Conflict("keys.select").Text == "Also used by A button." && !Conflict("keys.b").Visible, "Conflicts did not follow the change.");
        a.Begin();
        Press(a, Keys.Back);
        Require(Saved("keys.a") == "Backspace", "Backspace could not be bound (it is a real game key).");
        Press(a, Keys.Delete);
        Require(Saved("keys.a") == "None" && a.Text == "None", "Delete did not clear the key when not listening.");

        var save = Box("hotkeys.save1");
        save.Begin();
        Press(save, Keys.ShiftKey | Keys.Shift);
        Require(save.Capturing, "A hotkey bound a modifier while it was still held.");
        Press(save, Keys.F2 | Keys.Shift);
        Require(Saved("hotkeys.save1") == "Shift+F2", "A chord was not saved as Shift+F2.");
        save.Begin();
        Press(save, Keys.ControlKey | Keys.Control);
        Press(save, Keys.ControlKey, up: true);
        Require(Saved("hotkeys.save1") == "Left Ctrl", "A modifier pressed and released alone did not bind itself.");
        var turbo = Box("hotkeys.turbo");
        turbo.Begin();
        Press(turbo, Keys.Tab);
        Require(Saved("hotkeys.turbo") == "Tab" && !turbo.Capturing, "Tab could not be bound.");
        // The numpad shares its key codes with the keys beside it: Enter always, the rest while Num Lock is off.
        string Typed(Keys key, bool extended)
        {
            a.Begin();
            SendMessage(a.Handle, 0x0100, (nint)key, 1 | (extended ? 1 << 24 : 0));   // WM_KEYDOWN, as Windows sends it
            Application.DoEvents();
            return Saved("keys.a");
        }
        Require(Typed(Keys.Return, true) == "Keypad Enter" && Typed(Keys.Return, false) == "Return", "The two Enter keys are not told apart: got " + Saved("keys.a") + ".");
        Require(Typed(Keys.Left, false) == "Keypad 4" && Typed(Keys.Left, true) == "Left", "Numpad 4 without Num Lock is not told apart from Left.");
        Require(Typed(Keys.Clear, false) == "Keypad 5" && Typed(Keys.Delete, false) == "Keypad ." && Typed(Keys.Delete, true) == "Delete" && Typed(Keys.NumPad4, false) == "Keypad 4",
            "A numpad key was saved as another key.");
        form.Hide();
        return new { name = "key-bindings", passed = true };
    }

    /// <summary>Before the first release: the Updates page exists, the sidebar button checks, and says so plainly.</summary>
    private static object NoReleasesYet(string root, string output)
    {
        Directory.CreateDirectory(root);
        var feed = Path.Combine(root, "feed.json");
        File.WriteAllText(feed, "[]");
        // Only another platform is declared, as in a project that has not published this one yet.
        var source = new UpdateSource("owner", "probe", new Dictionary<string, string> { ["linux-x64"] = "probe-{version}-linux-x64.zip" }, "Probe.Companion.exe") { FeedOverride = new Uri(feed) };
        var adapter = new UpdatableProbeAdapter(Path.Combine(root, "settings"), Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"),
            source, Path.Combine(root, "updates"), Path.Combine(root, "install"));
        var platform = UpdatePlatform.Current ?? throw new InvalidOperationException("Unsupported test platform.");
        using var service = new UpdateService(adapter, null, platform);
        using var form = new LauncherForm(new LauncherController(adapter), service) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        Require(Descendants(form).OfType<Label>().Any(label => label.Name == "launcher.version" && label.Text == "Version 1.0.0"), "The sidebar does not show the game version.");
        Require(LauncherForm.WithoutBuildMetadata("0.1.0+3f2c9e1ab") == "0.1.0" && LauncherForm.WithoutBuildMetadata(" 2.0.0-beta.1 ") == "2.0.0-beta.1", "A version still shows the commit the SDK appends.");
        Navigation(form, "Check for updates").PerformClick();
        PumpUntil(() => Descendants(form).OfType<Label>().Any(label => label.Name == "update.summary" && label.Text == "No releases published yet."), "Checking before the first release did not say so.");
        Require(Descendants(form).OfType<Label>().Any(label => label.Name == "update.version" && label.Text == "This version: 1.0.0"), "The Updates page does not show this version.");
        Capture(form, Path.Combine(output, "updates-no-releases.png"));
        File.WriteAllText(feed, JsonSerializer.Serialize(new[] { new Dictionary<string, object> { ["tag_name"] = "v1.0.0", ["name"] = "Probe 1.0.0", ["draft"] = false, ["prerelease"] = false, ["body"] = "", ["assets"] = Array.Empty<object>() } }));
        Action(form, "Check again").PerformClick();
        PumpUntil(() => Descendants(form).OfType<Label>().Any(label => label.Name == "update.summary" && label.Text == "No release for this computer has been published yet."), "A release for other computers was not explained.");
        form.Hide();
        return new { name = "updates-before-first-release", passed = true };
    }

    /// <summary>A theme background picture shows faintly behind the page area and nowhere else; a missing file is ignored.</summary>
    private static object BackdropPage(string root, string output)
    {
        Directory.CreateDirectory(root);
        var picture = Path.Combine(root, "backdrop.png");
        using (var bitmap = new Bitmap(400, 300)) { using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.White); bitmap.Save(picture, System.Drawing.Imaging.ImageFormat.Png); }
        var theme = LauncherTheme.Default with { BackgroundImage = picture, BackgroundOpacity = 0.2 };
        var adapter = new ProbeAdapter(root, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"), theme);
        using var form = new LauncherForm(new LauncherController(adapter)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        Navigation(form, "Display").PerformClick();   // the Play page is covered by its stage; settings pages show the backdrop
        var page = Descendants(form).OfType<FlowLayoutPanel>().Where(panel => panel.AutoScroll && panel.FlowDirection == FlowDirection.TopDown).OrderByDescending(panel => panel.Width * panel.Height).First();
        var path = Path.Combine(output, "backdrop.png");
        CaptureControl(page, path);
        Color corner;
        using (var shot = new Bitmap(path)) corner = shot.GetPixel(shot.Width - 4, shot.Height - 4);
        var background = ColorTranslator.FromHtml(LauncherTheme.Default.Background);
        // White at 20% over the background colour: brighter than the plain colour, far from white.
        Require(corner.R > background.R + 25 && corner.R < 120, $"The page backdrop did not show faintly (corner {corner}).");
        form.Hide();
        var missing = new ProbeAdapter(Path.Combine(root, "missing"), Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"),
            LauncherTheme.Default with { BackgroundImage = Path.Combine(root, "absent.png") });
        using var plain = new LauncherForm(new LauncherController(missing)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        plain.Show(); Application.DoEvents(); plain.Hide();
        return new { name = "theme-background-image", passed = true, corner = corner.Name };
    }

    /// <summary>Drives the real Updates page against a local file feed: check, notes, opt-out, install and the restart offer.</summary>
    private static object UpdatesPage(string root, string output)
    {
        var install = Path.Combine(root, "Games", "Probe", "v1.0.0");
        var userData = Path.Combine(root, "UserData");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "Probe.Companion.exe"), "old launcher");
        Directory.CreateDirectory(Path.Combine(userData, "settings"));
        var save = Path.Combine(userData, "ui-probe", "saves", "slot1.sav");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        File.WriteAllBytes(save, RandomNumberGenerator.GetBytes(2048));
        var saveHash = Hash(save);
        var zip = Path.Combine(root, "probe-1.1.0.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("probe-1.1.0/Probe.Companion.exe").Open())) writer.Write("new launcher");
            using (var writer = new StreamWriter(archive.CreateEntry("probe-1.1.0/engine.bin").Open())) writer.Write("new engine");
        }
        var platform = UpdatePlatform.Current ?? throw new InvalidOperationException("Unsupported test platform.");
        var asset = $"probe-1.1.0-{platform}.zip";
        var feed = Path.Combine(root, "feed.json");
        File.WriteAllText(feed, JsonSerializer.Serialize(new[] { new Dictionary<string, object> {
            ["tag_name"] = "v1.1.0", ["name"] = "Probe 1.1.0", ["draft"] = false, ["prerelease"] = false, ["body"] = "## What's new\n* Synthetic notes",
            ["assets"] = new[] { new Dictionary<string, object> { ["name"] = asset, ["size"] = new FileInfo(zip).Length,
                ["browser_download_url"] = new Uri(zip).AbsoluteUri, ["digest"] = "sha256:" + Hash(zip) } } } }));
        var source = new UpdateSource("owner", "probe", new Dictionary<string, string> { [platform] = "probe-{version}-" + platform + ".zip" }, "Probe.Companion.exe")
        { FeedOverride = new Uri(feed) };
        var adapter = new UpdatableProbeAdapter(Path.Combine(userData, "settings"), Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"),
            source, Path.Combine(userData, "ui-probe"), install);
        var clock = DateTimeOffset.Now;
        var service = new UpdateService(adapter, null, platform) { InstallOptions = new() { ShortcutDirectories = Array.Empty<string>() }, Now = () => clock };
        File.Move(feed, feed + ".away");   // the first check fails, as before the network is up
        using var form = new LauncherForm(new LauncherController(adapter), service)
        { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        PumpUntil(() => service.LastAutomaticCheck?.Error is not null, "The failed start-up check was not kept.");
        Button Offer() => Descendants(form).OfType<Button>().Single(button => button.Name == "play.update");
        Require(!Offer().Visible, "The Play page offered an update before one was found.");
        File.Move(feed + ".away", feed);
        clock = clock.AddSeconds(20);
        PumpUntil(() => Navigation(form, "Updates").Text.Contains("1.1.0"), "The second try did not announce the new version on the Updates button.");
        Require(Offer().Visible && Offer().Text == "Version 1.1.0 is available", "The Play page does not offer the new version.");
        Capture(form, Path.Combine(output, "play-update.png"));
        Offer().PerformClick();
        Require(Descendants(form).OfType<Label>().Any(label => label.Name == "update.automatic" && label.Text.Contains("found version 1.1.0")), "The Updates page does not say when the launcher checked.");
        Navigation(form, "Play").PerformClick();
        Require(Offer().Visible, "The update button was gone after leaving the Play page.");
        Navigation(form, "Updates").PerformClick();
        Require(Descendants(form).OfType<TextBox>().Single(box => box.Name == "update.notes").Text.Contains("Synthetic notes"), "Release notes were not shown.");
        var optOut = Descendants(form).OfType<CheckBox>().Single(box => box.Name == "update.check-on-start");
        optOut.Checked = false;
        Require(!UpdatePreferences.Load(adapter.UpdateDataDirectory).CheckOnStart, "Opting out was not stored under the data root.");
        Action(form, "Check again").PerformClick();
        PumpUntil(() => HasAction(form, "Download and install"), "Check again did not offer the update.");
        Capture(form, Path.Combine(output, "updates-available.png"));
        Action(form, "Download and install").PerformClick();
        PumpUntil(() => HasAction(form, "Restart now"), "Installing did not finish with a restart offer.");
        var target = Path.Combine(root, "Games", "Probe", "v1.1.0");
        Require(File.ReadAllText(Path.Combine(target, "Probe.Companion.exe")) == "new launcher" && File.ReadAllText(Path.Combine(target, "engine.bin")) == "new engine",
            "The new version was not installed side by side.");
        Require(File.ReadAllText(Path.Combine(install, "Probe.Companion.exe")) == "old launcher" && Hash(save) == saveHash, "The previous version or player data changed.");
        Require(VisibleStatus(form, "Installed and verified 1.1.0"), "The install result was not shown.");
        Capture(form, Path.Combine(output, "updates-installed.png"));
        Navigation(form, "Play").PerformClick();
        Require(!Offer().Visible, "The Play page still offers a version that is installed.");
        form.Hide();
        service.Dispose();

        // The same copy started by RecompLauncher: no start-up check or badge, and a note instead of check/install.
        using var managed = new UpdateService(adapter, null, platform) { EnvironmentVariable = name => name == "RECOMPLAUNCHER" ? "1" : null };
        managed.SetCheckOnStart(true);
        using var managedForm = new LauncherForm(new LauncherController(adapter), managed)
        { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        managedForm.Show();
        var until = DateTime.UtcNow.AddSeconds(1.5);
        while (DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(15); }
        Require(!Navigation(managedForm, "Updates").Text.Contains("1.1.0"), "A RecompLauncher-managed copy announced an update at start-up.");
        Navigation(managedForm, "Updates").PerformClick();
        Require(Descendants(managedForm).OfType<Label>().Any(label => label.Name == "update.managed" && label.Text.Contains("RecompLauncher keeps this copy up to date")),
            "The RecompLauncher note was not shown.");
        Require(!HasAction(managedForm, "Check for updates") && !HasAction(managedForm, "Download and install"), "A managed copy still offered to check or install.");
        Capture(managedForm, Path.Combine(output, "updates-recomplauncher.png"));
        managedForm.Hide();
        return new { name = "updates-page-check-install-restart-offer-and-recomplauncher-note", passed = true, newDirectory = target };
    }

    /// <summary>
    /// Controller, RetroAchievements, Saves, Tools and presets through the real form. Controllers are SIMULATED devices
    /// (SimulatedControllerBackend) and RetroAchievements is an in-process synthetic server: this proves the UI wiring,
    /// not hardware support or the live service.
    /// </summary>
    private static IEnumerable<object> KitPages(string root, string output)
    {
        var results = new List<object>();
        Directory.CreateDirectory(root);
        var server = new SyntheticRa();
        var adapter = new KitProbeAdapter(root, Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe"), server);
        var backend = new SimulatedControllerBackend();
        var controller = new LauncherController(adapter);
        using var form = new LauncherForm(controller, null, backend)
        { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), ResolveConflict = _ => ConflictPolicy.Swap, Confirm = _ => true };
        form.Show();
        Application.DoEvents();
        var session = form.ControllerSession!;
        // Regression: on CI the thread had only the base context, so awaits resumed on the thread pool and built
        // controls there; disposing the form then hit "Dispose() cannot be called while doing CreateHandle()".
        // Reproduce that ambient state deliberately: the form must not depend on it.
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        var uiThread = Environment.CurrentManagedThreadId;
        Require(Descendants(form).OfType<Button>().Count(button => button.AccessibleName is "Controller" or "RetroAchievements" or "Saves" or "Tools") == 4, "The new pages are not in the navigation rail.");
        Require(!Descendants(form).OfType<Button>().Any(button => button.AccessibleName == "Achievements"), "The retired Achievements page is still offered.");

        // Keyboard-only first: no device, default profile, still editable.
        Navigation(form, "Controller").PerformClick();
        Require(VisibleStatus(form, "No controller detected") && VisibleStatus(form, "SIMULATED CONTROLLERS"), "The empty state or the simulated-backend label is missing.");

        // A real Valve controller while Steam runs: say so, and only then (0.20.6).
        var steamRuns = true;
        form.SteamIsRunning = () => steamRuns;
        bool SteamNote() => Descendants(form).Single(control => control.Name == "controller.steam").Visible;
        Require(!SteamNote(), "The Steam note shows without a Valve controller.");
        backend.Connect(new ControllerDeviceInfo("sim-steam", "Synthetic Steam Controller", 0x28de, 0x1142, "03000000de2800004211000000000000", "Standard"));
        PumpUntil(() => session.Devices.Count == 1 && SteamNote(), "A Valve controller beside Steam is not explained.");
        steamRuns = false;
        PumpUntil(() => !SteamNote(), "The Steam note stayed after Steam closed.");
        backend.Disconnect("sim-steam");
        PumpUntil(() => session.Devices.Count == 0, "The unplugged Valve controller stayed listed.");
        results.Add(new { name = "controller-steam-note", passed = true, simulated = true });

        // Hot-plug an SN30 Pro USB, which reports Microsoft's shared Xbox 360 ID.
        var pad = backend.Connect(new ControllerDeviceInfo("sim-1", "Xbox 360 Controller", 0x045e, 0x028e, "0300fa675e0400008e02000014017801", "XBOX360", "usb", Rumble: true));
        PumpUntil(() => session.SelectedDevice is not null && VisibleStatus(form, "Uncertain"), "The hot-plugged controller was not picked up and flagged as uncertain.");
        pad.Buttons[(int)PhysicalControl.South] = true;
        PumpUntil(() => session.Pressed.Contains(PhysicalControl.South), "A live press did not reach the page.");
        Require(session.Label(PhysicalControl.South) == "A", "The shared ID should start with Xbox labels.");
        Capture(form, Path.Combine(output, "controller-xbox-guess.png"));
        var layout = Descendants(form).OfType<ComboBox>().Single(box => box.Name == "controller.layout");
        layout.SelectedIndex = layout.Items.Cast<object>().ToList().FindIndex(item => item.ToString()!.Contains("SN30 Pro USB"));
        PumpUntil(() => session.Layout.Id == "8bitdo-sn30pro-usb" && VisibleStatus(form, "Your choice"), "Choosing the SN30 layout did not take effect.");
        Require(session.Label(PhysicalControl.South) == "B" && session.Pressed.Contains(PhysicalControl.South), "The same physical press must now read B.");
        Require(session.Profile.BindingsFor("snes.b")[0].Control == PhysicalControl.South, "Changing the layout changed a binding.");
        var sizeBefore = form.ClientSize;
        form.ClientSize = new Size(1180, 1180);
        PumpUntil(() => form.DiagramView is { Width: > 100 }, "The diagram did not lay out.");
        pad.LeftX = 0.55; pad.LeftY = -0.4; pad.RightTrigger = 0.8;
        PumpUntil(() => session.ProcessedStick(AnalogStick.Left).X > 0.3, "The live stick did not reach the page.");
        Capture(form, Path.Combine(output, "controller-sn30-override.png"));
        pad.LeftX = 0; pad.LeftY = 0; pad.RightTrigger = 0;
        form.ClientSize = sizeBefore;
        PumpUntil(() => form.DiagramView is { Width: > 100 }, "The diagram did not lay out.");
        pad.LeftX = 0.7; pad.LeftY = -0.45; pad.RightTrigger = 1;
        PumpUntil(() => session.ProcessedStick(AnalogStick.Left).X > 0.5, "The live stick did not reach the preview.");
        CaptureControl(form.DiagramView!, Path.Combine(output, "diagram-sn30pro-usb-south-pressed.png"));
        pad.LeftX = 0; pad.LeftY = 0; pad.RightTrigger = 0;
        foreach (var id in new[] { "xbox", "dualsense", "switch-pro", "snes", "generic", "steam-deck", "switch2-pro" })
        {
            session.SetLayout(id);
            PumpUntil(() => form.DiagramView is { Width: > 100 } view && view.Session.Layout.Id == id, "The diagram did not switch to " + id + ".");
            CaptureControl(form.DiagramView!, Path.Combine(output, $"diagram-{id}.png"));
        }
        session.SetLayout("8bitdo-sn30pro-usb");
        PumpUntil(() => session.Layout.Id == "8bitdo-sn30pro-usb", "Layout did not return to SN30.");
        pad.Buttons[(int)PhysicalControl.South] = false;
        results.Add(new { name = "controller-sn30-manual-override-relabels-only", passed = true, simulated = true });

        // Diagram hit regions stay aligned at different window sizes.
        foreach (var size in new[] { new Size(980, 760), new Size(1600, 1050) })
        {
            form.ClientSize = size;
            PumpUntil(() => form.DiagramView is { Width: > 100 }, "The diagram did not lay out.");
            var view = form.DiagramView!;
            var east = view.CenterOf(PhysicalControl.East) ?? throw new InvalidOperationException("East is not drawn.");
            Require(view.ClickAt(east) == PhysicalControl.East, $"A click on East at {size} did not select East.");
            PumpUntil(() => Descendants(form).Any(control => control.Name == "controller.editor"), "Clicking a control did not open its editor.");
        }
        results.Add(new { name = "controller-diagram-hit-test-at-two-sizes", passed = true });

        // Test mode never edits; Remap swaps on conflict; capture by pressing.
        Require(!Descendants(form).OfType<ComboBox>().Single(box => box.Name == "binding-choice:snes.a").Enabled, "Test mode allowed editing.");
        Descendants(form).OfType<RadioButton>().Single(button => button.Name == "controller.mode.remap").Checked = true;
        PumpUntil(() => Descendants(form).OfType<ComboBox>().Any(box => box.Name == "binding-choice:snes.a" && box.Enabled), "Remap mode did not enable editing.");
        var choice = Descendants(form).OfType<ComboBox>().Single(box => box.Name == "binding-choice:snes.a");
        choice.SelectedIndex = choice.Items.Cast<object>().ToList().FindIndex(item => item.ToString()!.EndsWith("Bottom face button", StringComparison.Ordinal));
        PumpUntil(() => session.Profile.BindingsFor("snes.a")[0].Control == PhysicalControl.South, "Choosing a binding from the list did not apply.");
        Require(session.Profile.BindingsFor("snes.b")[0].Control == PhysicalControl.East, "The conflict was not swapped.");
        Descendants(form).OfType<Button>().Single(button => button.Name == "binding-capture:snes.y").PerformClick();
        PumpUntil(() => session.Capturing is not null, "Capture did not start.");
        pad.Buttons[(int)PhysicalControl.RightStickPress] = true;
        try { PumpUntil(() => session.Capturing is null && session.Profile.BindingsFor("snes.y")[0].Control == PhysicalControl.RightStickPress, "A captured press was not bound."); }
        catch (TimeoutException) { throw new TimeoutException($"capture={session.Capturing} y={string.Join(",", session.Profile.BindingsFor("snes.y"))} caps={session.Capabilities} pressed={string.Join(",", session.Pressed)} note={Descendants(form).OfType<Label>().LastOrDefault(l => l.Text.Contains("→") || l.Text.Contains("cannot") || l.Text.Contains("not"))?.Text}"); }
        pad.Buttons[(int)PhysicalControl.RightStickPress] = false;
        PumpUntil(() => !controller.HasChanges, "Controller edits were not saved at once.");
        var runtime = File.ReadAllText(Path.Combine(adapter.ProfileDirectory(controller.Profile), "companion-input.ini"));
        Require(runtime.Contains("device=045e:028e:xbox-360-controller") && runtime.Contains("action.snes.y=right-stick") && runtime.Contains("layout=8bitdo-sn30pro-usb"), "The runtime file was not written.");
        Require(File.ReadAllText(Path.Combine(adapter.ProfileDirectory(controller.Profile), "config.ini")).Contains("Controls = DpadUp, DpadDown, DpadLeft, DpadRight, Back, Start, B, A, Y, X, L1, R1"),
            "The default profile's Controls line changed although only the SN30 profile was edited.");
        results.Add(new { name = "controller-remap-swap-capture-apply", passed = true, simulated = true });

        // 0.16.0: a plain joystick (no SDL gamepad mapping) is listed, labelled by raw number and explained.
        var raw = backend.Connect(new ControllerDeviceInfo("sim-raw", "Synthetic Plain Joystick", 0x1209, 0x7000, "03000000091200000070000000000000", Sdl3ControllerBackend.RawJoystickType)
            { RawCounts = new RawJoystickCounts(16, 6, 1) });
        PumpUntil(() => session.Devices.Any(device => device.InstanceId == "sim-raw"), "The plain joystick was not listed.");
        session.SelectDevice("sim-raw");
        PumpUntil(() => session.Layout.Id == ControllerLayouts.RawJoystick && VisibleStatus(form, "plain joystick"), "The plain joystick was not identified and explained.");
        raw.Buttons[3] = true;
        PumpUntil(() => session.Pressed.Contains(PhysicalControl.North), "A raw button press did not reach the page.");
        Require(session.Label(PhysicalControl.North) == "Button 3" && session.Label(PhysicalControl.LeftTrigger) == "Axis 4" && VisibleStatus(form, "does not read button 15, its hat"),
            "The plain joystick is not labelled by raw number, or the unread controls are not named.");
        Capture(form, Path.Combine(output, "controller-plain-joystick.png"));
        raw.Buttons[3] = false;

        // 0.24.0: remapping it with a control the game does not read says so at once, next to the row, instead of waiting for ever.
        Label? Said() => Descendants(form).OfType<Label>().FirstOrDefault(label => label.Name == "capture-note");
        Button Named(string name) => Descendants(form).OfType<Button>().Single(button => button.Name == name);
        bool Shown(string name) => Descendants(form).OfType<Control>().Any(control => control.Name == name && control.Visible);
        var rawInput = backend.SetRaw("sim-raw", new RawJoystickState(new bool[16], new double[6], new int[1]));
        var time = TimeSpan.Zero;
        session.Clock = () => time;
        Descendants(form).OfType<RadioButton>().Single(button => button.Name == "controller.mode.remap").Checked = true;
        PumpUntil(() => Named("binding-capture:snes.y").Enabled, "Remap mode did not enable editing for the plain joystick.");
        Named("binding-capture:snes.y").PerformClick();
        PumpUntil(() => session.Capturing is not null && Said()?.Text.StartsWith("Press the controller button", StringComparison.Ordinal) == true && Named("binding-capture:snes.y").Text == "Cancel", "The waiting capture is not shown at its row.");
        rawInput.Hats[0] = 1;
        PumpUntil(() => session.Capturing is null && Said()?.Text.StartsWith("The game does not read that control", StringComparison.Ordinal) == true, "A hat left the capture waiting.");
        rawInput.Hats[0] = 0;
        Named("binding-capture:snes.y").PerformClick();
        PumpUntil(() => session.Capturing is not null, "Capture did not start again.");
        time += ControllerSession.CaptureLimit;
        PumpUntil(() => session.Capturing is null && Said()?.Text.StartsWith("No button was noticed", StringComparison.Ordinal) == true, "The capture has no time limit.");
        Require(!Shown("setup.begin"), "The setup is offered although the game loads no mappings.");

        // The guided setup, for a game that loads the mappings.
        adapter.LoadsMappings = true;
        session.SelectDevice("sim-raw");
        PumpUntil(() => Shown("setup.begin") && VisibleStatus(form, "does not know this controller yet"), "The setup is not offered.");
        Capture(form, Path.Combine(output, "controller-setup-offer.png"));
        Named("setup.begin").PerformClick();
        PumpUntil(() => Shown("setup.prompt"), "The setup did not start.");
        Require(!Named("setup.back").Enabled && form.PollPad(TimeSpan.FromSeconds(500)).Count == 0, "The setup starts with a previous question, or the controller moves the page.");
        void Step() { time += TimeSpan.FromMilliseconds(200); session.Poll(); }
        void Press(int button) { Step(); Step(); rawInput.Buttons[button] = true; Step(); rawInput.Buttons[button] = false; Step(); Application.DoEvents(); }
        Press(2);
        PumpUntil(() => session.Setup?.Current?.Target == "b" && Named("setup.back").Enabled, "The first button was not taken.");
        Press(2);
        PumpUntil(() => VisibleStatus(form, "That one is already"), "Using one button twice is not explained.");
        Capture(form, Path.Combine(output, "controller-setup.png"));
        Press(1);
        PumpUntil(() => session.Setup?.Current?.Target == "x", "The second button was not taken.");
        while (session.Setup is not null) { Named("setup.skip").PerformClick(); Application.DoEvents(); }
        PumpUntil(() => session.SelectedDevice is { IsRawJoystick: false } && VisibleStatus(form, "Your controller is set up") && Shown("setup.remove"), "The finished setup is not used.");
        var written = File.ReadAllText(adapter.GamepadMappingsPath(controller.Profile)!);
        Require(written == "03000000091200000070000000000000,Synthetic Plain Joystick,a:b2,b:b1,platform:Simulated,\n", "The mapping file is wrong: " + written);
        Named("setup.remove").PerformClick();
        PumpUntil(() => session.NeedsSetup && !Shown("setup.remove"), "Removing the setup did not bring the plain joystick back.");
        adapter.LoadsMappings = false;
        results.Add(new { name = "controller-guided-setup", passed = true, simulated = true });
        raw.Buttons[3] = false;
        session.SelectDevice("sim-1");
        backend.Disconnect("sim-raw");
        PumpUntil(() => session.Devices.All(device => device.InstanceId != "sim-raw"), "The unplugged plain joystick stayed listed.");
        results.Add(new { name = "controller-plain-joystick", passed = true, simulated = true });

        // RetroAchievements: sign in (password never stored), refresh progress, sign out.
        Navigation(form, "RetroAchievements").PerformClick();
        Require(Descendants(form).OfType<CheckBox>().Any(box => box.AccessibleName == "Use RetroAchievements"), "The RetroAchievements toggle is not on its own page.");
        Require(!Descendants(form).OfType<Button>().Any(button => button.AccessibleName == "RetroAchievements" && button.Text != "RetroAchievements"), "Unexpected navigation duplicate.");
        Descendants(form).OfType<TextBox>().Single(box => box.Name == "ra.user").Text = "player";
        var password = Descendants(form).OfType<TextBox>().Single(box => box.Name == "ra.password");
        Require(password.UseSystemPasswordChar, "The password box shows the password.");
        password.Text = "correct horse";
        Descendants(form).OfType<Button>().Single(button => button.Name == "ra.sign-in").PerformClick();
        PumpUntil(() => Descendants(form).OfType<Label>().Any(label => label.Name == "ra.account"), "Sign-in did not finish.");
        Require(File.ReadAllText(adapter.TokenPath) == "player\nsynthetic-token\n", "The token file is wrong.");
        Descendants(form).OfType<Button>().Single(button => button.Text == "Refresh progress").PerformClick();
        PumpUntil(() => Descendants(form).OfType<Label>().Any(label => label.Name == "ra.progress" && label.Text.Contains("1 of 2 earned")), "Progress did not load.");
        Capture(form, Path.Combine(output, "retroachievements.png"));
        Descendants(form).OfType<Button>().Single(button => button.Name == "ra.sign-out").PerformClick();
        Require(!File.Exists(adapter.TokenPath), "Sign out left the token behind.");
        results.Add(new { name = "retroachievements-sign-in-progress-sign-out", passed = true, syntheticServer = true, passwordStored = false });

        // Saves: back up, change, restore.
        var save = Path.Combine(adapter.SaveFolder(controller.Profile), "slot1.srm");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        File.WriteAllText(save, "before");
        Navigation(form, "Saves").PerformClick();
        Descendants(form).OfType<Button>().Single(button => button.Name == "saves.backup").PerformClick();
        PumpUntil(() => Descendants(form).OfType<Button>().Any(button => button.Name.StartsWith("backup-restore:", StringComparison.Ordinal)), "The backup is not listed.");
        File.WriteAllText(save, "after");
        Descendants(form).OfType<Button>().First(button => button.Name.StartsWith("backup-restore:", StringComparison.Ordinal)).PerformClick();
        Require(File.ReadAllText(save) == "before", "Restore did not bring the save back.");
        results.Add(new { name = "saves-backup-restore", passed = true });

        // Tools and presets.
        Navigation(form, "Tools").PerformClick();
        Descendants(form).OfType<Button>().Single(button => button.Name == "tool-run:report").PerformClick();
        PumpUntil(() => File.Exists(adapter.ReportPath(controller.Profile)) && VisibleStatus(form, "finished"), "The tool did not run.");
        Require(adapter.ToolContinuationThread == uiThread, "The tool's completion did not come back to the UI thread.");
        Require(adapter.ToolContinuationThread == uiThread && adapter.ToolStartedOnUi, "Tool work was not started from the UI thread.");
        Navigation(form, "Play").PerformClick();
        Descendants(form).OfType<Button>().Single(button => button.Name == "preset:soft").PerformClick();
        Require(!controller.HasChanges && controller.Snapshot.Values["display.integer"].ValueKind == JsonValueKind.False, "The preset did not save at once.");
        Action(form, "Undo last change").PerformClick();
        Require(controller.Snapshot.Values["display.integer"].ValueKind == JsonValueKind.True, "Undo did not take the preset back.");
        results.Add(new { name = "tools-and-presets", passed = true });

        // Music: the section's option moves to the page; a folder of silent tracks imports; the catalog opens a page.
        Require(!Descendants(form).OfType<Button>().Any(button => button.AccessibleName is "Music" && button.Name.StartsWith("section", StringComparison.Ordinal)), "The Music section is still a settings page.");
        var pack = Path.Combine(root, "synthetic-pack");
        Directory.CreateDirectory(pack);
        foreach (var n in new[] { 1, 2, 4 }) { var track = new byte[64]; "MSU1"u8.CopyTo(track); File.WriteAllBytes(Path.Combine(pack, $"Synthetic Pack-{n}.pcm"), track); }
        Uri? opened = null;
        var formThread = Environment.CurrentManagedThreadId;
        var strayThread = 0;
        foreach (var label in Descendants(form).OfType<Label>()) label.TextChanged += (_, _) => { if (Environment.CurrentManagedThreadId != formThread) strayThread++; };
        form.PickPath = kind => kind == "music-folder" ? pack : kind == "language-patch" ? Path.Combine(root, "testish.ips") : null;
        form.OpenWebPage = page => opened = page;
        Navigation(form, "Music").PerformClick();
        Require(VisibleStatus(form, "No music pack") && VisibleStatus(form, "Use original music"), "The empty Music page is wrong.");
        Descendants(form).OfType<Button>().Single(button => button.Name == "music.import-folder").PerformClick();
        PumpUntil(() => File.Exists(Path.Combine(adapter.MusicDirectory(controller.Profile), "probe-4.pcm")) && VisibleStatus(form, "3 of 4 tracks"), "The folder import did not finish.");
        Require(VisibleStatus(form, "Missing (original music plays): 3 Track 3"), "Missing tracks are not named.");
        Descendants(form).OfType<Button>().Single(button => button.Name == "music-pack-page:synthetic").PerformClick();
        Require(opened?.Host == "example.invalid" && VisibleStatus(form, "use Import ZIP"), "The download page did not open, or the note claims a download.");
        Require(strayThread == 0, "The music import changed the window from another thread.");
        Capture(form, Path.Combine(output, "music.png"));
        Descendants(form).OfType<Button>().Single(button => button.Name == "music.remove").PerformClick();
        Require(!Directory.Exists(adapter.MusicDirectory(controller.Profile)), "Remove left the pack behind.");
        results.Add(new { name = "music-import-catalog-remove", passed = true, syntheticTracks = 3 });

        // Language: the choice lives on the page; adding a recognised patch makes the language ready.
        File.WriteAllText(Path.Combine(root, "testish.ips"), "PATCHTESTISH");
        Navigation(form, "Language").PerformClick();
        Require(VisibleStatus(form, "Testish") && VisibleStatus(form, "Needs its patch") && VisibleStatus(form, "RetroAchievements are off"), "The language list is wrong.");
        // A long credit wraps inside its row instead of running off the edge (0.8.1).
        var testishRow = Descendants(form).Single(control => control.Name == "language:xx");
        var testishWords = testishRow.Controls.OfType<Label>().Single();
        var needed = TextRenderer.MeasureText(testishWords.Text, testishWords.Font, new Size(testishWords.Width, int.MaxValue), TextFormatFlags.WordBreak);
        Require(testishWords.Right <= testishRow.ClientSize.Width && testishWords.Bottom <= testishRow.ClientSize.Height && needed.Height <= testishWords.Height && needed.Height > 3 * testishWords.Font.Height,
            $"The language row cuts off its notes (label {testishWords.Bounds}, text needs {needed}, row {testishRow.Size}).");
        Descendants(form).OfType<Button>().Single(button => button.Name == "language.add-patch").PerformClick();
        Require(File.Exists(Path.Combine(adapter.DataRoot, "languages", "testish.ips")) && VisibleStatus(form, "Testish is ready"), "The patch was not added.");
        Capture(form, Path.Combine(output, "language.png"));
        // The window wears the exe's own icon (0.8.2), not WinForms' default.
        using (var expected = Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!.ToBitmap())
        using (var actual = form.Icon!.ToBitmap())
            Require(expected.Size == actual.Size && Enumerable.Range(0, expected.Width).All(x => Enumerable.Range(0, expected.Height).All(y => expected.GetPixel(x, y) == actual.GetPixel(x, y))),
                "The launcher window does not show the exe's icon.");
        results.Add(new { name = "language-list-add-patch", passed = true });
        form.Hide();
        return results;
    }

    private static void CaptureControl(Control control, string path)
    {
        Application.DoEvents();
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void Capture(Form form, string path)
    {
        foreach (var played in Descendants(form).OfType<PlayStage>()) played.Settle();   // the finished frame, not mid-entrance
        form.PerformLayout();
        Application.DoEvents();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    /// <summary>0.24.1: nothing of a page is on view while it is built (a control added to a visible page is drawn at once, at its default place).</summary>
    private static void PagesAppearWhole(LauncherForm form)
    {
        var page = (Panel)typeof(LauncherForm).GetField("page", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
        var start = form.CurrentPage;
        int added = 0, onView = 0;
        void Added(object? sender, ControlEventArgs args) { added++; if (IsWindowVisible(page.Handle)) onView++; }
        Require(IsWindowVisible(page.Handle), "The page is not on view before the check.");
        page.ControlAdded += Added;
        foreach (var key in new[] { "controller", "library", "credits", "play", start })
        {
            form.Navigate(key);
            Require(IsWindowVisible(page.Handle), "The finished page stayed hidden: " + key);
        }
        page.ControlAdded -= Added;
        Require(added > 10 && onView == 0, $"A page was on view while it was built ({onView} of {added} controls).");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    private static void SendKey(Form form, Keys key)
    {
        var method = typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        method.Invoke(form, [new KeyEventArgs(key)]);
        Application.DoEvents();
    }

    private static Button Navigation(Form form, string text) => Descendants(form).OfType<Button>().Single(button => button.AccessibleName == text);
    private static Button Action(Form form, string text) => Descendants(form).OfType<Button>().Single(button => button.Text == text && button.AccessibleName is null);
    private static bool HasAction(Form form, string text) => Descendants(form).OfType<Button>().Any(button => button.Text == text && button.AccessibleName is null);
    private static bool VisibleStatus(Form form, string text) => Descendants(form).OfType<Label>().Any(label => label.Visible && label.Text.Contains(text, StringComparison.OrdinalIgnoreCase));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static void PumpUntil(Func<bool> condition, string failure)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException(failure);
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Application.DoEvents();
    }

    private static void CheckReceipt(string path, string launchKind)
    {
        using var receipt = JsonDocument.Parse(File.ReadAllText(path));
        var arguments = receipt.RootElement.GetProperty("arguments").EnumerateArray().Select(value => value.GetString()).ToArray();
        Require(arguments.Contains(launchKind), "The process did not receive the requested launch kind.");
        Require(arguments.Contains("value with spaces"), "The process lost an argument boundary.");
    }
}

internal class ProbeAdapter : JsonGameAdapterBase
{
    private readonly string engine;
    public bool Ready { get; set; } = true;
    public bool CancelSetup { get; set; }
    public int ApplyCalls { get; private set; }
    public int SetupStarted { get; private set; }
    public int SetupCancelled { get; private set; }
    public int SetupSucceeded { get; private set; }
    public List<bool> PlanCalls { get; } = [];
    public string AuthoritativeMarker => Path.Combine(DataRoot, "authoritative-marker.txt");
    public string NormalReceipt => Path.Combine(DataRoot, "normal-receipt.json");
    public string ResumeReceipt => Path.Combine(DataRoot, "resume-receipt.json");

    public ProbeAdapter(string root, string engine, params OptionDefinition[] extraOptions) : this(root, engine, null, extraOptions) { }

    public ProbeAdapter(string root, string engine, LauncherTheme? branding, params OptionDefinition[] extraOptions) : base(
        new GameDefinition("ui-probe", "Synthetic UI Probe", "A private integration probe.", new[] {
            new OptionDefinition("display.integer", "Display", "Integer scaling", OptionKind.Boolean, OptionValue.From(true), "Synthetic boolean setting.") }.Concat(extraOptions).ToArray(),
            HasSetup: true, CanResume: true, Branding: branding),
        new[] { new ProfileDescriptor("original", "Synthetic original", "original") }, root)
    {
        this.engine = engine;
        var pages = Path.Combine(root, "library");
        Directory.CreateDirectory(pages);
        for (var page = 1; page <= 3; page++)
        {
            using var bitmap = new Bitmap(320, 220);
            using (var graphics = Graphics.FromImage(bitmap)) { graphics.Clear(Color.FromArgb(240, 236, 224)); graphics.DrawString("Synthetic page " + page, SystemFonts.DefaultFont, Brushes.Black, 20, 20); }
            bitmap.Save(Path.Combine(pages, $"page-{page}.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        if (!File.Exists(engine)) throw new FileNotFoundException("Build the synthetic SampleEngine fixture first.", engine);
        File.WriteAllText(AuthoritativeMarker, "authoritative original data");
    }

    public override IReadOnlyList<LibraryDocument> ReadLibrary(ProfileDescriptor profile) =>
    [
        new("manual", "Synthetic manual", "Three generated pages", new[] { 1, 2, 3 }.Select(page => Path.Combine(DataRoot, "library", $"page-{page}.png")).ToList()),
        new("missing", "Missing card", "Never shipped", [Path.Combine(DataRoot, "library", "absent.png")])
    ];

    public string SettingsPath(ProfileDescriptor profile) => Path.Combine(ProfileDirectory(profile), "settings.json");

    /// <summary>When set, saving is refused with this message (like a game that is running).</summary>
    public string? RefuseWith { get; set; }

    public override void ApplySettings(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, string expectedRevision)
    {
        if (RefuseWith is not null) throw new IOException(RefuseWith);
        base.ApplySettings(profile, values, expectedRevision);
        ApplyCalls++;
    }

    public int ReadyCalls { get; private set; }

    /// <summary>When set, Play starts a game that keeps running and writes its process number here.</summary>
    public string? WaitFile { get; init; }

    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values)
    {
        ReadyCalls++;
        return new(Ready, Ready ? "Synthetic game data ready." : "Synthetic game data needs setup.");
    }

    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume)
    {
        PlanCalls.Add(resume);
        if (WaitFile is not null) return new(engine, Path.GetDirectoryName(engine)!, new[] { "--wait", WaitFile });
        return new(engine, Path.GetDirectoryName(engine)!, new[] { "--receipt", resume ? ResumeReceipt : NormalReceipt, resume ? "resume" : "normal", "value with spaces" });
    }

    public override async Task SetupAsync(ProfileDescriptor profile, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        SetupStarted++;
        progress?.Report(new("Preparing synthetic game data…", .2));
        try
        {
            await Task.Delay(CancelSetup ? Timeout.Infinite : 60, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var settings = ReadSettings(profile);
            settings.Values["display.integer"] = OptionValue.From(true);
            base.ApplySettings(profile, settings.Values, settings.Revision);
            File.WriteAllText(AuthoritativeMarker, "synthetic setup completed");
            Ready = true;
            SetupSucceeded++;
            progress?.Report(new("Synthetic game data ready.", 1));
        }
        catch (OperationCanceledException) { SetupCancelled++; throw; }
    }
}

/// <summary>Ready once the chosen ROM exists; until then it asks for the ROM (Browse) and the language (its page).</summary>
internal sealed class ChoosingProbeAdapter(string root, string engine, params OptionDefinition[] options) : ProbeAdapter(root, engine, options)
{
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
        File.Exists(values["files.rom"].GetString() ?? "")
            ? new(true, "Ready to play.")
            : new(false, "Choose your ROM to begin.") { Choose = ["files.rom", "files.language"] };
}

internal sealed class UpdatableProbeAdapter(string root, string engine, UpdateSource source, string updateData, string install, params OptionDefinition[] options)
    : ProbeAdapter(root, engine, options), IUpdatableGame
{
    public UpdateSource UpdateSource => source;
    public string UpdateDataDirectory => updateData;
    public string? CurrentVersion => "1.0.0";
    public string InstallDirectory => install;
}

internal sealed class TranslatedProbeAdapter(string root, string engine, IReadOnlyList<UiLanguage> languages) : ProbeAdapter(root, engine), IGameAdapter
{
    private GameDefinition? translated;
    GameDefinition IGameAdapter.Definition => translated ??= Definition with { Languages = languages };
}

internal sealed class CreditsProbeAdapter(string root, string engine) : ProbeAdapter(root, engine), IGameCredits
{
    public GameCredits Credits { get; } = new("This synthetic game was made by nobody.",
        new[] { new CreditLink("Their website", new Uri("https://example.invalid/site")), new CreditLink("Their credits page", new Uri("https://example.invalid/credits")) },
        new[]
        {
            CreditGroup.Of("Graphics & Maps", Enumerable.Range(1, 14).Select(n => "Artist_" + n).ToArray()),
            CreditGroup.Of("Translation", "One", "Two & Three") with { Note = "Based on the synthetic work of several people who do not exist, with touchups by a few more of them, and long enough to need a second line:" },
            CreditGroup.WithRoles("Special Thanks", ("Somebody & the synthetic community", "Synthetic Preview Tool"), ("Solo", "inspiration Ω")),
            CreditGroup.WithRoles("Soundtrack", Enumerable.Range(1, 40).Select(n => ("Song " + n, "Arranger/Other " + n)).ToArray()),
        }, "Thank you.");
}

/// <summary>Adapter for the 0.4.0 pages. Everything is synthetic and lives under the test's own data folder.</summary>
internal sealed class KitProbeAdapter : ProbeAdapter, IRetroAchievementsGame, IControllerAwareGame, IGameSaves, IGameTools, IGamePresets, IMusicPackGame, ILanguageGame
{
    private readonly HttpMessageHandler ra;
    public KitProbeAdapter(string root, string engine, HttpMessageHandler ra) : base(root, engine,
        new OptionDefinition("retroachievements.enabled", "RetroAchievements", "Use RetroAchievements", OptionKind.Boolean, OptionValue.From(false)),
        new OptionDefinition("music.original", "Music", "Use original music", OptionKind.Boolean, OptionValue.From(false)),
        new OptionDefinition("language", "Language", "Language", OptionKind.Choice, OptionValue.From("en"),
            Choices: new[] { new ChoiceItem("en", "English"), new ChoiceItem("xx", "Testish") }))
    {
        this.ra = ra;
        Directory.CreateDirectory(ProfileDirectory(Profiles[0]));
        File.WriteAllText(Path.Combine(ProfileDirectory(Profiles[0]), "config.ini"), "[GamepadMap]\nControls = DpadUp, DpadDown, DpadLeft, DpadRight, Back, Start, B, A, Y, X, L1, R1\n");
    }
    public string TokenPath => Path.Combine(DataRoot, "retroachievements.token");
    public string SaveFolder(ProfileDescriptor profile) => Path.Combine(ProfileDirectory(profile), "saves");
    public string ReportPath(ProfileDescriptor profile) => Path.Combine(ProfileDirectory(profile), "report.txt");

    public IReadOnlyList<MusicTrack> Tracks { get; } = Enumerable.Range(1, 4).Select(n => new MusicTrack(n, "Track " + n, "Scene " + n)).ToArray();
    public string MusicDirectory(ProfileDescriptor profile) => Path.Combine(ProfileDirectory(profile), "msu");
    public string TrackFileName(int number) => $"probe-{number}.pcm";
    public IReadOnlyList<KnownMusicPack> KnownPacks { get; } = new[] { new KnownMusicPack("synthetic", "Synthetic Pack", "Nobody", new Uri("https://example.invalid/pack"), 1234) };
    public string LanguageOptionId => "language";
    public IReadOnlyList<LanguageInfo> Languages(ProfileDescriptor profile) => new[]
    {
        new LanguageInfo("en", "English", true, "Built in"),
        new LanguageInfo("xx", "Testish", File.Exists(Path.Combine(DataRoot, "languages", "testish.ips")), "From your patch", "Synthetic translators, version 1.0: every line of dialogue, every item, spell, enemy and place name, the menus, the shops, the inns, the ending and the credits translated, with the original names kept wherever the story calls for them", KeepsAchievements: false),
    };
    public string? PatchDirectory(ProfileDescriptor profile) => Path.Combine(DataRoot, "languages");
    public LanguagePatchMatch IdentifyPatch(ProfileDescriptor profile, string path) =>
        File.ReadAllText(path) == "PATCHTESTISH" ? new("xx", "Testish") : throw new InvalidDataException("Not a patch this game knows.");

    public string RaClientName => "UiProbe";
    public IRaCredentialStore CredentialStore(ProfileDescriptor profile) => new TokenFileStore(TokenPath);
    public RaGameReference? GameFor(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new("Synthetic", GameId: 7);
    public HttpMessageHandler? RaHttpHandler => ra;
    public Uri? RaEndpoint => new("https://ra.synthetic.invalid/dorequest.php");

    public IReadOnlyList<InputActionDefinition> InputActions { get; } = SnesRecompGamepadMap.SnesActions();
    public string ControllerConfigurationPath(ProfileDescriptor profile) => Path.Combine(DataRoot, "controllers.json");
    public bool LoadsMappings { get; set; }
    public string? GamepadMappingsPath(ProfileDescriptor profile) => LoadsMappings ? Path.Combine(DataRoot, "controller-mappings.txt") : null;
    public ControllerConfiguration? ImportExisting(ProfileDescriptor profile)
    {
        var (document, _) = new NativeFileStore(Path.Combine(ProfileDirectory(profile), "config.ini")).ReadIni();
        if (document?.Get("GamepadMap", "Controls") is not { } controls) return null;
        var configuration = ControllerConfiguration.CreateDefault(InputActions);
        foreach (var (id, bindings) in SnesRecompGamepadMap.Read(controls, SnesRecompGamepadMap.SnesActionIds())) configuration.DefaultProfile.Bindings[id] = bindings;
        return configuration;
    }
    public void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration)
    {
        var store = new NativeFileStore(Path.Combine(ProfileDirectory(profile), "config.ini"));
        var (document, revision) = store.ReadIni();
        document!.Set("GamepadMap", "Controls", SnesRecompGamepadMap.Write(configuration.DefaultProfile, SnesRecompGamepadMap.SnesActionIds()));
        store.Write(document.ToBytes(), revision);
        CompanionInputIni.WriteFile(Path.Combine(ProfileDirectory(profile), "companion-input.ini"), configuration, InputActions);
    }
    public ControllerRuntimeFeatures RuntimeFeatures => new(Vibration: true, StickInversion: true, Sensitivity: true, TriggerDeadzone: true);

    public IReadOnlyList<string> SaveSources(ProfileDescriptor profile) => new[] { SaveFolder(profile) };
    public string BackupDirectory(ProfileDescriptor profile) => Path.Combine(ProfileDirectory(profile), "save-backups");
    public bool BackupBeforePlay => false;
    public int ToolContinuationThread { get; private set; }
    public bool ToolStartedOnUi { get; private set; }
    private readonly int constructedOn = Environment.CurrentManagedThreadId;
    public IReadOnlyList<LauncherTool> Tools => new[] { new LauncherTool("report", "Write a report", "Synthetic tool.", async context =>
    {
        ToolStartedOnUi = Environment.CurrentManagedThreadId == constructedOn;
        // Force a real thread-pool hop so a missing UI context shows up deterministically, not by timing.
        await Task.Run(() => File.WriteAllText(ReportPath(context.Profile), "synthetic"), context.CancellationToken);
        ToolContinuationThread = Environment.CurrentManagedThreadId;
    }) };
    public IReadOnlyList<OptionPreset> Presets { get; } = new[] { new OptionPreset("sharp", "Sharp", "Integer scaling on.", new Dictionary<string, JsonElement> { ["display.integer"] = OptionValue.From(true) }),
        new OptionPreset("soft", "Soft", "Integer scaling off.", new Dictionary<string, JsonElement> { ["display.integer"] = OptionValue.From(false) }) };
}

/// <summary>In-process stand-in for retroachievements.org. Nothing leaves the machine.</summary>
internal sealed class SyntheticRa : HttpMessageHandler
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

internal sealed class JukeboxProbeAdapter(string root, string? engine) : ProbeAdapter(root, engine ?? Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe")), Companion.Launcher.Music.IJukeboxGame
{
    public IReadOnlyList<Companion.Launcher.Music.MusicTrack> JukeboxTracks { get; } =
        [new(1, "Opening theme", "Title"), new(2, "Town at dusk", "Towns"), new(3, "Battle", "Fights"), new(4, "Ending")];
    public System.Diagnostics.ProcessStartInfo? JukeboxProcess(ProfileDescriptor profile) =>
        engine is null ? null : new System.Diagnostics.ProcessStartInfo(engine) { ArgumentList = { "--jukebox" } };
    public string? JukeboxUnavailableReason(ProfileDescriptor profile) => "Choose the game file to hear its music.";
    public int JukeboxLoops => 100;   // the fixture's tone loops every 0.4 s: stay on one track for the whole check
}

/// <summary>A sound device that hears what it is given in real time.</summary>
internal sealed class TestPcmOutput : IPcmStreamOutput
{
    private readonly object gate = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private long queued, total;
    private double heardAt;
    private int bytesPerSecond = 128000;
    public long Total { get { lock (gate) return total; } }
    public int Queued => QueuedBytes;
    public bool Open(int sampleRate, int channels) { bytesPerSecond = sampleRate * channels * 2; return true; }
    private void Hear() { var now = clock.Elapsed.TotalSeconds; queued = Math.Max(0, queued - (long)((now - heardAt) * bytesPerSecond)); heardAt = now; }
    public int QueuedBytes { get { lock (gate) { Hear(); return (int)queued; } } }
    public void Put(ReadOnlySpan<byte> pcm) { lock (gate) { Hear(); queued += pcm.Length; total += pcm.Length; } }
    public void Clear() { lock (gate) { Hear(); queued = 0; } }
    public void Dispose() { }
}

/// <summary>0.15.0 fixture: a "Multiworld" section with an intro and placed tools that report results. Synthetic only.</summary>
internal sealed class SectionToolsAdapter(string dataRoot) : JsonGameAdapterBase(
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
    private async Task<LauncherToolResult> Make(LauncherToolContext context)
    {
        using var stop = context.CancellationToken.Register(() => Stopped = true);
        await Report.Task;
        context.Progress?.Report(new OperationProgress("1 of 9", 0.1));
        await End.Task;
        context.CancellationToken.ThrowIfCancellationRequested();
        return LauncherToolResult.Success("Made.");
    }
    private async Task<LauncherToolResult> Install(LauncherToolContext context)
    {
        await Task.Run(() => { Directory.CreateDirectory(InstallTarget); File.WriteAllText(Path.Combine(InstallTarget, "synthetic.world"), "synthetic"); }, context.CancellationToken);
        return LauncherToolResult.Success("Installed to " + InstallTarget);
    }
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(false, "Synthetic probe.");
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => new("none", ProfileDirectory(profile), Array.Empty<string>());
}
