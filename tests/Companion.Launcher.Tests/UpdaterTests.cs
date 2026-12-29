using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Companion.Launcher.Updates;

/// <summary>Updater checks against a local fake feed. Nothing here reaches the network.</summary>
internal static class UpdaterTests
{
    private const string Platform = "windows-x64";
    private static int checks;

    private static void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }

    private static async Task Refused(Func<Task> action, string label, string? contains = null)
    {
        try { await action(); }
        catch (UpdateException error)
        {
            if (contains is not null && !error.Message.Contains(contains, StringComparison.OrdinalIgnoreCase))
                throw new Exception($"FAIL: {label}: unexpected message: {error.Message}");
            checks++;
            return;
        }
        throw new Exception("FAIL: " + label + " was not refused");
    }

    public static async Task<int> RunAsync(string temporary)
    {
        checks = 0;
        var root = Path.Combine(temporary, "updater");
        Directory.CreateDirectory(root);
        SemanticVersionEdgeCases();
        SourceValidation();
        await NewestVersionSelected(root);
        await RefusalsBeforeInstall(root);
        await SuccessfulInstallKeepsPlayerData(root);
        await PlayerFilesFollowTheUpdate(root);
        await LargeFoldersAreLinked(root);
        await RollbackOnFailure(root);
        await SkipAndOptOut(root);
        await FileFeedOverride(root);
        await NoReleasesYet(root);
        await AndroidOpensTheBrowser(root);
        return checks;
    }

    // ---------- semver ----------

    private static void SemanticVersionEdgeCases()
    {
        var ordered = new[] { "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.9.0", "1.10.0", "2.0.0" };
        for (var index = 1; index < ordered.Length; index++)
            Check(SemanticVersion.Parse(ordered[index - 1]) < SemanticVersion.Parse(ordered[index]), $"semver order {ordered[index - 1]} < {ordered[index]}");
        Check(SemanticVersion.Parse("v1.2.3").Equals(SemanticVersion.Parse("1.2.3")), "leading v accepted");
        Check(SemanticVersion.Parse("1.2.3+build.5").Equals(SemanticVersion.Parse("1.2.3+other")), "build metadata ignored for precedence");
        Check(SemanticVersion.Parse("1.2.3+abc").ToString() == "1.2.3" && SemanticVersion.Parse("v1.0.0-rc.1").ToString() == "1.0.0-rc.1", "normalised form");
        Check(SemanticVersion.Parse("0.3.0+f00dfeed").CompareTo(SemanticVersion.Parse("0.3.0")) == 0, "SDK-stamped informational version compares as its release");
        foreach (var bad in new[] { "", "1", "1.2", "1.2.3.4", "01.2.3", "1.02.3", "1.2.03", "1.2.3-01", "1.2.3-", "1.2.3+", "1.2.3-a..b", "99999999999.0.0", "latest", " v", "1.2.3 beta" })
            Check(!SemanticVersion.TryParse(bad, out _), "rejects malformed version '" + bad + "'");
        Check(SemanticVersion.TryParse("1.2.3-0", out _) && SemanticVersion.TryParse("1.2.3-0a", out _), "zero and alphanumeric identifiers allowed");
        Check(SemanticVersion.Parse("1.0.0-2") < SemanticVersion.Parse("1.0.0-10") && SemanticVersion.Parse("1.0.0-10") < SemanticVersion.Parse("1.0.0-a"), "numeric identifiers numeric and below alphanumeric");
    }

    private static void SourceValidation()
    {
        void Bad(Action action, string label) { try { action(); } catch (ArgumentException) { checks++; return; } throw new Exception("FAIL: " + label); }
        var patterns = new Dictionary<string, string> { [Platform] = "game-{version}-windows-x64.zip" };
        Bad(() => _ = new UpdateSource("owner/x", "repo", patterns, "Game.exe"), "owner with slash refused");
        Bad(() => _ = new UpdateSource("owner", "..", patterns, "Game.exe"), "dot-dot repository refused");
        Bad(() => _ = new UpdateSource("owner", "repo", new Dictionary<string, string> { [Platform] = "game.zip" }, "Game.exe"), "pattern without {version} refused");
        Bad(() => _ = new UpdateSource("owner", "repo", new Dictionary<string, string> { ["amiga-68k"] = "g-{version}.zip" }, "Game.exe"), "unknown platform refused");
        Bad(() => _ = new UpdateSource("owner", "repo", patterns, "../Game.exe"), "launcher path escaping the install refused");
        var source = new UpdateSource("owner", "repo", patterns, "Game.exe");
        Check(source.FeedUri.ToString() == "https://api.github.com/repos/owner/repo/releases?per_page=50", "GitHub releases API feed");
        Check(source.AssetNameFor(Platform, SemanticVersion.Parse("v1.2.0")) == "game-1.2.0-windows-x64.zip" && source.AssetNameFor("linux-x64", SemanticVersion.Parse("1.2.0")) is null, "asset name per platform");
    }

    // ---------- feed selection ----------

    private static async Task NewestVersionSelected(string root)
    {
        var zip = Zip(Path.Combine(root, "select.zip"), "game-1.2.0", ("Game.exe", "new launcher"));
        var hash = Sha(zip);
        var feed = Feed(
            Release("v1.1.0", Asset("game-1.1.0-windows-x64.zip", hash)),
            Release("v1.3.0", Asset("game-1.3.0-linux-x64.zip", hash)),          // newer, but not for this platform
            Release("v1.2.0", Asset("game-1.2.0-windows-x64.zip", hash), Asset("game-1.2.0-linux-x64.zip", hash)),
            Release("v2.0.0", draft: true, assets: new[] { Asset("game-2.0.0-windows-x64.zip", hash) }),
            Release("v1.4.0-beta.2", prerelease: true, assets: new[] { Asset("game-1.4.0-beta.2-windows-x64.zip", hash) }),
            Release("v1.4.0-beta.10", prerelease: false, assets: new[] { Asset("game-1.4.0-beta.10-windows-x64.zip", hash) }),   // suffix alone marks a pre-release
            Release("nightly", Asset("game-nightly-windows-x64.zip", hash)),
            Release("v0.9.0", Asset("game-0.9.0-windows-x64.zip", hash)));
        var source = new UpdateSource("owner", "repo", new Dictionary<string, string> { [Platform] = "game-{version}-windows-x64.zip" }, "Game.exe");
        var picked = UpdateFeed.PickLatest(feed, source, Platform);
        Check(picked?.Version.ToString() == "1.2.0" && picked.Package.Sha256 == hash && picked.FolderName == "v1.2.0", "newest stable release with this platform's zip selected");
        var linux = new UpdateSource("owner", "repo", new Dictionary<string, string> { ["linux-x64"] = "game-{version}-linux-x64.zip" }, "Game.exe");
        Check(UpdateFeed.PickLatest(feed, linux, "linux-x64")?.Version.ToString() == "1.3.0", "each platform picks its own newest zip");
        var pre = new UpdateSource("owner", "repo", source.AssetPatterns, "Game.exe") { IncludePrereleases = true };
        Check(UpdateFeed.PickLatest(feed, pre, Platform)?.Version.ToString() == "1.4.0-beta.10", "pre-release opt-in picks beta.10 over beta.2");
        Check(UpdateFeed.PickLatest("[]", source, Platform) is null, "empty feed offers nothing");
        try { UpdateFeed.PickLatest("{\"message\":\"Not Found\"}", source, Platform); throw new Exception("FAIL: object feed"); } catch (UpdateException) { checks++; }
        try { UpdateFeed.PickLatest("not json", source, Platform); throw new Exception("FAIL: corrupt feed"); } catch (UpdateException) { checks++; }

        var handler = new FakeHandler();
        handler.Add(source.FeedUri, feed);
        using var client = new UpdateClient(source, handler);
        var fetched = await client.FetchLatestAsync(Platform);
        Check(fetched?.Version.ToString() == "1.2.0" && handler.Requests.Count == 1 && handler.Requests[0].Host == "api.github.com", "client reads the GitHub feed through the fake transport");
        var current = new UpdateCheck(SemanticVersion.Parse("1.2.0"), fetched);
        Check(!current.IsNewer && new UpdateCheck(SemanticVersion.Parse("1.1.9"), fetched).IsNewer && !new UpdateCheck(SemanticVersion.Parse("1.3.0-rc.1"), fetched).IsNewer, "offered only when newer than the running version");
        Check(UpdateFeed.PlainText("## Fixes\r\n* **Bold** [link](https://x)\n`code`") == "Fixes\n- Bold link\ncode", "release notes shown as plain text");
    }

    // ---------- refusals ----------

    private static async Task RefusalsBeforeInstall(string root)
    {
        var env = Scenario(root, "refusals");
        var zip = Zip(Path.Combine(env.Root, "pkg.zip"), "game-1.2.0", ("Game.exe", "new launcher"));
        var hash = Sha(zip);
        var before = Snapshot(env.Root);

        // Digest mismatch.
        var mismatched = Install(env, zip, digest: new string('0', 64));
        await Refused(() => mismatched.Service.DownloadAndInstallAsync(mismatched.Release), "digest mismatch refused", "does not match");
        Check(!Directory.Exists(Path.Combine(env.Games, "v1.2.0")) && SameTree(before, Snapshot(env.Root)), "mismatch left no new folder and changed nothing");

        // No digest and no sidecar: refused before any download request.
        var missing = Install(env, zip, digest: null);
        await Refused(() => missing.Service.DownloadAndInstallAsync(missing.Release), "missing checksum refused", "no published SHA-256");
        Check(!missing.Handler.Requests.Any(uri => uri.AbsolutePath.EndsWith(".zip", StringComparison.Ordinal)), "unverifiable package never downloaded");

        // Sidecar disagrees with the digest.
        var disagree = Install(env, zip, digest: hash, sidecar: new string('a', 64) + "  game-1.2.0-windows-x64.zip\n");
        await Refused(() => disagree.Service.DownloadAndInstallAsync(disagree.Release), "digest and sidecar disagreement refused", "disagree");

        // Sidecar alone with a wrong hash.
        var badSidecar = Install(env, zip, digest: null, sidecar: new string('b', 64) + " *game-1.2.0-windows-x64.zip\n");
        await Refused(() => badSidecar.Service.DownloadAndInstallAsync(badSidecar.Release), "sidecar mismatch refused", "does not match");

        // Unreadable sidecar.
        var garbage = Install(env, zip, digest: null, sidecar: "not a checksum");
        await Refused(() => garbage.Service.DownloadAndInstallAsync(garbage.Release), "unreadable sidecar refused", ".sha256");

        // Plain HTTP and foreign hosts in production mode.
        var http = Install(env, zip, digest: hash, assetUrl: new Uri("http://github.com/owner/repo/releases/download/v1.2.0/game-1.2.0-windows-x64.zip"));
        await Refused(() => http.Service.DownloadAndInstallAsync(http.Release), "plain HTTP asset refused", "HTTPS");
        var foreign = Install(env, zip, digest: hash, assetUrl: new Uri("https://example.com/game-1.2.0-windows-x64.zip"));
        await Refused(() => foreign.Service.DownloadAndInstallAsync(foreign.Release), "non-GitHub host refused", "HTTPS from GitHub");
        var redirected = Install(env, zip, digest: hash, redirectTo: new Uri("https://evil.example/pkg.zip"));
        await Refused(() => redirected.Service.DownloadAndInstallAsync(redirected.Release), "redirect off GitHub refused", "HTTPS from GitHub");

        // Size limit, declared and streamed.
        var large = Install(env, zip, digest: hash, maxBytes: 16);
        await Refused(() => large.Service.DownloadAndInstallAsync(large.Release), "oversized download refused", "larger");
        var undeclared = Install(env, zip, digest: hash, maxBytes: 16, declaredSize: 1);
        await Refused(() => undeclared.Service.DownloadAndInstallAsync(undeclared.Release), "oversized stream refused even when the listing understates it", "larger");

        // A verified but malformed package.
        var traversal = Zip(Path.Combine(env.Root, "traversal.zip"), null, ("../evil.txt", "x"), ("Game.exe", "x"));
        var unsafeZip = Install(env, traversal, digest: Sha(traversal));
        await Refused(() => unsafeZip.Service.DownloadAndInstallAsync(unsafeZip.Release), "zip path traversal refused", "unsafe path");
        var noLauncher = Zip(Path.Combine(env.Root, "nolauncher.zip"), "game-1.2.0", ("readme.txt", "x"));
        var incomplete = Install(env, noLauncher, digest: Sha(noLauncher));
        await Refused(() => incomplete.Service.DownloadAndInstallAsync(incomplete.Release), "package without the launcher refused", "missing Game.exe");

        // Not newer, and an existing target folder.
        var same = Install(env, zip, digest: hash, current: "1.2.0");
        await Refused(() => same.Service.DownloadAndInstallAsync(same.Release), "same version not reinstalled", "not newer");
        Directory.CreateDirectory(Path.Combine(env.Games, "v1.2.0"));
        var occupied = Install(env, zip, digest: hash);
        await Refused(() => occupied.Service.DownloadAndInstallAsync(occupied.Release), "existing v1.2.0 folder never overwritten", "already exists");
        Directory.Delete(Path.Combine(env.Games, "v1.2.0"));

        Check(SameTree(before, Snapshot(env.Root)), "every refusal left the install, user data and games folder unchanged");
        Check(!Directory.EnumerateFileSystemEntries(env.Games, ".companion-update*").Any(), "work folders and lock removed after refusals");
    }

    // ---------- success ----------

    private static async Task SuccessfulInstallKeepsPlayerData(string root)
    {
        var env = Scenario(root, "success");
        var zip = Zip(Path.Combine(env.Root, "pkg.zip"), "game-1.2.0", ("Game.exe", "new launcher"), ("data/engine.bin", "new engine"), ("portable.ini", "packaged default"));
        var userBefore = Snapshot(env.UserData);
        var oldBefore = Snapshot(env.Install);
        var shortcuts = Path.Combine(env.Root, "shortcuts");
        Directory.CreateDirectory(shortcuts);
        string? link = null;
        if (OperatingSystem.IsWindows())
        {
            link = Path.Combine(shortcuts, "Play.lnk");
            ShellLinks.Create(link, Path.Combine(env.Install, "Game.exe"), env.Install, Path.Combine(env.Install, "Game.exe"));
        }
        var unrelated = Path.Combine(shortcuts, "Other.lnk");
        if (OperatingSystem.IsWindows()) ShellLinks.Create(unrelated, Path.Combine(env.Root, "elsewhere.exe"), env.Root, "");

        var run = Install(env, zip, sidecar: Sha(zip) + "  game-1.2.0-windows-x64.zip\n", digest: null, shortcutDirectories: new[] { shortcuts },
            migrate: context =>
            {
                Check(context.PreviousVersion?.ToString() == "1.0.0" && context.NewVersion.ToString() == "1.2.0", "migration hook sees both versions");
                Check(context.CarryFile("portable.ini", replacePackaged: true), "hook can replace a packaged default with the player's file");
                Check(context.CarryDirectory("screenshots") == 2, "hook carries an install-local folder");
                Check(!context.CarryFile("missing.txt"), "missing optional file is not an error");
                Check(!context.CarryFile("Game.exe"), "packaged file is not replaced by default");
            });
        var progress = new List<UpdateProgress>();
        var result = await run.Service.DownloadAndInstallAsync(run.Release, new SyncProgress<UpdateProgress>(progress.Add));
        var target = Path.Combine(env.Games, "v1.2.0");
        Check(result.NewDirectory == target && File.ReadAllText(Path.Combine(target, "Game.exe")) == "new launcher" && File.ReadAllText(Path.Combine(target, "data", "engine.bin")) == "new engine",
            "installed side by side as v1.2.0 with the single top folder stripped");
        Check(File.ReadAllText(Path.Combine(target, "portable.ini")) == "player's portable settings" && File.ReadAllText(Path.Combine(target, "screenshots", "b", "two.png")) == "2",
            "install-local player files carried by the hook");
        Check(result.Carried.Count == 3 && result.Launcher == Path.Combine(target, "Game.exe"), "result reports carried files and the new launcher");
        Check(SameTree(userBefore, Snapshot(env.UserData)), "player data in the user data root untouched by a successful update");
        Check(SameTree(oldBefore, Snapshot(env.Install)), "previous install kept intact as a fallback");
        using (var pointer = JsonDocument.Parse(File.ReadAllText(Path.Combine(env.Games, UpdateInstaller.PointerName))))
            Check(pointer.RootElement.GetProperty("version").GetString() == "1.2.0" && pointer.RootElement.GetProperty("launcher").GetString() == "v1.2.0/Game.exe", "current-version pointer switched");
        Check(progress.Any(value => value.Phase == "Downloading" && value.Fraction == 1) && progress.Any(value => value.Phase == "Verifying") && progress[^1].Phase == "Installed", "progress reported through download, verify and install");
        Check(!Directory.EnumerateFileSystemEntries(env.Games, ".companion-update*").Any(), "work folder and lock removed after install");
        if (link is not null && OperatingSystem.IsWindows())
        {
            var (linkTarget, workingDirectory, icon) = ShellLinks.Read(link);
            Check(result.Shortcuts.Count == 1 && linkTarget == Path.Combine(target, "Game.exe") && workingDirectory == target && icon == Path.Combine(target, "Game.exe"), "player's shortcut moved to the new version");
            Check(ShellLinks.Read(unrelated).Target == Path.Combine(env.Root, "elsewhere.exe"), "unrelated shortcut left alone");
        }

        // First start of the new version.
        var next = new FakeGame(target, env.UserDataUpdates, "1.2.0", run.Game.UpdateSource);
        using var nextService = new UpdateService(next, new FakeHandler(), Platform);
        var finish = nextService.FinishPending();
        Check(finish is { Version: "1.2.0", PreviousVersion: "1.0.0", PreviousStillPresent: true } && finish.PreviousDirectory == env.Install, "new version reports the finished update once");
        Check(nextService.FinishPending() is null && !File.Exists(Path.Combine(target, UpdateInstaller.MarkerName)), "finish marker consumed");
        Check(Directory.Exists(env.Install) && SameTree(userBefore, Snapshot(env.UserData)), "first start deletes neither the previous version nor player data");
    }

    // ---------- 0.13.0: every player file is carried; the new folder is named after the old one ----------

    private static async Task PlayerFilesFollowTheUpdate(string root)
    {
        Check(UpdateInstaller.FolderNameFor(Path.Combine(Path.GetTempPath(), "games", "v1.0.0"), SemanticVersion.Parse("1.0.0"), SemanticVersion.Parse("1.2.0")) == "v1.2.0", "a v<version> folder becomes the new version's");
        Check(UpdateInstaller.FolderNameFor("/games/game-1.0.0-windows-x64", SemanticVersion.Parse("1.0.0"), SemanticVersion.Parse("1.2.0")) == "game-1.2.0-windows-x64", "a release zip's folder name keeps its shape");
        Check(UpdateInstaller.FolderNameFor("/games/My Game Playtest", SemanticVersion.Parse("1.0.0"), SemanticVersion.Parse("1.2.0")) == "My Game Playtest v1.2.0", "a folder the player named keeps its name, with the version added");
        Check(UpdateInstaller.FolderNameFor("/games/Game 11.0.0", SemanticVersion.Parse("1.0.0"), SemanticVersion.Parse("1.2.0")) == "Game 11.0.0 v1.2.0", "a longer number that merely contains the version is not rewritten");
        Check(UpdateInstaller.FolderNameFor("/games/Game", null, SemanticVersion.Parse("1.2.0")) == "Game v1.2.0", "an unknown current version adds the new one");

        // A folder unzipped by hand under the player's own name: no package list.
        var env = Scenario(root, "player-files");
        var named = Path.Combine(env.Games, "My Game Playtest");
        Directory.Move(env.Install, named);
        env = env with { Install = named };
        Directory.CreateDirectory(Path.Combine(named, "diagnostics"));
        File.WriteAllText(Path.Combine(named, "diagnostics", "on.txt"), "1");
        File.WriteAllText(Path.Combine(named, "diagnostics", "flags.csv"), "flag,value\n");
        File.WriteAllText(Path.Combine(named, "keybinds.txt"), "jump=Z");
        File.WriteAllText(Path.Combine(named, "old-engine.dll"), "old program file");
        File.WriteAllText(Path.Combine(named, "Game.runtimeconfig.json"), "{}");
        var zip = Zip(Path.Combine(env.Root, "pkg.zip"), "game-1.2.0", ("Game.exe", "new launcher"), ("portable.ini", "packaged default"), ("diagnostics/README.txt", "shipped"));
        var oldBefore = Snapshot(named);
        var run = Install(env, zip, digest: Sha(zip));
        var result = await run.Service.DownloadAndInstallAsync(run.Release);
        var target = Path.Combine(env.Games, "My Game Playtest v1.2.0");
        Check(result.NewDirectory == target, "the new version is installed beside the old one under the player's folder name");
        Check(File.ReadAllText(Path.Combine(target, "diagnostics", "on.txt")) == "1" && File.Exists(Path.Combine(target, "diagnostics", "flags.csv")) && File.Exists(Path.Combine(target, "diagnostics", "README.txt")),
            "a player folder the game never named (diagnostics) follows the update, beside the package's own files in it");
        Check(File.ReadAllText(Path.Combine(target, "keybinds.txt")) == "jump=Z" && File.ReadAllText(Path.Combine(target, "screenshots", "b", "two.png")) == "2", "every other player file follows too");
        Check(!File.Exists(Path.Combine(target, "old-engine.dll")) && !File.Exists(Path.Combine(target, "Game.runtimeconfig.json")), "the old version's program files stay behind when it has no package list");
        Check(File.ReadAllText(Path.Combine(target, "Game.exe")) == "new launcher" && File.ReadAllText(Path.Combine(target, "portable.ini")) == "packaged default", "nothing the new package ships is replaced without the game asking");
        Check(SameTree(oldBefore, Snapshot(named)), "the old folder is kept exactly as it was");
        using (var pointer = JsonDocument.Parse(File.ReadAllText(Path.Combine(env.Games, UpdateInstaller.PointerName))))
            Check(pointer.RootElement.GetProperty("launcher").GetString() == "My Game Playtest v1.2.0/Game.exe", "the pointer names the new folder");

        // The next update reads the package list the updater wrote: whatever it did not ship is the player's, even a .dll.
        var second = Path.Combine(env.Games, "My Game Playtest v1.2.0");
        File.WriteAllText(Path.Combine(second, "mod-loader.dll"), "the player's own");
        File.WriteAllText(Path.Combine(second, "diagnostics", "README.txt"), "edited");
        var env2 = env with { Install = second };
        var zip3 = Zip(Path.Combine(env.Root, "pkg3.zip"), "game-1.3.0", ("Game.exe", "newer launcher"));
        var run3 = Install(env2, zip3, digest: Sha(zip3), current: "1.2.0", version: "1.3.0");
        var result3 = await run3.Service.DownloadAndInstallAsync(run3.Release);
        var third = Path.Combine(env.Games, "My Game Playtest v1.3.0");
        Check(result3.NewDirectory == third && File.ReadAllText(Path.Combine(third, "mod-loader.dll")) == "the player's own", "with a package list, a player's own .dll is carried");
        Check(!File.Exists(Path.Combine(third, "portable.ini")) && !File.Exists(Path.Combine(third, "diagnostics", "README.txt")), "files the old package shipped stay behind");
        Check(File.Exists(Path.Combine(third, "diagnostics", "on.txt")) && File.Exists(Path.Combine(third, "keybinds.txt")), "player files are carried again");
        Check(File.ReadAllText(Path.Combine(third, UpdateInstaller.ManifestName)).Contains("1.3.0"), "the new package list is the new version's, not a carried copy");

        // A game that opts out carries only what it names.
        var optOut = Scenario(root, "player-files-off");
        File.WriteAllText(Path.Combine(optOut.Install, "keybinds.txt"), "jump=Z");
        var zip4 = Zip(Path.Combine(optOut.Root, "pkg.zip"), null, ("Game.exe", "new launcher"));
        var run4 = Install(optOut, zip4, digest: Sha(zip4), carryPlayerFiles: false);
        var result4 = await run4.Service.DownloadAndInstallAsync(run4.Release);
        Check(result4.Carried.Count == 0 && !File.Exists(Path.Combine(result4.NewDirectory, "keybinds.txt")), "CarryPlayerFiles off carries nothing by itself");
    }

    // ---------- 0.26.0: large folders are linked, not copied ----------

    private static async Task LargeFoldersAreLinked(string root)
    {
        // COMPANION_TEST_CARRY_FILES=60000 measures a folder of that size.
        var many = int.TryParse(Environment.GetEnvironmentVariable("COMPANION_TEST_CARRY_FILES"), out var wanted) ? wanted : 300;
        Env Pictures(string name, int files)
        {
            var made = Scenario(root, name);
            for (var index = 0; index < files; index++)
            {
                var folder = Path.Combine(made.Install, "hd-pictures", "replacements", (index / 1000).ToString());
                if (index % 1000 == 0) Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, index + ".png"), new byte[4096]);
            }
            File.WriteAllText(Path.Combine(made.Install, "hd-pictures", "set.txt"), "original");
            File.WriteAllText(Path.Combine(made.Install, "hd-pictures", "locked.txt"), "original");
            File.SetAttributes(Path.Combine(made.Install, "hd-pictures", "locked.txt"), FileAttributes.ReadOnly);
            Directory.CreateDirectory(Path.Combine(made.Install, "hd-pictures-old"));
            File.WriteAllText(Path.Combine(made.Install, "hd-pictures-old", "x.txt"), "original");
            return made;
        }
        static void Unlock(string install) { var file = Path.Combine(install, "hd-pictures", "locked.txt"); if (File.Exists(file)) File.SetAttributes(file, FileAttributes.Normal); }
        // One file under two names: a byte written through one is read through the other.
        static bool Shared(string old, string next, string relative)
        {
            File.AppendAllText(Path.Combine(old, relative), "!");
            return File.ReadAllText(Path.Combine(next, relative)).EndsWith('!');
        }

        var env = Pictures("linked", many);
        var zip = Zip(Path.Combine(env.Root, "pkg.zip"), "game-1.2.0", ("Game.exe", "new launcher"));
        var progress = new List<UpdateProgress>();
        var links = 0;
        bool Count(string link, string existing) { var made = HardLinks.TryCreate(link, existing); if (made) links++; return made; }
        var run = Install(env, zip, digest: Sha(zip), linkedFolders: new[] { "hd-pictures/" }, link: Count, migrate: context =>
        {
            Check(context.CarryFile("hd-pictures/set.txt") && context.CarryDirectory("hd-pictures/replacements") == many, "carrying a linked file again is no error");
            context.WriteFile("hd-pictures/replacements/0/1.png", Encoding.UTF8.GetBytes("rewritten"));
        });
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await run.Service.DownloadAndInstallAsync(run.Release, new SyncProgress<UpdateProgress>(progress.Add));
        if (many > 300) Console.WriteLine($"Carried {many:N0} files in {clock.Elapsed.TotalSeconds:0.0} s; free space went down by {(free - new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace) / 1048576.0:0.0} MB of {many * 4096 / 1048576.0:0} MB.");
        var (old, next) = (env.Install, result.NewDirectory);
        Check(links == many + 1, $"every file of the named folder is linked, none copied ({links} of {many + 1})");
        Check(Directory.GetFiles(Path.Combine(next, "hd-pictures", "replacements"), "*", SearchOption.AllDirectories).Length == many && result.Carried.Count == result.Carried.Distinct().Count(), "every file is in the new version, listed once");
        Check(new FileInfo(Path.Combine(old, "hd-pictures", "replacements", "0", "1.png")).Length == 4096 && File.ReadAllText(Path.Combine(next, "hd-pictures", "replacements", "0", "1.png")) == "rewritten",
            "a file the game writes during the update does not change the old version's");
        var carrying = progress.Where(value => value.Phase == "Carrying your files").ToList();
        Check(carrying[^1].Done == carrying[^1].Total && carrying[^1].Total >= many && carrying.Zip(carrying.Skip(1)).All(pair => pair.Second.Done >= pair.First.Done), "carrying reports how many of how many");
        Check((File.GetAttributes(Path.Combine(next, "hd-pictures", "locked.txt")) & FileAttributes.ReadOnly) != 0, "a read-only file follows too");
        Unlock(old);
        Check((File.GetAttributes(Path.Combine(next, "hd-pictures", "locked.txt")) & FileAttributes.ReadOnly) != 0, "a read-only file is a copy: its mark is not shared");
        Check(Shared(old, next, "hd-pictures/set.txt"), "a file in a named folder is linked");
        Check(!Shared(old, next, "hd-pictures-old/x.txt") && !Shared(old, next, "portable.ini"), "files outside the named folder are copied, also in a folder whose name only starts the same");
        Directory.Delete(old, true);
        Check(File.ReadAllText(Path.Combine(next, "hd-pictures", "set.txt")) == "original!" && File.ReadAllBytes(Path.Combine(next, "hd-pictures", "replacements", "0", "2.png")).Length == 4096, "with the old version deleted, the new one still has its files");
        Unlock(next);

        // A disk that cannot link: copied, as before.
        var plain = Pictures("linked-copy", 3);
        var asked = 0;
        var copyRun = Install(plain, zip, digest: Sha(zip), linkedFolders: new[] { "hd-pictures" }, link: (_, _) => { asked++; return false; });
        var copied = await copyRun.Service.DownloadAndInstallAsync(copyRun.Release);
        Check(asked == 4 && File.ReadAllText(Path.Combine(copied.NewDirectory, "hd-pictures", "set.txt")) == "original" && !Shared(plain.Install, copied.NewDirectory, "hd-pictures/set.txt"), "where the disk cannot link, files are copied");
        Unlock(plain.Install); Unlock(copied.NewDirectory);

        // Cancelled half-way, and failed: the old version keeps its files and their marks.
        var stopped = Pictures("linked-cancel", 50);
        var before = Snapshot(stopped.Install);
        using var cancellation = new CancellationTokenSource();
        var cancelRun = Install(stopped, zip, digest: Sha(zip), linkedFolders: new[] { "hd-pictures" }, step: name => { if (name.EndsWith("/20.png", StringComparison.Ordinal)) cancellation.Cancel(); });
        try { await cancelRun.Service.DownloadAndInstallAsync(cancelRun.Release, cancel: cancellation.Token); throw new Exception("FAIL: cancel while carrying"); }
        catch (OperationCanceledException) { checks++; }
        Check(!Directory.Exists(Path.Combine(stopped.Games, "v1.2.0")) && SameTree(before, Snapshot(stopped.Install)), "cancelling while files are carried removes only the new folder");
        var failing = Install(stopped, zip, digest: Sha(zip), linkedFolders: new[] { "hd-pictures" }, migrate: _ => throw new InvalidOperationException("Synthetic"));
        await Refused(() => failing.Service.DownloadAndInstallAsync(failing.Release), "failure after linking reported", "left exactly as it was");
        Check(SameTree(before, Snapshot(stopped.Install)) && (File.GetAttributes(Path.Combine(stopped.Install, "hd-pictures", "locked.txt")) & FileAttributes.ReadOnly) != 0, "a rollback leaves the old files and their read-only mark");
        Unlock(stopped.Install);

        try { Install(stopped, zip, digest: Sha(zip), linkedFolders: new[] { "../elsewhere" }); throw new Exception("FAIL: folder outside the install"); }
        catch (ArgumentException) { checks++; }
    }

    // ---------- rollback ----------

    private static async Task RollbackOnFailure(string root)
    {
        foreach (var failAt in new[] { "carry:portable.ini", "hook", "marker", "pointer", "switched" })
        {
            var env = Scenario(root, "rollback-" + failAt.Replace(':', '-'));
            File.WriteAllText(Path.Combine(env.Games, UpdateInstaller.PointerName), "{\"version\":\"1.0.0\",\"directory\":\"v1.0.0\",\"launcher\":\"v1.0.0/Game.exe\"}");
            var zip = Zip(Path.Combine(env.Root, "pkg.zip"), "game-1.2.0", ("Game.exe", "new launcher"), ("portable.ini", "default"));
            var before = Snapshot(env.Root);
            var run = Install(env, zip, digest: Sha(zip),
                step: name => { if (name == failAt) throw new IOException("Simulated failure at " + name); },
                migrate: context =>
                {
                    context.CarryDirectory("screenshots");
                    context.CarryFile("portable.ini", replacePackaged: true);
                    if (failAt == "hook") throw new InvalidOperationException("Game migration failed");
                });
            await Refused(() => run.Service.DownloadAndInstallAsync(run.Release), "failure at " + failAt + " reported", "left exactly as it was");
            Check(!Directory.Exists(Path.Combine(env.Games, "v1.2.0")), "rollback removed the new folder after a failure at " + failAt);
            Check(SameTree(before, Snapshot(env.Root)), "rollback restored install, pointer and user data after a failure at " + failAt);
        }

        var cancelled = Scenario(root, "rollback-cancel");
        var cancelZip = Zip(Path.Combine(cancelled.Root, "pkg.zip"), null, ("Game.exe", "new launcher"));
        var cancelBefore = Snapshot(cancelled.Root);
        using var cancellation = new CancellationTokenSource();
        var cancelRun = Install(cancelled, cancelZip, digest: Sha(cancelZip), migrate: _ => cancellation.Cancel());
        try { await cancelRun.Service.DownloadAndInstallAsync(cancelRun.Release, cancel: cancellation.Token); throw new Exception("FAIL: cancel"); }
        catch (OperationCanceledException) { checks++; }
        Check(SameTree(cancelBefore, Snapshot(cancelled.Root)), "cancellation during install rolls back completely");
    }

    // ---------- preferences ----------

    private static async Task SkipAndOptOut(string root)
    {
        var env = Scenario(root, "preferences");
        var zip = Zip(Path.Combine(env.Root, "pkg.zip"), null, ("Game.exe", "new launcher"));
        var run = Install(env, zip, digest: Sha(zip));
        var service = run.Service;
        Check(service.Preferences.CheckOnStart && service.Preferences.SkippedVersion is null, "start-up check on by default");
        Check((await service.QuietCheckAsync())?.Latest?.Version.ToString() == "1.2.0", "quiet check offers a newer version");
        service.SkipVersion(SemanticVersion.Parse("1.2.0"));
        Check(await service.QuietCheckAsync() is null, "skipped version not announced at start-up");
        Check((await service.CheckAsync()).IsNewer, "a manual check still shows the skipped version");
        var file = Path.Combine(env.UserDataUpdates, UpdatePreferences.FileName);
        Check(File.Exists(file) && UpdatePreferences.Load(env.UserDataUpdates).SkippedVersion == "1.2.0", "skip stored under the launcher data root");
        Check(!File.Exists(Path.Combine(env.Install, UpdatePreferences.FileName)), "preferences never written into the install");

        run.Handler.Add(run.Game.UpdateSource.FeedUri, Feed(Release("v1.3.0", Asset("game-1.3.0-windows-x64.zip", Sha(zip)))));
        Check((await service.QuietCheckAsync())?.Latest?.Version.ToString() == "1.3.0", "a release newer than the skipped one is announced again");

        service.SetCheckOnStart(false);
        var requests = run.Handler.Requests.Count;
        Check(await service.QuietCheckAsync() is null && run.Handler.Requests.Count == requests, "opt-out: the start-up check makes no request at all");
        using var reloaded = new UpdateService(run.Game, new FakeHandler(), Platform);
        Check(!reloaded.Preferences.CheckOnStart && reloaded.Preferences.SkippedVersion == "1.2.0", "opt-out and skip survive a restart");
        Check((await service.CheckAsync()).Latest is not null && run.Handler.Requests.Count == requests + 1, "a manual check still works after opting out");

        File.WriteAllText(file, "{ corrupt");
        Check(UpdatePreferences.Load(env.UserDataUpdates, checkOnStartByDefault: false) == new UpdatePreferences(false, null), "corrupt preferences fall back to the game's default");

        var offline = new FakeHandler { Offline = true };
        using var quiet = new UpdateService(new FakeGame(env.Install, Path.Combine(env.Root, "fresh-prefs"), "1.0.0", run.Game.UpdateSource), offline, Platform);
        Check(await quiet.QuietCheckAsync() is null, "offline start-up check is silent");
        await RetriesByItself(env, run);
        using var android = new UpdateService(run.Game, new FakeHandler(), null);
        Check(!android.PlatformPublished && android.CannotInstallReason is not null && (await android.CheckAsync()).Latest is null, "no self-update on an unknown platform");
        var dev = new FakeGame(Path.Combine(env.Root, "bin-debug"), env.UserDataUpdates, "1.0.0", run.Game.UpdateSource);
        Directory.CreateDirectory(dev.InstallDirectory);
        using var devService = new UpdateService(dev, new FakeHandler(), Platform);
        Check(devService.CannotInstallReason?.Contains("installed release", StringComparison.Ordinal) == true, "a development build without the launcher file cannot self-update");
        var inside = new FakeGame(env.Install, Path.Combine(env.Install, "UserData"), "1.0.0", run.Game.UpdateSource);
        using var insideService = new UpdateService(inside, new FakeHandler(), Platform);
        Check(insideService.CannotInstallReason?.Contains("outside", StringComparison.Ordinal) == true, "preferences inside the install are refused");

        // RecompLauncher installs and updates the copies it manages: no start-up request, no badge, no install.
        var managedHandler = new FakeHandler();
        managedHandler.Add(run.Game.UpdateSource.FeedUri, Feed(Release("v1.3.0", Asset("game-1.3.0-windows-x64.zip", Sha(zip)))));
        using var managed = new UpdateService(new FakeGame(env.Install, Path.Combine(env.Root, "managed-prefs"), "1.0.0", run.Game.UpdateSource), managedHandler, Platform)
            { EnvironmentVariable = name => name == "RECOMPLAUNCHER" ? "1" : null };
        Check(managed.ManagedByRecompLauncher && managed.Preferences.CheckOnStart, "RECOMPLAUNCHER=1 marks the copy as managed");
        Check(await managed.QuietCheckAsync() is null && managedHandler.Requests.Count == 0, "a managed copy makes no start-up request");
        Check(managed.CannotInstallReason?.Contains("RecompLauncher", StringComparison.Ordinal) == true, "a managed copy never installs over itself");
        using var unmanaged = new UpdateService(new FakeGame(env.Install, Path.Combine(env.Root, "managed-prefs"), "1.0.0", run.Game.UpdateSource), managedHandler, Platform)
            { EnvironmentVariable = _ => null };
        Check(!unmanaged.ManagedByRecompLauncher && (await unmanaged.QuietCheckAsync())?.Latest is not null, "the same copy started on its own still checks");
    }

    /// <summary>0.31.0: a failed start-up check is kept, tried again at growing intervals, and repeated every 3 hours.</summary>
    private static async Task RetriesByItself(Env env, Run run)
    {
        var clock = new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var handler = new FakeHandler { Offline = true };
        handler.Add(run.Game.UpdateSource.FeedUri, run.Handler.Text(run.Game.UpdateSource.FeedUri));
        using var service = new UpdateService(new FakeGame(env.Install, Path.Combine(env.Root, "retry-prefs"), "1.0.0", run.Game.UpdateSource), handler, Platform)
            { Now = () => clock, EnvironmentVariable = _ => null };
        Check(service.QuietCheckDue && service.LastAutomaticCheck is null && service.AutomaticCheckLine()!.Contains("not checked by itself yet", StringComparison.Ordinal), "a check is due at start");
        foreach (var wait in new[] { 20, 120, 600, 3600, 3600 })
        {
            Check(await service.QuietCheckAsync() is null && service.LastAutomaticCheck is { Check: null, Error.Length: > 0 }, "a failed check is kept, not thrown");
            Check(service.AutomaticCheckLine()!.Contains("did not work: Could not reach the update server", StringComparison.Ordinal), "the Updates page can say why");
            clock = clock.AddSeconds(wait - 1);
            Check(!service.QuietCheckDue, $"not asked again before {wait} seconds");
            clock = clock.AddSeconds(1);
            Check(service.QuietCheckDue, $"asked again after {wait} seconds");
        }
        handler.Offline = false;
        Check((await service.QuietCheckAsync())?.Latest?.Version.ToString() == "1.3.0", "the retry finds the release once the network is there");
        Check(service.LastAutomaticCheck is { Error: null } && service.AutomaticCheckLine()!.Contains("found version 1.3.0", StringComparison.Ordinal), "and says what it found");
        clock = clock.AddHours(3).AddSeconds(-1);
        Check(!service.QuietCheckDue, "no more requests for 3 hours");
        clock = clock.AddSeconds(1);
        Check(service.QuietCheckDue, "an open launcher asks again after 3 hours");
        handler.Offline = true;
        await service.QuietCheckAsync();
        clock = clock.AddSeconds(20);
        Check(service.QuietCheckDue, "the short waits start over after a success");
        service.SetCheckOnStart(false);
        Check(!service.QuietCheckDue && service.AutomaticCheckLine() is null, "nothing is due after opting out");
    }

    // ---------- file feed (shell tests use this) ----------

    /// <summary>0.9.0: the Check button works before the first release and says so, instead of reporting an error.</summary>
    private static async Task NoReleasesYet(string root)
    {
        var env = Scenario(root, "no-releases");
        var source = new UpdateSource("owner", "repo", new Dictionary<string, string> { [Platform] = "game-{version}-windows-x64.zip" }, "Game.exe");
        var missing = new FakeHandler();
        using (var service = new UpdateService(new FakeGame(env.Install, env.UserDataUpdates, "1.0.0", source), missing, Platform))
        {
            var check = await service.CheckAsync();
            Check(check.Latest is null && check.PublishedReleases == 0 && !check.IsNewer && missing.Requests.Count == 1, "a repository without a release list counts as no releases (GitHub 404)");
        }
        var empty = new FakeHandler();
        empty.Add(source.FeedUri, "[]");
        using (var service = new UpdateService(new FakeGame(env.Install, env.UserDataUpdates, "1.0.0", source), empty, Platform))
            Check((await service.CheckAsync()).PublishedReleases == 0, "an empty release list is no releases");
        var other = new FakeHandler();
        other.Add(source.FeedUri, Feed(Release("v1.1.0", Asset("game-1.1.0-linux-x64.zip", new string('a', 64), new Uri("https://github.com/owner/repo/x")))));
        var unpublished = new UpdateSource("owner", "repo", new Dictionary<string, string> { ["linux-x64"] = "game-{version}-linux-x64.zip" }, "Game.exe");
        using (var service = new UpdateService(new FakeGame(env.Install, env.UserDataUpdates, "1.0.0", unpublished), other, Platform))
        {
            var check = await service.CheckAsync();
            Check(!service.PlatformPublished && check.Latest is null && check.PublishedReleases == 1, "a platform without builds still checks and reports releases for other computers");
            Check(await service.QuietCheckAsync() is null && other.Requests.Count == 1, "the start-up check stays off where this platform has no builds");
        }
        var broken = new FakeHandler { Offline = true };
        using (var service = new UpdateService(new FakeGame(env.Install, env.UserDataUpdates, "1.0.0", source), broken, Platform))
            await Refused(() => service.CheckAsync(), "offline is still an error, not \"no releases\"");
    }

    /// <summary>0.28.0: Android checks and announces like the others; the browser downloads the .apk.</summary>
    private static async Task AndroidOpensTheBrowser(string root)
    {
        const string Phone = "android-arm64";
        var env = Scenario(root, "android");
        var source = new UpdateSource("owner", "repo", new Dictionary<string, string> { [Platform] = "game-{version}-windows-x64.zip", [Phone] = "game-{version}-android-arm64.apk" }, "Game.exe");
        foreach (var (platform, pattern) in new[] { (Phone, "game-{version}.zip"), (Platform, "game-{version}.apk") })
            try { _ = new UpdateSource("owner", "repo", new Dictionary<string, string> { [platform] = pattern }, "Game.exe"); throw new Exception("FAIL: " + pattern + " for " + platform); } catch (ArgumentException) { checks++; }
        var handler = new FakeHandler();
        handler.Add(source.FeedUri, Feed(Release("v1.3.0", Asset("game-1.3.0-windows-x64.zip", new string('a', 64))),
            Release("v1.2.0", Asset("game-1.2.0-android-arm64.apk", new string('b', 64)), Asset("game-1.2.0-android-arm64.apk.sha256", null))));
        using (var service = new UpdateService(new FakeGame(env.Install, env.UserDataUpdates, "1.0.0", source), handler, Phone))
        {
            var quiet = await service.QuietCheckAsync();
            Check(service.OpensInBrowser && quiet?.Latest is { Version: { Minor: 2 } } && quiet.Latest.Notes.Contains("Fixes", StringComparison.Ordinal), "Android announces the newest release that has an .apk, with its notes");
            Check(service.DownloadAddress(quiet!.Latest!).AbsoluteUri.EndsWith("/game-1.2.0-android-arm64.apk", StringComparison.Ordinal)
                && service.ReleasePage(quiet.Latest).AbsoluteUri == "https://github.com/owner/repo/releases/tag/v1.2.0" && service.ReleasePage(null) == source.ReleasesPage, "the browser gets the .apk or the release page");
            await Refused(() => service.DownloadAndInstallAsync(quiet.Latest!), "nothing is unpacked beside an Android app");
            try { service.DownloadAddress(quiet.Latest! with { Package = quiet.Latest!.Package with { Url = new Uri("https://example.com/x.apk") } }); throw new Exception("FAIL: address elsewhere"); } catch (UpdateException) { checks++; }
        }
        using (var same = new UpdateService(new FakeGame(env.Install, env.UserDataUpdates, "1.2.0", source), handler, Phone))
            Check(await same.QuietCheckAsync() is null && !(await same.CheckAsync()).IsNewer, "the version already installed is not offered again");
        using (var unknown = new UpdateService(new FakeGame(env.Install, env.UserDataUpdates, "", source), handler, Phone))
            Check(unknown.CurrentVersion is null && await unknown.QuietCheckAsync() is null, "an app that cannot tell its version announces nothing at start");
        using (var shown = new UpdateService(new VersionedGame(env.Install, env.UserDataUpdates, source), handler, Phone))
            Check(shown.CurrentVersion?.ToString() == "1.2.0", "the version the game shows stands in for a missing one");
        try
        {
            UpdateEnvironment.InstalledVersion = "1.4.2";
            Check(UpdateEnvironment.EntryAssemblyVersion() == "1.4.2", "the installed app's version is the default on Android");
        }
        finally { UpdateEnvironment.InstalledVersion = null; }
    }

    private sealed class VersionedGame(string install, string data, UpdateSource source) : IUpdatableGame, Companion.Launcher.Core.IGameVersion
    {
        public UpdateSource UpdateSource => source;
        public string UpdateDataDirectory => data;
        public string? CurrentVersion => null;
        public string InstallDirectory => install;
        public string DisplayVersion => "1.2.0";
    }

    private static async Task FileFeedOverride(string root)
    {
        var env = Scenario(root, "file-feed");
        var zip = Zip(Path.Combine(env.Root, "pkg.zip"), "game-1.2.0", ("Game.exe", "new launcher"));
        var feedPath = Path.Combine(env.Root, "feed.json");
        File.WriteAllText(feedPath, Feed(Release("v1.2.0", Asset("game-1.2.0-windows-x64.zip", Sha(zip), new Uri(zip)))));
        var source = new UpdateSource("owner", "repo", new Dictionary<string, string> { [Platform] = "game-{version}-windows-x64.zip" }, "Game.exe") { FeedOverride = new Uri(feedPath) };
        using var service = new UpdateService(new FakeGame(env.Install, env.UserDataUpdates, "1.0.0", source), null, Platform) { InstallOptions = new() { ShortcutDirectories = Array.Empty<string>() } };
        var check = await service.CheckAsync();
        var result = await service.DownloadAndInstallAsync(check.Latest!);
        Check(File.ReadAllText(Path.Combine(result.NewDirectory, "Game.exe")) == "new launcher", "file: test feed installs without any network");
        using var production = new UpdateClient(new UpdateSource("owner", "repo", source.AssetPatterns, "Game.exe"));
        try { production.RequireAllowed(new Uri(feedPath)); throw new Exception("FAIL: file URL in production"); } catch (UpdateException) { checks++; }
        try { production.RequireAllowed(new Uri("http://127.0.0.1:8080/feed")); throw new Exception("FAIL: loopback in production"); } catch (UpdateException) { checks++; }
        production.RequireAllowed(new Uri("https://objects.githubusercontent.com/x"));
        checks++;
    }

    // ---------- helpers ----------

    private sealed record Env(string Root, string Games, string Install, string UserData, string UserDataUpdates);

    private static Env Scenario(string root, string name)
    {
        var scenario = Path.Combine(root, name);
        var games = Path.Combine(scenario, "Games", "My Game");
        var install = Path.Combine(games, "v1.0.0");
        var data = Path.Combine(scenario, "UserData");
        Directory.CreateDirectory(Path.Combine(install, "screenshots", "b"));
        File.WriteAllText(Path.Combine(install, "Game.exe"), "old launcher");
        File.WriteAllText(Path.Combine(install, "portable.ini"), "player's portable settings");
        File.WriteAllText(Path.Combine(install, "screenshots", "one.png"), "1");
        File.WriteAllText(Path.Combine(install, "screenshots", "b", "two.png"), "2");
        Directory.CreateDirectory(Path.Combine(data, "my-game", "original", "original", "unseeded"));
        File.WriteAllText(Path.Combine(data, "my-game", "original", "original", "unseeded", "settings.json"), "{\"volume\":42}");
        Directory.CreateDirectory(Path.Combine(data, "my-game", "saves"));
        File.WriteAllBytes(Path.Combine(data, "my-game", "saves", "slot1.sav"), RandomNumberGenerator.GetBytes(4096));
        return new(scenario, games, install, data, Path.Combine(data, "my-game"));
    }

    private sealed record Run(UpdateService Service, UpdateRelease Release, FakeHandler Handler, FakeGame Game);

    private static Run Install(Env env, string zip, string? digest, string? sidecar = null, Uri? assetUrl = null, Uri? redirectTo = null,
        long? maxBytes = null, long? declaredSize = null, string current = "1.0.0", Action<string>? step = null,
        Action<UpdateMigrationContext>? migrate = null, IReadOnlyList<string>? shortcutDirectories = null, string version = "1.2.0", bool carryPlayerFiles = true,
        IReadOnlyList<string>? linkedFolders = null, Func<string, string, bool>? link = null)
    {
        var source = new UpdateSource("owner", "repo", new Dictionary<string, string> { [Platform] = "game-{version}-windows-x64.zip" }, "Game.exe")
        { MaxDownloadBytes = maxBytes ?? (64L << 20) };
        var name = $"game-{version}-windows-x64.zip";
        var url = assetUrl ?? new Uri($"https://github.com/owner/repo/releases/download/v{version}/" + name);
        var assets = new List<object> { Asset(name, digest, url, declaredSize ?? new FileInfo(zip).Length) };
        var sidecarUrl = new Uri(url + ".sha256");
        if (sidecar is not null) assets.Add(Asset(name + ".sha256", null, sidecarUrl, sidecar.Length));
        var handler = new FakeHandler();
        handler.Add(source.FeedUri, Feed(Release("v" + version, assets.ToArray())));
        if (redirectTo is not null) handler.Redirect(url, redirectTo, File.ReadAllBytes(zip));
        else handler.Add(url, File.ReadAllBytes(zip));
        if (sidecar is not null) handler.Add(sidecarUrl, sidecar);
        var game = new FakeGame(env.Install, env.UserDataUpdates, current, source) { Migrate = migrate, CarryPlayerFiles = carryPlayerFiles, LinkedFolders = linkedFolders ?? Array.Empty<string>() };
        var service = new UpdateService(game, handler, Platform) { InstallOptions = new() { Step = step, Link = link, ShortcutDirectories = shortcutDirectories ?? Array.Empty<string>() } };
        var release = UpdateFeed.PickLatest(handler.Text(source.FeedUri), source, Platform) ?? throw new Exception("FAIL: fixture release");
        return new(service, release, handler, game);
    }

    internal sealed class FakeGame(string install, string data, string version, UpdateSource source) : IUpdatableGame
    {
        public Action<UpdateMigrationContext>? Migrate { get; init; }
        public bool CarryPlayerFiles { get; init; } = true;
        public IReadOnlyList<string> LinkedFolders { get; init; } = Array.Empty<string>();
        public UpdateSource UpdateSource => source;
        public string UpdateDataDirectory => data;
        public string? CurrentVersion => version;
        public string InstallDirectory => install;
        public void MigrateInstall(UpdateMigrationContext context) => Migrate?.Invoke(context);
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }

    /// <summary>Serves canned responses by URL and records every request. Unknown URLs are 404.</summary>
    internal sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (byte[] Body, Uri? FinalUrl)> responses = new(StringComparer.Ordinal);
        public List<Uri> Requests { get; } = new();
        public bool Offline { get; set; }
        public void Add(Uri url, string text) => Add(url, Encoding.UTF8.GetBytes(text));
        public void Add(Uri url, byte[] body) => responses[url.AbsoluteUri] = (body, null);
        public void Redirect(Uri url, Uri final, byte[] body) => responses[url.AbsoluteUri] = (body, final);
        public string Text(Uri url) => Encoding.UTF8.GetString(responses[url.AbsoluteUri].Body);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            if (Offline) throw new HttpRequestException("offline (fake)");
            if (!responses.TryGetValue(request.RequestUri!.AbsoluteUri, out var response))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            if (response.FinalUrl is not null) request.RequestUri = response.FinalUrl;   // what HttpClientHandler does after a redirect
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(response.Body), RequestMessage = request });
        }
    }

    private static string Feed(params object[] releases) => JsonSerializer.Serialize(releases);

    private static object Release(string tag, params object[] assets) => Release(tag, false, false, assets);

    private static object Release(string tag, bool draft = false, bool prerelease = false, params object[] assets) => new Dictionary<string, object?>
    {
        ["tag_name"] = tag, ["name"] = "Release " + tag, ["draft"] = draft, ["prerelease"] = prerelease,
        ["body"] = "## What's new\n* Fixes for " + tag, ["html_url"] = "https://github.com/owner/repo/releases/tag/" + tag, ["assets"] = assets
    };

    private static object Asset(string name, string? sha256, Uri? url = null, long size = 100) => new Dictionary<string, object?>
    {
        ["name"] = name, ["size"] = size,
        ["browser_download_url"] = (url ?? new Uri("https://github.com/owner/repo/releases/download/x/" + name)).AbsoluteUri,
        ["digest"] = sha256 is null ? null : "sha256:" + sha256
    };

    private static string Zip(string path, string? top, params (string Name, string Text)[] files)
    {
        if (File.Exists(path)) File.Delete(path);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var (name, text) in files)
            {
                var entry = archive.CreateEntry(top is null ? name : top + "/" + name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        return path;
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static Dictionary<string, string> Snapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(".zip", StringComparison.Ordinal))
            .ToDictionary(path => Path.GetRelativePath(root, path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));

    private static bool SameTree(Dictionary<string, string> before, Dictionary<string, string> after) =>
        before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var hash) && hash == pair.Value);
}
