using System.IO.Compression;
using System.Security.Cryptography;
using Companion.Launcher.Core;
using Companion.Launcher.Languages;
using Companion.Launcher.Music;

/// <summary>Music packs and language patches, with synthetic files only (silent MSU-1 tracks, a made-up patch).</summary>
static class MusicLanguageTests
{
    sealed class MusicGame(string root) : IMusicPackGame
    {
        public IReadOnlyList<MusicTrack> Tracks { get; } = Enumerable.Range(1, 6).Select(n => new MusicTrack(n, "Track " + n)).ToArray();
        public string MusicDirectory(ProfileDescriptor profile) => Path.Combine(root, "music", profile.Id);
        public string TrackFileName(int number) => $"game-{number}.pcm";
        public List<KnownMusicPack> Known { get; } = new();
        public IReadOnlyList<KnownMusicPack> KnownPacks => Known;
    }

    sealed class LanguageGame(string root) : ILanguageGame
    {
        public string LanguageOptionId => "language";
        public IReadOnlyList<LanguageInfo> Languages(ProfileDescriptor profile) => new[]
        {
            new LanguageInfo("en", "English", true),
            new LanguageInfo("xx", "Testish", File.Exists(Path.Combine(root, "patches", "testish.ips")), KeepsAchievements: false),
        };
        public string? PatchDirectory(ProfileDescriptor profile) => Path.Combine(root, "patches");
        public LanguagePatchMatch IdentifyPatch(ProfileDescriptor profile, string path) =>
            File.ReadAllText(path).StartsWith("PATCHTESTISH", StringComparison.Ordinal)
                ? new LanguagePatchMatch("xx", "Testish")
                : throw new InvalidDataException("This patch is not one this game knows.");
    }

    static byte[] Silent(int samples) { var b = new byte[8 + samples * 4]; "MSU1"u8.CopyTo(b); return b; }

    public static async Task<int> RunAsync(string temporary)
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        async Task Throws<T>(Func<Task> action, string label) where T : Exception
        {
            try { await action(); } catch (T) { checks++; return; }
            throw new Exception("FAIL: " + label + " did not throw " + typeof(T).Name);
        }

        var root = Path.Combine(temporary, "music-language");
        var game = new MusicGame(root);
        var profile = new ProfileDescriptor("original", "Original", "original");

        Check(MusicPackImporter.TrackNumber("Some Pack-12.pcm") == 12, "number at the end");
        Check(MusicPackImporter.TrackNumber("track03.pcm") == 3, "zero-padded number");
        Check(MusicPackImporter.TrackNumber("05 - Opening.pcm") == 5, "leading number");
        Check(MusicPackImporter.TrackNumber("readme.pcm") is null, "no number");
        Check(!MusicPackImporter.Read(game, profile).Installed, "nothing imported yet");

        // A folder pack with odd names, extras, a bad track, an unknown track and an alternate.
        var folder = Path.Combine(root, "pack-folder");
        Directory.CreateDirectory(Path.Combine(folder, "alt"));
        File.WriteAllBytes(Path.Combine(folder, "My Pack-1.pcm"), Silent(10));
        File.WriteAllBytes(Path.Combine(folder, "My Pack-2.pcm"), Silent(10));
        File.WriteAllBytes(Path.Combine(folder, "My Pack-3.pcm"), Silent(10));
        File.WriteAllBytes(Path.Combine(folder, "alt", "Alternate 3.pcm"), Silent(5));
        File.WriteAllBytes(Path.Combine(folder, "My Pack-4.pcm"), new byte[16]);
        File.WriteAllBytes(Path.Combine(folder, "My Pack-99.pcm"), Silent(1));
        File.WriteAllText(Path.Combine(folder, "My Pack.msu"), "");
        File.WriteAllText(Path.Combine(folder, "My Pack.ips"), "PATCH");
        var status = await MusicPackImporter.ImportAsync(game, profile, folder);
        Check(status.Installed && status.Found.SequenceEqual(new[] { 1, 2, 3 }), "folder import takes tracks 1-3");
        Check(status.Missing.Select(t => t.Number).SequenceEqual(new[] { 4, 5, 6 }), "missing tracks listed");
        Check(status.Ignored.Any(i => i.Contains("no MSU1 header")), "headerless track refused");
        Check(status.Ignored.Any(i => i.Contains("track 99")), "unknown track ignored");
        Check(status.Ignored.Any(i => i.Contains("Alternate 3.pcm") && i.Contains("another version")), "alternate loses to the pack's own naming");
        Check(status.Ignored.Any(i => i.Contains(".ips")), "patch file reported, never used");
        Check(File.ReadAllBytes(Path.Combine(game.MusicDirectory(profile), "game-3.pcm")).Length == Silent(10).Length, "main track 3 copied under the runtime's name");
        Check(status.Summary(6).Contains("3 of 6"), "plain summary");

        // A ZIP pack replaces the folder pack whole, and is recognised from the catalog.
        var zipPath = Path.Combine(root, "pack.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            for (var n = 1; n <= 6; n++)
                await using (var entry = zip.CreateEntry($"Pack Folder/track{n:00}.pcm").Open())
                    await entry.WriteAsync(Silent(4));
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zipPath)));
        game.Known.Add(new KnownMusicPack("test-pack", "Test Pack", "Nobody", new Uri("https://example.invalid/pack"), new FileInfo(zipPath).Length, hash));
        status = await MusicPackImporter.ImportAsync(game, profile, zipPath);
        Check(status.Found.Count == 6 && status.Missing.Count == 0 && status.KnownPackId == "test-pack", "zip import complete and recognised");
        Check(!File.Exists(Path.Combine(game.MusicDirectory(profile), "My Pack-1.pcm")) && status.Ignored.Count == 0, "previous pack replaced, not merged");

        // Failures leave the current pack in place.
        var empty = Path.Combine(root, "empty");
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(empty, "notes.txt"), "no tracks");
        await Throws<InvalidDataException>(() => MusicPackImporter.ImportAsync(game, profile, empty), "a pack without tracks is refused");
        var notZip = Path.Combine(root, "fake.zip");
        File.WriteAllText(notZip, "not a zip");
        await Throws<InvalidDataException>(() => MusicPackImporter.ImportAsync(game, profile, notZip), "a non-zip file is refused");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            await Throws<OperationCanceledException>(() => MusicPackImporter.ImportAsync(game, profile, folder, cancellationToken: cancelled.Token), "cancellation");
        }
        Check(MusicPackImporter.Read(game, profile).Found.Count == 6, "failed imports keep the previous pack");
        Check(!Directory.EnumerateDirectories(Path.GetDirectoryName(game.MusicDirectory(profile))!, ".*").Any(), "no staging folders left behind");
        MusicPackImporter.Remove(game, profile);
        Check(!MusicPackImporter.Read(game, profile).Installed, "remove returns to original music");

        // Language patches: checked by the game before they are copied; archives refused.
        var languages = new LanguageGame(root);
        var patch = Path.Combine(root, "testish.ips");
        File.WriteAllText(patch, "PATCHTESTISH");
        Check(!languages.Languages(profile)[1].Ready, "translation not ready before its patch");
        var match = LanguagePatches.Add(languages, profile, patch);
        Check(match.Code == "xx" && languages.Languages(profile)[1].Ready, "recognised patch added and ready");
        var wrong = Path.Combine(root, "other.ips");
        File.WriteAllText(wrong, "PATCHOTHER");
        await Throws<InvalidDataException>(() => Task.Run(() => LanguagePatches.Add(languages, profile, wrong)), "unrecognised patch refused");
        Check(!File.Exists(Path.Combine(root, "patches", "other.ips")), "refused patch not copied");
        var archive = Path.Combine(root, "patch.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create)) zip.CreateEntry("testish.ips");
        await Throws<InvalidDataException>(() => Task.Run(() => LanguagePatches.Add(languages, profile, archive)), "archive refused");
        return checks;
    }
}
