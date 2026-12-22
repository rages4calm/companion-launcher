using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Companion.Launcher.Avalonia;
using Companion.Launcher.Core;

/// <summary>Picked items the way Android hands them over: a content:// document with a stream and no local path.</summary>
static class Content
{
    public static PickedFile File(string name, Func<Stream> read) => new(name, null, _ => Task.FromResult(read()));
    public static PickedFolder Folder(string name, params (string Path, Func<Stream> Read)[] files) =>
        new(name, null, () => List(files));
    static async IAsyncEnumerable<Companion.Launcher.Core.PickedFolderFile> List((string Path, Func<Stream> Read)[] files)
    {
        foreach (var (path, read) in files) { await Task.Yield(); yield return new(path, _ => Task.FromResult(read())); }
    }
}

/// <summary>A stream that fails part-way, like a document provider that drops the connection.</summary>
sealed class FailingStream(int failAfter) : MemoryStream(new byte[failAfter * 4])
{
    public override int Read(byte[] buffer, int offset, int count) => Position >= failAfter ? throw new IOException("The document provider stopped responding.") : base.Read(buffer, offset, Math.Min(count, failAfter));
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Position >= failAfter ? ValueTask.FromException<int>(new IOException("The document provider stopped responding.")) : base.ReadAsync(buffer[..Math.Min(buffer.Length, failAfter)], cancellationToken);
}

static class ContentPickProbe
{
    /// <summary>0.17.0: picks with no local path are copied into the import folder and used; one-time copies are removed.</summary>
    public static int Run(string output, Action pump, Action<Func<bool>> until)
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); count++; }
        var root = Path.Combine(output, "content-picks");
        var imports = Path.Combine(root, "rom-imports");
        Directory.CreateDirectory(root);
        string[] Slots() => Directory.Exists(imports) ? Directory.GetDirectories(imports).Select(Path.GetFileName).OfType<string>().ToArray() : Array.Empty<string>();

        // A path option (the ROM) picked from content://.
        var rom = Enumerable.Range(0, 4096).Select(i => (byte)(i * 7)).ToArray();
        var adapter = new ChoosingAdapter(Path.Combine(root, "data"), null);
        var controller = new LauncherController(adapter);
        PickedItem? next = null;
        var view = new CompanionView(controller, new DesktopLaunchService()) { ImportDirectory = imports, PickItem = _ => next };
        var window = new Window { Width = 1120, Height = 800, Content = view };
        window.Show(); pump();
        T Control<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        bool Has(string name) => window.GetVisualDescendants().OfType<Control>().Any(control => control.Name == name);
        bool Says(string words) => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains(words, StringComparison.Ordinal) == true);
        void Click(string name) { Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); pump(); }

        var failing = Content.File("Broken Quest.sfc", () => new FailingStream(1000));
        next = failing;
        Click("play.browse:game.rom");
        until(() => Says("stopped responding"));
        Check(controller.Snapshot.Values["game.rom"].GetString() == "" && Slots().Length == 0,
            "a copy that fails part-way shows a plain error, changes no setting and leaves nothing behind");

        next = Content.File("Synthetic Quest (USA).sfc", () => new MemoryStream(rom));
        Click("play.browse:game.rom");
        until(() => !Has("play.browse:game.rom"));
        var saved = controller.Snapshot.Values["game.rom"].GetString()!;
        Check(Path.GetFileName(saved) == "Synthetic Quest (USA).sfc" && saved.StartsWith(Path.GetFullPath(imports), StringComparison.Ordinal) && File.ReadAllBytes(saved).SequenceEqual(rom),
            "a content:// ROM is copied into the import folder under its own name, and the setting points at the copy");
        Check(Control<Button>("play").IsEnabled, "the game is ready to play with the copy");
        window.Close();

        // Copies nothing uses are removed when a view opens; the selected one never is.
        var stale = Path.Combine(imports, "20200101000000-00000000");
        Directory.CreateDirectory(stale); File.WriteAllText(Path.Combine(stale, "old.sfc"), "old");
        Directory.CreateDirectory(Path.Combine(imports, "20200101000000-11111111.partial"));
        var reopened = new CompanionView(new LauncherController(adapter), new DesktopLaunchService()) { ImportDirectory = imports };
        var second = new Window { Width = 800, Height = 600, Content = reopened };
        second.Show(); pump();
        Check(!Directory.Exists(stale) && Slots().Length == 1 && File.Exists(saved), "an unused copy and an unfinished one are removed; the ROM in use is kept");
        second.Close();

        // A content:// music folder (with a subfolder) and a content:// patch: copied, imported, then the copies are removed.
        var kit = new KitAdapter(Path.Combine(root, "kit"));
        var kitController = new LauncherController(kit);
        imports = Path.Combine(root, "kit-imports");   // one import folder per game: cleanup only knows its own game's settings
        var kitView = new CompanionView(kitController, new DesktopLaunchService(), null, new Companion.Launcher.Input.SimulatedControllerBackend()) { ImportDirectory = imports, PickItem = _ => next };
        window = new Window { Width = 1120, Height = 900, Content = kitView };
        window.Show(); pump();
        static Stream Track() { var track = new byte[64]; "MSU1"u8.CopyTo(track); return new MemoryStream(track); }
        next = Content.Folder("Synthetic Pack", ("track01.pcm", Track), ("track02.pcm", Track), ("more/track03.pcm", Track), ("more/track05.pcm", Track));
        kitView.Navigate("music"); pump();
        Click("music.import-folder");
        until(() => Says("4 of 5 tracks"));
        Check(File.Exists(Path.Combine(kit.MusicDirectory(kitController.Profile), "example-5.pcm")) && Slots().Length == 0, "a content:// music folder imports, and its copy is removed afterwards");
        File.WriteAllText(Path.Combine(root, "example.ips"), "PATCHEXAMPLE");
        next = Content.File("example.ips", () => File.OpenRead(Path.Combine(root, "example.ips")));
        kitView.Navigate("language"); pump();
        Click("language.add-patch");
        until(() => Says("Example translation is ready"));
        Check(File.Exists(Path.Combine(kit.DataRoot, "languages", "example.ips")) && Slots().Length == 0, "a content:// patch is added under its own name, and its copy is removed");

        // Saves out through the system's save dialog, and back in from a picked document.
        var saves = Path.Combine(kit.ProfileDirectory(kitController.Profile), "saves");
        Directory.CreateDirectory(saves);
        File.WriteAllText(Path.Combine(saves, "slot1.srm"), "synthetic save one");
        var exported = new MemoryStream();
        string? suggested = null;
        kitView.PickSaveFile = name => { suggested = name; return new PickedSaveTarget(name, () => Task.FromResult<Stream>(new KeepOpen(exported))); };
        kitView.Navigate("saves"); pump();
        Click("saves.export");
        until(() => Says("Saved a copy as"));
        using (var archive = new ZipArchive(new MemoryStream(exported.ToArray())))
            Check(suggested!.StartsWith("example-trail-saves-", StringComparison.Ordinal) && suggested.EndsWith(".zip", StringComparison.Ordinal)
                && archive.Entries.Any(entry => entry.FullName.EndsWith("slot1.srm", StringComparison.Ordinal)), "Save a copy writes a full backup through the save dialog");
        File.WriteAllText(Path.Combine(saves, "slot1.srm"), "lost");
        Directory.Delete(kit.BackupDirectory(kitController.Profile), recursive: true);   // as after a reinstall
        next = Content.File(suggested!, () => new MemoryStream(exported.ToArray()));
        kitView.Navigate("saves"); pump();
        Click("saves.import");
        until(() => Says("Choose Restore on it"));
        var imported = SaveBackups.List(kit.BackupDirectory(kitController.Profile)).Single();
        Check(imported.Name.StartsWith("imported-", StringComparison.Ordinal) && Slots().Length == 0, "the picked backup is checked and added, and its copy removed");
        Click("backup-restore:" + imported.Name); Click("backup-restore:" + imported.Name);
        Check(File.ReadAllText(Path.Combine(saves, "slot1.srm")) == "synthetic save one", "restoring it brings the saves back");
        next = Content.File("holiday.zip", () => { var bytes = new MemoryStream(); using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true)) zip.CreateEntry("photo.jpg"); bytes.Position = 0; return bytes; });
        Click("saves.import");
        until(() => Says("not a save backup"));
        Check(SaveBackups.List(kit.BackupDirectory(kitController.Profile)).Count == 2 && Slots().Length == 0, "a ZIP that is not a save backup is refused in plain words and not kept");
        using (var image = window.CaptureRenderedFrame()!) image.Save(Path.Combine(output, "portable-saves-export.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        window.Close();
        kitView.Shutdown();
        return count;
    }

    /// <summary>Lets the test read what was written after the launcher closes the stream.</summary>
    sealed class KeepOpen(MemoryStream inner) : Stream
    {
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => inner.Length; public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
