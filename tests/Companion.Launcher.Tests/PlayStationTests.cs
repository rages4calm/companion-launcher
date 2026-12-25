using System.Text;
using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Input;

/// <summary>0.21.0: TOML files, disc images, long checks, memory cards and psxrecomp's controller file. Made-up data only.</summary>
static class PlayStationTests
{
    static int checks;
    static void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
    static string Fails<T>(Action action, string label) where T : Exception
    {
        try { action(); } catch (T error) { checks++; return error.Message; }
        throw new Exception("FAIL: " + label + " did not throw " + typeof(T).Name);
    }

    public static async Task<int> Run(string temporary)
    {
        checks = 0;
        var root = Path.Combine(temporary, "playstation");
        Directory.CreateDirectory(root);
        Toml();
        await Discs(root);
        await LongChecks(root);
        Cards(root);
        Pads();
        return checks;
    }

    static void Toml()
    {
        const string Text = "# mine\nformat = 2 # keep\r\n\r\n[video] # picture\nres = \"4x\"   # sharp\nvsync='on'\nscale = 1.0\nlist = [ 1, 2, # two\n  \"]\" ]\n\n[audio.main]\nvolume = 80\nname = \"\"\"\nline \\\n   one\"\"\"\nwhen = 1979-05-27 07:32:00\n\n[[pad]]\nid = 1\n[[pad]]\nid = 2\n[pad.map]\nup = 0x10\n";
        var document = TomlDocument.Parse(Text);
        Check(document.Get("", "format") == TomlValue.Of(2) && document.Get("video", "res") == TomlValue.Of("4x") && document.Get("video", "vsync")!.Text == "on" && document.Get("video", "scale") == TomlValue.Of(1.0), "values and kinds");
        Check(document.Get("video", "list")!.Kind == TomlKind.Other && document.Get("audio.main", "name")!.Text == "line one" && document.Get("audio.main", "when")!.Kind == TomlKind.Other && document.Get("pad", "id") is null, "lists, long texts, dates and [[tables]] are read past");
        Check(document.ToString() == Text.Replace("\r\n", "\n").Replace("\n", "\r\n"), "nothing changes by itself");
        document.Set("video", "res", TomlValue.Of("a\"b\\"));
        document.Set("video", "list", TomlValue.Of(true));
        document.Set("audio.main", "volume", TomlValue.Of(5));
        document.Set("video", "new", TomlValue.Of(0.25));
        document.Set("extra", "on", TomlValue.Of(false));
        document.Set("", "top", TomlValue.Of(7));
        Check(document.Remove("video", "vsync") && !document.Remove("video", "vsync"), "a key is removed once");
        var changed = document.ToString().Replace("\r\n", "\n");
        Check(changed.StartsWith("# mine\nformat = 2 # keep\ntop = 7\n\n[video] # picture\nres = \"a\\\"b\\\\\"   # sharp\nscale = 1.0\nlist = true\nnew = 0.25\n\n[audio.main]\nvolume = 5\n") && changed.EndsWith("up = 0x10\n\n[extra]\non = false\n"), "only what was set changed, comments stay: " + changed);
        Check(TomlDocument.FromBytes(document.ToBytes()).Get("video", "res")!.Text == "a\"b\\", "written text reads back");
        var dotted = TomlDocument.Parse("video.a = 1\n");
        dotted.Set("video", "b", TomlValue.Of(2));
        Check(dotted.ToString() == "video.a = 1\nvideo.b = 2\n", "a table made by dotted names gets no second header");
        var empty = TomlDocument.Parse("");
        empty.Set("video", "a", TomlValue.Of(1.0));
        empty.Set("", "format", TomlValue.Of(2));
        Check(empty.ToString() == "format = 2\n\n[video]\na = 1.0\n", "a new file, top keys first");
        foreach (var bad in new[] { "a = 1\na = 2\n", "[v]\n[v]\n", "a = yes\n", "a = \"open\n", "a\n", "a = 1 2\n", "a = [1\n", "a = \"C:\\games\"\n", "= 1\n", "[v\n" })
            Check(Fails<InvalidDataException>(() => TomlDocument.Parse(bad), "broken: " + bad).StartsWith("Line "), "a broken file is refused with its line");
        Fails<InvalidDataException>(() => TomlDocument.Parse("video = { a = 1 }\n").Set("video", "b", TomlValue.Of(1)), "no key inside an inline table");
    }

    static async Task Discs(string root)
    {
        var folder = Path.Combine(root, "disc");
        var track = SyntheticDisc.Track("PLAYSTATION", ("README.TXT", "hello"), ("SYSTEM.CNF", "BOOT = cdrom:\\SLES_123.45;1\r\nTCB = 4\r\n"));
        var cue = SyntheticDisc.Write(folder, "Made Up", track);
        var disc = DiscImage.Open(cue);
        Check(disc is { Kind: DiscFileKind.Cue, Tracks.Count: 2 } && disc.DataTrack!.Length == track.Length && !disc.Tracks[1].IsData, "a cue sheet gives its tracks");
        Check(DiscImage.Open(Path.Combine(folder, "Made Up (Track 2).bin")).Path == cue && DiscImage.Open(Path.Combine(folder, "Made Up (Track 1).bin")).Path == cue, "any track finds the cue");
        var game = PlayStationDisc.Read(disc.DataTrack!)!;
        Check(game is { Serial: "SLES-12345", Region: PlayStationRegion.Europe, BootFile: "SLES_123.45" }, "the serial comes from SYSTEM.CNF");
        using (var files = new DiscFileSystem(disc.DataTrack!)) Check(Encoding.ASCII.GetString(files.ReadFile("readme.txt")!) == "hello" && files.ReadFile("NOT.HERE") is null && files.SystemName == "PLAYSTATION", "files on the disc");

        var one = Path.Combine(root, "one");
        Directory.CreateDirectory(one);
        File.WriteAllBytes(Path.Combine(one, "all.bin"), track.Concat(new byte[10 * 2352]).ToArray());
        File.WriteAllText(Path.Combine(one, "all.cue"), "FILE all.BIN BINARY\n TRACK 01 MODE2/2352\n  INDEX 01 00:00:00\n TRACK 02 AUDIO\n  INDEX 00 00:00:24\n  INDEX 01 00:00:26\n");
        var joined = DiscImage.Open(Path.Combine(one, "all.cue"));
        Check(joined.DataTrack!.Length == track.Length && joined.Tracks[1].Offset == track.Length && joined.Tracks[1].Length == 10 * 2352, "tracks inside one file are told apart");
        Check((await FileHasher.ComputeAsync(joined.DataTrack.FilePath, 0, joined.DataTrack.Length)).Sha1 == (await FileHasher.ComputeAsync(disc.DataTrack!.FilePath)).Sha1, "the same track has the same hash either way");

        File.Delete(Path.Combine(folder, "Made Up (Track 2).bin"));
        Check(Fails<DiscImageException>(() => DiscImage.Open(cue), "missing track").Contains("Made Up (Track 2).bin"), "a missing track is named");
        Check(Fails<DiscImageException>(() => DiscImage.Open(Path.Combine(folder, "gone.cue")), "missing file").Contains("not found"), "a missing file");
        var plain = Path.Combine(root, "plain.bin");
        File.WriteAllBytes(plain, new byte[20 * 2352]);
        Fails<DiscImageException>(() => PlayStationDisc.Read(DiscImage.Open(plain).DataTrack!), "a file that is no disc");
        var other = Path.Combine(root, "other.bin");
        File.WriteAllBytes(other, SyntheticDisc.Track("SOMETHING", ("A.TXT", "x")));
        Check(DiscImage.Open(other).Kind == DiscFileKind.Image && PlayStationDisc.Read(DiscImage.Open(other).DataTrack!) is null, "a disc for something else");
        File.WriteAllBytes(other, SyntheticDisc.Track("PLAYSTATION", ("SYSTEM.CNF", "BOOT2 = cdrom0:\\SLUS_200.00;1\r\n")));
        Check(PlayStationDisc.Read(DiscImage.Open(other).DataTrack!) is null, "a PlayStation 2 disc");
        var zip = Path.Combine(root, "zipped.bin");
        File.WriteAllBytes(zip, "PK\u0003\u0004............"u8.ToArray());
        Check(Fails<DiscImageException>(() => DiscImage.Open(zip), "an archive").Contains("Unpack"), "an archive is named as one");

        var chd = Path.Combine(root, "disc.chd");
        File.WriteAllBytes(chd, SyntheticDisc.Chd(false, ("MODE2_RAW", 24), ("AUDIO", 4)));
        Check(DiscImage.Open(chd) is { Kind: DiscFileKind.Chd, Chd: { Version: 5, NeedsParent: false } info } && info.Tracks.SequenceEqual(new[] { new ChdTrack(1, "MODE2_RAW", 24), new ChdTrack(2, "AUDIO", 4) }), "a CHD's track list");
        File.WriteAllBytes(chd, SyntheticDisc.Chd(true, ("MODE2_RAW", 24)));
        Check(DiscImage.Open(chd).Chd!.NeedsParent, "a CHD that needs another one");
        File.WriteAllText(chd, "not a chd at all");
        Fails<DiscImageException>(() => DiscImage.Open(chd), "a false CHD");
    }

    sealed class Checker(string file, FileHashCache cache) : IBackgroundCheck
    {
        public int Runs;
        public bool Fail;
        public string? PendingCheck(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => Fail ? "fail" : cache.Find(file) is null ? file : null;
        public async Task RunCheckAsync(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Runs);
            if (Fail) throw new IOException("made up");
            await cache.GetAsync(file, progress: new ProgressGate<double>(part => progress?.Report(new("Checking…", part))), cancellationToken: cancellationToken);
        }
    }

    static async Task LongChecks(string root)
    {
        var file = Path.Combine(root, "long.bin");
        File.WriteAllBytes(file, Encoding.ASCII.GetBytes("123456789"));
        var hashes = await FileHasher.ComputeAsync(file);
        Check(hashes is { Size: 9, Crc32: "cbf43926", Md5: "25f9e794323b453885f5181f1b624d0b", Sha1: "f7c3bc1d808e04732adf679965ccc34ca7ae3441" }, "known check values");
        var big = new byte[3_000_001];
        new Random(1).NextBytes(big);
        File.WriteAllBytes(file, big);
        Check((await FileHasher.ComputeAsync(file)).Crc32 == RomIdentity.Crc32(big).ToString("x8") && (await FileHasher.ComputeAsync(file, 5, 1000)).Crc32 == RomIdentity.Crc32(big.AsSpan(5, 1000)).ToString("x8"), "the fast CRC agrees with the plain one");

        var all = await FileHasher.ComputeAsync(file);
        Check(await FileHasher.ComputeAsync(file, kinds: FileHashKinds.Sha1) == all with { Crc32 = "", Md5 = "" } &&
              await FileHasher.ComputeAsync(file, kinds: FileHashKinds.Crc32 | FileHashKinds.Md5) == all with { Sha1 = "" }, "only the hashes asked for");
        var some = Path.Combine(root, "cache", "some.json");
        Check((await new FileHashCache(some).GetAsync(file, kinds: FileHashKinds.Sha1)).Md5 == "" && new FileHashCache(some).Find(file) is null &&
              new FileHashCache(some).Find(file, kinds: FileHashKinds.Sha1)?.Sha1 == all.Sha1, "the cache knows which hashes it has");
        Check(await new FileHashCache(some).GetAsync(file) == all && new FileHashCache(some).Find(file) == all, "missing hashes are added to the known ones");

        var store = Path.Combine(root, "cache", "hashes.json");
        var queue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var game = new Checker(file, new FileHashCache(store));
        using var runner = new BackgroundCheckRunner(game, queue.Enqueue);
        var profile = new ProfileDescriptor("p", "P", "p");
        var values = new Dictionary<string, JsonElement>();
        var finished = 0;
        runner.Finished += () => finished++;
        async Task Until(int count) { for (var n = 0; n < 500 && finished < count; n++) { while (queue.TryDequeue(out var next)) next(); await Task.Delay(5); } Check(finished == count, "the check ended"); }
        runner.Update(profile, values);
        Check(runner.Words == "Checking…", "the window can say so at once");
        runner.Update(profile, values);
        await Until(1);
        runner.Update(profile, values);
        Check(game.Runs == 1 && runner.Words is null && runner.Error is null, "one check, done once");
        Check(new FileHashCache(store).Find(file) is not null, "the result is there at the next start");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
        Check(new FileHashCache(store).Find(file) is null, "a changed file is checked again");
        runner.Update(profile, values);
        await Until(2);
        game.Fail = true;
        runner.Update(profile, values);
        await Until(3);
        runner.Update(profile, values);
        Check(game.Runs == 3 && runner.Error == "made up", "a failed check is not repeated for the same file");
        File.WriteAllText(store, "{ broken");
        Check(new FileHashCache(store).Find(file) is null, "a broken cache is only slow");
    }

    static void Cards(string root)
    {
        var blank = PlayStationMemoryCard.Blank().ToBytes();
        Check(PlayStationMemoryCard.Parse(blank).Saves.Count == 0, "a blank card");
        var raw = SyntheticCard.With(blank, ("BASLUS-12345SAVE1", "ＭＡＤＥ　ＵＰ　０１", new[] { 1 }), ("BESLES-54321A", "テスト plain", new[] { 3, 5, 4 }));
        var card = PlayStationMemoryCard.Parse(raw);
        Check(card.Saves.SequenceEqual(new[] { new MemoryCardSave("BASLUS-12345SAVE1", "MADE UP 01", 1), new MemoryCardSave("BESLES-54321A", "テスト plain", 3) }) && card.UsedBlocks == 4 && card.Saves[0].Serial == "SLUS-12345", "saves, titles and blocks: " + string.Join(", ", card.Saves));
        var gme = new byte[3904 + raw.Length];
        "123-456-STD"u8.CopyTo(gme);
        raw.CopyTo(gme, 3904);
        var vmp = new byte[128 + raw.Length];
        "\0PMV"u8.CopyTo(vmp);
        raw.CopyTo(vmp, 128);
        Check(PlayStationMemoryCard.Parse(gme).ToBytes().SequenceEqual(raw) && PlayStationMemoryCard.Parse(vmp).ToBytes().SequenceEqual(raw), "DexDrive and PSP cards give the plain card");
        Check(PlayStationMemoryCard.Parse(new byte[PlayStationMemoryCard.Size]).ToBytes().SequenceEqual(blank), "an unformatted card is an empty one");
        Fails<InvalidDataException>(() => PlayStationMemoryCard.Parse(new byte[8320]), "a single save");
        raw[0] = (byte)'X';
        Fails<InvalidDataException>(() => PlayStationMemoryCard.Parse(raw), "another file of the same size");
        var loop = SyntheticCard.With(blank, ("BASLUS-12345LOOP", "LOOP", new[] { 1, 2 }));
        (loop[2 * 128 + 8], loop[2 * 128 + 9]) = (0, 0);
        Check(PlayStationMemoryCard.Parse(loop).Saves.Single().Blocks == 2, "a damaged list of blocks ends");
        var file = Path.Combine(root, "big.mcr");
        File.WriteAllBytes(file, new byte[200 * 1024]);
        Check(Fails<InvalidDataException>(() => PlayStationMemoryCard.ReadFile(file), "a large file").StartsWith("big.mcr"), "the message names the file");
    }

    sealed class Pads1 : IControllerAwareGame
    {
        public string Folder = "";
        public IReadOnlyList<InputActionDefinition> InputActions { get; } = PsxRecompInput.Actions(rightStick: false, stickPresses: false);
        public string ControllerConfigurationPath(ProfileDescriptor profile) => Path.Combine(Folder, "controllers.json");
        public void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration) { }
        public ControllerRuntimeFeatures RuntimeFeatures => new() { OneDeadzone = One, DefaultStick = Stick };
        public bool One = true;
        public StickSettings Stick = new();
    }

    static void Pads()
    {
        var actions = PsxRecompInput.Actions();
        Check(actions.Count == 24 && PsxRecompInput.Actions(rightStick: false, stickPresses: false).Count == 18 && actions.Single(action => action.Id == "psx.cross").OriginalButton == "✕", "the PlayStation buttons");
        Check(actions.All(action => PsxRecompInput.Read(PsxRecompInput.Default(), actions)[action.Id].SequenceEqual(action.Defaults.Select(binding => binding.ToString()))), "the default file is the defaults");
        var document = IniDocument.Parse("; mine\n[controller]\ndeadzone = 6553 ; a bit\n\n[mapping]\ncross = b, paddle1 ; swapped\ncircle = none\nup = dpup,lefty-\nr3 = rightstick # keep\n\n[mapping.0300abcd]\ncross = y\n");
        var read = PsxRecompInput.Read(document, actions);
        Check(read["psx.cross"].Count == 2 && read["psx.circle"].Count == 0 && read["psx.square"].Count == 1 && PsxRecompInput.ReadDeadzone(document) == 0.2, "a player's file is read as the game reads it");
        Check(PsxRecompInput.Read(document, actions, guid: "0300ABCD") is var own && own["psx.cross"].Single() == new PadBinding(PhysicalControl.North).ToString() && own["psx.circle"].Count == 0, "a controller's own section goes over the shared one");
        var configuration = ControllerConfiguration.CreateDefault(actions);
        foreach (var (id, bindings) in read) configuration.DefaultProfile.Bindings[id] = bindings;
        var before = document.ToString();
        var few = PsxRecompInput.Actions(rightStick: false, stickPresses: false);
        PsxRecompInput.Write(document, configuration.DefaultProfile, few.Where(action => document.Get("mapping", action.Id[4..]) is not null).ToArray());
        Check(document.ToString() == before, "writing the same bindings changes nothing");
        configuration.DefaultProfile.Bindings["psx.cross"] = new() { new PadBinding(PhysicalControl.LeftStickDown).ToString() };
        PsxRecompInput.Write(document, configuration.DefaultProfile, few);
        PsxRecompInput.Write(document, configuration.DefaultProfile, few, guid: "0300FFFF");
        Check(document.Get("mapping", "cross") == "lefty+" && document.Get("mapping", "r3") == "rightstick # keep" && document.Get("mapping.0300ffff", "circle") == "none" && document.Get("mapping.0300abcd", "cross") == "y", "bindings are written; other keys and controllers stay");
        Check(document.RemoveSection("mapping.0300ffff") && !document.RemoveSection("mapping.0300ffff") && document.Get("mapping.0300abcd", "cross") == "y", "a controller's section can go");
        foreach (var control in Enum.GetValues<PhysicalControl>()) if (control is not PhysicalControl.Guide) PsxRecompInput.Name(control);

        var game = new Pads1 { Folder = Directory.CreateTempSubdirectory("companion-pads-").FullName };
        try
        {
            var backend = new SimulatedControllerBackend();
            using var session = new ControllerSession(game, new("p", "P", "p"), backend);
            backend.Connect(new ControllerDeviceInfo("sim", "Made Up Pad", 0x1234, 0x5678, "0300aa", "PS5", "usb"));
            session.Poll();
            session.SetLeftStick(session.Profile.LeftStick with { InnerDeadzone = 0.3 });
            Check(!session.EditingDeviceProfile && session.Draft.DefaultProfile.RightStick.InnerDeadzone == 0.3, "one deadzone is for every controller");
            session.ClearBinding("psx.cross", 0);
            session.SetLeftStick(session.Profile.LeftStick with { InnerDeadzone = 0.2 });
            Check(session.Profile.DeviceGuid == "0300aa" && session.Draft.Profiles.All(profile => profile.LeftStick.InnerDeadzone == 0.2), "a controller's own profile knows its GUID");
            session.RestoreDefaults();
            Check(session.Draft.Profiles.All(profile => profile.LeftStick.InnerDeadzone == 0.1), "and the defaults are for every controller too");

            foreach (var one in new[] { true, false })
            {
                game.One = one;
                game.Stick = new(InnerDeadzone: 0.24);
                using var own24 = new ControllerSession(game, new("p", "P", "p"), new SimulatedControllerBackend());
                Check(own24.Profile.LeftStick.InnerDeadzone == 0.24 && own24.Profile.RightStick.InnerDeadzone == 0.24 && !own24.HasChanges, "a first start has the game's own deadzone");
                own24.SetLeftStick(own24.Profile.LeftStick with { InnerDeadzone = 0.4 });
                own24.RestoreDefaults();
                Check(own24.Profile.LeftStick.InnerDeadzone == 0.24 && own24.Profile.RightStick.InnerDeadzone == 0.24 && !own24.HasChanges, "restoring the defaults brings the game's own deadzone back");
            }
        }
        finally { Directory.Delete(game.Folder, true); }
    }
}
