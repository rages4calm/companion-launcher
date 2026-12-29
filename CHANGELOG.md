# Changelog

## 0.31.0

- **The launcher's own update check tries again.** It asked once at start and hid every error, so a network that was not up yet, or
  one refusal by GitHub, meant no notice until the next start. (Players of the Breath of Fire III port reported that only the button
  worked.) It now tries again after 20 seconds, 2 minutes, 10 minutes and then every hour, and asks every 3 hours while the launcher
  stays open. It does not ask while a game runs.
- **A new version shows on a button beside Play** ("Version 1.2.1 is available") that opens Updates and stays until that version is
  installed or skipped. Before, the notice was a status line that the next message replaced, plus the sidebar link, which phones do not have.
- The Updates page says when the launcher last checked by itself and what came of it, with the reason if it did not work.
- **Fixed: a music import could close the Windows launcher.** Its progress messages were written to the window from another thread.
- For other shells: `UpdateService.QuietCheckDue`, `LastAutomaticCheck` and `AutomaticCheckLine()`. Games change nothing.

## 0.30.0

(One line again: 0.29.0 brought the PlayStation parts to everyone.)
- **A tool that takes long has a Stop button** on its card, in the Windows launcher and in the one for Linux and Android. Until now
  the only way to stop one was to close the launcher. The button appears with the tool's first progress report, so a tool that is done
  in a moment, or that only asks for a file, never shows it. It cancels the `CancellationToken` the tool already receives.
- While a tool runs, the other tools' buttons are greyed out. Before, pressing one did nothing.
- **Fixed: on Android and Linux a page opened as far down as the page before had been scrolled.** Each page now opens at its top, and so does
  each page of a document. A page that is only built again, after a setting or a tool, stays where it was.

## 0.29.0

- 0.28.0 (below) for the PlayStation line: Android finds updates, and the browser downloads them.

## 0.28.0

(0.29 is the PlayStation line.)
- **Fixed: on Android no update was ever found.** The updater stopped before asking, for every game, and then said that no
  release for this computer had been published. (Reported by a player of the Breath of Fire III port.)
  A game names its .apk (`["android-arm64"] = "my-game-{version}-android-arm64.apk"`, or `android-x64`). The check, the
  notice at start and the release notes then work as elsewhere, with **Download in the browser** and **Open the release page**
  in place of "Download and install", so the app needs no permission to install others.
- A game that names no .apk now says so on Android, and links its release page.
- **The installed version is known on Android.** .NET has no entry assembly there, so every release would have looked new.
  `AndroidActivityLaunchService` reads it from the app itself (`UpdateEnvironment.InstalledVersion`).
- The Android starter asks for internet access and carries a version.

## 0.27.0

- 0.26.0 (below) for the PlayStation line: an update links the large folders a game names, and shows how many files it carried.

## 0.26.0

(0.27 is the PlayStation line.)
- **An update no longer copies large folders the game names** (`IUpdatableGame.LinkedFolders`). Their files are hard-linked
  into the new version: seconds instead of minutes, and no extra space. Copied as before where the disk cannot link.
- Carrying many files no longer slows down with every file carried.
- **"Carrying your files" shows how many of how many**, and Cancel works during it.

## 0.25.1

- The fixes of 0.24.1 (below): Windows pages appear finished, and button hints are not cut up.

## 0.24.1

- **Fixed: the Windows launcher flickered at every page change.** Each page was built on view, piece by piece. The old page
  now stays until the new one is finished, also when a page is rebuilt after a change, and the sidebar marks the new page at once. (Reported by a player of the Breath of
  Fire III port; found and first fixed there.)
- **Fixed: button hints with a space in them were cut up.** A plain joystick's "Button 9" was drawn as two keys, "Button" and
  "9", and a round one read "Bu/tt". Its keys now show their numbers. A shell of your own should draw `ControllerPrompt.Keys`
  and not split `Glyph`.

## 0.25.0

- 0.24.0 (below) for the PlayStation line: the guided controller setup, "Press…" that no longer waits for ever, and choices
  added while the launcher runs in a translated game.

## 0.24.0

Controllers SDL does not know, reported by a player of the Breath of Fire III port. (0.23 and 0.25 are the PlayStation line.)
- **A guided setup for a controller that is not recognised, or whose buttons are mixed up.** The Controller page asks for one
  control at a time, finds the button, D-pad, stick or trigger that answers, and writes a standard SDL mapping line. D-pads
  that are a hat or an axis, triggers that rest at either end, upside-down sticks and buttons above 14 all work.
  A game opts in with `IControllerAwareGame.GamepadMappingsPath` and loads the file with `SDL_AddGamepadMappingsFromFile`.
- **Fixed: "Press…" could wait for ever.** On a plain joystick the D-pad, buttons above 14 and extra axes were never noticed.
  A press on the D-pad or a high button now ends the wait and says why, and after 12 seconds without a button it ends by itself.
- **What to press, and what came of it, is now said at the row that was clicked**, not only at the top of the page. The button
  there turns into Cancel.
- **Fixed:** an axis that rests half way and trembles answered "Press…" by itself.
- **Fixed:** a plain joystick with an axis resting at one end moved through the pages without stopping.
- A controller that will not open is tried again every three seconds, not thirty times a second.
- **Fixed:** in a game with its own translation, choices added while the launcher runs (packs, hacks) were not listed and could
  not be chosen.

## 0.23.0

- The languages of 0.22.0 (below), for the PlayStation parts too: messages about discs and memory cards, the
  background check and the PlayStation button names.

## 0.21.4

- The fixes of 0.20.6 (below): the Windows launcher follows Windows' display scaling, a wider sidebar where the page names need it,
  and a note when Steam uses the same controller.

## 0.21.3

- The fix of 0.20.5 (below): on Linux, macOS and Android a file picked with Browse on a settings page is saved at once, so
  the line under it and the background check are about the new file.

## 0.21.2

- The quicker start of 0.20.4 (below): save backups before Play, and a launcher that leaves the game's files alone while it runs.
- **New:** `FileHasher.ComputeAsync` and `FileHashCache` take `kinds:` (`FileHashKinds`), so a game that compares only
  SHA-1 does not wait for the others. All three are computed when it is not given. Hashes not asked for are empty.

## 0.21.1

- The three fixes of 0.20.3 (below): save restores, numpad keys and damaged controller settings.
- **New:** `ControllerRuntimeFeatures.DefaultStick`, the stick settings a game comes with (10% deadzone when not given).
  "Restore default controls" and a first start use it.

## 0.21.0

Asked for by the first PlayStation game (psxrecomp).
- **Long checks in the background (optional).** An adapter that implements `IBackgroundCheck` can have a file checked that
  takes longer than a window may wait, such as a whole disc. The check starts by itself, the Play page shows how far it
  is, and choosing another file starts it over. `DirectPlay` runs it before the game starts.
- **Disc images.** `DiscImage` reads cue sheets, finds the cue of a picked track, names a missing track and reads the
  track list of a CHD (not its data). `DiscFileSystem` reads files from an ISO 9660 track and `PlayStationDisc` gives the
  serial and region. `FileHashCache` remembers hashes until the file's path, size or time changes.
- **PlayStation memory cards.** `PlayStationMemoryCard` lists the saves on a card, reads plain, DexDrive (`.gme`) and PSP
  (`.vmp`) cards, and writes plain ones. Single saves (`.mcs`, `.psx`) are not read.
- **psxrecomp controllers.** `PsxRecompInput` has the PlayStation buttons as actions and reads and writes `input.ini`.
  `ControllerRuntimeFeatures.OneDeadzone` shows one stick deadzone for runtimes that have only one, and
  `ControllerProfile.DeviceGuid` keeps the SDL GUID a runtime may file a controller under.
- `TomlDocument` edits typed TOML settings and keeps comments, order and keys it does not know.
  `IniDocument.RemoveSection` is new.
- **Fixed (Windows):** `--smoke-test` showed its window on the screen. It is now drawn outside every screen, stays out of
  the taskbar and never takes the focus.
- **Tests:** made-up discs, cards and files; the check in both shells with a simulated controller. The Android
  package was started and used in one game, in LDPlayer; not on a phone.

## 0.22.0

The launcher in the player's language. Asked for by a player of the Breath of Fire III port. (0.21 is the PlayStation line.)
- **The launcher's own texts can be translated, and Brazilian Portuguese is the first language.** A language list in the sidebar (on
  the Play page of a narrow window) changes everything at once, and the choice is remembered. All shells have it.
- **A game can translate its own texts**: option names, help, choices, page names, tools and messages, in one file per language
  (`GameDefinition.Languages`; ADAPTER-GUIDE 4c). The launcher starts in the system's language when the game has that translation,
  and in English otherwise. A text without a translation is shown in English.
- `--language-template pt-BR <file>` writes the file to translate, and completes one that exists. `IGameTexts` adds texts made in code.
- `scripts/check_languages.py` checks the launcher's own files: nothing missing, nothing left over, same placeholders.
- A refused value says what is allowed ("enter a whole number from 0 to 10") instead of "invalid integer value".
- With a controller, up and down stay in the page or in the sidebar; left goes to the sidebar.
- The "before you play" list on the Play page shows a chosen option by its name, not its stored value.

## 0.20.6

Found by a player of the Breath of Fire III port.
- **Fixed (Windows): text cut off at display scaling above 100%.** The text grew with Windows' scaling, but the boxes around it
  did not, so at 175% or 225% nearly every label, list, button and page link lost half its height. Every size now follows the
  scaling. The window never starts larger than the screen, and its saved size is converted when the scaling changes.
- The launcher uses the main display's scaling for as long as it runs. On a second monitor with another scaling, Windows resizes
  the whole window as a picture: a little less sharp, never cut off.
- **Windows: the sidebar is as wide as its longest page name needs** (218 to 300 pixels at 100%), and buttons widen for a longer word.
- **Fixed (Windows):** descriptions that wrapped one line later than expected, binding rows and music pack rows with long words,
  and the controller prompts on a narrow window were cut at any scaling.
- **A note on the Controller page when Steam uses the same controller.** With a Valve controller connected and Steam running,
  Steam's desktop layout acts on it too, so buttons act twice. The note says what to do. It stays away when Steam started the launcher.

## 0.20.5

Found by the Breath of Fire III port.
- **Fixed (Linux, macOS, Android):** a file or folder picked with Browse on a settings page was shown but only saved when the
  player left the page. Until then the line under it was about the old file, and closing the app lost the pick. Browse on
  the Play page was not affected, nor was the Windows launcher.
- **Fixed (Linux, macOS, Android):** a typed text that went back to what it was when the page opened was not saved.

## 0.20.4

A shorter wait after Play. Asked for by the Breath of Fire III port.
- **Save backups before Play are quicker.** When no save changed (same names, sizes and times) since the newest automatic
  backup, no new copy is made. Each file is read once instead of twice, and big files that are compressed already, like
  most save states, are stored without packing them again. `SaveBackups.Create` returns the existing backup when it is
  still current. The first Play after updating makes one more copy, because older backups do not record the times.
- **Windows: the launcher leaves the game's files alone while a game runs.** It asked the adapter's `CheckReady` twice a
  second; now it only looks whether the game is still running, and checks again when the game ends or the window is used.
- **Fixed:** two save backups made in the same millisecond got the same name, and the second one failed. A restore makes a
  backup first, so it could stop with an error.

## 0.20.3

Three fixes contributed by [g8x0](https://github.com/g8x0).
- **Fixed:** a save restore that failed half-way (a save open in another program) left a mix of old and new saves. The
  saves now go back to how they were, and the error is shown. Read-only saves can be restored too.
- **Fixed:** numpad keys were bound as other keys: numpad Enter as Enter, and the rest, with Num Lock off, as the arrows,
  Home and so on. They are now saved under their own `Keypad ...` names, in the Windows and the Avalonia launcher.
- **Fixed:** a damaged `controllers.json` kept the launcher from opening. It now opens with the game's existing controls or
  the defaults, says which file is damaged and leaves it untouched (`ControllerSession.Problem`).

## 0.20.2

Five fixes contributed by [g8x0](https://github.com/g8x0).
- **Fixed:** save backups could not be restored after the game folder was moved, or on another PC. Nothing outside the
  game's current save locations is written. Backups from 0.20.1 and earlier work too when the game has one save folder.
- **Fixed:** `--play` (shortcuts, Steam, Big Picture) made no automatic save backup.
- **Fixed:** picking a stick direction for a button closed the launcher in games that write snesrecomp's pad map. It is
  now refused with a message. `SnesRecompGamepadMap.Name`, `Format` and `Write` throw `InvalidOperationException` for it.
- **Fixed:** the comma key in a list of hotkeys moved every key after it. `KeyNames.JoinList` now refuses it.
- **New:** `OptionDefinition.Step`, how far one press of an arrow or the D-pad moves a number (default 1).

## 0.20.1

Both found by the Breath of Fire III port. Avalonia (Android, Linux, macOS) launchers only.
- **Fixed: Play was off screen on phones held sideways.** On screens under 680 high the logo shrinks to the space there
  is, the kicker, rule and description are left out, and the bars above and below the page take one line where they
  fit. The status line and Play are visible without scrolling from 360 high.
- **Fixed: the Android launcher used the processor while doing nothing.** Avalonia 12.1.4 fired Android timers without
  pause (AvaloniaUI/Avalonia pull request 22496). The packages now use **Avalonia 12.1.6**. A game's own
  `Avalonia.Android` or `Avalonia.Desktop` reference must move to 12.1.6 too.
- **Fixed:** button labels sat slightly above the middle of their buttons.
- **Tests:** layout checked in a headless window at 640x360, 915x412 and 1067x576. The timer fix was not run on a device here.

## 0.20.0

Asked for by a Breath of Fire player with an AYN Odin 3.
- **Back buttons on Android handhelds.** The two buttons Android calls C and Z were ignored. They now light up on the
  Controllers page and can be picked for any action, on every layout. They appear when the controller reports them, or
  at the first press if it does not.
- They are shown as "C" and "Z": which one is on the left differs between handhelds, and on some pads they are not on
  the back. An **AYN Odin 3** is recognised and shows M1 and M2.
- **Fixed:** the DualSense Edge and Switch 2 Pro could show four rear buttons instead of two.
- **Fixed:** the binding list said "Not bound" for a button the connected controller does not have. It now names it.
- Rear buttons keep their printed names when another label style is chosen.
- New: `ControllerDeviceInfo.ExtraButtons` and `HostModel`, `ControllerLayout.PositionName`, `ControllerSession.PositionName`
  and `BindableControls`, `AndroidGamepad.ApplyKey` and `WithExtraButtons`. `AndroidGamepad.Button` now answers for C and Z.
- **Tests:** simulated only. No handheld with back buttons was available.

## 0.19.0

Asked for by Breath of Fire, whose mods and language packs do not all go together.
- **Settings that cannot be used together are greyed out, with the reason (optional).** An adapter that implements
  `IOptionAvailability` is given every current value and answers with the options and choices they rule out:
  - A ruled-out **option** is dimmed and cannot be changed; its reason is always visible under it. Tab and the
    controller stop on the reason, and screen readers get it too.
  - A ruled-out **choice** stays in the list as "Label (reason)" and cannot be picked; the arrow keys, the wheel and
    the controller pass over it. If it is the current value it stays selected and is explained under the option.
  - A **note** (`Note`) is shown under an option that stays usable, for settings that only partly go together.
  - Stored values are never changed, and still validate and save.
  - The game is asked when a page with settings opens and once after each change, never per frame. If its check throws,
    everything stays usable and the status line says what went wrong.
- **Section intros show on the Language, RetroAchievements and Music pages too**, not only on plain settings pages.
- **Fixed:** the Language page kept "(chosen)" on the old language until it was opened again.
- **Fixed (Windows):** the last row of a page was cut off by a few pixels when scrolled to the end.
- New public types in Core: `IOptionAvailability`, `OptionAvailability`; `LauncherController.CheckAvailability()` and
  `AvailabilityError`. No existing contract changed.
- **Tests:** every kind of option and a ruled-out choice in both shells, with keyboard and simulated controller, plus a
  failing check.

## 0.18.0

For games that are other people's work, such as ROM hacks and translations.
- **A Credits page (optional).** An adapter that implements `IGameCredits` gets a "Credits" page, last in the sidebar:
  an intro, buttons that open web pages (https or http only), groups of names with an optional note, names that say
  what they are credited for, and a closing line. Both shells. Games that do not implement it see no change.
- The page is read, not chosen from: the D-pad and left stick scroll it to the end, and so do Page Up and Page Down.
- New public types in Core: `IGameCredits`, `GameCredits`, `CreditGroup`, `CreditEntry`, `CreditLink`.
- **Tests:** every name shown whole, links, keyboard and simulated-controller scrolling in both shells.

## 0.17.1

Reported by Breath of Fire from an Android emulator.
- **"Save a copy elsewhere…" suggested `…-saves-<date>.zip.zip` on Android.** The suggested name is now passed without
  its extension; the save dialog adds `.zip` once. Desktop dialogs behave the same.
- **`Companion.Launcher.Android` is packed.** `scripts/build.ps1` never packed it, so games could not pin it from
  `packages/`. It is now packed whenever the .NET Android workload, an Android SDK and a JDK are found (`ANDROID_HOME`
  / `JAVA_HOME`, else Android Studio's default places), lands in the packages ZIP, and is reported as
  `androidPackagePacked`; without them the build notes the skip instead of failing.

## 0.17.0

Asked for by Breath of Fire for its Android port.
- **Picks without a local path work.** The Avalonia shell only used `TryGetLocalPath()`, and Android's document picker
  returns `content://` documents with none, so a player could not choose a ROM, patch or music pack. Such a pick is
  now copied into an app-private import folder (`CompanionView.ImportDirectory`) under its original name and the copy
  is used. A copy is built under a `.partial` name and size-capped; a failure shows a plain error and changes nothing.
- **Folders too:** a picked `content://` folder (a music pack) is copied with its subfolders.
- **One-time copies are removed:** music packs and patches are copied into the game by their importers, so their
  source copy is deleted right after. When the view opens, copies no profile uses any more are deleted; a selected one
  never is.
- **Saves out and back in:** the Saves page offers **Save a copy elsewhere…** (through the system's save dialog) and
  **Add a backup from a file…** (validated, then restored as usual), since Android removes app storage on uninstall.
  `SaveBackups.Import` and `ExportName`; imported backups are not pruned with automatic ones.
- New public types: `PickedImports`, `PickedFolderFile`, `PickedImportException` (Core); `PickedItem`, `PickedFile`,
  `PickedFolder`, `PickedSaveTarget` and the `PickItem` / `PickSaveFile` hooks (Avalonia). Avalonia 12's storage
  interfaces cannot be implemented outside Avalonia, so these are how tests and hosts supply a pick.
- **Tests:** copies (names, collisions, size caps, a stream that fails part-way, refused and cancelled reads, folders
  that try to climb out), cleanup, and backup import (damaged and foreign ZIPs refused). The portable view is driven
  with picked items that have no local path: a ROM, a failing document, a music folder with a subfolder, a patch,
  and a save exported and brought back after the backups were wiped.

## 0.16.0

Asked for by Breath of Fire after a ROG Ally report.
- **The Controller page lists plain joysticks**: controllers SDL3 has no gamepad mapping for. A snesrecomp game
  still plays these by raw index, but the page only listed SDL gamepads, so the player could not see or rebind them.
  - `Sdl3ControllerBackend` enumerates `SDL_GetJoysticks` too and opens each one SDL does not call a gamepad, with
    hot-plug in the same poll. It reads them as the game does: raw button N (N < 15) is control N, axes 0–1 the left
    stick, 2–3 the right, 4–5 the triggers (pressed above 0). Rumble works where the joystick has it.
  - They report the backend type `JOYSTICK` (`ControllerDeviceInfo.IsRawJoystick`) and their button, axis and hat
    counts (`RawCounts`).
  - A new layout, **Plain joystick (button numbers)** (`ControllerLayouts.RawJoystick`), labels every control by its
    raw number ("Button 3", "Axis 0−", "Axis 4"). It is chosen automatically, even when the IDs are a known gamepad's,
    and the player can still pick another.
  - The page explains why, and names controls the game does not read (buttons above 14, axes above 5, hats).
  - Bindings and `companion-input.ini` are unchanged: they already use the numbering the game reads.
- **Tests:** an SDL virtual joystick that SDL does not map as a gamepad is listed, read by raw index, unplugged and
  plugged back in, beside a virtual gamepad that stays a gamepad. It needs a real SDL3 (`COMPANION_TEST_SDL3`), so CI
  reports it as skipped. Both shells' Controller pages are tested with a plain joystick.

## 0.15.0

Asked for by the Breath of Fire Archipelago page: tools that say how they went, and section pages that explain
themselves.
- **Tool results.** A tool can return a `LauncherToolResult` (`Success(message)` / `Failure(message)`), through a new
  `LauncherTool` constructor taking `Func<LauncherToolContext, Task<LauncherToolResult>>`. Its message is shown on the
  tool's card (green or red) and in the status line, instead of "<Title> finished.". The card keeps its last result
  while the launcher is open; an exception is now shown on the card too. Existing tools are unchanged.
- **Section intros.** `GameDefinition.SectionIntros` puts a paragraph (line breaks kept) at the top of a section's
  page, above its tools and settings.
- **Tool placement.** `LauncherTool.After = "<option id>"` puts a section tool right after that option's row instead
  of at the top. `LauncherToolLayout` (Core) decides placement for both shells.
- **Cards fit their text** in the Windows shell (they were a fixed height, so a long description or path was cut off).
- **Fixes:**
  - The Avalonia shell now shows section tools on their section's page; it listed them all on the Tools page.
  - A tool placed in the Music, Language or RetroAchievements section was shown nowhere; it now stays on the Tools
    page, and the Tools page only appears when it has something to show.
  - Avalonia: a text box nobody edited no longer "saves" itself when the page redraws, which printed
    "Saved: <option>." over the status line (for example over a tool's result).

## 0.14.0

- **Android: controllers and interface sounds.** The Android host has no SDL3, so it now uses Android's own APIs:
  - **`AndroidControllers`** (`Companion.Launcher.Android`) follows pads as they connect and go, reads their buttons,
    sticks, triggers and hat D-pads, and rumbles pads that have a motor. The launcher is driven exactly as on desktop:
    the D-pad or stick moves, South selects, East backs out, the shoulders turn pages, Start plays, and the prompt
    footer shows the pad's own labels (✕ ○ on a DualSense, identified by its USB IDs).
  - **`AndroidUiSoundOutput`** plays the interface sounds through a low-latency `AudioTrack`.
  - **`CompanionApp.ControllerBackendFactory` and `SoundOutputFactory`** let a host supply both; the Android sample
    and the generator's Android template wire them. `CompanionView` takes them as constructor arguments.
- **`FedControllerBackend` and `AndroidGamepad` (Input):** a controller backend fed by platform events, and the
  Android key/axis mapping as plain numbers, so both are tested on every platform.
  - A press always reads as held for at least 80 ms, so a quick tap (or an injected key event) is never missed
    between polls.
- **Narrow layout:** with the sidebar hidden (phones), East backs out to the page picker, then home to Play. Before,
  it tried to focus a hidden sidebar link and did nothing.
- Verified on an API 37 x86_64 emulator with injected gamepad events: prompts, focus moves, page turns,
  backing out, and the sound track opening.

## 0.13.0

- **Jukebox (both shells): the game's own music, played live.** A game implements `IJukeboxGame` (package
  `Companion.Launcher.Music`), and a Jukebox page plays its soundtrack. The game renders it from the player's own
  files in a `--jukebox` mode and writes PCM to standard output. Nothing is cached on disk or shipped.
  - **The page:** a "Now playing" card with the track, its time and a live loudness meter, then Play/Stop,
    Previous/Next, Play one / In order / Repeat / Shuffle, a volume slider, and the track list.
  - **Remembered:** the mode and volume.
  - **Order:** In order fades each track out after its loops (2 by default) and moves on; Shuffle deals every track
    once before any repeats, and never the same one twice in a row.
  - **Not ready, or refused:** a game that cannot play yet says why, and a game that refuses its data (exit code 2)
    shows its own reason.
  - Music keeps playing while the player browses other pages, and stops for Play and on close.
- **`JukeboxPlayer` (Music) and `IPcmStreamOutput` (Core),** testable without a window or a sound device.
  - The player keeps about 150 ms queued, so Stop and skip answer at once, and the game's pipe paces it at real
    time.
  - **`Sdl3PcmStreamOutput` (Input)** plays it: a second SDL3 stream beside the interface sounds, so a click never
    cuts the music.
- **Updates carry every player file.** The protocol, the folder name and the shortcuts all follow the player:
  - **Carrying:** every file and folder of the old install that its package did not ship now follows the update
    (`UpdateMigrationContext.CarryPlayerFiles`, on by default; `IUpdatableGame.CarryPlayerFiles` turns it off).
    Before, only the files the game's hook named were carried, so a playtest `diagnostics` folder was left behind.
  - **Folder name:** the new version's folder follows the current folder's name (`UpdateInstaller.FolderNameFor`).
    Before, it was always `v<version>`, even beside a folder the player had named.
  - **Shortcuts:** repointing also covers the shared Desktop and Start menu and taskbar pins.
- The Windows shell's buttons honour `TextAlign` and `Padding`; the default stays centred.

## 0.12.1

- **The Windows sidebar keeps every page link clear of its foot.** With many pages (Breath of Fire has 14), the last
  link ran into the version line, and the rail fell back to light system scrollbars. A horizontal bar there hid the
  last link.
  - Links now tighten to fit (42 px down to 32).
  - When even that is not enough, the list scrolls with the mouse wheel behind a thin themed thumb, with a hairline
    above the foot while more links lie below.
  - The focused link and the current page's link are always scrolled into view, so controller navigation never lands
    on a hidden link.

## 0.12.0

Keyboard keys and hotkeys can be changed as easily as controller buttons.

- **`OptionKind.Key`, the press-a-key option (both shells).** Declare it with `OptionDefinition.KeyBinding(...)`:
  - **Setting a key:** click it, press Enter or Space, or press South on a controller, and it reads "Press a key…".
    The next key is saved.
  - **Hotkeys:** with `chords: true`, the next key may be a chord such as `Shift+F1`, `Ctrl+R` or `Alt+Return`.
    A modifier pressed and released on its own binds itself (`Right Shift`).
  - **Cancel and clear:** Escape cancels. Every other key binds, Backspace and Delete included. When the box is not
    listening, Delete or Backspace clears the key to `None`. A controller's East also cancels.
  - **Values:** stored as SDL key names, the names `SDL_GetKeyFromName` and snesrecomp's `keybinds.ini` and
    `[KeyMap]` read, and shown readably (`Enter`, `Numpad 4`).
  - **Clashes:** two Key options on one page bound to the same key are both flagged, "Also used by …", until one
    changes.
- **`KeyNames` and `KeyCapture` (Core):** normalising, readable names, clash detection, comma lists such as
  `Load = Shift+F1,...`, and the capture logic, all testable without a window.

## 0.11.0

The launcher now works from the couch and sounds like part of the game. It also follows RecompLauncher's current
developer rules, which were researched in full: the docs, the schema, and how the most-installed games in its catalogue
ship.

- **Controller navigation (both shells).** Any controller drives the launcher:
  - The D-pad or left stick moves focus, with a pause and then repeat when held, and South selects.
  - East backs out to the sidebar, then home to Play.
  - The shoulders change page, and Start plays.
  - Choices and sliders change with left and right.
  - The Controller page keeps its buttons for testing: hold East to leave.
  - A press already held when the window opens or regains focus is ignored until released.
  - `PadNavigator` (Input) does the timing and is tested without hardware.
- **Controller prompt footer.** While a controller is connected, a strip under the status line shows Select, Back,
  Pages and Play as printed on that controller, in its own colours: ✕ ○ on PlayStation, B A on Nintendo, A B on Xbox,
  and the SNES colours on SNES-style pads. The focused control gets a ring in the rule colour, and sidebar links a solid edge.
- **Interface sounds.** Sounds for move, accept, back, page, Play and refusal. The built-in ones are synthesized at run
  time, so no audio files ship. `LauncherTheme.Sounds` (`UiSoundFiles`) swaps in the game's own 16-bit WAVs per
  moment, or silences one; `SoundVolume` sets the level. The player has a Sounds switch in the sidebar, saved in
  `launcher-preferences.json`. Windows plays through the system sound API; Avalonia plays through SDL3 audio
  (`Sdl3UiSoundOutput`) where it is present. Tests, smoke renders and `COMPANION_LAUNCHER_SILENT=1` stay silent.
- **RecompLauncher, brought up to its current rules:**
  - **Data:** under RecompLauncher, the data root is `RECOMPLAUNCHER_DATA`, the only place its rules allow a game to
    write. A player's existing folder is copied in the first time, never moved.
  - **Big Picture:** `RECOMPLAUNCHER_MODE=bigpicture` starts the game straight away when nothing needs choosing
    (`DirectPlay`), and the launcher returns the game's exit code.
  - **Flags:** `--play` does the same anywhere, and `--launcher` forces the window.
  - **Pad hint:** `RECOMPLAUNCHER_PAD` picks the prompts for a controller the catalogue does not know.
  - **Manifest:** the generated `recomplauncher.json` lists saves under `{data}` instead of `{local}` (now an error),
    and adds `exit_codes` and `folders`.
  - **Checker:** `check_recomplauncher.py` knows the current rules: read-only tokens, `..`, unknown top-level fields,
    the deprecated `game` field, legacy Switch keys, and missing `saves`/`$schema`. With `--archive` it checks a
    release file's name, layout and manifest.
  - **Packager:** the new `scripts/package_recomplauncher.py` packs one release per system with the manifest beside
    the program. It refuses installers, a `recompdata` folder and the player's own ROM.

## 0.10.1

- **Fix (both shells):** the sidebar and title bar showed a game's version with the commit the .NET SDK appends
  (`0.1.0+3f2c9e1`) when the version came from the default `IUpdatableGame.CurrentVersion`. Shown versions
  now drop the `+build` part; update comparisons are unchanged. Found by the Breath of Fire launcher.

## 0.10.0

The launcher stops looking like a stock settings window. The direction came from studying launchers that game
projects built for themselves (Unleashed Recompiled's installer and options, Zelda 64: Recompiled's launcher,
OpenMW, ES-DE themes, Battle.net and Riot game hubs); toolkit launchers were left out on purpose.

- **The stage (both shells).** The Play page opens on the game's key art at full strength on the right, fading into
  the background behind a title lockup: a letter-spaced kicker, the title in the game's display face (or its logo),
  a short rule and the description. Play and Resume sit at its foot. It eases in once (Windows skips it with
  animations off; Avalonia hosts can set `CompanionView.ReduceMotion`). Without art it draws a glow in the accent.
- **More of the game in the theme.** New `LauncherTheme` init properties: `HeroImage`, `Logo`, `Kicker`,
  `DisplayFont` (a .ttf/.otf file, used for the stage title, page headings and the sidebar name), `TitleColor` and
  `RuleColor`. Games that already set `BackgroundImage` get it on the stage automatically.
- **Browse on the Play page.** `Readiness.Choose` names the options the player still has to choose. The Play
  page's main button becomes "Choose your ROM…" (it opens the picker and saves), and each named option gets a row
  with Browse… or a way to its page. Play enables as soon as the game is ready. The generated starter uses it for
  its executable.
- **Sidebar.** Page links are left-aligned text with a lifted band and a bar in the rule colour for the current
  page, in place of a column of boxed buttons. The header no longer repeats the game's name on the Play page.
- The demo has its own theme and synthetic key art (`scripts/make_demo_keyart.py`, no game content).

## 0.9.0

Settings behave like a settings screen: a change saves the moment it is made. Breath of Fire asked
for all four parts.

- **Save on change (both shells).** There is no Apply step. Each change goes through the adapter
  at once (`LauncherController.Commit`), with the same revision check; an outside edit is reloaded
  and the change tried once more. **Revert** became **Undo last change**, which takes back saved
  changes newest first, presets as one step.
  - If the adapter refuses a change, its message appears beside that option and the control
    returns to the saved value. Nothing is dropped silently.
  - Typed text and paths save on leaving the box or pressing Enter, and before Play, setup, a
    profile switch or closing.
  - Controller edits and other `IDraftExtension` pages save the same way. New
    `IUndoableExtension` lets Undo take them back (`ControllerSession` implements it).
  - Closing no longer asks about unsaved changes, and profiles switch freely.
- **Browse buttons.** New `OptionKind.Path` renders a text box and a **Browse…** button that opens
  the system file or folder picker. Declare with `OptionDefinition.FilePath(..., PathPicker.File("SNES ROMs", "sfc", "smc"))`
  or `OptionDefinition.FolderPath(...)`. Values are strings, as with `Text`.
- **Switches.** Boolean options are one on/off switch with "On"/"Off" beside it, on every page
  (settings, Controller, Updates). A two-choice option labelled On/Off, Enabled/Disabled or Yes/No
  renders as a switch too and still saves its choice value (`OptionDefinition.IsOnOffChoice`).
- **Version and updates on every page.** The sidebar foot shows the launcher version and a
  **Check for updates** button. The Updates page appears for every `IUpdatableGame`, before the
  first release too, and says "No releases published yet" (GitHub's 404 counts as none) or that no
  release for this computer exists. New `UpdateCheck.PublishedReleases` and `UpdateException.StatusCode`.
  The quiet start-up check still waits until the source names an asset for this computer.
- Compatibility: the draft API (`SetOption`, `Apply`, `Reload`, `HasChanges`) and every existing
  option kind are unchanged; `OptionKind.Path` is a new value at the end of the enum.
- The generated starter declares its executable as a file path with a Browse button.

## 0.8.2

- **Fix (Windows):** the launcher window showed WinForms' default icon in its title bar and the
  taskbar even when the game's launcher exe has its own (`ApplicationIcon`). The window now uses
  the exe's icon.

## 0.8.1

- **Fix (Windows):** the Language page's rows kept one fixed height, so a language's credit, state
  and achievements note ran off the edge. The notes now wrap and the row grows to fit, as the
  Avalonia shell already did.

## 0.8.0

Music packs and languages as shared pages, so each game stops building its own (Breath of Fire is the
first game to use both).

- **`Companion.Launcher.Music`** (new package): `IMusicPackGame` declares the game's MSU-1 tracks, the
  folder its runtime reads and the file name it opens per track, plus known packs.
  - `MusicPackImporter` takes a ZIP or a folder and finds `.pcm` tracks whatever they are called
    (`pack-12.pcm`, `track12.pcm`, `12 - Title.pcm`). It checks the MSU1 header and the game's track
    list, and reports in plain words what is missing and what was not used (patches, `.msu` files,
    unknown tracks, alternates). Where two files claim a track, the one named like the rest of the
    pack wins.
  - An import replaces the music folder whole and only after every track was copied; failure or
    cancellation keeps the previous pack. A file matching a known pack's size and SHA-256 is
    recognised by name.
  - The **Music** page (both shells): import ZIP or folder, remove, the track list with what is
    present, the known-pack catalog whose button only opens the download page, and the options of
    a "Music" section (such as "Use original music").
- **`Companion.Launcher.Languages`** (new package): `ILanguageGame` lists the game's languages, which
  are ready, their credits, and which turn RetroAchievements off. `LanguagePatches.Add` checks a
  translation patch with the game before copying it into the game's patch folder, and refuses
  archives. The **Language** page (both shells) shows the "Language" section's choice, the list and
  "Add translation patch…".
- **Fix (Avalonia):** a redraw of the same page no longer cancels a pending "press again to
  confirm", which kept the Saves page's restore confirmation from ever completing.
- Test hooks on both shells: `PickPath` answers file and folder prompts, `OpenWebPage` receives
  pages instead of opening the browser. Tests use silent synthetic tracks and made-up patches only.
- The generator and consumer checks require the two packages on the feed (the shells depend on them).

## 0.7.0

RecompLauncher support, so games stop re-implementing it (Lagoon, EarthBound and Secret of the
Stars each carried their own copy; they were read, not edited).

- **Windowless setup step** (`IRecompLauncherGame`, `RecompLauncherPrepare`, Core):
  - The protocol, shared: `--rom=PATH` / `--input=ID=PATH`, UTF-8 `progress <0-1> <text>` lines,
    `wrong-input <id> <reason>` with exit 2, `progress 1 Already built`, and the failure reason
    printed last with exit 1.
  - Progress stays inside 0-1, only moves forward, uses a dot decimal in every culture, and
    ignores reports that arrive after the build ends.
  - `CompanionApplication.Run` (Windows) handles `--recomplauncher-prepare` for adapters that
    implement the interface.
- **Updater under RecompLauncher**: in a copy RecompLauncher manages, `UpdateService` makes no
  start-up request, so there is no badge. `CannotInstallReason` says to update through
  RecompLauncher, and both shells show "RecompLauncher keeps this copy up to date" on the Updates
  page instead of the check and install controls.
- **Generator**:
  - `new_game.py` writes `recomplauncher.json` for Windows and desktop games, with a prepare step,
    the start program, the data root as saves, and new `--repo`, `--rom-extension` and `--dump`
    options.
  - The adapter starter implements `IRecompLauncherGame`: it checks the ROM against the declared
    dumps and keeps a copy. The desktop `Program.cs` runs the setup step.
- **`scripts/check_recomplauncher.py`** checks a manifest before publishing. It flags required
  fields, the placeholder repo, malformed dumps and extensions, `{input:ID}` references to
  undeclared inputs, and program paths that leave the install folder. It accepts the seven
  existing game manifests unchanged.
- The generated-consumer proof now runs the real setup step from another folder: it builds,
  reports "Already built" on the second run, and refuses a ROM that matches no declared dump.

## 0.6.0

- `LauncherTheme` gains an optional `BackgroundImage` (full path to a PNG/JPEG/BMP) and
  `BackgroundOpacity` (0-1, default 0.12). The Windows Forms shell draws the picture faintly behind the
  page area, cover-scaled and fixed while the page scrolls; cards keep their solid surface on top.
  The picture is faded into the background colour once at load, so painting is a plain copy. A missing
  or unreadable file is ignored. Ship game art only in the packaged build, not in source control.
- The Windows interaction probe checks the picture shows faintly and that a missing one is ignored.

## 0.5.0

- Added an optional "Manual & extras" page. An adapter returns `LibraryDocument`s from the new
  `IGameAdapter.ReadLibrary` (a default interface method, so existing adapters compile unchanged and
  get no page); each document is a title, a description and an ordered list of page images.
- `LauncherController.ReadLibrary` lists only documents with at least one page on disk; missing pages
  are skipped, so a partial install still reads.
- Windows Forms and Avalonia shells: a document list, then a page reader with Previous/Next,
  Left/Right/Page Up/Page Down/Home/End to turn pages and Escape to go back. The Windows shell also
  opens the current page full size in the system image viewer.
- The Windows interaction probe covers listing, page turning by button and keyboard, and return; the
  smoke test renders each document's first page.

## 0.4.1

Fixes for launchers started from somewhere other than their own folder, carried over from problems
the Lagoon and EarthBound launchers hit (both were read, not edited), plus the two CI failures from 0.4.0.

- **Paths never depend on the current directory** (`LauncherPaths`, Core):
  - `ResolveUserPath` trims whitespace and the quotes Explorer's "Copy as path" adds, expands
    environment variables and `~`, and resolves a relative path against the launcher's folder.
  - `JsonGameAdapterBase.DataRoot` and `RomIdentity.Compute` use it. A relative
    `COMPANION_DATA_ROOT` or ROM path no longer depends on how the launcher was started, and a
    blank `COMPANION_DATA_ROOT` falls back to the default root.
  - `RomIdentity.Compute` refuses a folder with "choose the ROM file inside".
- **Setup tools are found by absolute path**: `LauncherPaths.FindExecutable`/`RequireExecutable`
  search PATH like a shell, but skip relative and empty entries (the current directory), unquote
  entries, honour PATHEXT on Windows and require the execute bit elsewhere.
  `SetupProcessRunner` needs an absolute executable, and this is how an adapter gets one.
- **Helper scripts behave the same however the launcher was started** (`ScriptLaunch`):
  - `PowerShell` runs Windows PowerShell 5.1 by absolute path with `-NoProfile -NonInteractive
    -ExecutionPolicy Bypass -File` and resets `PSModulePath`. A launcher started from
    PowerShell 7 can then no longer load 7's modules into 5.1.
  - `Python` runs with `-X utf8`, `PYTHONUTF8=1` and `PYTHONIOENCODING=utf-8`, and gives an
    install hint when no interpreter is on PATH.
- **A late progress line can no longer replace an error** (`ProgressGate<T>`): both shells close
  the gate before reporting how setup or a tool ended.
- **Generated Windows projects** list `win-x64` in `RuntimeIdentifiers`, so `dotnet publish -r
  win-x64` restores in locked mode against the generated lock file.
- **CI fixes:**
  - `companion_input.h` compiles warning-free under `-Werror` against the MSVC CRT. Its
    `sscanf`/`strcpy`/`fopen` uses no longer trip the deprecation warnings; a test now simulates
    them on any compiler.
  - The WinForms shell keeps setup, update, tool and RetroAchievements continuations on the UI
    thread (`FormSynchronizationContext`), even after WinForms removes its own context once a
    non-`Application.Run` message loop ends. Before this, CI's headless run could create
    controls off-thread and fail with "Dispose() cannot be called while doing CreateHandle()".

## 0.4.0

- **RetroAchievements** (`Companion.Launcher.RetroAchievements`):
  - The `IRetroAchievementsGame` opt-in.
  - Sign-in through the rcheevos-style `login2` call. Only the token is stored, as a two-line
    `retroachievements.token` by default; the password is never stored.
  - Set and unlock progress, a per-configuration "blocked" reason, and Casual-only unless the
    runtime enforces Hardcore.
  - Its own page in both shells. The 0.1–0.3 achievement browser is no longer offered for new
    games; its types still compile.
- **Universal controller manager** (`Companion.Launcher.Input`):
  - Positional SDL3-compatible controls, kept separate from labels, original buttons and
    actions.
  - Evidence-ranked identification (manual, VID:PID, name, SDL type, generic) that marks shared
    IDs as ambiguous.
  - The 8BitDo SN30 Pro USB (045e:028e) is handled with a saved per-device override that
    relabels without rebinding.
  - Hand-drawn family diagrams with live highlighting, sticks and triggers, click or keyboard
    editing, Test/Remap, Swap/Replace conflicts, capture with chords, and analog and vibration
    settings shown only when the runtime implements them.
  - Per-device profiles that are never overwritten, import from existing runtime files, player
    seats, an SDL3 backend loaded from the game's own library, and a simulated backend for tests.
- **Runtime exchange:**
  - snesrecomp `[GamepadMap] Controls` read/write.
  - `companion-input.ini` plus the single-header C reader `runtime/companion_input.h`, with an
    SDL3 helper layer, kept in step with the C# writer by a golden file and slug vectors.
- **Recomp helpers in Core:**
  - `IniDocument`/`NativeFileStore`: lossless INI edits with atomic, revision-checked writes.
  - `RomIdentity`: copier headers, CRC32/MD5/SHA-1/SHA-256, archive detection.
  - `SaveBackups` and `IGameSaves`: back up before Play, restore.
  - `IGameTools`, `IGamePresets` and `IGameDiagnostics`: last exit code and logs.
  - `IDraftExtension`, so extra drafts share Apply/Revert.
- Both shells add Controller, RetroAchievements, Saves and Tools pages. Game sections are no
  longer the only pages a game can have.
- The generator scaffolds RetroAchievements, controller and save support. Consumers and source
  exports include the new packages.

## 0.3.0

- Added `Companion.Launcher.Updates`: a game-neutral, opt-in self-updater for GitHub releases.
  A game opts in by implementing `IUpdatableGame` on its adapter; games that do not see no change.
- Picks the highest Semantic Versioning 2.0 release carrying the platform's zip (pre-releases only
  when opted in), shows plain-text release notes, and never installs without the player's action.
- HTTPS-only downloads from GitHub (re-checked after redirects), with size limits and mandatory
  SHA-256 verification against the asset `digest` or a `.sha256` sidecar; a release with neither is
  refused before anything is downloaded.
- Installs side by side as `v<version>` next to the current install, runs the adapter's migration
  hook, switches `companion-current.json` atomically and rolls everything back on any failure.
  User data is never written or deleted; the previous version is kept as a fallback.
- Player choices (start-up check opt-out, "skip this version") are stored in `updates.json` under the
  launcher's data root. No telemetry.
- Updates page in both the Windows Forms and Avalonia shells, with a quiet start-up check.
- Shell packages now depend on the Updates package; 0.2.0 consumers are unaffected until they
  deliberately adopt 0.3.0.

## 0.2.0

- Added an Avalonia UI host for Linux/macOS and Android, with responsive handheld navigation.
- Added desktop process service and Android embedded-activity launch bridge.
- Added portable desktop and Android examples; generator supports all three host types.
- Added portable interaction/rendering tests and Windows/Linux/macOS/Android CI.
- Retained the existing Windows Forms interface and its regression checks.
- Documented per-game integration, platform requirements and device-testing limits.

## 0.1.0

- Initial shared core, Windows shell, new-game generator and achievement browser.
