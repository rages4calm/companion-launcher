# Companion Launcher

[![Build and test](https://github.com/rages4calm/companion-launcher/actions/workflows/ci.yml/badge.svg)](https://github.com/rages4calm/companion-launcher/actions/workflows/ci.yml)

A reusable launcher for native games and recompiled ports. It shares the settings UI,
profiles, setup workflow, controller manager and RetroAchievements sign-in, and keeps each
game's engine rules in a small adapter. It was built from the Companion launchers used by
the EarthBound, Zelda, Illusion of Gaia and Lagoon ports.

**MIT licensed. No ROMs, games, artwork, music or user saves are included.**

## Screenshots

All screenshots come from the synthetic demo and the UI tests. No game content is shown, and
the controller is the kit's **simulated** test pad.

| Play page: the stage, with the demo's synthetic key art | Controller page (Windows) |
| --- | --- |
| ![Play page: synthetic dusk key art fading into the page behind the title, kicker and Play button](docs/screenshots/play.png) | ![Controller page: an 8BitDo SN30 Pro USB reporting the Xbox 360 ID, relabelled by a saved manual layout, with live stick, trigger and button highlights](docs/screenshots/controller.png) |

| Settings save as you change them | A refused change, explained beside its option |
| --- | --- |
| ![Files page with Browse buttons for a ROM file and a music folder, and VSync as an on/off switch](docs/screenshots/settings.png) | ![Integer scaling switch back at its saved value with the game's reason shown under it](docs/screenshots/settings-refused.png) |

| Updates before the first release | Choosing the ROM from the Play page (Avalonia) |
| --- | --- |
| ![Updates page saying no releases are published yet, with the version and Check for updates button in the sidebar](docs/screenshots/updates-no-releases.png) | ![Play page asking for the game ROM, with a Choose button on the stage and a Browse row below](docs/screenshots/play-choose-portable.png) |
| A game with many pages: every link fits above the foot | In a short window the list scrolls; the foot stays put |
| --- | --- |
| ![Sidebar with sixteen page links, Play to Updates, all fitting above the version line and Check for updates button](docs/screenshots/many-pages.png) | ![Shorter window: the sidebar list scrolled so its last link, Updates, sits just above the version line](docs/screenshots/many-pages-short.png) |

| Jukebox: the game's own music, live (Windows) | The same in the Avalonia shell |
| --- | --- |
| ![Jukebox page playing a synthetic track: a Now playing card with title, time and a loudness meter, transport buttons, play order and volume, and the highlighted track in the list](docs/screenshots/jukebox.png) | ![Avalonia Jukebox page with the same Now playing card, controls and track list](docs/screenshots/jukebox-portable.png) |

| Keyboard keys and hotkeys, with a clash flagged (Windows) | The same in the Avalonia shell |
| --- | --- |
| ![Keyboard page with press-a-key boxes: A button and B button both on Z and flagged "Also used by", Select on Right Shift, Turbo on Tab, Save state 1 on Shift+F1](docs/screenshots/key-bindings.png) | ![Avalonia Keyboard page with A button and B button both on Z, flagged, and Select on Right Shift](docs/screenshots/key-bindings-portable.png) |

| Driven with a DualSense (Windows) | Driven with a Switch Pro (Avalonia) |
| --- | --- |
| ![Play page with a focus ring on Open and a footer showing the DualSense's own buttons: cross Select, circle Back, L1 R1 Pages, Options Play](docs/screenshots/controller-prompts.png) | ![Play page with the Choose button focused and a footer showing the Switch Pro's labels: B Select, A Back, L R Pages](docs/screenshots/controller-prompts-portable.png) |

| RetroAchievements | Remap conflict (Avalonia, Linux/macOS/Android) |
| --- | --- |
| ![RetroAchievements page signed in against the synthetic test server](docs/screenshots/retroachievements.png) | ![Swap, Replace or Cancel prompt when a button is already used](docs/screenshots/controller-portable-conflict.png) |

Controller family diagrams, drawn for this kit:

| Xbox | PlayStation | Switch 2 |
| --- | --- | --- |
| ![Xbox diagram](docs/screenshots/diagram-xbox.png) | ![DualSense diagram](docs/screenshots/diagram-dualsense.png) | ![Switch 2 Pro diagram](docs/screenshots/diagram-switch2-pro.png) |

| SNES | 8BitDo SN30 Pro USB (live input) |
| --- | --- |
| ![SNES diagram](docs/screenshots/diagram-snes.png) | ![SN30 Pro diagram with B pressed, left stick moved and R2 held](docs/screenshots/diagram-sn30pro-usb.png) |

## Platforms

| Platform | Host | Requirements |
| --- | --- | --- |
| Windows | Existing Windows Forms shell | .NET 8; existing interface retained |
| Linux | Avalonia desktop shell | .NET 8; X11/XWayland and desktop graphics libraries |
| macOS | Avalonia desktop shell | .NET 8; Intel or Apple Silicon |
| Android | Avalonia single-view host + activity bridge; controllers through Android input, sounds through AudioTrack | Android 8/API 26+; ARM64 or x64; .NET 10 Android workload to build |

Version **0.31.0** tries the update check again when it fails or the launcher stays open, and shows a new version on a button beside Play. Version 0.30.0 gives a tool that takes long a Stop button, and opens each page at its top on Android and Linux. Version 0.29.0 finds updates on Android too, and the browser downloads them. Version 0.27.0 lets a game name large folders that an update links instead of copying. Version 0.25.1 shows each page of the Windows launcher finished instead of building it on view. Version 0.25.0 adds the guided setup of 0.24.0 for controllers the game does not know: the Controller page asks for each button in turn and writes the mapping the game loads. Version 0.23.0 adds the languages of 0.22.0: the launcher can be shown in **Brazilian Portuguese**, and a game can translate its own option names and help. Version 0.21.4 adds the fixes of 0.20.6: no more cut-off text in the Windows launcher when Windows' display scaling is above 100%, and a note when Steam uses the same controller. Version 0.21.3 adds the fix of 0.20.5. Version 0.21.2 lets a game compute only the file hashes it compares. Version 0.21.1 lets a game give its own default stick deadzone. Version 0.21.0 adds what PlayStation games need: disc images, memory cards, long checks in the background and psxrecomp's controller file. Version 0.20.5 saves a file picked with Browse at once on Linux, macOS and Android. Version 0.20.4 shortens the wait after Play: saves are backed up only when they changed, and the game's files are left alone while it runs. Version 0.20.3 undoes a save restore that fails half-way, binds numpad keys as numpad keys, and opens even when the saved controller settings are damaged. Version 0.20.2 restores save backups after the game folder moved, backs up saves before `--play` too, and lets number options move in steps. Version 0.20.1 keeps the Play button on screen on phones held sideways, and stops the Android launcher from using the processor while idle. Version 0.20.0 lets players use the **back buttons** of Android handhelds. Version 0.19.0 greys out settings that cannot be used together, each with its reason, as soon as the player changes something. Version 0.18.0 adds an optional **Credits** page: the people who made the game, with links to their site. Version 0.17.1 packs the Android package and fixes the saves export name; 0.17.0 makes file and folder picks work on **Android**, where the picker returns documents with no local path: they are copied into the launcher and used. The Saves page can also save a copy elsewhere and add one back, so saves survive a reinstall. Version 0.16.0 lists **plain joysticks** on the Controller page (controllers SDL has no gamepad mapping for, which the game still plays by raw button number), so they can be tested and rebound. Version 0.15.0 lets tools report their own result on their card, puts a short intro at the top of a section's page, and places tools right after the option they belong to. Version **0.14.0** brings controllers and interface sounds to **Android**: pads are read through Android's own input (no SDL3), so the launcher can be driven from the couch with the controller's own prompts, and sounds play through `AudioTrack`. Version 0.13.0 adds a **Jukebox** page that plays the game's own music live from the player's own files, never cached on disk. Updates now carry every player file and name the new folder after the old one. Version 0.12.1 keeps every sidebar link clear of the version line when a game has many pages. Version 0.12.0 adds press-a-key options, so players change keyboard keys and hotkeys (`Shift+F1`) as easily as controller buttons, with clashes flagged. Version 0.11.0 can be driven entirely with a controller, shows that controller's own button prompts in a footer, plays interface sounds (built in, or the game's own WAVs), and follows RecompLauncher's current rules: its data folder, Big Picture straight-to-game, and a manifest checker and release packager. Version 0.10.1 drops the "+commit" suffix from shown versions. Version 0.10.0 opens the Play page on a **stage**: the game's key art fading into the background behind a title lockup in the game's own display face, with theme fields for art, logo, kicker, font and colours. It also offers **Browse…** on the Play page for whatever the game still needs (`Readiness.Choose`), and restyles the sidebar. Version 0.9.0 saves each setting the moment it changes (with **Undo last change** instead of Apply/Revert), adds **Browse…** buttons for file and folder options, shows Boolean and On/Off options as one switch, and puts the launcher version and a **Check for updates** button on every page, which works before the first release too. Version 0.8.2 shows the launcher exe's own icon in the Windows title bar and taskbar. Version 0.8.1 wrapped long notes on the Windows Language page. Version 0.8.0 added shared **Music** (MSU-1 pack import, track check, known-pack catalog) and **Language** pages (`Companion.Launcher.Music`, `Companion.Launcher.Languages`). Version 0.7.0 added RecompLauncher support: a shared windowless setup step, a generated and checked `recomplauncher.json`, and an updater that stays out of the way in copies RecompLauncher manages. Version 0.6.0 added an optional faint background picture to the theme (`LauncherTheme.BackgroundImage`). Version 0.5.0 added an optional "Manual & extras" page (`IGameAdapter.ReadLibrary`) for the documents a game shipped with. Version 0.4.1 made paths, setup tools and helper scripts independent of the folder the launcher was started from ([changelog](CHANGELOG.md)). Version 0.4.0 added three things:

- RetroAchievements sign-in and progress, replacing the Companion Achievements browser.
- A universal controller manager ([controllers](CONTROLLERS.md)).
- Settings that do not go together greyed out with a reason (`IOptionAvailability`).
- An optional Credits page for the people who made the game (`IGameCredits`).
- Recomp helpers: INI editing, ROM identity, save backups, tools, presets and run diagnostics.

Version 0.3.0 added the optional verified self-updater; 0.2.0 added the portable host. Every
host uses the same core contracts. Existing game installations are not migrated by this SDK.
See [platform details and testing limits](PLATFORMS.md).

## Run an example

Desktop (Linux, macOS or Windows), with .NET 8 SDK or newer:

```sh
dotnet run --project samples/Companion.Desktop -c Release
```

Windows Forms example:

```powershell
dotnet run --project samples/Companion.Demo -c Release
```

The examples use synthetic settings, a simulated controller in `--smoke-test`, and a
RetroAchievements page that only talks to the real site if you sign in. Run their setup,
then Play to exercise a tiny process/activity fixture. They are not game ports.

Android requires the .NET 10 Android workload, Android SDK and JDK 21:

```sh
dotnet workload install android
dotnet build samples/Companion.Android -c Release -p:RuntimeIdentifier=android-arm64
```

If SDK discovery needs help, pass `-p:AndroidSdkDirectory=...` and
`-p:JavaSdkDirectory=...`. The signed development APK is in that project's
`bin/Release/net10.0-android/android-arm64` directory. Release-store signing and
physical-device certification are the consuming project's responsibility.

## Use it in your game

The shared libraries are ordinary local NuGet packages. They are not on nuget.org
or GitHub Packages. Pack them first, or use project references while developing:

```sh
dotnet pack src/Companion.Launcher.Core -c Release -o packages
dotnet pack src/Companion.Launcher.Updates -c Release -o packages
dotnet pack src/Companion.Launcher.Input -c Release -o packages
dotnet pack src/Companion.Launcher.RetroAchievements -c Release -o packages
dotnet pack src/Companion.Launcher.Music -c Release -o packages
dotnet pack src/Companion.Launcher.Languages -c Release -o packages
dotnet pack src/Companion.Launcher.Avalonia -c Release -o packages
# Windows Forms consumers also need Companion.Launcher.Windows.
# Android consumers also need Companion.Launcher.Android (Android workload required).
python scripts/new_game.py --id my-game --title "My Game" --platform desktop --output ../my-game-launcher
```

Choose `--platform windows`, `desktop` or `android`. The generator refuses existing
folders and produces a small adapter with pinned shared-package versions. Configure
the engine's supported options, asset validation, setup and native launch arguments.
The Android starter stays disabled until its actual game activity/assets are wired.
Porting a launcher does not automatically port a game engine or its ROM converter.

Common behavior includes:

- Boolean, integer, choice and text options with validation and Apply/Revert.
- Separate game, edition, profile and seed settings; stale-write detection.
- Desktop process launch with structured arguments; Android embedded-activity launch.
- Optional cancellable setup and quick-save resume, only when the game supplies them.
- RetroAchievements: sign in once (only the token is kept), see the set and your unlocks.
- Controller page: live diagram per controller family, Test/Remap, conflicts, capture,
  deadzones/sensitivity/inversion/vibration when the runtime implements them, per-device
  profiles and a single-header C reader for the game.
- Saves page with backup before Play and one-click restore; game tools and presets pages;
  the last run's exit code with a link to the game's logs.
- Compact touch navigation on handhelds and a familiar desktop layout.
- Optional self-update from GitHub releases with mandatory SHA-256 verification,
  side-by-side install and rollback, only for games that opt in.

[Adapter guide](ADAPTER-GUIDE.md) explains the integration boundary.
[Architecture](ARCHITECTURE.md) explains persistence and process lifetime.

## Updates

A game opts in by implementing `IUpdatableGame` (package `Companion.Launcher.Updates`)
on its adapter. Both shells then show an Updates page: check, read the release notes,
download with progress, verify, install beside the current version and restart. Nothing
is installed without the player's action, and an optional check (at start, and every few hours while open) only announces.

- Releases come from one GitHub repository; each platform has its own zip asset name
  with a `{version}` placeholder. The highest semantic version wins.
- Every download must match the asset's GitHub `digest` or a `<asset>.sha256` sidecar.
  A release with neither is refused. Only HTTPS to GitHub is allowed.
- The new version unpacks to `v<version>` beside the current folder. The game's migration
  hook can copy install-local files; settings and saves in the user data root are shared
  and never deleted. Any failure removes the new folder and leaves the current one as it was.
- "Skip this version" and the start-up check opt-out live in `updates.json` under the
  launcher's data root. No telemetry. On Android the launcher
  checks and announces the same way, and the browser downloads the .apk.

See [the adapter guide](ADAPTER-GUIDE.md#5-updates-optional) for the opt-in code.

## RetroAchievements

Games whose runtime embeds rcheevos implement `IRetroAchievementsGame` (package
`Companion.Launcher.RetroAchievements`). The launcher signs the player in, writes only the
returned token where the runtime reads it (`retroachievements.token` by default), shows the
game's set and the player's unlocks, and offers the on/off option. The game awards
achievements; the launcher never does. Casual (softcore) is the default, and Hardcore is
offered only when the adapter says its runtime enforces Hardcore rules. The password is
sent once over HTTPS and never stored.

The 0.1–0.3 Companion Achievements reader (`AchievementJsonReader`, `HasAchievements`) still
compiles for released consumers, but new games should use RetroAchievements.

## Controllers

See [CONTROLLERS.md](CONTROLLERS.md): identification, the 8BitDo SN30 Pro USB case,
per-device profiles, the runtime file and what was and was not verified on hardware.

## Test

```sh
dotnet run --project tests/Companion.Launcher.Tests -c Release
dotnet run --project tests/Companion.Launcher.Portable.Tests -c Release
python -m unittest discover -s tests -p test_generator.py
python -m unittest discover -s tests -p test_runtime_header.py   # needs clang or gcc
```

On Windows, `scripts/build.ps1` also checks the original Windows interface and
builds two independent package consumers. The portable probe renders desktop and
handheld layouts and tests actual settings, setup and process actions. Both shells'
probes drive the Controller page with a **simulated** controller and the
RetroAchievements page against an **in-process synthetic server**; neither is hardware
or the real site. CI runs
native checks on Windows, Linux and macOS, plus an Android build. These checks
are not a real-game playthrough or physical-device testing.

See [contributing](CONTRIBUTING.md), [changelog](CHANGELOG.md) and
[provenance](PROVENANCE.md). Copyright Carl Prewitt Jr. and contributors.
