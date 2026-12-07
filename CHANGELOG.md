# Changelog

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
