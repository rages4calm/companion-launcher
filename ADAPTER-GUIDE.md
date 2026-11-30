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

## 2. Native settings

`ReadSettings` returns a dictionary of cloned `JsonElement`s and a revision string.
Defaults fill missing declared keys; unknown keys survive. `ValidateCustom` adds engine
constraints to shared type/range/choice validation. Apply is explicit, and an unapplied
draft cannot launch or switch profile. Revert reloads the authoritative source.

Use `JsonGameAdapterBase` for brand-new launcher-owned JSON. For an existing engine's
INI/binary settings, implement `IGameAdapter` or override the read/apply methods together.
Compare the expected revision, merge known fields while preserving engine-owned fields,
and commit atomically. Do not write defaults over an unreadable owner file or create a
new settings path that abandons released preferences.

Input bindings are options keyed by names such as `action.fast-forward`. The engine
adapter decides which actions and physical controls exist; no shared 21-action table or
hardcoded controller indices are assumed.

## 3. Launch and setup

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

## 4. Achievements

Use the sibling CompanionAchievements toolkit for the gameplay core. Define a catalog and
generate C definitions with its `tools/catalog.py`. The native adapter emits confirmed wins,
story completions and other completed events. Save loading and battle entry must not award.
The game's writer commits before popup/sound; failed commits must preserve the old state.

Declare `HasAchievements` and implement the provider:

```csharp
public override AchievementSnapshot ReadAchievements(ProfileDescriptor profile) =>
    AchievementJsonReader.Read(catalogPath, progressPath,
        Definition.Id, profile.EditionId, profile.SeedId);
```

Schema 1 expects game/edition/seed identity, stable achievement IDs and Unix-second unlock
timestamps (zero while locked). The browser validates known states, ignores unknown IDs,
accepts a missing progress file as locked and never writes progress or triggers notifications.
The demo catalog is synthetic; each real game writes its own goals and titles.

EarthBound's existing achievement document is not assumed to have this schema. An EarthBound
adapter can translate its established records into `AchievementSnapshot` read-only rather
than rewriting earned dates, converting saves or moving profile paths.

## 5. Updates (optional)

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

    // Only for files the game keeps inside its install folder. Data in the user data root needs nothing.
    public void MigrateInstall(UpdateMigrationContext context)
    {
        context.CarryFile("portable.ini", replacePackaged: true);
        context.CarryDirectory("screenshots");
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

Shells construct `UpdateService` automatically. Tests or integrations can pass their own
(`new LauncherForm(controller, service)` / `new CompanionView(controller, launches, service)`),
for example with a fake `HttpMessageHandler` or `InstallOptions` for shortcut folders.

## Existing projects: deliberate migration later

- EarthBound: native binary/INI settings, Redux assets and seed rules remain in its adapter.
- Zelda: native INI, soundtrack and networking/campaign rules remain in its adapter.
- Other games: native input/setup/state rules remain in their own adapters.

Those games were not edited or migrated by this extraction. A future migration should
first build a private launcher against copied fixtures, prove settings/save path parity,
then replace only the intended launcher after the owner requests that migration.

## Verification

`scripts/build.ps1` runs core/process/updater, generator and real Windows interaction checks,
renders the demo, proves two consumers use pinned packages, and exports source/packages.
Use `-AchievementSdk "../CompanionAchievements"` after building that sibling's synthetic
host to also validate the native-written progress with the managed achievement reader.
The demo's `--smoke-test <fresh-dir>` renders every declared page, checks actual boolean
edits, draft survival, disabled Play, blocked profile switches and Revert without applying.
The Windows probe also tests Apply, actual Play/Resume processes, cancelled setup data
preservation and successful setup's settings refresh/readiness. Synthetic checks are
not a full-game or another-platform certification.
