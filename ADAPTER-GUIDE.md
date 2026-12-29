# Add a game once, reuse the shared launcher

Run `scripts/new_game.py` after `scripts/build.ps1`. The generated app consumes the
appropriate local packages with exact versions. The generated `nuget.config` points to this
folder's package feed; distribute the feed or configure a real package source on another
computer. Keep its `packages.lock.json` and use `dotnet restore --locked-mode` in CI.
The feed config also allows nuget.org for Microsoft framework packs if a newer installed
SDK needs the .NET 8 references. Source mapping keeps Companion packages on the local feed.

## 1. Identity and branding

Choose a stable lowercase ASCII game ID, title, profiles and edition IDs. IDs used for
folder names reject traversal, reserved devices and trailing dots. A seed's user-visible
phrase is separate from its canonical safe ID/hash. Never derive session identity from
a display title that can change or from a numeric option index.

Change `GameDefinition.Branding` to a `LauncherTheme` with hex colors. The shared shell
keeps the familiar Companion layout. Each game may declare its own supported sections.
Avoid exposing a graphics/audio/input option merely because another game had it.

Since 0.10.0 the Play page opens on a **stage**: the game's key art on the right at full strength, fading into
the background colour behind a title lockup. Give it the game's own look with these `LauncherTheme` init
properties (all optional, all paths to files shipped beside the launcher, never in source control):

```csharp
Branding = new LauncherTheme("#0B1316", "#16242A", "#F2B544", "#EEF2EE", "#93A7A6")
{
    HeroImage = Path.Combine(AppContext.BaseDirectory, "Assets", "keyart.jpg"),  // wide art, subject on the right
    Logo = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png"),         // replaces the title in type
    Kicker = "Super Nintendo · Recompiled",                                       // the small line above the title
    DisplayFont = Path.Combine(AppContext.BaseDirectory, "Assets", "title.ttf"),  // stage title, headings, sidebar name
    TitleColor = "#FFF1D6", RuleColor = "#F2B544"
}
```

- Without `HeroImage` the stage uses `BackgroundImage` (the faint page picture from 0.6.0) at full strength,
  and without either it draws a soft glow in the accent colour.
- The stage eases in once when the page opens. Windows skips it when animations are off;
  Avalonia hosts can set `CompanionView.ReduceMotion`.
- On screens under 680 high (phones held sideways) Avalonia hosts shrink the logo and leave out the kicker, rule and
  description, so the status line and Play are visible without scrolling (0.20.1).
- Pick a palette from the game's own materials (box, title screen, in-game menus) rather than the default
  violet: the default is deliberately plain so a game that sets nothing still looks finished.
- `samples/Companion.Demo` shows a full theme with synthetic art (`scripts/make_demo_keyart.py`).

## 2. Native settings

`ReadSettings` returns a dictionary of cloned `JsonElement`s and a revision string.
Defaults fill missing declared keys; unknown keys survive. `ValidateCustom` adds engine
constraints to shared type/range/choice validation.

Since 0.9.0 a change saves the moment the player makes it: there is no Apply step. Each change
goes through `LauncherController.Commit(id, value)`, which validates, calls `ApplySettings` with
the revision it read, and on a `SettingsConflictException` reloads and tries once more. If the
adapter refuses (it throws, or `ValidateCustom` objects), its message appears beside that option
and the control returns to the saved value. **Undo last change** (`Controller.Undo()`) takes back
saved changes one at a time, newest first. Presets save in one step (`CommitPreset`) and undo as
one step. Typed text and paths save when the player leaves the box or presses Enter.

Option kinds the shells render:

- `Boolean`: one on/off switch with "On"/"Off" beside it. A two-choice `Choice` whose labels
  are On/Off (or Enabled/Disabled, Yes/No) renders the same way (`IsOnOffChoice`) and saves
  its choice value, so existing settings files stay the same.
- `Path`: a text box plus a **Browse…** button. Declare a file with
  `OptionDefinition.FilePath(id, section, label, default, PathPicker.File("SNES ROMs", "sfc", "smc"))`
  or a folder with `OptionDefinition.FolderPath(...)`. Typed paths still work; the value is a
  JSON string, like `Text`, so changing `Text` to `Path` does not change what is saved. Check that
  the path exists in `ValidateCustom` or `CheckReady` if the game needs it.
- `Key` (0.12.0): a keyboard key or hotkey the player sets by pressing it. Declare one with
  `OptionDefinition.KeyBinding(id, section, label, "Right Shift")` for a single key (a player's
  controls) or `KeyBinding(id, section, label, "Shift+F1", chords: true)` for a hotkey that may
  hold Ctrl, Shift or Alt. The player clicks the key (or presses South on a controller), the box
  reads "Press a key…", and the next key or chord is saved. Escape cancels. Every other key binds,
  Backspace and Delete included, because games use them (snesrecomp rewinds on Backspace). When the
  box is not listening, Delete or Backspace clears it to `None`.
  - The value is the SDL key name, which `SDL_GetKeyFromName` reads: `X`, `Right Shift`, `Return`,
    `Keypad 4`, `F1`. Chords use `Ctrl+`, `Shift+` and `Alt+` prefixes, the form snesrecomp's
    `[KeyMap]` reads. `None` means unbound.
  - Players see readable names: `Enter`, `Numpad 4`, `Page Up`.
  - Two `Key` options on the same page bound to the same key are both flagged ("Also used by
    Jump."). Nothing is refused, because some games mean it.
  - `KeyNames.Normalize`, `Display`, `Same`, `SplitList` and `JoinList` help an adapter read and
    write files. A comma list such as snesrecomp's `Load = Shift+F1,...,Shift+F10` is one `Key`
    option per slot, split on read and joined on write. `JoinList` refuses the comma key, which such a list cannot
    hold; let its message reach the shell.
  - Values read from a game file in another spelling (`Ctrl+r`) are valid as they are. The
    shells save the canonical spelling (`Ctrl+R`) only when the player changes a key.
- `Integer`: set `Step` when the game takes only every so many numbers (25, 50, 75, ...), so that one press of an arrow or
  of the D-pad gives the next one it takes. Typed numbers are not rounded; refuse a wrong one in `ValidateCustom`.
- `Choice`, `Text` as before.

The draft API (`SetOption`, `Apply`, `Reload`, `HasChanges`) is still there for code that
uses it.

Use `JsonGameAdapterBase` for brand-new launcher-owned JSON. For an existing engine's
INI/binary settings, implement `IGameAdapter` or override the read/apply methods together.
Compare the expected revision, merge known fields while preserving engine-owned fields,
and commit atomically. Do not write defaults over an unreadable owner file or create a
new settings path that abandons released preferences.

Existing INI files: `NativeFileStore` reads bytes plus a revision, and `IniDocument` edits
keys while keeping comments, order, unknown keys, BOM and newline style. Write the result
back through `NativeFileStore.Write(bytes, revision)`, which is atomic and refuses a stale
revision. Controller bindings are not options: implement `IControllerAwareGame` (section 6).

## 2a. Settings that do not go together (optional, 0.19.0)

Implement `IOptionAvailability` when one setting rules out another, or a choice needs a file the player may not have:

```csharp
public OptionAvailability CheckOptions(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values)
{
    var answer = new OptionAvailability();
    if (values["language"].GetString() != "en") answer.Disable("mods.script-fixes", "These fixes are for the English script only.");
    if (!File.Exists(ScriptPatch)) answer.DisableChoice("mods.script", "definitive", "needs its .ips file");
    return answer;
}
```

- `Disable` greys out the whole option and shows the reason under it: write a full sentence.
- `DisableChoice` keeps the choice in its list as "Label (reason)": write a few words, without a full stop.
- `Note(optionId, text)` shows a line under an option that stays usable, for a partial conflict: "Portraits is set to GBA,
  so the menus show the GBA faces." A greyed-out option shows its reason instead.
- An On/Off choice is a switch. It is greyed out when the side it would go to is ruled out.
- `values` holds every option's current value. Do not change anything here: return what is ruled out now.
- The launcher asks when a settings page opens and once after each change, so a quick look at the disk is fine.
- **The game still decides what happens.** The stored values are kept, so a ruled-out option can still be on. Ignore it in
  `BuildLaunchPlan` (or in the game), and never refuse it in `ValidateCustom`, or the player could not change anything.
- Don't rule out an option that `Readiness.Choose` asks for: the Play page offers it regardless.

## 3. Launch and setup

`CheckReady` returns a `Readiness`. When the game still needs something from the player (the game folder, the
ROM), name those options in `Readiness.Choose` (0.10.0), in order:

```csharp
return File.Exists(rom) ? new(true, "Ready to play.")
    : new(false, "Choose your ROM to begin.") { Choose = ["files.rom"] };
```

The Play page then offers each one right there: its main button becomes "Choose your ROM…" for the first path option,
and every named option gets a row with **Browse…** (a path) or a way to its page (anything else). Play enables
once `CheckReady` says ready.

`CheckReady` checks the chosen profile's executable and validated content. `BuildLaunchPlan`
returns an absolute executable, absolute working directory, argument list and optional
environment. Each argument is a separate string:

```csharp
return new LaunchPlan(exe, installRoot,
    new[] { "--assets", assetPack, "--session-dir", existingSaveSession });
```

Do not concatenate a shell command. Define only flags the actual engine implements.
`CanResume` requires a tested quick-save path; never pass a resume flag by assumption.

Set `HasSetup` and implement `SetupAsync` only for a real setup flow. Validate the user's
input, prepare a fresh staging directory, run adapter-owned tools with `SetupProcessRunner`,
validate all generated data, then commit. On cancellation/failure leave existing content
unchanged. Progress uses `OperationProgress(detail, fraction)` with fraction 0-1 or null.
This toolkit contains no generic ROM extractor, patch compiler or downloaded game content.

Never rely on the current directory: a launcher started from a shortcut, a file manager, another
launcher or a terminal elsewhere gets an arbitrary one. Use these helpers:

- `LauncherPaths.ResolveUserPath(text)` for any path the player types or pastes, or a setting stores.
  It strips quotes and resolves relative paths against the launcher folder.
- `LauncherPaths.RequireExecutable("tool", "install hint")` to give `SetupProcessRunner` an absolute
  tool path. It never searches the current directory.
- `ScriptLaunch.PowerShell(script)` and `ScriptLaunch.Python(script)` for helper scripts. They give
  Windows PowerShell 5.1 with no profile and its own module path, and Python in UTF-8 mode.

### Long checks (optional, 0.21.1)

`CheckReady` runs on the window's thread and must be quick. If a file needs a long check, such as hashing a disc,
implement `IBackgroundCheck`:

- `PendingCheck` names the check these settings still need (the file's path, size and time), or returns null. It is
  asked often, so use `FileHashCache.Find`, which only looks the result up.
- `RunCheckAsync` does it and remembers the result (`FileHashCache.GetAsync`). Report `OperationProgress` as it goes.
- Pass `kinds: FileHashKinds.Sha1` (or the ones you compare) to `Find`, `GetAsync` and `FileHasher.ComputeAsync`. The default
  computes all three hashes, which takes longer on a disc. Hashes that were not asked for are empty.
- `CheckReady` never does the check itself. While it is pending it returns not ready.

For disc games, `DiscImage.Open` and `PlayStationDisc.Read` throw `DiscImageException` with a message for the player.

## 4. RetroAchievements (optional)

The game's runtime embeds rcheevos and awards achievements. The launcher signs in, stores
the token where the runtime reads it, shows the set and unlocks, and carries the on/off
option. Declare a Boolean option in a section named `RetroAchievements` (it moves to its
own page) and implement:

```csharp
using Companion.Launcher.RetroAchievements;

public sealed class GameAdapter : JsonGameAdapterBase, IRetroAchievementsGame
{
    public string RaClientName => "MyGameCompanion";              // User-Agent product token
    public IRaCredentialStore CredentialStore(ProfileDescriptor profile) =>
        new TokenFileStore(Path.Combine(InstallRoot, "retroachievements.token")); // what snesrecomp reads
    public RaGameReference? GameFor(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
        IsOriginalRom(profile) ? new("My Game", Hash: RomIdentity.Compute(RomPath(profile)).Md5) : null;
    public string? BlockedReason(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
        CheatsOn(values) ? "Unlocks are paused while cheats are on." : null;
}
```

- `GameFor` returns null when the content has no set (a randomizer seed, translation or
  mod pack). Give `GameId` when you know it, otherwise the ROM hash RetroAchievements lists.
- `HardcoreSupported` stays false unless the runtime really enforces Hardcore rules
  (no save states, cheats, slowdown or rewind). The page then says Casual only.
- The password is passed straight through and cleared from the box. Only `user` and
  `token` reach `IRaCredentialStore.Save`.
- `RaHttpHandler` and `RaEndpoint` are test hooks. Tests use an in-process fake; nothing in
  the build contacts retroachievements.org.

Adapters written for 0.1–0.3 that declare `HasAchievements` and read Companion Achievements
JSON still compile, but the shells no longer show that page for new games.

## 4a. Music packs (optional)

The game's runtime plays MSU-1 tracks; the launcher imports a pack into the folder it reads.
Implement `IMusicPackGame` (package `Companion.Launcher.Music`) and the Music page appears:

```csharp
public IReadOnlyList<MusicTrack> Tracks { get; } = new MusicTrack[] { new(1, "Title theme", "Title screen"), /* ... */ };
public string MusicDirectory(ProfileDescriptor profile) => Path.Combine(DataRoot, "msu");  // replaced whole on import
public string TrackFileName(int number) => $"mygame-{number}.pcm";                         // what the runtime opens
public IReadOnlyList<KnownMusicPack> KnownPacks { get; } = new[] { new KnownMusicPack("id", "Pack", "Author", new Uri("https://..."), Size: 123, Sha256: "...") };
```

- Declare "Use original music" (or anything else the runtime reads) as an option in a section named
  `Music`; it moves to the Music page.
- Track numbers come from the file names; the player never renames anything. A missing track should
  fall back to the original music in the runtime, and the page says so.
- The catalog button only opens the pack's page in the browser. Pin each pack's size and SHA-256 so
  an import can say which pack it was. Never ship pack audio.

## 4a-ii. Jukebox: the game's own music, live (optional, 0.13.0)

The launcher plays the game's own soundtrack, rendered by the game from the player's own files as it plays.
Nothing is cached on disk or shipped. Implement `IJukeboxGame` (package `Companion.Launcher.Music`) and a
**Jukebox** page appears in both shells. It has a track list, Play/Stop, Previous/Next, Play one / In order /
Repeat / Shuffle, a volume slider, and a "Now playing" card with the time and a live loudness meter. Mode and
volume are remembered (`LauncherPreferences`).

```csharp
public IReadOnlyList<MusicTrack> JukeboxTracks => MusicTracks.All;          // numbers are what `play` takes
public ProcessStartInfo? JukeboxProcess(ProfileDescriptor profile) =>
    RomPath(profile) is { } rom
        ? new ProcessStartInfo(GameExe) { ArgumentList = { "--jukebox", "--rom", rom, "--data-dir", DataRoot } }
        : null;                                                              // null: the page says why
public string? JukeboxUnavailableReason(ProfileDescriptor profile) => "Choose your ROM on the Play page first.";
// Optional: JukeboxSampleRate (32000), JukeboxChannels (2), JukeboxLoops (2 before In order moves on).
```

The game's side of the protocol (the kit redirects all three standard streams):

- **Commands on standard input,** one per line: `rate <hz>`, then `play <track>`. `quit` or end of input ends
  the process. Each track is a new process, so no old music is ever left in the pipe.
- **Standard output:** raw signed 16-bit little-endian PCM, interleaved, at that rate. Render ahead freely: the
  kit reads only while less than about 150 ms is queued, so the full pipe paces the game at real time.
- **Standard error:** JSON event lines. `{"loop":16,"n":1}` is sent each time the track loops; after
  `JukeboxLoops` loops, In order and Shuffle fade the track out over 2 s and move on. `{"ended":16}` means a track
  with no loop has finished; then exit with 0.
- **A refusal:** exit with code 2, and make the last line on standard error a reason a player can read ("This is
  not the USA ROM."). The page shows it.

The music plays through SDL3 (`Sdl3PcmStreamOutput`, a second stream beside the interface sounds, so a click never
cuts it). SDL3 is found next to the game's executable, as for controllers. Music keeps playing while the player
browses other pages; Play (the game) and closing the launcher stop it. Hosts and tests can pass their own output with
`UseMusicOutput(IPcmStreamOutput)` on either shell.

## 4b. Languages (optional)

Declare the language as a Choice option in a section named `Language` (it moves to the Language page
and is applied like any setting), and implement `ILanguageGame` (package `Companion.Launcher.Languages`):

```csharp
public string LanguageOptionId => "language";
public IReadOnlyList<LanguageInfo> Languages(ProfileDescriptor profile) => /* code, name, ready?, detail, credit, keeps achievements? */;
public string? PatchDirectory(ProfileDescriptor profile) => Path.Combine(InstallRoot, "languages"); // null: no patches
public LanguagePatchMatch IdentifyPatch(ProfileDescriptor profile, string path) => /* by hash; throw InvalidDataException otherwise */;
```

`LanguagePatches.Add` asks the game to identify a patch before copying it into `PatchDirectory`, so
only patches the game will use are kept. The game applies them itself; the launcher never patches a ROM.

## 4c. The launcher's own language (optional, 0.22.0)

Section 4b is about the language the game is played in. This is about the launcher: its texts are translated in the kit
(`src/Companion.Launcher.Core/Languages`), and the player picks a language in the sidebar. Your option names, help and
messages are yours to translate. Ship one file per language:

```json
{ "language": "pt-BR", "name": "Português (Brasil)", "texts": { "Integer scaling": "Escala inteira", "Display": "Imagem" } }
```

The key is the English text exactly as your definition has it. A missing or empty text is shown in English. Texts the kit has
already (On, Off, Music, Language…) need no line; give one to use another word.

```csharp
new GameDefinition(...) { Languages = UiLanguage.Folder(Path.Combine(AppContext.BaseDirectory, "languages")) }
// Android, where files are assets:  Languages = new[] { UiLanguage.Read(Assets.Open("languages/pt-BR.json")) }
```

- **Write the file with the launcher itself:** `Your.Companion.exe --language-template pt-BR languages/pt-BR.json`. It lists your
  options, sections, choices, profiles, presets, tools, credits and controller actions. Run it again after adding options: it
  keeps the translations and adds what is new. Desktop projects on the Avalonia shell call `LanguageTemplate` in `Program.cs`
  (see `samples/Companion.Desktop`).
- **Texts made in code** (what `CheckReady` says, why an option is unavailable, track titles) are looked up in your file too.
  Implement `IGameTexts` so that the template lists them. For a text with values in it, use `UiText.TrF($"Disc {number} is missing.")`;
  its key is `Disc {0} is missing.`
- **Values, ids and section names in code stay English.** Only what is shown is translated, so settings files do not change.
- The launcher starts in the system's language only when your game has a file for it. Otherwise it starts in English and the player can choose.
- Translations are longer than English. Look at every page once in each language.

## 5. Manual & extras (optional)

Override `ReadLibrary` to give players the documents that shipped with the game: the manual,
a reference card, box art. Each `LibraryDocument` is an id, title, description and an ordered
list of page image paths (PNG or JPEG). Return none and the page does not appear.

```csharp
public override IReadOnlyList<LibraryDocument> ReadLibrary(ProfileDescriptor profile) =>
[
    new("manual", "Game manual", "Scanned from the boxed release", manualPages),
    new("reference", "Reference card", "Keyboard controls", cardPages)
];
```

Pages that do not exist are skipped, and a document with no page on disk is not listed. Ship
only documents you have the right to redistribute; the toolkit never fetches them.

## 5a. Credits (optional, 0.18.0)

Implement `IGameCredits` when the game is other people's work, as a ROM hack or translation is. The launcher then has
a Credits page.

```csharp
public GameCredits Credits { get; } = new(
    "This game is the Example team's work. This port is unofficial.",
    [new("Their website", new Uri("https://example.org/"))],
    [
        CreditGroup.Of("Maps", "First", "Second") with { Note = "Based on the work of Somebody:" },
        CreditGroup.WithRoles("Special thanks", ("Third", "Map editor")),
    ],
    "Thank you.");
```

Keep the team's own spelling and order. Links must be https or http and open in the player's browser. An empty group
or a bad link shows an error on the page, so open it once.

## 6. Updates (optional)

Implement `IUpdatableGame` on the same adapter class to get the Updates page in both shells.
Games that do not implement it are unchanged. Stamp the launcher with its release version
(`<Version>1.4.0</Version>` in the project, or override `CurrentVersion`).

```csharp
using Companion.Launcher.Updates;

public sealed class GameAdapter : JsonGameAdapterBase, IUpdatableGame
{
    public UpdateSource UpdateSource { get; } = new("my-org", "my-game-releases",
        new Dictionary<string, string>
        {
            ["windows-x64"] = "my-game-{version}-windows-x64.zip",
            ["linux-x64"] = "my-game-{version}-linux-x64.zip",
        },
        launcherPath: "my-game.Companion.exe")
    {
        // Test hook only: a releases JSON at a file:, loopback or other HTTPS URL.
        FeedOverride = Environment.GetEnvironmentVariable("MY_GAME_UPDATE_FEED") is { Length: > 0 } feed ? new Uri(feed) : null,
    };

    // Outside the install folder: update preferences (opt-out, skipped version) live here.
    public string UpdateDataDirectory => Path.Combine(DataRoot, Definition.Id);

    // Every install-local file the old package did not ship (a diagnostics folder, keybinds, screenshots)
    // is carried automatically since 0.13.0. The hook is only for files the package ships and the player
    // edits, or files that need rewriting. Data in the user data root needs nothing.
    public void MigrateInstall(UpdateMigrationContext context)
    {
        context.CarryFile("portable.ini", replacePackaged: true);
    }
}
```

Publish each release as a GitHub release tagged with a semantic version (`v1.4.0`), with one zip
per platform named by the pattern. GitHub's asset `digest` is used when present; otherwise also
upload `<zip>.sha256` (`sha256sum` format). A release with neither is refused. The zip may contain
one top folder (it is stripped) and must contain `launcherPath`. Set `IncludePrereleases` to offer
pre-releases. Ship releases inside a per-game folder (for example `Games/My Game/v1.4.0/`) because
the next version is created beside the running one; `companion-current.json` in that folder names
the current version for stubs or scripts. The hook may only read the old install and write the new
one; throwing from it rolls the update back. Never put saves or settings in a place the hook must
move: keep them in the user data root, which every version shares.

**What follows the player (0.13.0).** Before the hook runs, every file of the old install that its package did
not ship is carried, whatever it is called. The package list is `.companion-package.json`, which the updater
writes into every folder it installs. A folder the player unzipped by hand has no list; there, program files
(`.exe`, `.dll`, `.pdb`, `.so`, `.dylib`, `*.deps.json`, `*.runtimeconfig.json`) count as the old version's and
stay behind. A file the new package ships is never replaced unless the hook asks (`replacePackaged: true`). A game
that keeps large throwaway files in its install folder can set `CarryPlayerFiles => false` and carry by name.

**Large folders (0.26.0).** Files are copied, which takes time and space for a folder of tens of thousands. Name such
a folder and its files are hard-linked instead, in seconds and without extra space:

```csharp
public IReadOnlyList<string> LinkedFolders => new[] { "hd-pictures" };
```

Both versions then share each file. Deleting either version leaves the other complete, but a file changed in place
changes in both, so name only folders whose files are never edited: the game may delete them, or write a new file and
move it over the old one. Where the disk cannot link (exFAT), and for read-only files, the updater copies.
The updater that runs is the installed version's, so this helps from the update after the one that brings it.

**The new folder's name (0.13.0)** follows the current one (`UpdateInstaller.FolderNameFor`). A `v1.4.0` folder
becomes `v1.5.0`, `my-game-1.4.0-windows-x64` becomes `my-game-1.5.0-windows-x64`, and a name the player chose
gets the version added (`My Game Playtest` becomes `My Game Playtest v1.5.0`). Shortcuts into the old folder are
repointed on the player's Desktop and Start menu, the shared Desktop and Start menu where Windows allows it, and
taskbar pins.

**Android (0.28.0).** Name the .apk beside the zips:

```csharp
["android-arm64"] = "my-game-{version}-android-arm64.apk",   // or android-x64
```

The check, the start-up notice and the release notes are the same as on desktop. The player's browser downloads the .apk
and Android installs it over the app, so `launcherPath`, `MigrateInstall` and `LinkedFolders` do not apply. Three things to get right:

- The app needs `<uses-permission android:name="android.permission.INTERNET" />`.
- The version compared is the installed app's `ApplicationDisplayVersion`, which must be the release's version, such as
  `1.4.0`; `AndroidActivityLaunchService` reads it. `1.0` is not one. An app without a usable version announces nothing at start.
- Android installs over the old app only when both are signed with the same key and `ApplicationVersion` has risen.

The updater that runs is the installed version's: players get this from the release after the one that brings it.

Shells construct `UpdateService` automatically. Tests or integrations can pass their own
(`new LauncherForm(controller, service)` / `new CompanionView(controller, launches, service)`),
for example with a fake `HttpMessageHandler` or `InstallOptions` for shortcut folders.

Every page shows the launcher version at the foot of the sidebar with a **Check for updates**
button, and the Updates page is there for every game that implements `IUpdatableGame`, before
its first release too. A check then says "You have the latest version (x.y.z)", "No releases
published yet" (`UpdateCheck.PublishedReleases == 0`, also when GitHub answers 404), or that no
release for this computer exists yet. `UpdateService.PlatformPublished` (the source names an asset for this computer) now only decides whether
the launcher checks by itself: at start, again after a failure (20 seconds, 2 and 10 minutes, then hourly), and every 3 hours
while it stays open and no game runs (0.31.0). A shell of your own asks `QuietCheckDue` and then calls `QuietCheckAsync`.

A copy that RecompLauncher installed is updated by RecompLauncher. The updater detects it from
`RECOMPLAUNCHER=1` or a `recompdata` folder in the install (`UpdateService.ManagedByRecompLauncher`).
In such a copy it makes no start-up request and never installs. The Updates page shows
"RecompLauncher keeps this copy up to date" instead of its check and install controls.

## 6a. RecompLauncher (optional)

RecompLauncher installs a game from the GitHub releases named in the game's `recomplauncher.json`.
Its `prepare` step runs the launcher without a window to build the game from the player's files.
Implement `IRecompLauncherGame` on the adapter and the Windows shell's `CompanionApplication.Run`
handles that step, and Big Picture straight-to-game (below). Avalonia hosts call `RecompLauncherPrepare.Run` and
`DirectPlay.Run` themselves before starting the app; the generated `Program.cs` already does.

```csharp
public bool IsPrepared() => File.Exists(builtMarker);              // cheap; runs after every release
public void ValidateInput(string inputId, string path) { ... }      // throw InvalidDataException for a wrong file
public Task PrepareAsync(IReadOnlyDictionary<string, string> inputs, IProgress<OperationProgress> progress,
    CancellationToken cancellationToken) { ... }                    // build; leave old data on failure
```

The protocol, which games no longer write themselves:

- Inputs arrive as `--rom=PATH` (input `game`) or `--input=ID=PATH`.
- Progress is printed as UTF-8 lines `progress <0-1> <text>`.
- A wrong file prints `wrong-input <id> <reason>` and exits 2, so RecompLauncher asks for it again.
- A current build prints `progress 1 Already built`.
- Any other failure prints its reason last and exits 1.

`new_game.py` writes a `recomplauncher.json` and a starter `IRecompLauncherGame`, which keeps a
verified copy of the ROM. Pass `--repo OWNER/NAME` and `--dump NAME:SIZE:CRC32` per supported ROM,
or fill them in later.

**What the kit already does under RecompLauncher (0.11.0).** These follow RecompLauncher's developer guide
(`docs/DEVELOPERS.md` in `elripalda/RecompLauncher`, read December 2026); a game built on the kit gets them without code:

| RecompLauncher asks | The kit |
|---|---|
| Write only under `{install}` and `{data}`; use `RECOMPLAUNCHER_DATA` as the one data root | `CompanionDataPaths.DesktopRoot()` returns `RECOMPLAUNCHER_DATA` when RecompLauncher started the game. The first time, a player's existing folder from `%LOCALAPPDATA%\CompanionGames` (or the XDG / Application Support equivalent) is **copied** in, never moved |
| No self-update or update check when `RECOMPLAUNCHER=1` | The Updates page says RecompLauncher keeps the copy up to date and never checks or installs |
| Skip your own launcher window in Big Picture mode | With `RECOMPLAUNCHER_MODE=bigpicture` the launcher starts the game straight away and returns its exit code. It opens the window only when something must be chosen first. `--play` does the same anywhere; `--launcher` forces the window |
| Show the right button glyphs (`RECOMPLAUNCHER_PAD`) | The controller prompt footer uses it for a controller the catalogue does not recognise |
| Headless, idempotent `prepare` with `progress`/`wrong-input` lines | `RecompLauncherPrepare` (above) |

**The manifest.** The generated `recomplauncher.json` lists the saves at `{data}/<id>/…/saves`: never the
RetroAchievements token beside them, since RecompLauncher can upload saves to its cloud. It also sets
`exit_codes` and `folders.saves`. Check it before every release:

```
python scripts/check_recomplauncher.py recomplauncher.json
```

The checker follows the current rules. These are errors:
- `{local}`, `{documents}`, `{config}`, `{appdata}` or `{home}` in `saves`/`config`/`folders`/`start`/`prepare` (since 2026-12-02);
- `..` in a path;
- unknown top-level fields (RecompLauncher skips the whole file);
- placeholders, malformed dumps, and `{input:ID}` references to undeclared inputs.

It warns about the deprecated top-level `game` field, legacy `shared` Switch keys, a missing `$schema` and missing `saves`.

**The release files.** RecompLauncher installs straight from GitHub releases and never runs an installer.
Each system gets one portable archive, named for its system and CPU, with `recomplauncher.json` at the top beside the
program. Pack them with:

```
python scripts/package_recomplauncher.py --build out/win-x64 --manifest recomplauncher.json \
    --name MyGame --version 1.2.0 --system windows --arch x64 --output dist
```

That writes `dist/MyGame-v1.2.0-Windows-x64.zip` (Linux: `.tar.xz`; macOS: a `.zip` holding the `.app`) and checks
the result. It refuses to pack an installer, a `recompdata` folder, or any file with an extension the manifest asks
the player for (their ROM), so a test copy left in the build folder cannot ship. Check a file made elsewhere with
`check_recomplauncher.py --archive FILE`. For Linux, RecompLauncher also wants an AppImage of the same folder; it
unpacks it and runs `AppRun` with `APPIMAGE` unset, so put `recomplauncher.json` at the AppDir root too.

Left to each game, because they need the game itself:
- `inputs[].check` or `dumps` (Verified Copies);
- `settings`/`config` mirroring the game's own settings file;
- `mods`, `looks` and `system` requirements, copied only from the game's README.

## 6b. Interface sounds and controller navigation (0.11.0)

Every launcher can now be driven from the couch, with no adapter code:
- Any controller moves focus (D-pad or left stick, with a pause and then repeat when held), and South selects.
- East backs out to the sidebar, then home to Play.
- The shoulders change page, and Start plays.
- Choice rows change with left and right, like a console menu's `< VALUE >` rows.
- A prompt strip under the status line shows those buttons **as printed on the controller in hand**: ✕ ○ on a
  DualSense in their colours, B A on a Switch Pro, A B on an Xbox pad.
- The focused control wears a ring in the rule colour.
- On the Controller page the buttons are being tested, so only a long hold of East leaves it.
- SDL3 is loaded the same way as for the Controller page; without SDL3 the launcher simply has no controller navigation.
  On Android, controllers come from Android's own input instead (see 6c).
- In a narrow window (a phone) the sidebar is hidden, and East backs out to the page picker at the top instead.

Interface sounds play for moves, presses, page changes, Play and refusals. The built-in sounds are synthesized at run
time, so the kit ships no audio files. To use the game's own sounds, ship 16-bit PCM WAVs beside the launcher:

```csharp
Branding = new LauncherTheme(...)
{
    Sounds = new UiSoundFiles
    {
        Accept = Path.Combine(AppContext.BaseDirectory, "Assets", "ui-accept.wav"),
        Launch = Path.Combine(AppContext.BaseDirectory, "Assets", "ui-start.wav"),
        Move = UiSoundFiles.Silent,              // this moment makes no sound
    },                                           // moments left out use the built-in sound
    SoundVolume = 0.5,                           // 0 turns them off for this game
}
```

- Use only sounds the game's authors made or licensed for this; the kit's no-private-assets rule applies.
- The player turns sounds on or off in the sidebar. The choice is saved in `launcher-preferences.json` in the data root.
- Windows plays through the system sound API. The Avalonia shell plays through SDL3's audio where SDL3 is present,
  and is silent otherwise. Android plays through `AudioTrack` (see 6c).
- Automated runs stay silent: smoke renders, and anything with `COMPANION_LAUNCHER_SILENT=1` in the environment.

## 6c. Android: controllers and sounds (0.14.0)

The Android host has no SDL3, so `Companion.Launcher.Android` brings its own: `AndroidControllers` reads pads
through Android's input APIs, and `AndroidUiSoundOutput` plays the interface sounds through an `AudioTrack`. The
generator's Android template wires both. An existing activity adds five lines:

```csharp
AndroidControllers? controllers;
protected override void OnCreate(Android.OS.Bundle? state)
{
    controllers ??= new AndroidControllers(this);
    CompanionApp.ControllerBackendFactory = () => controllers.Backend;
    CompanionApp.SoundOutputFactory = () => new AndroidUiSoundOutput();
    // ...AdapterFactory and LaunchServiceFactory as before...
    base.OnCreate(state);
}
public override bool DispatchKeyEvent(Android.Views.KeyEvent? e) => controllers?.Handle(e) == true || base.DispatchKeyEvent(e);
public override bool DispatchGenericMotionEvent(Android.Views.MotionEvent? e) => controllers?.Handle(e) == true || base.DispatchGenericMotionEvent(e);
protected override void OnDestroy() { if (IsFinishing) { controllers?.Dispose(); controllers = null; } base.OnDestroy(); }
```

- **Controller events are consumed by the launcher.** The D-pad and B never reach Avalonia's keyboard focus or the
  system Back gesture twice; navigation comes from the same polling as on desktop, so it behaves identically.
  Touch, keyboards and the on-screen Back gesture are untouched.
- **Mapping** (`AndroidGamepad`, in `Companion.Launcher.Input`, testable anywhere): Android's A/B/X/Y are the
  bottom/right/left/top buttons; L2/R2 come from `LTRIGGER`/`RTRIGGER`, else `BRAKE`/`GAS`; the right stick from
  `Z`/`RZ`, else `RX`/`RY`; a hat-switch D-pad sets the D-pad buttons. Controllers get an SDL-shaped GUID from
  their USB IDs, so saved profiles match the ones made on desktop.
- **Back buttons (0.20.0):** Android has no key code for them; handhelds send `BUTTON_C` and `BUTTON_Z`, which are
  stored as `left-paddle-1` and `right-paddle-1`. The names are fixed to the key, not to a side: which one is on the
  left differs between models, and on some generic pads C and Z are ordinary front buttons. So the page calls them
  "C" and "Z", except on an AYN Odin 3 ("M1" left, "M2" right). Your runtime must read C as `left-paddle-1` and Z as
  `right-paddle-1` on every device. If it has no name for them, refuse them in your adapter
  (`SnesRecompGamepadMap.Supports` is false for both). Back buttons that a handheld sets to copy another button
  cannot be told apart from that button.
- **A quick tap is never lost:** each press reads as held for at least 80 ms, longer than the launcher's polling.
- **Rumble** works on pads with a motor (`VibratorManager` on Android 12+, the pad's `Vibrator` before).
- **The game itself is unaffected:** while it runs, the launcher reads every button as released.
- Another platform input (iOS, a console) can feed `FedControllerBackend` the same way.

## 6d. Android: picked files and saves (0.17.0)

Android's document picker hands over `content://` documents, which have no path a game can open. The Avalonia
shell now copies such a pick into an app-private import folder and uses the copy; desktop picks with a real path are
used as before. Nothing is needed from the adapter.

- **Path options (ROM and the like):** the copy keeps the original file name, sits in its own folder under
  `CompanionView.ImportDirectory`, and the setting stores the copy's path. A copy is built under a `.partial` name and
  is limited to 2 GB (4 GB for a folder), so a failed or cancelled copy never looks finished; the player gets a plain
  error and the setting is unchanged.
- **Music packs and translation patches** (folders too): copied, imported as usual, then the copy is deleted, since
  the game keeps its own.
- **Cleanup:** when the view opens, copies that no profile's settings point at are deleted. A copy that is still
  selected is never deleted, and nothing is deleted if any profile's settings cannot be read.
  `ImportDirectory` defaults to `LocalApplicationData/CompanionImports/<game id>`. If you set it, give each game its
  own folder: cleanup only knows that game's settings.
- **Saves out and back in:** the Saves page has **Save a copy elsewhere…** (a fresh backup written through the
  system's save dialog) and **Add a backup from a file…** (checked for completeness and damage, then listed to
  Restore). App storage is removed with the app on Android, so this is how a player keeps saves across a reinstall.
  Imported backups are never pruned with the automatic ones.
- Core API for other shells: `PickedImports` (`ImportFileAsync`, `ImportFolderAsync`, `Prune`, `Delete`) and
  `SaveBackups.Import` / `ExportName`. Tests and custom hosts can answer pickers with `CompanionView.PickItem`
  (`PickedFile` / `PickedFolder` with no local path) and `PickSaveFile`.

## 7. Controllers (optional)

Implement `IControllerAwareGame` (package `Companion.Launcher.Input`). See
[CONTROLLERS.md](CONTROLLERS.md) for the page itself.

```csharp
public IReadOnlyList<InputActionDefinition> InputActions { get; } = SnesRecompGamepadMap.SnesActions()
    .Append(new InputActionDefinition("hotkey.menu", "Open menu", "Hotkeys", new[] { new PadBinding(PhysicalControl.Guide) }))
    .ToArray();
public string ControllerConfigurationPath(ProfileDescriptor profile) => Path.Combine(DataRoot, Definition.Id, "controllers.json");
public ControllerConfiguration? ImportExisting(ProfileDescriptor profile) { /* read config.ini [GamepadMap] Controls */ }
public void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration) { /* write it back + companion-input.ini */ }
public IEnumerable<string> Sdl3SearchDirectories => new[] { InstallRoot };
public ControllerRuntimeFeatures RuntimeFeatures => new(Vibration: false, StickShaping: true);
public string? GamepadMappingsPath(ProfileDescriptor profile) => Path.Combine(DataRoot, Definition.Id, "controller-mappings.txt");   // only if the game loads it
```

- `GamepadMappingsPath` (0.24.0) offers a guided setup for controllers SDL does not know. Return a path only when the game calls
  `SDL_AddGamepadMappingsFromFile(path)` after `SDL_Init` and before it opens controllers. The file is absent until a
  player finishes a setup, so a return value of -1 is normal. Give it its own file: do not point it at a
  `gamecontrollerdb.txt` you ship, which an update would overwrite.

- Declare only actions the runtime reads, and only `RuntimeFeatures` it implements.
  Settings the runtime would ignore are hidden.
- `ImportExisting` runs once, when `controllers.json` does not exist, so players keep their
  current mapping. `samples/PortableDemo.Shared/TemplateFeatures.cs` reads and writes snesrecomp's
  `[GamepadMap]` with `SnesRecompGamepadMap` and also writes `companion-input.ini`.
- `ExportToRuntime` throwing aborts the save and leaves the saved document as it was. Controller
  edits save as soon as they are made, like every other setting.
- Your own `IDraftExtension` pages save the same way: the shells call `Validate` and `Apply` as
  soon as `HasChanges` turns true. Implement `IUndoableExtension` (`SavedState`, `RestoreDraft`)
  so **Undo last change** can take an extension's change back too.
- A runtime with per-device profiles, inversion, sensitivity or rumble reads
  `companion-input.ini` with `runtime/companion_input.h`: copy the header into the game
  source and call `ci_load` at start-up, then `ci_profile_for_gamepad` per SDL3 gamepad.

## 8. Saves, tools, presets and diagnostics (optional)

- `IGameSaves`: list save files or folders. The launcher zips them to `BackupDirectory`
  before each Play when a file changed since the last automatic one (keeping `KeepBackups` of them), and the Saves page backs
  up and restores on demand. Restore first backs up what it replaces. After the game folder moved, a backup goes into the
  current save locations, matched by position: always list the same ones in the same order, missing ones too.
- `IGameTools`: game-owned actions (soundtrack import, language packs, save copies, edition
  rebuilds) on a Tools page, so adapters never reach into a shell's controls. See 8a for results,
  placing tools on a section's page, and section intros.
- `IGamePresets`: named option sets (Classic, Enhanced) saved in one step, undone in one step.
- `IGameDiagnostics`: the folder with logs or crash reports. After a non-zero exit the Play
  page shows the exit code and that folder.
- `RomIdentity.Compute/Verify`: copier-header handling, CRC32/MD5/SHA-1/SHA-256 and a
  refusal of zip, 7-Zip, RAR and gzip archives before hashing. Use it for setup validation and for
  `RaGameReference.Hash`.

## 8a. Tool results, placement and section intros (0.15.0)

A section's page can explain itself, hold its own tools where they belong, and show what each tool did:

```csharp
// The game definition: a paragraph at the top of the "Archipelago" page (line breaks are kept). Since 0.19.0
// "Language", "RetroAchievements" and "Music" work too.
Definition = new GameDefinition(id, title, description, options)
{
    SectionIntros = new Dictionary<string, string>
    {
        ["Archipelago"] = "1. Install the world into Archipelago.\n2. Save your player file and generate a room.\n3. Fill in the room below, test it, then press Play.",
    },
};

public IReadOnlyList<LauncherTool> Tools => new[]
{
    // Top of the section page (no After):
    new LauncherTool("ap-install", "Install into Archipelago", "Adds this game to your Archipelago install.", InstallAsync, RequiresCleanDraft: false, Section: "Archipelago"),
    // Right after the "ap.password" option's row:
    new LauncherTool("ap-test", "Test the connection", "Tries the room now.", TestAsync, RequiresCleanDraft: false, Section: "Archipelago") { After = "ap.password" },
};

private async Task<LauncherToolResult> InstallAsync(LauncherToolContext context)
{
    var target = await Task.Run(() => Install(...), context.CancellationToken);
    return LauncherToolResult.Success("Installed to " + target);
}

private async Task<LauncherToolResult> TestAsync(LauncherToolContext context) =>
    await Connect(...) is { } problem ? LauncherToolResult.Failure("Could not connect: " + problem) : LauncherToolResult.Success("Connected to the room.");
```

- **Results:** a tool that returns `Task<LauncherToolResult>` (the second `LauncherTool` constructor; method
  groups and async lambdas both pick it) has its message shown **on its card**, green for success and red for
  failure, and in the status line, instead of "<Title> finished.". Each card keeps its last result while the launcher
  is open. A tool returning a plain `Task` still says "finished."; a thrown exception still shows as a failure (and
  now on the card too); cancelling clears the card. No message box is needed.
- **Stop (0.30.0):** once a tool has reported progress (`context.Progress`), its card shows a **Stop** button that cancels
  `context.CancellationToken`. So a tool that reports progress has to look at the token often, leave usable files behind, and end with
  `OperationCanceledException`. A tool that reports nothing gets no button.
- **Placement:** `Section` puts a tool on that section's page; `After = "<option id>"` puts it right after that
  option's row (several tools after one option keep their order). Without `After`, or with an option that is not on
  that page, it goes at the top, under the intro. A tool whose section has no settings page (Music, Language,
  RetroAchievements, or a name with no options) stays on the Tools page, and the Tools page only appears when it has
  tools to show.
- **Cards fit their text:** a long description or result makes the card taller; nothing is cut off.
- **A window of your own (Windows):** the kit sizes its pages for Windows' display scaling, but not a form a tool opens. Set
  `AutoScaleDimensions = new SizeF(96, 96)` and `AutoScaleMode = AutoScaleMode.Dpi` on it, in that order, after adding its
  controls, or its text is cut off at 150% and more.
- `LauncherToolLayout` (Core) decides all of this for both shells, so the Windows and Avalonia pages always agree.

## Existing projects: deliberate migration later

Illusion of Gaia, Lagoon and EarthBound were surveyed read-only for 0.4.0 and **not edited**.
What they add on top of 0.2.0, and where it lands now:

- **Extra pages.** Gaia inserts navigation buttons at run time and Lagoon adds sidebar tools.
  These become `IGameTools`, `IRetroAchievementsGame` and `IControllerAwareGame`, which
  the shells already render as pages.
- **Reflection into a private Revert.** Not needed: the shells reload after tools and
  external changes.
- **RetroAchievements.** Gaia and EarthBound already use snesrecomp's rcheevos with a
  two-line token file. Point `TokenFileStore` at the same path and keep the game's own
  block rules in `BlockedReason`.
- **Input.** Gaia's Windows-only XInput controller screen and `[GamepadMap]` editing map
  directly onto `SnesRecompGamepadMap` and the Controller page. EarthBound's binding
  arrays stay in its adapter's `ImportExisting`/`ExportToRuntime`.
- **Settings.** Lagoon's native INI editor maps onto `IniDocument` plus `NativeFileStore`.
  Its edition chooser, X68000 setup and save-copy tools stay game code, exposed as tools.

A migration should bump the pins to 0.31.0 in a branch of that game, build against copied
fixtures, prove that settings, save and token paths are unchanged, and replace the released
launcher only when the owner asks.

## Verification

`scripts/build.ps1` runs core/process/updater/RetroAchievements/controller checks, the generator
and runtime-header tests, real Windows interaction checks (Controller, RetroAchievements, Saves,
Tools), the portable probe, renders the demo, proves two consumers use pinned packages, and
exports source/packages. Controllers in those checks are simulated and RetroAchievements is an
in-process synthetic server.
The demo's `--smoke-test <fresh-dir>` renders every declared page, checks actual boolean
edits and that the launcher version is shown, without saving anything.
The Windows probe also tests saving on change, Undo, a refused change shown beside its option,
Browse on file and folder options, "No releases published yet", actual Play/Resume processes, cancelled setup data
preservation and successful setup's settings refresh/readiness. Synthetic checks are
not a full-game or another-platform certification.
