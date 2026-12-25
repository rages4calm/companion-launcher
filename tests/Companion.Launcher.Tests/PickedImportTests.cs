using System.IO.Compression;
using Companion.Launcher.Core;

/// <summary>0.17.0: copies of picked items that have no local path (Android content:// documents), and saves carried out and back.</summary>
static class PickedImportTests
{
    public static async Task<int> Run(string temporary)
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        var root = Path.Combine(temporary, "picked-imports");
        string[] Slots() => Directory.Exists(root) ? Directory.GetDirectories(root) : Array.Empty<string>();
        static Func<CancellationToken, Task<Stream>> Bytes(byte[] data) => _ => Task.FromResult<Stream>(new MemoryStream(data));

        var copy = await PickedImports.ImportFileAsync(Bytes(new byte[] { 1, 2, 3 }), "Quest: Part 2?.sfc", root);
        Check(Path.GetFileName(copy) == "Quest_ Part 2_.sfc" && File.ReadAllBytes(copy).SequenceEqual(new byte[] { 1, 2, 3 }), "a copy keeps its name, made safe on every platform");
        var again = await PickedImports.ImportFileAsync(Bytes(new byte[] { 9 }), "Quest: Part 2?.sfc", root);
        Check(again != copy && File.Exists(copy) && File.ReadAllBytes(again)[0] == 9, "two picks with the same name never overwrite each other");
        Check(PickedImports.SafeName("../../etc/passwd", "x") == "passwd" && PickedImports.SafeName("  ..  ", "fallback") == "fallback" && PickedImports.SafeName("a.partial", "x") == "a.partial_",
            "names cannot climb out of the import folder or pose as an unfinished copy");

        var before = Slots().Length;
        try { await PickedImports.ImportFileAsync(Bytes(new byte[2048]), "big.bin", root, maximumBytes: 1024); Check(false, "too large"); }
        catch (PickedImportException error) { Check(error.Message.Contains("big.bin") && error.Message.Contains("larger than"), "a file over the size cap is refused in plain words"); }
        Check(Slots().Length == before && !Directory.EnumerateFileSystemEntries(root, "*.partial").Any(), "and leaves nothing behind");
        try { await PickedImports.ImportFileAsync(_ => throw new UnauthorizedAccessException("denied"), "locked.sfc", root); Check(false, "locked"); }
        catch (PickedImportException error) { Check(error.Message.Contains("did not allow reading locked.sfc"), "a document the device will not open is explained"); }
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            try { await PickedImports.ImportFileAsync(Bytes(new byte[10]), "c.sfc", root, cancellationToken: cancel.Token); Check(false, "cancel"); }
            catch (OperationCanceledException) { Check(Slots().Length == before, "a cancelled copy leaves nothing behind"); }
        }

        static async IAsyncEnumerable<PickedFolderFile> Files(params (string Path, byte[] Data)[] files)
        {
            foreach (var (path, data) in files) { await Task.Yield(); yield return new(path, Bytes(data)); }
        }
        var folder = await PickedImports.ImportFolderAsync(Files(("track01.pcm", new byte[] { 1 }), ("disc 2/track02.pcm", new byte[] { 2 })), "My Pack", root);
        Check(Path.GetFileName(folder) == "My Pack" && File.ReadAllBytes(Path.Combine(folder, "disc 2", "track02.pcm"))[0] == 2, "a folder copy keeps its name and subfolders");
        before = Slots().Length;
        try { await PickedImports.ImportFolderAsync(Files(("ok.pcm", new byte[1]), ("../escape.pcm", new byte[1])), "Bad", root); Check(false, "escape"); }
        catch (PickedImportException) { Check(Slots().Length == before, "a folder entry that climbs out is refused and the partial copy removed"); }
        try { await PickedImports.ImportFolderAsync(Files(("a.pcm", new byte[700]), ("b.pcm", new byte[700])), "Big", root, maximumTotalBytes: 1000); Check(false, "folder cap"); }
        catch (PickedImportException error) { Check(error.Message.Contains("b.pcm") && Slots().Length == before, "the folder cap counts every file together"); }
        try { await PickedImports.ImportFolderAsync(Files(), "Empty", root); Check(false, "empty"); }
        catch (PickedImportException error) { Check(error.Message.Contains("empty"), "an empty (or unlistable) folder is explained"); }

        // Cleanup: only what nothing uses, never anything outside the import folder.
        var outside = Path.Combine(temporary, "outside-imports.sfc");
        File.WriteAllText(outside, "player's own file");
        Directory.CreateDirectory(Path.Combine(root, "x.partial"));
        Check(PickedImports.SlotOf(outside, root) is null && PickedImports.SlotOf(Path.Combine(folder, "track01.pcm"), root) == Path.GetDirectoryName(folder), "an import's slot is found from any path inside it");
        var removed = PickedImports.Prune(root, new[] { copy, Path.Combine(folder, "disc 2", "track02.pcm"), outside, "" });
        Check(removed == 2 && File.Exists(copy) && Directory.Exists(folder) && !File.Exists(again) && File.Exists(outside), "Prune removes the unused copy and the unfinished one, keeps both in use and the outside file");
        PickedImports.Delete(outside, root);
        Check(File.Exists(outside), "Delete never touches a path outside the import folder");
        PickedImports.Delete(copy, root);
        Check(!File.Exists(copy) && Directory.Exists(folder), "Delete removes exactly one import");

        // Saves carried out and back in.
        var saves = Path.Combine(temporary, "picked-saves");
        var backups = Path.Combine(temporary, "picked-backups");
        Directory.CreateDirectory(saves);
        File.WriteAllText(Path.Combine(saves, "slot1.srm"), "one");
        var made = SaveBackups.Create(new[] { saves }, backups, automatic: true)!;
        Check(SaveBackups.ExportName("bof1", made).StartsWith("bof1-saves-", StringComparison.Ordinal), "an export is named for the game and the date");
        var carried = Path.Combine(temporary, "carried.zip");
        File.Copy(made.Path, carried);
        Directory.Delete(backups, recursive: true);
        var imported = SaveBackups.Import(carried, backups);
        Check(imported.Name.StartsWith("imported-", StringComparison.Ordinal) && imported.FileCount == 1, "a carried backup is added back");
        for (var i = 0; i < 3; i++)
        {
            File.WriteAllText(Path.Combine(saves, "slot1.srm"), new string('x', i + 10));   // unchanged saves would not be backed up again
            SaveBackups.Create(new[] { saves }, backups, automatic: true, keepAutomatic: 1, now: DateTimeOffset.Now.AddMinutes(i + 1));
        }
        Check(SaveBackups.List(backups).Any(entry => entry.Name == imported.Name), "automatic pruning never removes the player's imported backup");
        var damaged = Path.Combine(temporary, "damaged.zip");
        File.Copy(carried, damaged);
        using (var zip = ZipFile.Open(damaged, ZipArchiveMode.Update))
        {
            var entry = zip.Entries.First(item => item.FullName.EndsWith("slot1.srm", StringComparison.Ordinal));
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(entry.FullName).Open());
            writer.Write("tampered");
        }
        try { SaveBackups.Import(damaged, backups); Check(false, "damaged"); }
        catch (InvalidDataException error) { Check(error.Message.Contains("damaged"), "a damaged backup is refused before it is added"); }
        var notBackup = Path.Combine(temporary, "holiday.zip");
        using (var zip = ZipFile.Open(notBackup, ZipArchiveMode.Create)) zip.CreateEntry("photo.jpg");
        try { SaveBackups.Import(notBackup, backups); Check(false, "not a backup"); }
        catch (InvalidDataException error) { Check(error.Message.Contains("not a save backup"), "a ZIP that is not a save backup is refused"); }
        return checks;
    }
}
