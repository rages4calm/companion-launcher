# Shared code and game boundaries

```
Each game's small adapter + branding + optional capabilities
                              |
      Companion.Launcher.Windows / .Avalonia 0.28.0 (declared pages)
                              |
   Core (contracts, drafts, INI/JSON, ROM identity, save backups, processes)
   Input (controller model, identification, diagrams, profiles, runtime export)
   RetroAchievements (sign-in, token store, progress)    Updates (self-update)
   Music (MSU-1 pack import, track check, catalog)       Languages (choice, readiness, patches)
                              |
            Game's own native engine / setup tools / data

Launcher Apply --> controllers.json --> adapter ExportToRuntime --> config.ini [GamepadMap]
                                                               \-> companion-input.ini --> companion_input.h in the game
Launcher sign-in --> retroachievements.token --> rcheevos in the game awards achievements
```

## Shared launcher

- Descriptor-driven options: Boolean, Integer, Choice and Text, grouped into sections.
- Configurable palette, title and description; no embedded game artwork.
- Draft/Apply/Revert, validation, stale-write conflict detection and unknown JSON-key preservation.
- Stable game/profile/edition/seed namespaces. Null seed and a seed literally named `unseeded` differ.
- Readiness and declared optional setup/quick-save resume capabilities.
- Optional capabilities by interface: RetroAchievements, controllers, saves, tools, presets,
  diagnostics and updates. A page appears only when the adapter implements it.
- `IDraftExtension`: extra drafts (controller profiles) block Play and switch profiles exactly
  like options, are applied by Apply and dropped by Revert.
- Structured executable/cwd/argument/environment plans, process status, explicit setup cancellation.
- Windows page rendering and draft safety smoke checks.

The core does not depend on WinForms, Avalonia, SDL, a ROM, an emulator or an engine.
The Windows/portable shells is a replaceable host. The `ProcessGameRuntime` helper is appropriate
for desktop processes; Android uses the injected in-package activity launch service.

## Adapter owns the game's behavior

The adapter defines supported settings and maps them to the native format. It validates
ROM/assets, performs staged setup, chooses exact native flags/environment, preserves
released save paths and says where the runtime reads tokens and input files. It does not assume all games
use the same input actions, widescreen implementation, binary saves or engine settings.

`JsonGameAdapterBase` is for a new integration where launcher JSON is authoritative.
For an existing engine-owned file, implement `IGameAdapter` and read/merge that format.
`ApplySettings` owns the whole write operation; the core never writes a second settings
file before or after an adapter that could leave two sources out of sync.

## Persistence guarantees and limits

The default JSON writer holds a cooperative per-file lock, compares the revision of the
file that was read, flushes a same-directory temporary file and atomically replaces the
destination. Failed validation/conflicts leave the file and draft unchanged. It creates
no recovery archives. A native writer that ignores this lock can still race the final
revision check; adapters for such engines must apply that engine's own synchronization.

Settings namespace for new adapters:
`<data-root>/<game-id>/<edition-id>/<profile-id>/unseeded/settings.json`, or
`.../<profile-id>/seeded/<seed-id>/settings.json`.
Controller documents (`controllers.json`) use the same atomic, revision-checked writer and
are usually per game, not per profile. RetroAchievements tokens live wherever the adapter's
`IRaCredentialStore` says; the default token file is written atomically (owner-only on Unix).

Closing the launcher only disposes process handles. It does not kill the game. Cancelling
an adapter-owned setup process stops that child tree, drains output and reports cancellation;
staging/validation/commit remain the adapter's responsibility.

## Updates (optional)

`Companion.Launcher.Updates` has no GUI or engine dependency and no dependency on the core.
An adapter that also implements `IUpdatableGame` gets an `UpdateService` in either shell.
The updater reads the GitHub releases API, picks the highest semver release with this
platform's zip, and downloads only over HTTPS from GitHub hosts (re-checked after redirects).
The zip must match the asset's `digest` or a `.sha256` sidecar (both must agree when both exist).

On Android the check is the same, but the player's browser downloads the .apk and Android installs it over the app.

Installation is side by side: the verified zip is unpacked in a work folder beside the install,
checked (no absolute/`..` paths, no duplicates, bounded size, launcher present), renamed into
place under a name that follows the current folder's (`v1.4.0` → `v1.5.0`, `My Game` → `My Game v1.5.0`).
Every install-local file the old package did not ship is carried (the package list is `.companion-package.json`),
then the adapter's `MigrateInstall` hook copies anything else it needs (it reads the old folder and writes only the
new one). A marker records the source and
`companion-current.json` beside the version folders is replaced atomically. Any failure up to
and including that switch deletes the new folder and restores the pointer. The user data root
is never written or deleted; the previous version remains as a fallback until the player removes
it. The new version's first start consumes the marker and reports the result. Preferences
(`updates.json`) live under the adapter's data folder, which must be outside the install.

## Versions

Shared packages are pinned to 0.28.0. Consumers include exact-version
NuGet references and a restore lock file. Fixes are implemented here, tested with consumers,
packed as a new version and deliberately adopted. Do not silently overwrite an installed
game's launcher merely because a shared package changed.

`controllers.json` schema 1 and the `companion-input.ini` format version 1 are separate
version axes. A newer controller schema is refused rather than overwritten; the C reader
ignores unknown keys and controls. The 0.1–0.3 Companion Achievements reader remains for
released consumers only.
