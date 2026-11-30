# Changelog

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
