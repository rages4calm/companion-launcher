using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.RetroAchievements;
using Companion.Launcher.Updates;

/// <summary>
/// 0.4.0 checks: shared recomp helpers, RetroAchievements (against a synthetic in-process server, never the real one)
/// and the controller manager (simulated devices, clearly labelled; only real SDL3 hardware runs are "verified").
/// </summary>
static class KitTests
{
    static int checks;
    static void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
    static void Throws<T>(Action action, string label) where T : Exception
    {
        try { action(); } catch (T) { checks++; return; }
        throw new Exception("FAIL: " + label + " did not throw " + typeof(T).Name);
    }
    static async Task ThrowsAsync<T>(Func<Task> action, string label) where T : Exception
    {
        try { await action(); } catch (T) { checks++; return; }
        throw new Exception("FAIL: " + label + " did not throw " + typeof(T).Name);
    }

    public static async Task<(int Core, int RetroAchievements, int Controllers)> RunAsync(string temporary, string repositoryRoot)
    {
        var root = Path.Combine(temporary, "kit");
        Directory.CreateDirectory(root);
        checks = 0; Core(root); var core = checks;
        checks = 0; await RetroAchievementsChecks(root); var ra = checks;
        checks = 0; Controllers(root, repositoryRoot); var input = checks;
        return (core, ra, input);
    }

    // ---------------------------------------------------------------- core helpers

    static void Core(string root)
    {
        Paths(root);
        RecompLauncherSetup(root);
        // Line-preserving INI: comments, ordering, unknown keys and CRLF survive an edit.
        var ini = IniDocument.Parse("; keep me\r\n[General]\r\nRetroAchievements = 0\r\nUnknown=7\r\n\r\n[GamepadMap]\r\nControls=a\r\n");
        ini.Set("General", "RetroAchievements", "1");
        ini.Set("General", "NewKey", "x");
        ini.Set("Graphics", "Scale", "3");
        var text = ini.ToString();
        Check(text.StartsWith("; keep me\r\n[General]\r\n", StringComparison.Ordinal) && text.Contains("Unknown=7") && text.Contains("\r\n"), "INI keeps comments, unknown keys and CRLF");
        Check(ini.Get("general", "retroachievements") == "1" && ini.Get("General", "NewKey") == "x" && ini.Get("Graphics", "Scale") == "3", "INI set in place, append to section, create section");
        Check(text.IndexOf("NewKey", StringComparison.Ordinal) < text.IndexOf("[GamepadMap]", StringComparison.Ordinal), "new key lands inside its section, not at the end");
        Check(IniDocument.Parse("[A]\nk=1\nk=2\n").Get("A", "k") == "2", "last duplicate wins like the runtime reader");
        Throws<ArgumentException>(() => ini.Set("General", "bad\nkey", "1"), "INI key injection refused");
        Throws<ArgumentException>(() => ini.Set("General", "k", "multi\nline"), "INI value injection refused");
        Check(ini.Remove("General", "Unknown") && ini.Get("General", "Unknown") is null, "INI remove");
        var bom = IniDocument.FromBytes(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("[A]\nk=v\n")).ToArray());
        Check(bom.HasByteOrderMark && bom.ToBytes().Take(3).SequenceEqual(Encoding.UTF8.GetPreamble()) && bom.Get("A", "k") == "v", "INI byte-order mark round-trips");

        // Native file store: revision-checked atomic writes.
        var config = Path.Combine(root, "native", "config.ini");
        var store = new NativeFileStore(config);
        var (missing, missingRevision) = store.Read();
        Check(missing is null && missingRevision == "missing", "missing native file has a stable revision");
        store.Write(Encoding.UTF8.GetBytes("[General]\nA=1\n"), missingRevision);
        var (_, first) = store.ReadIni();
        File.WriteAllText(config, "[General]\nA=2\n");
        var external = File.ReadAllBytes(config);
        Throws<SettingsConflictException>(() => store.Write(Encoding.UTF8.GetBytes("[General]\nA=3\n"), first), "stale native write refused");
        Check(File.ReadAllBytes(config).SequenceEqual(external), "refused native write leaves the file untouched");
        Check(!Directory.EnumerateFiles(Path.GetDirectoryName(config)!, "*.tmp").Any(), "no temporary files left behind");

        // ROM identity: SNES copier header stripped, archives rejected, RetroAchievements hash is MD5 of the data.
        var rom = new byte[0x8000];
        for (var i = 0; i < rom.Length; i++) rom[i] = (byte)(i * 7);
        var clean = Path.Combine(root, "synthetic.sfc");
        var headered = Path.Combine(root, "synthetic-headered.smc");
        File.WriteAllBytes(clean, rom);
        File.WriteAllBytes(headered, new byte[512].Concat(rom).ToArray());
        var a = RomIdentity.Compute(clean, CopierHeaderRule.Snes512);
        var b = RomIdentity.Compute(headered, CopierHeaderRule.Snes512);
        Check(a.HeaderBytes == 0 && b.HeaderBytes == 512 && a.Sha256 == b.Sha256 && a.Md5 == b.Md5 && a.DataSize == rom.Length, "SNES 512-byte copier header stripped before hashing");
        Check(a.Md5 == Convert.ToHexString(System.Security.Cryptography.MD5.HashData(rom)).ToLowerInvariant(), "MD5 of ROM data (RetroAchievements hash)");
        Check(RomIdentity.Crc32(Encoding.ASCII.GetBytes("123456789")) == 0xCBF43926, "CRC-32 check value");
        var zip = Path.Combine(root, "game.zip");
        File.WriteAllBytes(zip, new byte[] { 0x50, 0x4B, 0x03, 0x04, 0, 0, 0, 0 });
        Throws<InvalidDataException>(() => RomIdentity.Compute(zip), "archive refused as a ROM");
        Check(RomIdentity.Verify(headered, CopierHeaderRule.Snes512, new[] { new RomExpectation("Synthetic", a.Sha256) }).Match.Title == "Synthetic", "verify matches by data hash");
        Throws<InvalidDataException>(() => RomIdentity.Verify(clean, CopierHeaderRule.Snes512, new[] { new RomExpectation("Other", new string('0', 64)) }), "unknown ROM refused");

        // Save backups: manifest with hashes, pruning, safety snapshot, refuse targets outside the save roots.
        var saves = Path.Combine(root, "saves");
        var backups = Path.Combine(root, "backups");
        Directory.CreateDirectory(Path.Combine(saves, "slot"));
        File.WriteAllText(Path.Combine(saves, "slot", "1.srm"), "first");
        var t0 = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        Check(SaveBackups.Create(new[] { Path.Combine(root, "no-saves") }, backups, automatic: true) is null, "nothing to back up creates nothing");
        var original = SaveBackups.Create(new[] { saves }, backups, automatic: false, now: t0)!;
        for (var n = 1; n <= 4; n++)
        {
            File.SetLastWriteTimeUtc(Path.Combine(saves, "slot", "1.srm"), t0.UtcDateTime.AddMinutes(n));
            SaveBackups.Create(new[] { saves }, backups, automatic: true, keepAutomatic: 2, now: t0.AddMinutes(n));
        }
        var listed = SaveBackups.List(backups);
        Check(listed.Count(entry => entry.Automatic) == 2 && listed.Any(entry => entry.Name == original.Name), "automatic backups pruned, manual kept");
        File.WriteAllText(Path.Combine(saves, "slot", "1.srm"), "second");
        var safety = SaveBackups.Restore(original, new[] { saves }, backups);
        Check(File.ReadAllText(Path.Combine(saves, "slot", "1.srm")) == "first" && safety is not null, "restore puts the old save back after a safety snapshot");
        var hostile = Path.Combine(backups, "hostile.zip");
        using (var archive = ZipFile.Open(hostile, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("000/x").Open())) writer.Write("x");
            using var manifest = new StreamWriter(archive.CreateEntry("companion-save-manifest.json").Open());
            manifest.Write(JsonSerializer.Serialize(new { schemaVersion = 1, automatic = false, created = t0.ToString("O"), files = new[] { new { entry = "000/x", source = Path.Combine(root, "outside.txt"), sha256 = "", size = 1 } } }));
        }
        var hostileEntry = SaveBackups.List(backups).Single(entry => entry.Name == "hostile.zip");
        Throws<InvalidDataException>(() => SaveBackups.Restore(hostileEntry, new[] { saves }, backups), "backup cannot write outside the save roots");
        Check(!File.Exists(Path.Combine(root, "outside.txt")), "hostile restore wrote nothing");
        MovedBackups(Path.Combine(root, "moved-backups"));
        StoppedRestore(Path.Combine(root, "stopped-restore"));
        UnchangedSaves(Path.Combine(root, "unchanged-saves"));

        // Presets and extensions: presets edit the draft only; extensions apply with options; RecompLauncher detection.
        var adapter = new FeatureAdapter(Path.Combine(root, "feature"));
        var controller = new LauncherController(adapter);
        var extension = new FakeExtension();
        controller.AddExtension(extension);
        controller.ApplyPreset("classic");
        Check(controller.HasChanges && controller.Snapshot.Values["display.aspect"].GetString() == "4:3" && !File.Exists(Path.Combine(adapter.ProfileDirectory(controller.Profile), "settings.json")), "preset changes the draft, not the saved file");
        Check(controller.MatchingPreset()?.Id == "classic", "matching preset recognised");
        Throws<ArgumentException>(() => controller.ApplyPreset("missing"), "unknown preset refused");
        controller.Reload();
        extension.Dirty = true;
        Check(controller.HasChanges && !controller.HasOptionChanges, "extension changes count as unapplied");
        extension.Errors = new[] { "bad binding" };
        Throws<SettingsValidationException>(() => controller.Apply(), "invalid extension blocks Apply");
        Check(extension.Applied == 0, "nothing applied when validation fails");
        extension.Errors = Array.Empty<string>();
        controller.Apply();
        Check(extension.Applied == 1 && !controller.HasChanges, "extension applied with the options");
        SaveAsYouGo(Path.Combine(root, "instant"));
        Check(UpdateEnvironment.IsManagedByRecompLauncher(root, name => name == "RECOMPLAUNCHER" ? "1" : null), "RECOMPLAUNCHER=1 marks a managed install");
        Check(!UpdateEnvironment.IsManagedByRecompLauncher(root, _ => null), "plain folder is self-managed");
        Directory.CreateDirectory(Path.Combine(root, "recompdata"));
        Check(UpdateEnvironment.IsManagedByRecompLauncher(root, _ => null), "recompdata folder marks a managed install");
    }

    // 0.9.0: every change saves at once through the adapter, a refusal keeps the saved value, Undo takes it back.
    static void SaveAsYouGo(string root)
    {
        var adapter = new InstantAdapter(root);
        var controller = new LauncherController(adapter);
        var file = Path.Combine(adapter.ProfileDirectory(controller.Profile), "settings.json");
        Check(!controller.CanUndo && controller.UndoDescription is null, "nothing to undo at first");
        controller.Commit("fullscreen", OptionValue.From(true));
        Check(File.Exists(file) && controller.Snapshot.Values["fullscreen"].GetBoolean() && !controller.HasChanges && adapter.Writes == 1, "a commit writes at once and leaves no draft");
        Check(controller.CanUndo && controller.UndoDescription == "Fullscreen", "the change can be undone by name");
        controller.Commit("fullscreen", OptionValue.From(true));
        Check(adapter.Writes == 1, "committing the saved value again writes nothing");
        adapter.GameRunning = true;
        Throws<IOException>(() => controller.Commit("scale", OptionValue.From(4)), "a refusal reaches the shell");
        Check(controller.Snapshot.Values["scale"].GetInt32() == 2 && !controller.HasChanges && adapter.Writes == 1, "a refused change keeps the saved value");
        adapter.GameRunning = false;
        adapter.Forbid = true;
        Throws<SettingsValidationException>(() => controller.Commit("scale", OptionValue.From(5)), "the adapter's own validation refuses");
        Check(controller.Snapshot.Values["scale"].GetInt32() == 2, "validation refusal keeps the saved value");
        adapter.Forbid = false;
        Throws<SettingsValidationException>(() => controller.Commit("scale", OptionValue.From(99)), "out-of-range value refused before the adapter");
        controller.Commit("scale", OptionValue.From(3));
        // Another program rewrites the file: the next change lands on top of it instead of failing.
        var outside = new JsonSettingsStore(file);
        var current = outside.Read();
        var edited = new Dictionary<string, JsonElement>(current.Values) { ["mode"] = OptionValue.From("arcade") };
        outside.Write(edited, current.Revision);
        controller.Commit("fullscreen", OptionValue.From(false));
        Check(controller.Snapshot.Values["mode"].GetString() == "arcade" && !controller.Snapshot.Values["fullscreen"].GetBoolean(), "a change after an outside edit keeps both");
        controller.Undo();
        Check(controller.Snapshot.Values["fullscreen"].GetBoolean() && controller.Snapshot.Values["mode"].GetString() == "arcade", "undo restores only the option it changed");
        controller.Undo();
        Check(controller.Snapshot.Values["scale"].GetInt32() == 2 && controller.UndoDescription == "Fullscreen", "undo walks back in order");
        controller.CommitPreset("big");
        Check(controller.Snapshot.Values["scale"].GetInt32() == 4 && controller.Snapshot.Values["mode"].GetString() == "story" && controller.UndoDescription == "Big screen", "a preset saves at once as one step");
        controller.Undo();
        Check(controller.Snapshot.Values["scale"].GetInt32() == 2 && controller.Snapshot.Values["mode"].GetString() == "arcade", "undoing a preset restores every value it set");

        var extension = new UndoableExtension();
        controller.AddExtension(extension);
        extension.Draft = "remapped";
        controller.CommitExtensions();
        Check(extension.Saved == "remapped" && !controller.HasChanges && controller.UndoDescription == "Bindings", "an extension edit saves at once");
        extension.Draft = "broken";
        extension.Refuse = true;
        Throws<IOException>(() => controller.CommitExtensions(), "an extension refusal reaches the shell");
        Check(extension.Draft == "remapped" && !extension.HasChanges, "a refused extension edit is reloaded to its saved state");
        extension.Refuse = false;
        controller.Undo();
        Check(extension.Saved == "original", "undo restores an extension");
        controller.Commit("fullscreen", OptionValue.From(false));
        controller.SelectProfile("second");
        Check(!controller.CanUndo, "switching profiles forgets the undo list");

        // A number can move by more than one; the step belongs to numbers and must move them.
        var stepped = new OptionDefinition("hp", "Game", "Enemy HP %", OptionKind.Integer, OptionValue.From(200), Minimum: 25, Maximum: 400) { Step = 25 };
        void Define(OptionDefinition option) => OptionValidation.ValidateDefinition(new GameDefinition("steps", "Steps", "", new[] { option }), new[] { new ProfileDescriptor("a", "A", "a") });
        Define(stepped);
        Throws<ArgumentException>(() => Define(stepped with { Step = 0 }), "a step of nothing refused");
        Throws<ArgumentException>(() => Define(new OptionDefinition("on", "Game", "On", OptionKind.Boolean, OptionValue.From(true)) { Step = 25 }), "a step on an option that is not a number refused");

        // Two-choice On/Off options render as switches; path options validate their picker.
        var choice = new OptionDefinition("vsync", "Display", "VSync", OptionKind.Choice, OptionValue.From("1"), Choices: new[] { new ChoiceItem("0", "Off"), new ChoiceItem("1", "On") });
        Check(choice.IsOnOffChoice(out var on, out var off) && on == "1" && off == "0", "an On/Off choice is recognised with its stored values");
        Check(!(choice with { Choices = new[] { new ChoiceItem("a", "Fast"), new ChoiceItem("b", "Slow") } }).IsOnOffChoice(out _, out _), "other two-choice options stay drop-downs");
        var rom = OptionDefinition.FilePath("rom", "Game", "ROM", "", PathPicker.File("SNES ROMs", "sfc", "smc"));
        var folder = OptionDefinition.FolderPath("msu", "Game", "MSU-1 folder", "");
        OptionValidation.ValidateDefinition(new GameDefinition("paths", "Paths", "", new[] { rom, folder }), new[] { new ProfileDescriptor("a", "A", "a") });
        Check(rom.Kind == OptionKind.Path && rom.Picker!.Extensions!.SequenceEqual(new[] { "sfc", "smc" }) && folder.Picker!.Target == PathTarget.Folder, "file and folder path options");
        Check(OptionValidation.ValidateValue(rom, OptionValue.From(@"C:\Games\x.sfc")) is null && OptionValidation.ValidateValue(rom, OptionValue.From(3)) is not null, "a path value is text");
        Throws<ArgumentException>(() => OptionValidation.ValidateDefinition(new GameDefinition("paths", "Paths", "", new[] { rom with { Picker = PathPicker.File("ROMs", ".SFC") } }), new[] { new ProfileDescriptor("a", "A", "a") }), "picker extensions are lowercase without the dot");
        Throws<ArgumentException>(() => OptionValidation.ValidateDefinition(new GameDefinition("paths", "Paths", "", new[] { new OptionDefinition("t", "Game", "T", OptionKind.Text, OptionValue.From("")) { Picker = PathPicker.Folder } }), new[] { new ProfileDescriptor("a", "A", "a") }), "only a Path option takes a picker");
    }

    sealed class InstantAdapter(string root) : JsonGameAdapterBase(new("instant-game", "Instant", "Synthetic", new[] {
        new OptionDefinition("fullscreen", "Display", "Fullscreen", OptionKind.Boolean, OptionValue.From(false)),
        new OptionDefinition("scale", "Display", "Scale", OptionKind.Integer, OptionValue.From(2), Minimum: 1, Maximum: 8),
        new OptionDefinition("mode", "Game", "Mode", OptionKind.Choice, OptionValue.From("story"), Choices: new[] { new ChoiceItem("story", "Story"), new ChoiceItem("arcade", "Arcade") }) }),
        new[] { new ProfileDescriptor("first", "First", "first"), new ProfileDescriptor("second", "Second", "second") }, root), IGamePresets
    {
        public int Writes; public bool GameRunning, Forbid;
        public IReadOnlyList<OptionPreset> Presets { get; } = new[] { new OptionPreset("big", "Big screen", "", new Dictionary<string, JsonElement> { ["scale"] = OptionValue.From(4), ["mode"] = OptionValue.From("story") }) };
        public override IReadOnlyList<string> ValidateCustom(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
            Forbid ? new[] { "Scale cannot change in this edition." } : Array.Empty<string>();
        public override void ApplySettings(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, string expectedRevision)
        {
            if (GameRunning) throw new IOException("Close the game first.");
            base.ApplySettings(profile, values, expectedRevision);
            Writes++;
        }
        public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(true, "ok");
        public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => new("x.exe", DataRoot, Array.Empty<string>());
    }

    sealed class UndoableExtension : IUndoableExtension
    {
        public string Saved = "original", Draft = "original"; public bool Refuse;
        public string Name => "bindings";
        public bool HasChanges => Draft != Saved;
        public IReadOnlyList<string> Validate() => Array.Empty<string>();
        public void Apply() { if (Refuse) throw new IOException("Locked."); Saved = Draft; }
        public void Reload() => Draft = Saved;
        public object SavedState() => Saved;
        public void RestoreDraft(object state) => Draft = (string)state;
    }

    // ---------------------------------------------------------------- RetroAchievements

    // Regressions from game launchers started outside their own folder: a shortcut, a file manager, another
    // launcher or a terminal somewhere else gives an arbitrary current directory, and a pasted path arrives quoted.
    // RecompLauncher's windowless setup protocol, driven through a synthetic game (no ROM data, no real launcher).
    static void RecompLauncherSetup(string root)
    {
        var folder = Path.Combine(root, "recomplauncher");
        Directory.CreateDirectory(folder);
        var rom = Path.Combine(folder, "synthetic rom.sfc");
        File.WriteAllBytes(rom, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        (int Code, string[] Lines) Run(PrepareProbe game, params string[] args)
        {
            var output = new StringWriter { NewLine = "\n" };
            var code = RecompLauncherPrepare.Run(game, args, output: output);
            return (code, output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }

        Check(RecompLauncherPrepare.IsRequested(new[] { "--x", RecompLauncherPrepare.Flag }) && !RecompLauncherPrepare.IsRequested(new[] { "--smoke-test" }), "flag detection");
        var parsed = RecompLauncherPrepare.ParseInputs(new[] { "--recomplauncher-prepare", "--rom=a.sfc", "--input", "disk=b.zip", "--input=bios=c d.bin" });
        Check(parsed["game"] == "a.sfc" && parsed["disk"] == "b.zip" && parsed["bios"] == "c d.bin", "--rom= and --input ID=PATH forms");
        Check(RecompLauncherPrepare.ParseInputs(new[] { "--rom", rom })["game"] == rom, "--rom PATH form");

        var built = new PrepareProbe { Prepared = true };
        var already = Run(built, RecompLauncherPrepare.Flag);
        Check(already.Code == 0 && already.Lines.SequenceEqual(new[] { "progress 1 Already built" }) && built.Prepares == 0, "a current build needs no input and does nothing");

        var missing = Run(new PrepareProbe(), RecompLauncherPrepare.Flag);
        Check(missing.Code == RecompLauncherPrepare.WrongInput && missing.Lines[^1].StartsWith("wrong-input game ", StringComparison.Ordinal), "a first build without the ROM asks for it");
        var absent = Run(new PrepareProbe(), RecompLauncherPrepare.Flag, "--rom=" + Path.Combine(folder, "absent.sfc"));
        Check(absent.Code == RecompLauncherPrepare.WrongInput && absent.Lines[^1].StartsWith("wrong-input game ", StringComparison.Ordinal), "a missing file is a wrong input");
        var wrong = Run(new PrepareProbe { Reject = "This is a patched copy.\nChoose the original." }, RecompLauncherPrepare.Flag, "--rom=" + rom);
        Check(wrong.Code == 2 && wrong.Lines[^1] == "wrong-input game This is a patched copy. Choose the original.", "a rejected ROM is reported on one line");
        var malformed = Run(new PrepareProbe(), RecompLauncherPrepare.Flag, "--input=nothing");
        Check(malformed.Code == RecompLauncherPrepare.Failed, "a malformed --input fails without building");

        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        var game = new PrepareProbe();
        var writer = new StringWriter { NewLine = "\n" };
        int code;
        try { code = RecompLauncherPrepare.Run(game, new[] { RecompLauncherPrepare.Flag, "--rom=\"" + rom + "\"" }, output: writer); }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
        game.ReportLate();
        var good = (Code: code, Lines: writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Check(good.Code == 0 && game.Prepares == 1 && game.Inputs!["game"] == rom, "the quoted ROM path reaches the game resolved");
        Check(good.Lines[^1] == "progress 1 Game data ready", "success is the last line");
        var fractions = good.Lines.Select(line => line.Split(' ')).ToList();
        Check(fractions.All(parts => parts[0] == "progress" && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)), "every line is 'progress <number> <text>' with a dot decimal, whatever the culture");
        var values = fractions.Select(parts => double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Check(values.Zip(values.Skip(1)).All(pair => pair.First <= pair.Second) && values.All(value => value is >= 0 and <= 1), "progress only moves forward within 0-1");
        Check(good.Lines.Contains("progress 0.52 Halfway") && good.Lines.Contains("progress 0.52 Still working"), "game fractions map into the step's range; text-only reports keep the last fraction");
        Check(!good.Lines.Any(line => line.Contains("late", StringComparison.Ordinal)), "a report after the build ended is dropped");

        var broken = Run(new PrepareProbe { Failure = new IOException("Disk full") }, RecompLauncherPrepare.Flag, "--rom=" + rom);
        Check(broken.Code == RecompLauncherPrepare.Failed && broken.Lines[^1] == "Setup could not build the game data: Disk full", "a failure prints its reason last");
    }

    sealed class PrepareProbe : IRecompLauncherGame
    {
        public bool Prepared;
        public string? Reject;
        public Exception? Failure;
        public int Prepares;
        public IReadOnlyDictionary<string, string>? Inputs;
        IProgress<OperationProgress>? last;
        public bool IsPrepared() => Prepared;
        public void ValidateInput(string inputId, string path) { if (Reject is not null) throw new InvalidDataException(Reject); }
        public Task PrepareAsync(IReadOnlyDictionary<string, string> inputs, IProgress<OperationProgress> progress, CancellationToken cancellationToken)
        {
            Prepares++;
            Inputs = inputs;
            if (Failure is not null) throw Failure;
            progress.Report(new("Halfway", 0.5));
            progress.Report(new("Still working"));
            progress.Report(new("Going back", 0.1));
            last = progress;
            Prepared = true;
            return Task.CompletedTask;
        }
        public void ReportLate() => last?.Report(new("late", 0.9));
    }

    static void Paths(string root)
    {
        var app = Path.Combine(root, "paths", "app");
        var elsewhere = Path.Combine(root, "paths", "elsewhere");
        Directory.CreateDirectory(app); Directory.CreateDirectory(elsewhere);
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(elsewhere);
        try
        {
            Check(LauncherPaths.ResolveUserPath("data", app) == Path.Combine(app, "data"), "relative path resolves against the base, not the current directory");
            Check(LauncherPaths.ResolveUserPath("data") == Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "data")), "default base is the launcher folder");
            Check(LauncherPaths.ResolveUserPath("  \"" + Path.Combine(app, "rom.sfc") + "\"  ") == Path.Combine(app, "rom.sfc"), "Explorer 'Copy as path' quotes are stripped");
            Check(LauncherPaths.ResolveUserPath("'" + app + "'") == app, "single quotes are stripped");
            Check(LauncherPaths.ResolveUserPath(Path.Combine("..", "elsewhere"), app) == elsewhere, "parent segments normalise");
            Environment.SetEnvironmentVariable("COMPANION_TEST_ROOT", app);
            Check(LauncherPaths.ResolveUserPath(Path.Combine("%COMPANION_TEST_ROOT%", "x")) == Path.Combine(app, "x") || !OperatingSystem.IsWindows(), "environment variables expand");
            Environment.SetEnvironmentVariable("COMPANION_TEST_ROOT", null);
            Check(LauncherPaths.ResolveUserPath("~/saves") == Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "saves")), "~ expands to the profile folder");
            Throws<ArgumentException>(() => LauncherPaths.ResolveUserPath("  \"\"  "), "an empty pasted path is refused");

            // PATH search: relative entries (the current directory) are never used, quoted entries are.
            var tools = Path.Combine(root, "paths", "tool dir");
            Directory.CreateDirectory(tools);
            var name = OperatingSystem.IsWindows() ? "synthtool.exe" : "synthtool";
            File.WriteAllText(Path.Combine(tools, name), "synthetic");
            File.WriteAllText(Path.Combine(elsewhere, name), "planted in the current directory");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Path.Combine(tools, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(Path.Combine(elsewhere, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            var pathVariable = string.Join(Path.PathSeparator, ".", "", "relative" + Path.DirectorySeparatorChar + "bin", "\"" + tools + "\"");
            Check(LauncherPaths.FindExecutable("synthtool", pathVariable: pathVariable) == Path.Combine(tools, name), "PATH search skips relative entries and unquotes");
            Check(LauncherPaths.FindExecutable("synthtool", pathVariable: ".") is null, "a tool only in the current directory is not found");
            Check(LauncherPaths.FindExecutable("missing-synthtool", pathVariable: tools) is null, "missing tool returns null");
            Check(LauncherPaths.FindExecutable(Path.Combine(tools, "synthtool"), pathVariable: "") == Path.Combine(tools, name), "a full path is used as given");
            Check(LauncherPaths.FindExecutable("synthtool", new[] { tools }, pathVariable: "") == Path.Combine(tools, name), "extra directories are searched first");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Path.Combine(tools, name), UnixFileMode.UserRead | UnixFileMode.UserWrite);
                Check(LauncherPaths.FindExecutable("synthtool", pathVariable: tools) is null, "a file without the execute bit is not a tool");
            }

            // ROM paths: a folder is not a ROM, and a quoted relative path is not read from the current directory.
            Throws<InvalidDataException>(() => RomIdentity.Compute(app), "a folder is refused with an actionable message");
            File.WriteAllBytes(Path.Combine(app, "synthetic.bin"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(elsewhere, "synthetic.bin"), new byte[] { 9, 9, 9, 9 });
            Check(RomIdentity.Compute("\"" + Path.Combine(app, "synthetic.bin") + "\"").Path == Path.Combine(app, "synthetic.bin"), "a quoted ROM path is accepted");

            // Script helpers: absolute interpreter, UTF-8 mode, working directory beside the script.
            var script = Path.Combine(app, "helper.py");
            File.WriteAllText(script, "print('synthetic')\n");
            var python = ScriptLaunch.Python(script, new[] { "--flag" }, interpreter: Path.Combine(tools, name));
            Check(python.Executable == Path.Combine(tools, name) && python.WorkingDirectory == app, "Python plan uses absolute paths");
            Check(python.Arguments.SequenceEqual(new[] { "-X", "utf8", script, "--flag" }), "Python runs in UTF-8 mode");
            Check(python.Environment!["PYTHONUTF8"] == "1" && python.Environment["PYTHONIOENCODING"] == "utf-8", "Python output is UTF-8");
            Throws<FileNotFoundException>(() => ScriptLaunch.Python(Path.Combine(app, "missing.py")), "a missing helper script is reported");
            if (OperatingSystem.IsWindows())
            {
                var ps1 = Path.Combine(app, "setup.ps1");
                File.WriteAllText(ps1, "Write-Output synthetic\n");
                var plan = ScriptLaunch.PowerShell(ps1, new[] { "-Mode", "Test" });
                Check(Path.IsPathFullyQualified(plan.Executable) && plan.Executable.EndsWith(Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"), StringComparison.OrdinalIgnoreCase), "Windows PowerShell 5.1 by absolute path");
                Check(plan.Arguments.Take(6).SequenceEqual(new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", ps1 }), "no profile, no prompts");
                Check(plan.Environment!["PSModulePath"].EndsWith(Path.Combine("WindowsPowerShell", "v1.0", "Modules"), StringComparison.OrdinalIgnoreCase), "PowerShell 7 module path is not inherited");
            }
        }
        finally { Directory.SetCurrentDirectory(previous); }

        // A report that arrives after the operation ended must not replace its outcome.
        var seen = new List<string>();
        var gate = new ProgressGate<string>(seen.Add);
        gate.Report("working");
        gate.Close();
        gate.Report("late");
        Check(seen.SequenceEqual(new[] { "working" }) && gate.IsClosed, "progress gate drops late reports");
    }

    static async Task RetroAchievementsChecks(string root)
    {
        var server = new SyntheticRaServer();
        var game = new RaGame(Path.Combine(root, "ra"), server);
        var profile = new ProfileDescriptor("original", "Original", "original");
        var values = new Dictionary<string, JsonElement> { ["retroachievements.enabled"] = OptionValue.From(true) };
        using var service = new RetroAchievementsService(game);
        Check(service.SessionSummary(profile, values).Contains("not signed in"), "summary says when signed out");
        await ThrowsAsync<RetroAchievementsException>(() => service.SignInAsync(profile, "player", "wrong"), "wrong password refused");
        Check(!File.Exists(game.TokenPath), "failed sign-in stores nothing");
        var account = await service.SignInAsync(profile, "player", "correct horse");
        var stored = File.ReadAllText(game.TokenPath);
        Check(account.User == "player" && stored == "player\nsynthetic-token-123\n", "sign-in stores the user and token for the runtime");
        Check(!stored.Contains("correct horse") && !server.Requests.Any(request => request.Contains("correct+horse") && !request.StartsWith("r=login2")), "password never stored or resent");
        Check(server.UserAgents.All(agent => agent.Contains("SyntheticGame/") && agent.Contains("CompanionLauncher/")), "User-Agent names the game and the kit");
        Check(service.SessionSummary(profile, values).StartsWith("Casual", StringComparison.Ordinal), "Casual (softcore) is the default mode");
        var progress = await service.RefreshAsync(profile, values);
        Check(progress is not null && progress.Official.Count() == 2 && progress.Earned == 1 && progress.PointsEarned == 5 && progress.PointsTotal == 15, "progress counts official achievements only");
        Check(server.Requests.Any(request => request.StartsWith("r=gameid") && request.Contains("m=00112233445566778899aabbccddeeff")), "game resolved from the ROM hash");
        Check(server.Requests.Where(request => request.StartsWith("r=patch") || request.StartsWith("r=unlocks")).All(request => request.Contains("t=synthetic-token-123")), "progress requests use the token");
        Check(!server.Urls.Any(url => url.Contains("token") || url.Contains('?')), "no secret ever placed in a URL");
        server.Offline = true;
        try { await service.RefreshAsync(profile, values); throw new Exception("FAIL offline refresh should throw"); }
        catch (RetroAchievementsException error) { Check(error.IsOffline, "offline reported as offline"); }
        server.Offline = false;
        server.ExpireToken = true;
        try { await service.RefreshAsync(profile, values); throw new Exception("FAIL expired token should throw"); }
        catch (RetroAchievementsException error) { Check(error.IsCredentialError, "expired token reported as a credential problem"); }
        Check(game.Seeded is false && service.SessionSummary(new ProfileDescriptor("seed", "Seed", "original", "s1"), values).Contains("no RetroAchievements set"), "content without a set keeps unlocks off");
        service.SignOut(profile);
        Check(!File.Exists(game.TokenPath) && service.Account(profile) is null, "sign out removes the token");
        Throws<ArgumentException>(() => new RetroAchievementsClient("Bad Name!"), "client name validated");
        Throws<ArgumentException>(() => new RetroAchievementsClient("Ok", endpoint: new Uri("http://example.invalid/dorequest.php")), "plain HTTP refused");
        File.WriteAllText(game.TokenPath, "user\ntoken with space\n");
        Check(new TokenFileStore(game.TokenPath).Load() is null, "unsafe token file ignored rather than trusted");
    }

    // ---------------------------------------------------------------- controllers

    static ControllerDeviceInfo Device(string id, string name, ushort vendor, ushort product, string type, string? serial = null, bool rumble = true) =>
        new(id, name, vendor, product, "03000000" + Convert.ToHexString(Encoding.ASCII.GetBytes(id)).ToLowerInvariant().PadRight(24, '0')[..24], type, "usb", serial, Rumble: rumble);

    static void Controllers(string root, string repositoryRoot)
    {
        // Identification. 045e:028e is genuinely shared (the SN30 Pro USB uses it), so it must be ambiguous, never "exact".
        var sn30AsXbox = Device("1", "Xbox 360 Controller", 0x045e, 0x028e, "XBOX360");
        var shared = ControllerIdentifier.Identify(sn30AsXbox);
        Check(shared.LayoutId == "xbox360" && shared.Confidence == IdentificationConfidence.Ambiguous && shared.Reason.Contains("8BitDo"), "shared Xbox 360 ID is ambiguous and explains why");
        Check(ControllerIdentifier.Identify(sn30AsXbox, "8bitdo-sn30pro-usb") is { LayoutId: "8bitdo-sn30pro-usb", Confidence: IdentificationConfidence.Manual }, "manual override wins");
        Check(ControllerIdentifier.Identify(Device("2", "8BitDo SN30 Pro USB", 0x045e, 0x028e, "XBOX360")).LayoutId == "8bitdo-sn30pro-usb", "explicit 8BitDo name beats the shared ID");
        Check(ControllerIdentifier.Identify(Device("3", "Xbox Series X Controller", 0x045e, 0x0b12, "XBOXONE")).Confidence == IdentificationConfidence.Exact, "Xbox Series exact by ID");
        Check(ControllerIdentifier.Identify(Device("4", "DualSense Wireless Controller", 0x054c, 0x0ce6, "PS5")).LayoutId == "dualsense", "DualSense by ID");
        Check(ControllerIdentifier.Identify(Device("5", "Pro Controller", 0x057e, 0x2009, "NINTENDO_SWITCH_PRO")).LayoutId == "switch-pro", "Switch Pro by ID");
        var steam = ControllerIdentifier.Identify(Device("6", "Steam Virtual Gamepad", 0x28de, 0x11ff, "XBOX360"));
        Check(steam.Confidence == IdentificationConfidence.Ambiguous && steam.Reason.Contains("Steam Input"), "Steam Input virtual pad flagged");
        var valve = new[] { Device("7", "Steam Controller", 0x28de, 0x1142, "Standard") };
        Check(SteamOverlap.Applies(valve, () => true, startedBySteam: false), "A Valve controller beside Steam is explained");
        Check(!SteamOverlap.Applies(valve, () => false, startedBySteam: false) && !SteamOverlap.Applies(valve, () => true, startedBySteam: true), "No Steam note without Steam, or when Steam started the launcher");
        Check(!SteamOverlap.Applies(new[] { Device("8", "Steam Virtual Gamepad", 0x28de, 0x11ff, "XBOX360"), Device("9", "Xbox", 0x045e, 0x028e, "XBOX360") },
            () => throw new InvalidOperationException("Steam was looked for"), startedBySteam: false), "Other controllers never look for Steam");
        Check(ControllerIdentifier.Identify(Device("7", "Mystery Pad", 0x1234, 0x5678, "STANDARD")) is { LayoutId: "generic", Confidence: IdentificationConfidence.Unknown }, "unknown falls back to generic, labelled unknown");
        Check(ControllerIdentifier.Identify(Device("8", "Some PS4 pad", 0x1111, 0x2222, "PS4")).LayoutId == "playstation4", "SDL type used when ID and name are unknown");
        var switch2 = ControllerLayouts.Get("switch2-pro");
        Check(switch2.IsFallback && switch2.FallbackNote!.Contains("Not verified"), "Switch 2 layout is an explicit, labelled fallback");
        Check(ControllerLayouts.Menu.Select(item => item.Id).ToHashSet().IsSupersetOf(new[] { "auto", "xbox", "playstation4", "dualsense", "switch-pro", "switch2-pro", "snes", "8bitdo-sn30pro", "8bitdo-sn30pro-usb", "generic", "custom" }), "layout menu offers every family");
        Check(ControllerLayouts.All.All(layout => ControllerDiagrams.All.Any(diagram => diagram.Id == layout.DiagramId)), "every layout has a diagram");
        Check(ControllerIdentifier.Deduplicate(new[] { Device("a", "Pad", 1, 2, "X", "SER"), Device("b", "Pad", 1, 2, "X", "SER"), Device("c", "Pad", 1, 2, "X") }).Count == 2, "one device seen through two APIs counted once");

        // Labels follow the layout; the physical position never changes.
        Check(ControllerLayouts.Get("xbox360").Label(PhysicalControl.South) == "A" && ControllerLayouts.Get("8bitdo-sn30pro-usb").Label(PhysicalControl.South) == "B"
            && ControllerLayouts.Get("dualsense").Label(PhysicalControl.South) == "✕" && ControllerLayouts.Get("switch-pro").Label(PhysicalControl.East) == "A", "south/east labels per family");
        Check(PromptSets.Spoken("✕") == "Cross", "symbol prompts have spoken names");

        // Slugs match the C runtime (vectors shared with tests/runtime).
        foreach (var line in File.ReadAllLines(Path.Combine(repositoryRoot, "tests", "runtime", "slug-vectors.txt")).Where(line => line.Length > 0 && line[0] != '#'))
        {
            var parts = line.Split('\t');
            Check(ControllerIdentifier.Slug(parts[0]) == parts[1], "slug parity: " + parts[0]);
        }

        // Stick and trigger maths.
        var stick = new StickSettings(0.1, 0.02, 1.0);
        Check(stick.Apply(0.05, 0.05) == (0, 0), "inside the deadzone reads zero");
        var (fx, fy) = stick.Apply(1, 0);
        Check(Math.Abs(fx - 1) < 1e-9 && fy == 0, "full deflection reaches 1 after rescale");
        var (hx, _) = (stick with { Sensitivity = 2 }).Apply(0.3, 0);
        Check(Math.Abs(hx - Math.Min(1, (0.3 - 0.1) / 0.88 * 2)) < 1e-9, "sensitivity applied after the deadzone");
        var (ix, iy) = (stick with { InvertX = true, InvertY = true }).Apply(0.5, 0.5);
        Check(ix < 0 && iy < 0, "inversion flips the axes");
        Check(new StickSettings(0.9, 0.1).Validate("Left stick").Count > 0 && new TriggerSettings(0.5, 0.3).Validate("Triggers").Count > 0, "unusable deadzones refused");
        Check(new TriggerSettings(0.1, 0.5).Apply(0.1) == 0 && Math.Abs(new TriggerSettings(0.1, 0.5).Apply(0.55) - 0.5) < 1e-9, "trigger deadzone rescales");

        // Binding editor: conflicts, swap, replace, chords.
        var actions = SnesRecompGamepadMap.SnesActions().Concat(new[] {
            new InputActionDefinition("hotkey.save", "Quick save", "Hotkeys", new[] { new PadBinding(PhysicalControl.RightShoulder, PhysicalControl.LeftTrigger) }, Context: "hotkey", AllowChord: true),
            new InputActionDefinition("hotkey.menu", "Menu", "Hotkeys", new[] { new PadBinding(PhysicalControl.Guide) }, Context: "hotkey") }).ToArray();
        var config = ControllerConfiguration.CreateDefault(actions);
        var profile = config.DefaultProfile;
        var southConflict = BindingEditor.FindConflicts(profile, actions, "snes.a", new PadBinding(PhysicalControl.South));
        Check(southConflict.Single().ActionId == "snes.b", "conflict found within the same context");
        Check(BindingEditor.FindConflicts(profile, actions, "hotkey.menu", new PadBinding(PhysicalControl.South)).Count == 0, "different contexts do not conflict");
        var (swapped, swap) = BindingEditor.Assign(profile, actions, "snes.a", new PadBinding(PhysicalControl.South), 0, ConflictPolicy.Swap);
        Check(swapped.BindingsFor("snes.a")[0].Control == PhysicalControl.South && swapped.BindingsFor("snes.b")[0].Control == PhysicalControl.East && swap.DisplacedTo == "east", "swap trades the two buttons");
        var (replaced, _) = BindingEditor.Assign(profile, actions, "snes.a", new PadBinding(PhysicalControl.South), 0, ConflictPolicy.Replace);
        Check(replaced.BindingsFor("snes.b").Count == 0 && BindingEditor.Validate(replaced, actions).Count == 0, "replace unbinds the other action (allowed, not an error)");
        Throws<InvalidOperationException>(() => BindingEditor.Assign(profile, actions, "snes.a", new PadBinding(PhysicalControl.South, PhysicalControl.LeftTrigger), 0, ConflictPolicy.Replace), "chords only where the action allows them");
        Throws<InvalidOperationException>(() => BindingEditor.Assign(profile, actions, "snes.a", new PadBinding(PhysicalControl.Touchpad), 0, ConflictPolicy.Replace, ControllerLayouts.Get("snes").Capabilities), "cannot bind a control the pad lacks");
        Check(PadBinding.Parse("left-trigger+right-shoulder") == new PadBinding(PhysicalControl.RightShoulder, PhysicalControl.LeftTrigger), "chord parse");
        Throws<FormatException>(() => PadBinding.Parse("left-trigger+banana"), "unknown control refused");
        Check(BindingEditor.RestoreAll(replaced, actions).BindingsFor("snes.b")[0].Control == PhysicalControl.South, "restore defaults");

        // snesrecomp [GamepadMap] Controls: positional names, round trip, Lagoon's Lb/Rb spelling.
        var ids = SnesRecompGamepadMap.SnesActionIds();
        var defaultsLine = SnesRecompGamepadMap.Write(profile, ids);
        Check(defaultsLine == SnesRecompGamepadMap.DefaultControls, "defaults reproduce the shipped Controls line exactly");
        Check(SnesRecompGamepadMap.Write(profile, ids, shoulderAsLb: true).Contains("Lb, Rb"), "Lb/Rb spelling for runtimes that use it");
        var custom = SnesRecompGamepadMap.Read("DpadUp, DpadDown, DpadLeft, DpadRight, Back, Start, A, B, Y, X, Lb, Rb", ids);
        Check(custom["snes.a"][0] == "south" && custom["snes.b"][0] == "east" && custom["snes.l"][0] == "left-shoulder", "existing Controls line imported (Lb read as L1)");
        Throws<FormatException>(() => SnesRecompGamepadMap.Read("A, B", ids), "short Controls line refused");
        // A stick direction has no name there. The refusal must be one the shells show, not one that ends the launcher.
        var stickRoot = Path.Combine(root, "stick-direction");
        Directory.CreateDirectory(stickRoot);
        var stickIni = Path.Combine(stickRoot, "config.ini");
        File.WriteAllText(stickIni, "[GamepadMap]\nControls = " + SnesRecompGamepadMap.DefaultControls + "\n");
        using (var stickSession = new ControllerSession(new ControllerGame(stickRoot, stickRoot, actions), new ProfileDescriptor("original", "Original", "original"), new SimulatedControllerBackend()))
        {
            var launcher = new LauncherController(new FeatureAdapter(Path.Combine(stickRoot, "data")));
            launcher.AddExtension(stickSession);
            var iniBefore = File.ReadAllText(stickIni);
            stickSession.Assign("snes.up", new PadBinding(PhysicalControl.LeftStickUp), 0, ConflictPolicy.Replace);
            Throws<InvalidOperationException>(() => launcher.CommitExtensions(), "a stick direction the runtime cannot name is refused");
            Check(stickSession.Profile.BindingsFor("snes.up")[0].Control == PhysicalControl.DpadUp && !stickSession.HasChanges && File.ReadAllText(stickIni) == iniBefore, "the refused stick direction leaves the saved binding in place");
        }

        // Diagrams: hit testing and fit are size independent (DPI robustness), fallback layouts keep a diagram.
        foreach (var diagram in ControllerDiagrams.All)
            foreach (var control in diagram.Controls)
            {
                var hit = diagram.HitTest(control.CenterX, control.CenterY, ControllerCapabilities.Everything);
                Check(hit == control.Control, $"{diagram.Id}: {control.Control} hit at its own centre");
            }
        foreach (var (w, h) in new[] { (640.0, 420.0), (1280.0, 900.0), (2560.0, 1800.0), (500.0, 1000.0) })
        {
            var (scale, ox, oy) = ControllerDiagram.Fit(w, h);
            var south = ControllerDiagrams.Xbox.Controls.Single(control => control.Control == PhysicalControl.South);
            var screenX = ox + south.CenterX * scale; var screenY = oy + south.CenterY * scale;
            Check(ControllerDiagrams.Xbox.HitTest((screenX - ox) / scale, (screenY - oy) / scale, ControllerCapabilities.Everything) == PhysicalControl.South
                && ox >= 0 && oy >= 0 && ControllerDiagram.Width * scale <= w + 0.001 && ControllerDiagram.Height * scale <= h + 0.001, $"diagram fits {w}x{h} and keeps hit regions aligned");
        }
        var snesCaps = ControllerLayouts.Get("snes").Capabilities;
        Check(!ControllerDiagrams.Snes.VisibleControls(snesCaps).Any(control => control.Control is PhysicalControl.LeftStickPress or PhysicalControl.Touchpad), "unavailable controls are hidden");
        Check(ControllerDiagrams.Xbox.Neighbor(PhysicalControl.South, 0, -1, ControllerCapabilities.Everything) is { } up && up != PhysicalControl.South, "keyboard navigation moves between controls");

        // Session with simulated devices (SIMULATED: these prove logic, not hardware support).
        var gameRoot = Path.Combine(root, "controllers");
        var runtimeDirectory = Path.Combine(gameRoot, "runtime");
        Directory.CreateDirectory(runtimeDirectory);
        File.WriteAllText(Path.Combine(runtimeDirectory, "config.ini"), "[GamepadMap]\nControls = DpadUp, DpadDown, DpadLeft, DpadRight, Back, Start, A, B, Y, X, L1, R1\nGamepadDeadzone = 3277\n");
        var game = new ControllerGame(gameRoot, runtimeDirectory, actions);
        var backend = new SimulatedControllerBackend();
        var gameProfile = new ProfileDescriptor("original", "Original", "original");
        using var session = new ControllerSession(game, gameProfile, backend);
        Check(session.Migrated && session.Profile.BindingsFor("snes.a")[0].Control == PhysicalControl.South, "first run imports the existing Controls line exactly");
        Check(!session.HasChanges && !File.Exists(session.StorePath), "migration reads only; nothing written until Apply");
        session.Poll();
        Check(session.Devices.Count == 0 && session.Profile.DeviceKey is null && session.Layout.Id == "generic", "keyboard-only: no device, default profile, generic diagram");
        Throws<InvalidOperationException>(() => { session.Mode = ControllerMode.Remap; session.BeginCapture("snes.a", 0); }, "capture needs a controller");

        var sn30 = Device("pad-1", "Xbox 360 Controller", 0x045e, 0x028e, "XBOX360");
        var sn30State = backend.Connect(sn30);
        session.Poll();
        Check(session.SelectedDevice?.InstanceId == "pad-1" && session.Identification!.Confidence == IdentificationConfidence.Ambiguous, "hot-plugged pad selected and identified");
        sn30State.Buttons[(int)PhysicalControl.South] = true;
        session.Poll();
        Check(session.Pressed.Contains(PhysicalControl.South) && session.Label(PhysicalControl.South) == "A", "south press lights south, labelled A under the Xbox guess");
        session.SetLayout("8bitdo-sn30pro-usb");
        Check(session.Label(PhysicalControl.South) == "B" && session.Pressed.Contains(PhysicalControl.South) && session.Diagram.Id == "sn30pro", "SN30 override: same physical press now shows B on the SN30 diagram");
        Check(session.Profile.DeviceKey == "045e:028e:xbox-360-controller" && session.Draft.DefaultProfile.Layout == "auto", "override saved to this device's own profile only");
        Check(session.Profile.BindingsFor("snes.b")[0].Control == PhysicalControl.East && session.Profile.BindingsFor("snes.a")[0].Control == PhysicalControl.South, "changing the layout did not change any binding");
        Check(!session.Capabilities.AnalogTriggers && session.Capabilities.DigitalTriggers, "SN30 Pro USB shows digital triggers, no analog-only settings");
        sn30State.Buttons[(int)PhysicalControl.South] = false;

        // Remap by capture: Remap mode only, chords, release-alone modifier, Test mode never edits.
        PadBinding? captured = null;
        session.Captured += (_, _, binding) => captured = binding;
        session.Mode = ControllerMode.Test;
        Throws<InvalidOperationException>(() => session.BeginCapture("snes.a", 0), "Test mode cannot capture");
        session.Mode = ControllerMode.Remap;
        session.BeginCapture("snes.y", 0);
        sn30State.Buttons[(int)PhysicalControl.North] = true;
        session.Poll();
        Check(captured == new PadBinding(PhysicalControl.North) && session.Capturing is null, "capture records the next new press");
        sn30State.Buttons[(int)PhysicalControl.North] = false; session.Poll();
        captured = null;
        session.BeginCapture("hotkey.save", 0);
        sn30State.LeftTrigger = 1; session.Poll();
        Check(captured is null, "a held modifier waits for a second button");
        sn30State.Buttons[(int)PhysicalControl.West] = true; session.Poll();
        Check(captured == new PadBinding(PhysicalControl.West, PhysicalControl.LeftTrigger), "chord captured as modifier + button");
        sn30State.LeftTrigger = 0; sn30State.Buttons[(int)PhysicalControl.West] = false; session.Poll();
        captured = null;
        session.BeginCapture("hotkey.save", 0);
        sn30State.Buttons[(int)PhysicalControl.LeftShoulder] = true; session.Poll();
        sn30State.Buttons[(int)PhysicalControl.LeftShoulder] = false; session.Poll();
        Check(captured == new PadBinding(PhysicalControl.LeftShoulder), "a modifier pressed and released alone becomes a plain binding");
        var change = session.Assign("snes.y", new PadBinding(PhysicalControl.North), 0, ConflictPolicy.Swap);
        Check(change.Conflict?.ActionId == "snes.x" && session.Profile.BindingsFor("snes.x")[0].Control == PhysicalControl.West, "captured swap: X takes Y's old button");

        // Vibration and sticks.
        Check(session.TestVibration() && backend.RumbleLog.Count == 1, "vibration test reaches the device");
        session.SetVibration(new VibrationSettings(Enabled: false));
        Check(!session.TestVibration() && backend.RumbleLog.Count == 1, "vibration off is respected");
        sn30State.LeftX = 0.05; session.Poll();
        Check(session.ProcessedStick(AnalogStick.Left) == (0, 0), "live preview applies the deadzone");

        // A second, different device keeps its own profile.
        var dualsense = Device("pad-2", "DualSense Wireless Controller", 0x054c, 0x0ce6, "PS5");
        backend.Connect(dualsense);
        session.Poll();
        session.SelectDevice("pad-2");
        Check(session.Layout.Id == "dualsense" && session.Label(PhysicalControl.South) == "✕" && !session.EditingDeviceProfile, "second device identified, uses the default until edited");
        Check(session.Profile.BindingsFor("snes.y")[0].Control == PhysicalControl.West, "SN30 edits did not leak into another device");
        session.SetLeftStick(new StickSettings(0.2));
        Check(session.Draft.Profiles.Count == 3, "each edited device gets its own profile");

        // Apply writes the runtime files first, then the document; disconnect/reconnect restores the profile.
        session.Apply();
        var configIni = File.ReadAllText(Path.Combine(runtimeDirectory, "config.ini"));
        Check(configIni.Contains("GamepadDeadzone = 3277") || configIni.Contains("GamepadDeadzone=3277"), "runtime file keeps the default profile's deadzone");
        Check(configIni.Contains("Controls") && File.Exists(Path.Combine(runtimeDirectory, "companion-input.ini")) && File.Exists(session.StorePath), "Apply wrote runtime files and the document");
        var exported = File.ReadAllText(Path.Combine(runtimeDirectory, "companion-input.ini"));
        Check(exported.Contains("device=045e:028e:xbox-360-controller") && exported.Contains("layout=8bitdo-sn30pro-usb") && exported.Contains("action.snes.y=north"), "per-device profile exported for the runtime");
        backend.Disconnect("pad-1"); backend.Disconnect("pad-2");
        session.Poll();
        Check(session.SelectedDevice is null && session.Profile.DeviceKey is null, "disconnect falls back to the default profile");
        backend.Connect(sn30 with { InstanceId = "pad-1-again" });
        session.Poll();
        Check(session.Layout.Id == "8bitdo-sn30pro-usb" && session.Identification!.Confidence == IdentificationConfidence.Manual, "reconnected SN30 remembers its saved layout");

        using (var reopened = new ControllerSession(game, gameProfile, new SimulatedControllerBackend()))
            Check(!reopened.Migrated && reopened.Draft.Profiles.Count == 3, "profiles persist across launcher runs");
        var foreignWriter = new ControllerConfigurationStore(session.StorePath);
        var (doc, rev) = foreignWriter.Read();
        foreignWriter.Write(doc! with { Extra = new Dictionary<string, JsonElement> { ["future"] = OptionValue.From(1) } }, rev);
        session.SetPrompts(PromptStyle.Snes);
        Throws<SettingsConflictException>(() => session.Apply(), "stale controller draft cannot overwrite an external change");
        session.Reload();
        Check(session.Draft.Extra?.ContainsKey("future") == true, "unknown fields from newer tools are preserved");
        Throws<InvalidDataException>(() => ControllerConfigurationJson.Parse("{\"profiles\":[]}"), "document without a default profile refused");

        // A document that cannot be read (damaged, or from a newer launcher) must not keep the launcher from opening.
        var unreadableRoot = Path.Combine(root, "unreadable-controllers");
        var unreadable = new ControllerGame(unreadableRoot, unreadableRoot, actions);
        var unreadablePath = unreadable.ControllerConfigurationPath(gameProfile);
        Directory.CreateDirectory(Path.GetDirectoryName(unreadablePath)!);
        foreach (var text in new[] { "", "{\"schemaVersion\":1,\"profiles\":[", "{\"schemaVersion\":99,\"profiles\":[]}", ControllerConfigurationJson.Serialize(session.Draft).Replace("\"prompts\": \"", "\"prompts\": \"new-") })
        {
            File.WriteAllText(unreadablePath, text);
            ControllerSession opened;
            try { opened = new ControllerSession(unreadable, gameProfile, new SimulatedControllerBackend()); }
            catch (Exception error) { throw new Exception("FAIL: an unreadable controller document keeps the launcher from opening: " + error.Message); }
            Check(opened.Profile.BindingsFor("snes.a").Count > 0 && !opened.HasChanges, "an unreadable controller document opens with the default controls");
            opened.Reload();
            opened.SetPrompts(PromptStyle.Xbox);
            Throws<InvalidOperationException>(() => opened.Apply(), "nothing is saved over an unreadable controller document");
            Check(File.ReadAllText(unreadablePath) == text, "an unreadable controller document is left as it is");
            var launcher = new LauncherController(new FeatureAdapter(Path.Combine(root, "unreadable-launcher")));
            launcher.AddExtension(opened);
            Throws<InvalidOperationException>(() => launcher.CommitExtensions(), "the launcher reports a control change it cannot save");
            Check(!launcher.HasChanges && File.ReadAllText(unreadablePath) == text, "a control change that cannot be saved is dropped, so the game can still be played");
            File.WriteAllText(unreadablePath, ControllerConfigurationJson.Serialize(session.Draft));
            opened.Reload();
            Check(opened.Draft.Profiles.Count == session.Draft.Profiles.Count, "the document is used again once it can be read");
            opened.Dispose();
        }

        // Golden runtime file shared with the C header test.
        var golden = GoldenConfiguration(actions);
        var goldenText = CompanionInputIni.Write(golden, actions);
        var goldenPath = Path.Combine(repositoryRoot, "tests", "runtime", "companion-input.golden.ini");
        if (Environment.GetEnvironmentVariable("COMPANION_UPDATE_GOLDEN") == "1") File.WriteAllText(goldenPath, goldenText);
        Check(File.ReadAllText(goldenPath).Replace("\r\n", "\n") == goldenText, "companion-input.ini matches the golden file the C runtime test reads");
    }

    static ControllerConfiguration GoldenConfiguration(IReadOnlyList<InputActionDefinition> actions)
    {
        var configuration = ControllerConfiguration.CreateDefault(actions);
        var device = configuration.DefaultProfile with
        {
            Id = "device-045e-028e-xbox-360-controller", Name = "Xbox 360 Controller", DeviceKey = "045e:028e:xbox-360-controller", Layout = "8bitdo-sn30pro-usb",
            LeftStick = new StickSettings(0.2, 0.05, 1.5, InvertY: true), Triggers = new TriggerSettings(0.1, 0.6), Vibration = new VibrationSettings(true, 40),
            Bindings = new Dictionary<string, List<string>>(configuration.DefaultProfile.Bindings) { ["snes.y"] = new() { "north" }, ["snes.x"] = new() { "west" } },
        };
        return configuration with { Profiles = new() { configuration.DefaultProfile, device }, Players = new() { new(1, "045e:028e:xbox-360-controller", device.Id) } };
    }

    /// <summary>0.20.4: an automatic backup is only made when a save changed, and packing keeps every byte, whatever the file is like.</summary>
    static void UnchangedSaves(string root)
    {
        var saves = Path.Combine(root, "saves");
        var backups = Path.Combine(root, "backups");
        Directory.CreateDirectory(saves);
        var packed = new byte[1_500_000];
        new Random(5).NextBytes(packed);   // like a compressed save state
        var contents = new Dictionary<string, byte[]> { ["card.mcd"] = new byte[131072], ["empty.sav"] = Array.Empty<byte>(), ["plain.state"] = new byte[1_500_000], ["packed.state"] = packed };
        foreach (var (name, bytes) in contents) File.WriteAllBytes(Path.Combine(saves, name), bytes);
        var minute = 0;
        var t0 = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        SaveBackupEntry Auto() => SaveBackups.Create(new[] { saves }, backups, automatic: true, now: t0.AddMinutes(++minute))!;
        int Count() => Directory.GetFiles(backups, "*.zip").Length;

        var first = Auto();
        Check(first == SaveBackups.List(backups).Single() && first.FileCount == 4, "a new backup is described as the list describes it");
        using (var zip = ZipFile.OpenRead(first.Path))
        {
            ZipArchiveEntry Entry(string name) => zip.Entries.Single(entry => entry.FullName.EndsWith("/" + name, StringComparison.Ordinal));
            Check(Entry("packed.state").CompressedLength >= packed.Length && Entry("plain.state").CompressedLength < 100_000 && Entry("card.mcd").CompressedLength < 10_000, "only a file that is compressed already is stored as it is");
        }
        Check(Auto() == first && Count() == 1, "unchanged saves are not packed again before the next session");
        Check(SaveBackups.Create(new[] { saves }, backups, automatic: false, now: t0.AddMinutes(++minute)) is { Automatic: false } && Count() == 2, "a backup asked for by hand is always made");
        Check(Auto() == first, "a backup made by hand does not stand in for the automatic one");

        var card = Path.Combine(saves, "card.mcd");
        var time = File.GetLastWriteTimeUtc(card);
        File.SetLastWriteTimeUtc(card, time.AddSeconds(1));
        Check(Auto() != first && Count() == 3, "a save of the same size written later is backed up");
        File.AppendAllText(card, "x"); File.SetLastWriteTimeUtc(card, time.AddSeconds(1));
        Auto(); Check(Count() == 4, "a save of another size is backed up");
        File.Move(card, Path.Combine(saves, "card2.mcd"));
        Auto(); Check(Count() == 5, "a renamed save is backed up");
        File.Delete(Path.Combine(saves, "empty.sav"));
        var last = Auto(); Check(Count() == 6 && last.FileCount == 3, "a removed save is noticed");
        File.WriteAllText(last.Path, "damaged");
        Auto(); Check(Count() == 7, "a damaged newest backup does not count as a copy");

        var same = Enumerable.Range(0, 3).Select(_ => SaveBackups.Create(new[] { saves }, backups, automatic: false, now: t0)!).ToArray();
        Check(same.Select(entry => entry.Path).Distinct().Count() == 3 && same.All(entry => File.Exists(entry.Path)) && same[2].Created > same[0].Created, "backups made in the same millisecond do not get in each other's way");
        var imported = Enumerable.Range(0, 2).Select(_ => SaveBackups.Import(first.Path, backups, t0).Path).ToArray();
        Check(imported[0] != imported[1], "nor do backups brought back in the same millisecond");

        foreach (var file in Directory.GetFiles(saves)) File.WriteAllText(file, "played on");
        SaveBackups.Restore(first, new[] { saves }, backups);
        Check(contents.All(pair => File.ReadAllBytes(Path.Combine(saves, pair.Key)).AsSpan().SequenceEqual(pair.Value)), "every restored save is the same, byte for byte");
    }

    /// <summary>A restore that cannot replace every file puts the saves back as they were, never a mix of old and new.</summary>
    static void StoppedRestore(string root)
    {
        var saves = Path.Combine(root, "saves");
        var backups = Path.Combine(root, "backups");
        string Save(string name) => Path.Combine(saves, name);
        string[] Texts() => new[] { "1.srm", "3.srm" }.Select(name => File.ReadAllText(Save(name))).ToArray();
        Directory.CreateDirectory(saves);
        foreach (var name in new[] { "0.srm", "1.srm", "2.srm", "3.srm" }) File.WriteAllText(Save(name), "old");
        var backup = SaveBackups.Create(new[] { saves }, backups, automatic: false)!;
        foreach (var name in new[] { "1.srm", "3.srm" }) File.WriteAllText(Save(name), "new");
        File.Delete(Save("0.srm"));
        File.Delete(Save("2.srm"));
        Directory.CreateDirectory(Save("2.srm"));   // the third file cannot be put back while this is in its place
        try { SaveBackups.Restore(backup, new[] { saves }, backups); Check(false, "a restore that cannot replace a file reports it"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Check(Texts().SequenceEqual(new[] { "new", "new" }) && !File.Exists(Save("0.srm")), "a restore that stops half-way leaves the saves as they were");
        Directory.Delete(Save("2.srm"));
        SaveBackups.Restore(backup, new[] { saves }, backups);
        Check(Texts().SequenceEqual(new[] { "old", "old" }) && File.Exists(Save("0.srm")) && File.Exists(Save("2.srm")), "the same backup restores once nothing is in the way");
        Check(Directory.GetFiles(saves).Length == 4, "a restore leaves no temporary files");

        // A file listed twice (its folder, and the file itself) is replaced twice: going back must end at the player's own.
        var last = Path.Combine(root, "last.srm");
        File.WriteAllText(last, "old");
        var sources = new[] { saves, Save("1.srm"), last };
        var twice = SaveBackups.Create(sources, backups, automatic: false)!;
        File.WriteAllText(Save("1.srm"), "new");
        File.Delete(last);
        Directory.CreateDirectory(last);
        try { SaveBackups.Restore(twice, sources, backups); Check(false, "a restore that cannot replace the last file reports it"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Check(File.ReadAllText(Save("1.srm")) == "new" && Directory.GetFiles(saves).Length == 4, "a file listed twice goes back to the player's own save");
    }

    /// <summary>A backup stays restorable when the game folder moves, or when it is carried to another PC.</summary>
    static void MovedBackups(string root)
    {
        static void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        var backups = Path.Combine(root, "backups");
        string[] Places(string folder) => new[] { Path.Combine(root, folder, "replays"), Path.Combine(root, folder, "saves"), Path.Combine(root, folder, "options.sav") };
        // The first place is still empty when the backup is made: the others must not be taken for it.
        Put(Path.Combine(root, "old", "saves", "slot", "1.srm"), "first");
        Put(Path.Combine(root, "old", "options.sav"), "fast text");
        var backup = SaveBackups.Create(Places("old"), backups, automatic: false)!;
        Directory.Move(Path.Combine(root, "old"), Path.Combine(root, "new"));
        File.WriteAllText(Path.Combine(root, "new", "saves", "slot", "1.srm"), "second");
        File.Delete(Path.Combine(root, "new", "options.sav"));
        SaveBackups.Restore(backup, Places("new"), backups);
        Check(File.ReadAllText(Path.Combine(root, "new", "saves", "slot", "1.srm")) == "first", "a backup made before the game folder moved restores into the new one");
        Check(File.ReadAllText(Path.Combine(root, "new", "options.sav")) == "fast text", "a single save file goes back to its new place too");
        Check(!Directory.Exists(Path.Combine(root, "old")) && !Directory.Exists(Path.Combine(root, "new", "replays")), "nothing is written to the old folder or to another save location");
        Throws<InvalidDataException>(() => SaveBackups.Restore(backup, Places("new")[..2], backups), "a backup of other save locations refused");

        // Backups made up to 0.20.0 hold only the full path; with one save folder, that is enough.
        SaveBackupEntry Written(string name, object files, int? places = null)
        {
            using (var archive = ZipFile.Open(Path.Combine(backups, name), ZipArchiveMode.Create))
            {
                foreach (var entry in new[] { "000/slot/1.srm", "001/2.srm" })
                    using (var writer = new StreamWriter(archive.CreateEntry(entry).Open())) writer.Write("older");
                using var manifest = new StreamWriter(archive.CreateEntry("companion-save-manifest.json").Open());
                manifest.Write(JsonSerializer.Serialize(new { schemaVersion = 1, automatic = false, created = "2026-01-01T00:00:00Z", places, files }));
            }
            return SaveBackups.List(backups).Single(entry => entry.Name == name);
        }
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("older"))).ToLowerInvariant();
        var saves = Path.Combine(root, "new", "saves");
        object Old(string entry, string source) => new { entry, source, sha256 = sha, size = 5 };
        SaveBackups.Restore(Written("older.zip", new[] { Old("000/slot/1.srm", @"Q:\Games\Old\saves\slot\1.srm"), Old("001/2.srm", @"Q:\Games\Old\saves\2.srm") }), new[] { saves }, backups);
        Check(File.ReadAllText(Path.Combine(saves, "slot", "1.srm")) == "older" && File.ReadAllText(Path.Combine(saves, "2.srm")) == "older", "an older backup restores into the moved game's save folder");
        File.WriteAllText(Path.Combine(saves, "slot", "1.srm"), "kept");
        Throws<InvalidDataException>(() => SaveBackups.Restore(Written("older-two.zip", new[] { Old("000/slot/1.srm", @"Q:\Games\Old\saves\slot\1.srm"), Old("001/2.srm", @"Q:\Games\Other\saves\2.srm") }), new[] { saves }, backups),
            "an older backup of two folders refused: it does not say which is which");
        Throws<InvalidDataException>(() => SaveBackups.Restore(Written("older-other.zip", new[] { Old("001/2.srm", @"Q:\Games\Old\screenshots\2.srm") }), new[] { saves }, backups), "an older backup of another folder refused");

        // Whatever a backup names, only the save locations are written.
        foreach (var (path, place) in new[] { ("../../escaped.srm", 0), (Path.Combine(root, "escaped.srm"), 0), ("", 0), ("2.srm", 1), ("2.srm", -1) })
            Throws<InvalidDataException>(() => SaveBackups.Restore(Written(Guid.NewGuid().ToString("N") + ".zip",
                new[] { new { entry = "001/2.srm", source = @"Q:\Games\Old\saves\2.srm", place, path, sha256 = sha, size = 5 } }, places: 1), new[] { saves }, backups), $"a backup naming '{path}' in place {place} refused");
        Check(File.ReadAllText(Path.Combine(saves, "slot", "1.srm")) == "kept" && !Directory.EnumerateFiles(root, "escaped*", SearchOption.AllDirectories).Any(), "refused backups wrote nothing");
    }

    // ---------------------------------------------------------------- fixtures

    sealed class FakeExtension : IDraftExtension
    {
        public bool Dirty; public int Applied; public IReadOnlyList<string> Errors = Array.Empty<string>();
        public string Name => "fake";
        public bool HasChanges => Dirty;
        public IReadOnlyList<string> Validate() => Errors;
        public void Apply() { Applied++; Dirty = false; }
        public void Reload() => Dirty = false;
    }

    sealed class FeatureAdapter(string root) : JsonGameAdapterBase(new("feature-game", "Feature", "Synthetic", new[] {
        new OptionDefinition("display.aspect", "Display", "Aspect", OptionKind.Choice, OptionValue.From("16:9"), Choices: new[] { new ChoiceItem("4:3", "4:3"), new ChoiceItem("16:9", "16:9") }) }),
        new[] { new ProfileDescriptor("original", "Original", "original") }, root), IGamePresets
    {
        public IReadOnlyList<OptionPreset> Presets { get; } = new[] { new OptionPreset("classic", "Classic", "4:3", new Dictionary<string, JsonElement> { ["display.aspect"] = OptionValue.From("4:3") }) };
        public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(true, "ok");
        public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => new("x.exe", DataRoot, Array.Empty<string>());
    }

    sealed class ControllerGame(string root, string runtime, IReadOnlyList<InputActionDefinition> actions) : IControllerAwareGame
    {
        public IReadOnlyList<InputActionDefinition> InputActions => actions;
        public string ControllerConfigurationPath(ProfileDescriptor profile) => Path.Combine(root, "controllers.json");
        public ControllerRuntimeFeatures RuntimeFeatures => new(Vibration: true, StickShaping: true, StickInversion: true, Sensitivity: true, TriggerDeadzone: true);
        public ControllerConfiguration? ImportExisting(ProfileDescriptor profile)
        {
            var (document, _) = new NativeFileStore(Path.Combine(runtime, "config.ini")).ReadIni();
            if (document?.Get("GamepadMap", "Controls") is not { } controls) return null;
            var configuration = ControllerConfiguration.CreateDefault(actions);
            foreach (var (id, bindings) in SnesRecompGamepadMap.Read(controls, SnesRecompGamepadMap.SnesActionIds())) configuration.DefaultProfile.Bindings[id] = bindings;
            return configuration;
        }
        public void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration)
        {
            var store = new NativeFileStore(Path.Combine(runtime, "config.ini"));
            var (document, revision) = store.ReadIni();
            document!.Set("GamepadMap", "Controls", SnesRecompGamepadMap.Write(configuration.DefaultProfile, SnesRecompGamepadMap.SnesActionIds()));
            document.Set("GamepadMap", "GamepadDeadzone", SnesRecompGamepadMap.Deadzone(configuration.DefaultProfile).ToString());
            store.Write(document.ToBytes(), revision);
            CompanionInputIni.WriteFile(Path.Combine(runtime, "companion-input.ini"), configuration, actions);
        }
    }

    sealed class RaGame(string root, HttpMessageHandler handler) : IRetroAchievementsGame
    {
        public string TokenPath => Path.Combine(root, "retroachievements.token");
        public bool Seeded => false;
        public string RaClientName => "SyntheticGame";
        public IRaCredentialStore CredentialStore(ProfileDescriptor profile) => new TokenFileStore(TokenPath);
        public RaGameReference? GameFor(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
            profile.SeedId is null ? new RaGameReference("Synthetic", Hash: "00112233445566778899AABBCCDDEEFF") : null;
        public HttpMessageHandler? RaHttpHandler => handler;
        public Uri? RaEndpoint => new("https://ra.synthetic.invalid/dorequest.php");
    }

    /// <summary>An in-process stand-in for dorequest.php. No request leaves the machine.</summary>
    sealed class SyntheticRaServer : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        public List<string> Urls { get; } = new();
        public List<string> UserAgents { get; } = new();
        public bool Offline, ExpireToken;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Offline) throw new HttpRequestException("synthetic offline");
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Requests.Add(body); Urls.Add(request.RequestUri!.ToString()); UserAgents.Add(request.Headers.UserAgent.ToString());
            var form = body.Split('&').Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => WebUtility.UrlDecode(pair[1]));
            object reply = form["r"] switch
            {
                "login2" when form.GetValueOrDefault("p") == "correct horse" || form.GetValueOrDefault("t") == "synthetic-token-123" =>
                    new { Success = true, User = "player", Token = "synthetic-token-123", Score = 10, SoftcoreScore = 20 },
                "login2" => new { Success = false, Error = "Invalid user/password combination.", Code = "invalid_credentials" },
                _ when ExpireToken => new { Success = false, Error = "The access token has expired.", Code = "expired_token" },
                "gameid" => new { Success = true, GameID = form["m"] == "00112233445566778899aabbccddeeff" ? 42 : 0 },
                "patch" => new { Success = true, PatchData = new { ID = 42, Title = "Synthetic Set", Achievements = new object[] {
                    new { ID = 1, Title = "First", Description = "Synthetic", Points = 5, BadgeName = "00001", Flags = 3 },
                    new { ID = 2, Title = "Second", Description = "Synthetic", Points = 10, BadgeName = "00002", Flags = 3 },
                    new { ID = 3, Title = "Unofficial", Description = "Synthetic", Points = 50, BadgeName = "00003", Flags = 5 } } } },
                "unlocks" => new { Success = true, UserUnlocks = form["h"] == "1" ? Array.Empty<int>() : new[] { 1 } },
                _ => new { Success = false, Error = "unknown request" },
            };
            var status = reply.GetType().GetProperty("Success")!.GetValue(reply) is true ? HttpStatusCode.OK : HttpStatusCode.Unauthorized;
            return new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(reply), Encoding.UTF8, "application/json") };
        }
    }
}
