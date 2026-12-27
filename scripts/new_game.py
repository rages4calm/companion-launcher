#!/usr/bin/env python3
"""Create a small game adapter that consumes pinned Companion Launcher packages."""
from __future__ import annotations

import argparse
import html
import json
import re
from pathlib import Path

VERSION = "0.29.0"
ROOT = Path(__file__).resolve().parents[1]


def validate_id(value: str) -> str:
    if not re.fullmatch(r"[a-z0-9][a-z0-9._-]{0,79}", value) or value.endswith("."):
        raise ValueError("game ID must be 1-80 lowercase ID characters, starting with a letter or digit")
    stem = value.split(".", 1)[0]
    if stem in {"con", "prn", "aux", "nul"} | {f"{prefix}{i}" for prefix in ("com", "lpt") for i in range(1, 10)}:
        raise ValueError("game ID must not be a reserved device name")
    return value


def parse_dump(value: str) -> tuple[str, int, str]:
    """NAME:SIZE:CRC32, for example "USA:2097152:1c3848c0" (size of the unheadered data, CRC32 in hex)."""
    name, _, rest = value.rpartition(":")
    name, _, size = name.rpartition(":")
    if not name.strip() or not size.isdigit() or int(size) <= 0 or not re.fullmatch(r"[0-9a-fA-F]{8}", rest):
        raise ValueError(f"--dump must be NAME:SIZE:CRC32, for example USA:2097152:1c3848c0 (got {value!r})")
    return name.strip(), int(size), rest.lower()


def recomplauncher_manifest(game_id: str, title: str, platform: str, repo: str | None,
                            extensions: tuple[str, ...], dumps: tuple[tuple[str, int, str], ...]) -> dict:
    """The recomplauncher.json RecompLauncher installs from. Fill in "repo" and the dumps before publishing;
    scripts/check_recomplauncher.py lists anything still missing."""
    programs = [f"{game_id}.Companion.exe"] + ([f"{game_id}.Companion"] if platform == "desktop" else [])
    shown = " or ".join("." + extension for extension in extensions)
    game_input = {"id": "game", "label": f"Your {title} ROM ({shown}).",
                  "formats": [{"type": "file", "extensions": list(extensions)}]}
    if dumps:
        game_input["dumps"] = [{"name": name, "size": size, "crc32": crc} for name, size, crc in dumps]
    manifest = {
        "$schema": "https://recomplauncher.com/schema/recomplauncher.json",
        "format": 1,
        "name": title,
        "repo": repo or "OWNER/REPOSITORY",
        "retroachievements": True,
        "inputs": [game_input],
        "prepare": {"program": programs, "args": ["--recomplauncher-prepare", "--rom={input:game}"],
                    "label": "Setting up the game from your ROM"},
        # No arguments: the Companion window opens on the desktop; in RecompLauncher's Big Picture mode it starts the
        # game straight away when nothing needs choosing (RECOMPLAUNCHER_MODE=bigpicture), as RecompLauncher asks.
        "start": {"program": programs},
        # Under RecompLauncher the data root is RECOMPLAUNCHER_DATA ({data}), the only place a game may write. Only the
        # saves are listed (never the RetroAchievements token beside them): RecompLauncher backs these up and cloud-saves them.
        "saves": [f"{{data}}/{game_id}/original/original/unseeded/saves"],
        "folders": {"saves": [{"path": f"{{data}}/{game_id}/original/original/unseeded/saves"}]},
        "exit_codes": {"0": "ok"},
    }
    if platform == "windows":
        manifest["system"] = {"windows": {"version": "10"}}
    return manifest


def create(game_id: str, title: str, output: Path, feed: Path, platform: str = "windows", *,
           repo: str | None = None, rom_extensions: tuple[str, ...] = ("sfc", "smc"),
           dumps: tuple[tuple[str, int, str], ...] = ()) -> Path:
    validate_id(game_id)
    if repo is not None and not re.fullmatch(r"[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}", repo):
        raise ValueError("repo must be OWNER/NAME, the GitHub repository whose releases RecompLauncher installs")
    rom_extensions = tuple(extension.strip().lstrip(".").lower() for extension in rom_extensions)
    if not rom_extensions or any(not re.fullmatch(r"[a-z0-9]{1,10}", extension) for extension in rom_extensions):
        raise ValueError("ROM extensions must be short letters/digits, for example sfc smc")
    if not title.strip() or len(title) > 160 or any(ord(c) < 32 or 0xD800 <= ord(c) <= 0xDFFF for c in title):
        raise ValueError("title must contain 1-160 printable characters")
    output, feed = output.resolve(), feed.resolve()
    if output.exists():
        raise ValueError(f"output already exists; no files changed: {output}")
    if platform not in ("windows", "desktop", "android"):
        raise ValueError("platform must be windows, desktop or android")
    required = ["Companion.Launcher.Core", "Companion.Launcher.Windows" if platform == "windows" else "Companion.Launcher.Avalonia"]
    if platform == "android": required.append("Companion.Launcher.Android")
    # Every adapter uses the RetroAchievements and controller packages; the shells also depend on the updater,
    # so all of them must be on the same feed even for games that do not opt in to updates.
    required += ["Companion.Launcher.Input", "Companion.Launcher.RetroAchievements"]
    # 0.8.0: the shells also depend on the music-pack and language packages.
    for package in required + ["Companion.Launcher.Updates", "Companion.Launcher.Music", "Companion.Launcher.Languages"]:
        if not (feed / f"{package}.{VERSION}.nupkg").is_file():
            raise ValueError(f"missing pinned package {package} {VERSION}; run scripts/build.ps1 first")
    qid, qtitle = json.dumps(game_id), json.dumps(title, ensure_ascii=True)
    snes = set(rom_extensions) <= {"sfc", "smc", "swc", "fig"}
    header_rule = "Snes512" if snes else "Ines16" if rom_extensions == ("nes",) else "None"
    rom_suffix = "." + rom_extensions[0]
    known_dumps = ", ".join(f'({size}, "{crc}")' for _, size, crc in dumps)
    files = {
        "Game.Companion.csproj": f'''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net8.0-windows</TargetFramework>
    <UseWindowsForms>true</UseWindowsForms>
    <EnableWindowsTargeting>true</EnableWindowsTargeting>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>{html.escape(game_id)}.Companion</AssemblyName>
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
    <!-- Puts the win-x64 graph in packages.lock.json, so `dotnet publish -r win-x64` also restores in locked mode. -->
    <RuntimeIdentifiers>win-x64</RuntimeIdentifiers>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Companion.Launcher.Core" Version="[{VERSION}]" />
    <PackageReference Include="Companion.Launcher.Windows" Version="[{VERSION}]" />
    <PackageReference Include="Companion.Launcher.Input" Version="[{VERSION}]" />
    <PackageReference Include="Companion.Launcher.RetroAchievements" Version="[{VERSION}]" />
  </ItemGroup>
</Project>
''',
        "nuget.config": f'''<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear/>
    <add key="CompanionLocal" value="{html.escape(str(feed), quote=True)}" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="CompanionLocal"><package pattern="Companion.Launcher.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
''',
        "Program.cs": '''using Companion.Launcher.Windows;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => CompanionApplication.Run(new GameAdapter(), args);
}
''',
        "GameAdapter.cs": f'''using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.RetroAchievements;

// This is the only game-specific layer. Declare settings only when the engine implements them.
public sealed class GameAdapter : JsonGameAdapterBase, IRetroAchievementsGame, IControllerAwareGame, IGameSaves, IRecompLauncherGame
{{
    private static readonly GameDefinition Game = new(
        {qid}, {qtitle}, "Choose your native game executable to begin.",
        new[] {{
            // A path option: a text box plus a Browse button. Settings save the moment the player changes them.
            OptionDefinition.FilePath("engine.path", "Game", "Native executable",
                Path.Combine(AppContext.BaseDirectory, "Game", "Game.exe"),
                OperatingSystem.IsWindows() ? PathPicker.File("Programs", "exe") : PathPicker.File("Programs"),
                "An existing native executable. ROM conversion and engine settings belong in this adapter."),
            // Shown on the RetroAchievements page. The runtime (rcheevos rc_client) reads it and does the awarding.
            new OptionDefinition("retroachievements.enabled", "RetroAchievements", "Use RetroAchievements", OptionKind.Boolean,
                OptionValue.From(false), "The game signs in with the saved token and awards Casual (softcore) achievements while you play.") }});

    public GameAdapter(string? dataRoot = null) : base(Game, new[] {{ new ProfileDescriptor("original", "Original", "original") }}, dataRoot ??
        (Environment.GetEnvironmentVariable("COMPANION_DATA_ROOT") is {{ }} root && !string.IsNullOrWhiteSpace(root) ? root : null) ??
        CompanionDataPaths.DesktopRoot()) {{ }}

    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values)
    {{
        var executable = values["engine.path"].GetString() ?? "";
        return Path.IsPathFullyQualified(executable) && File.Exists(executable)
            ? new(true, "Ready to play.") : new(false, "Choose your native executable to begin.") {{ Choose = new[] {{ "engine.path" }} }};
    }}

    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume)
    {{
        var executable = values["engine.path"].GetString()!;
        // Add structured native arguments here. Do not build a shell command string.
        return new(executable, Path.GetDirectoryName(executable)!, Array.Empty<string>());
    }}

    // ---- RetroAchievements: the launcher signs in and shows progress; the game's rcheevos client awards unlocks. ----
    public string RaClientName => {json.dumps(re.sub(r"[^A-Za-z0-9]", "", title.title()) or "Game")} + "Companion";
    // The runtime reads this two-line file (user, token). The password is never stored.
    public IRaCredentialStore CredentialStore(ProfileDescriptor profile) => new TokenFileStore(Path.Combine(DataRoot, "retroachievements.token"));
    // Return the verified ROM's RetroAchievements hash: RomIdentity.Compute(romPath, CopierHeaderRule.Snes512).Md5.
    // Return null for content with no set (randomizer seeds, translations, mods) so unlocks stay off.
    public RaGameReference? GameFor(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => null;

    // ---- Controllers: positional SNES actions; the runtime reads the files written by ExportToRuntime. ----
    public IReadOnlyList<InputActionDefinition> InputActions {{ get; }} = SnesRecompGamepadMap.SnesActions();
    public string ControllerConfigurationPath(ProfileDescriptor profile) => Path.Combine(DataRoot, "controllers.json");
    public void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration)
    {{
        // snesrecomp runtimes: also write config.ini [GamepadMap] Controls with SnesRecompGamepadMap.Write(...)
        // through NativeFileStore so existing builds keep working. companion-input.ini carries per-device profiles.
        CompanionInputIni.WriteFile(Path.Combine(ProfileDirectory(profile), "companion-input.ini"), configuration, InputActions);
    }}
    // Point this at the folder holding the game's SDL3 library so the launcher sees controllers exactly as the game does.
    public IEnumerable<string> Sdl3SearchDirectories => new[] {{ Path.Combine(AppContext.BaseDirectory, "Game") }};
    // Turn on only what the runtime implements; unimplemented settings stay hidden.
    public ControllerRuntimeFeatures RuntimeFeatures => new(StickShaping: true);

    // ---- Saves: backed up before every session and restorable from the Saves page. ----
    public IReadOnlyList<string> SaveSources(ProfileDescriptor profile) => new[] {{ Path.Combine(ProfileDirectory(profile), "saves") }};
    public string BackupDirectory(ProfileDescriptor profile) => Path.Combine(ProfileDirectory(profile), "save-backups");

    // ---- RecompLauncher: its "prepare" step (recomplauncher.json) runs this launcher with --recomplauncher-prepare
    // and no window. The starter keeps a verified copy of the player's ROM; replace PrepareAsync with this game's
    // real build (and make IsPrepared say whether that build is current). Leave old data untouched on failure.
    private static readonly (long Size, string Crc32)[] KnownDumps = {{ {known_dumps} }};
    private string ImportedRom => Path.Combine(DataRoot, "rom", "game{rom_suffix}");
    public bool IsPrepared() => File.Exists(ImportedRom);
    public void ValidateInput(string inputId, string path)
    {{
        if (inputId != "game") throw new InvalidDataException("This game takes one file: its ROM.");
        var identity = RomIdentity.Compute(path, CopierHeaderRule.{header_rule});
        if (KnownDumps.Length > 0 && !KnownDumps.Any(dump => dump.Size == identity.DataSize && dump.Crc32 == identity.Crc32))
            throw new InvalidDataException({json.dumps("This is not a supported " + title + " ROM. Patched copies and other regions are a different program.")});
    }}
    public async Task PrepareAsync(IReadOnlyDictionary<string, string> inputs, IProgress<OperationProgress> progress, CancellationToken cancellationToken)
    {{
        progress.Report(new("Copying your ROM", 0.5));
        Directory.CreateDirectory(Path.GetDirectoryName(ImportedRom)!);
        var staging = ImportedRom + ".partial";
        await using (var source = File.OpenRead(inputs["game"]))
        await using (var destination = File.Create(staging))
            await source.CopyToAsync(destination, cancellationToken);
        File.Move(staging, ImportedRom, overwrite: true);
    }}

    // Optional: IGameTools, IGamePresets, IGameDiagnostics, HasSetup/CanResume, and
    // Companion.Launcher.Updates.IUpdatableGame for verified side-by-side self-update.
    // Existing games must preserve their released save/settings paths instead of adopting new ones blindly.
}}
''',

        "README.md": f'''# {title} Companion

Generated from Companion Launcher {VERSION}. Shared implementation lives in the packages;
`GameAdapter.cs` supplies this game's behavior. No engine, ROM or game assets are included.

Build with `dotnet build -c Release`, then run the executable in `bin/Release/net8.0-windows`.
Use `--smoke-test <fresh-folder>` to render the declared pages without starting a game.

Choose the native executable under Game with Browse (or type its path); settings save as soon as you change them. This starter launches it with no arguments.
Before real integration, implement the engine's native settings translation, data/session arguments,
asset readiness and optional setup. Do not add controls for features the engine does not implement.

The local Companion packages are pinned to {VERSION} in `nuget.config`; nuget.org supplies
Microsoft framework packs if the installed SDK needs them. Keep `packages.lock.json`
after the first restore; use `dotnet restore --locked-mode` in CI. Distribute that package version
or configure your own feed for another machine; the generated project does not copy the shared source.

New settings go under `CompanionGames/{game_id}/original/original/unseeded` in local application data.
`COMPANION_DATA_ROOT` can select an isolated test root; a relative value resolves against the launcher folder, not the current directory. Native saves remain the adapter's responsibility.

RetroAchievements: the game links rcheevos (rc_client) and awards unlocks itself. The launcher
signs the player in (storing only the returned token), shows progress, and writes the
`retroachievements.enabled` option. Return the verified ROM's hash from `GameFor` to enable it.

Controllers: the Controller page edits `controllers.json` and writes `companion-input.ini` as soon as a change is made
for the runtime (see `runtime/companion_input.h` in the Companion.Launcher.Input package).

RecompLauncher: `recomplauncher.json` describes the game to RecompLauncher. Its setup step runs
`{game_id}.Companion.exe --recomplauncher-prepare --rom=<path>` without a window; `PrepareAsync`
in `GameAdapter.cs` does the work. Before publishing, fill in `repo` and the ROM dumps, then run
`python <Companion Launcher>/scripts/check_recomplauncher.py recomplauncher.json`. Pack each release with
`scripts/package_recomplauncher.py` (it names the file for its system and CPU, puts the manifest beside the program
and refuses to pack a ROM). Under RecompLauncher the game's settings and saves live in its data folder
(RECOMPLAUNCHER_DATA), Big Picture mode skips this window when nothing needs choosing, and updates come from
RecompLauncher, never the built-in updater.
''',
        ".gitignore": "bin/\nobj/\n.vs/\n*.user\n",
    }
    if platform != "windows":
        package_refs = '\n'.join(f'    <PackageReference Include="{name}" Version="[{VERSION}]" />' for name in required)
        external = "Avalonia.Android" if platform == "android" else "Avalonia.Desktop"
        android_properties = f'<SupportedOSPlatformVersion>26.0</SupportedOSPlatformVersion><ApplicationId>org.companion.game_{re.sub("[^a-z0-9]", "_", game_id)}</ApplicationId><ApplicationTitle>{html.escape(title)}</ApplicationTitle><Version>0.1.0</Version><ApplicationDisplayVersion>$(Version)</ApplicationDisplayVersion><ApplicationVersion>1</ApplicationVersion><AndroidPackageFormats>apk</AndroidPackageFormats><PublishTrimmed>false</PublishTrimmed><RunAOTCompilation>false</RunAOTCompilation><AndroidEnableMarshalMethods>false</AndroidEnableMarshalMethods><RuntimeIdentifier Condition="\'$(RuntimeIdentifier)\'==\'\'">android-arm64</RuntimeIdentifier>' if platform == "android" else ""
        files["Game.Companion.csproj"] = f'''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>{"Exe" if platform == "android" else "WinExe"}</OutputType><TargetFramework>{"net10.0-android" if platform == "android" else "net8.0"}</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><RestorePackagesWithLockFile>true</RestorePackagesWithLockFile><AssemblyName>{game_id}.Companion</AssemblyName>{android_properties}</PropertyGroup>
  <ItemGroup>
{package_refs}
    <PackageReference Include="{external}" Version="12.1.6" />
  </ItemGroup>
</Project>
'''
        files["README.md"] += f'\nPlatform: **{platform}**. This project consumes the shared Avalonia view.\n'
        if platform == "desktop":
            files["Program.cs"] = '''using Avalonia;
using Companion.Launcher.Avalonia;
using Companion.Launcher.Core;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // RecompLauncher's windowless setup step (see recomplauncher.json).
        if (RecompLauncherPrepare.IsRequested(args)) { Environment.ExitCode = RecompLauncherPrepare.Run(new GameAdapter(), args); return; }
        // Straight to the game under RecompLauncher's Big Picture mode, or with --play, when nothing needs choosing.
        if (DirectPlay.IsRequested(args) && DirectPlay.Run(new LauncherController(new GameAdapter()), Console.Error) is { } exitCode) { Environment.ExitCode = exitCode; return; }
        // --language-template pt-BR languages/pt-BR.json: the file to translate this game's texts in.
        if (Companion.Launcher.Input.LanguageTemplate.IsRequested(args)) { Environment.ExitCode = Companion.Launcher.Input.LanguageTemplate.Run(new GameAdapter(), args, Console.Error); return; }
        CompanionApp.AdapterFactory = () => new GameAdapter();
        AppBuilder.Configure<CompanionApp>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
    }
}
'''
        else:
            del files["Program.cs"]
            files["GameAdapter.cs"] = f'''using System.Text.Json;
using Companion.Launcher.Core;

public sealed class GameAdapter(string dataRoot) : JsonGameAdapterBase(
    new GameDefinition({qid}, {qtitle}, "Connect this game's Android engine and assets in GameAdapter.cs.", Array.Empty<OptionDefinition>()),
    new[] {{ new ProfileDescriptor("original", "Original", "original") }}, dataRoot)
{{
    // Validate this game's private assets here. No desktop executables or ROMs are bundled.
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(false, "Android game integration has not been supplied yet.");
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) =>
        new("game", ProfileDirectory(profile), Array.Empty<string>());
}}
'''
            files["MainActivity.cs"] = '''using Android.App;
using Android.Content;
using Android.Content.PM;
using Avalonia;
using Avalonia.Android;
using Companion.Launcher.Avalonia;
using Companion.Launcher.Android;

[Activity(MainLauncher=true, Exported=true, Theme="@style/CompanionTheme", ConfigurationChanges=ConfigChanges.Orientation|ConfigChanges.ScreenSize|ConfigChanges.UiMode)]
public sealed class MainActivity : AvaloniaMainActivity
{
    AndroidActivityLaunchService? launch;
    AndroidControllers? controllers;
    protected override void OnCreate(Android.OS.Bundle? state)
    {
        launch = new(this, typeof(GameActivity), "game");
        controllers ??= new AndroidControllers(this);   // controllers through Android input (no SDL3 in the launcher)
        CompanionApp.AdapterFactory = () => new GameAdapter(Path.Combine(FilesDir!.AbsolutePath, "GameData"));
        CompanionApp.LaunchServiceFactory = () => launch;
        CompanionApp.ControllerBackendFactory = () => controllers.Backend;
        CompanionApp.SoundOutputFactory = () => new AndroidUiSoundOutput();
        base.OnCreate(state);
    }
    public override bool DispatchKeyEvent(Android.Views.KeyEvent? e) => controllers?.Handle(e) == true || base.DispatchKeyEvent(e);
    public override bool DispatchGenericMotionEvent(Android.Views.MotionEvent? e) => controllers?.Handle(e) == true || base.DispatchGenericMotionEvent(e);
    protected override void OnDestroy() { if (IsFinishing) { controllers?.Dispose(); controllers = null; } base.OnDestroy(); }
    protected override void OnActivityResult(int code, Result result, Intent? data)
    {
        if (launch?.OnActivityResult(code, result) != true) base.OnActivityResult(code, result, data);
    }
}

[Android.App.Application]
public sealed class AndroidApp(nint reference, Android.Runtime.JniHandleOwnership ownership) : AvaloniaAndroidApplication<CompanionApp>(reference, ownership)
{
    public override void OnCreate() => base.OnCreate();
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => base.CustomizeAppBuilder(builder).WithInterFont();
}

// Replace this placeholder with this game's embedded SDL/native activity.
[Activity(Exported=false, Theme="@style/CompanionTheme")]
public sealed class GameActivity : Activity
{
    protected override void OnCreate(Android.OS.Bundle? state)
    {
        base.OnCreate(state);
        SetContentView(new Android.Widget.TextView(this) { Text = "Supply the native Android game activity for this project." });
    }
}
'''
            files["Resources/values/styles.xml"] = '<?xml version="1.0" encoding="utf-8"?><resources><style name="CompanionTheme" parent="Theme.AppCompat.NoActionBar" /></resources>\n'
            files["Properties/AndroidManifest.xml"] = '<?xml version="1.0" encoding="utf-8"?><manifest xmlns:android="http://schemas.android.com/apk/res/android"><uses-permission android:name="android.permission.INTERNET" /><application android:allowBackup="false" /></manifest>\n'
            files["README.md"] += '\nRequires .NET 10 Android workload, Android SDK and JDK 21. Build with `dotnet build -c Release`. Readiness stays disabled until you integrate the native Android engine/activity and validated game assets. Paths are app-private; use an Android document picker for user ROM imports rather than requesting broad storage access.\n'
    if platform != "windows":
        files["README.md"] = f"""# {title} Companion

Generated with Companion Launcher {VERSION}, using the **{platform}** host.
Shared implementation comes from pinned packages; GameAdapter.cs supplies the game's rules.
No engine, game assets or ROM converter is bundled.

Build with `dotnet build -c Release`. Desktop requires .NET 8; Android requires .NET 10,
the Android workload, Android SDK and JDK 21. SDK paths can be passed as MSBuild properties.
The local feed is in nuget.config; nuget.org supplies framework/Avalonia dependencies.
Keep packages.lock.json and use locked restore in CI.

Desktop: choose the native executable (Browse…); settings save as soon as they change. Add actual engine settings/session
arguments in GameAdapter.cs. Android: replace the placeholder Activity and validate
app-private game assets; readiness deliberately stays disabled until that integration exists.
Use Android's document picker for imports, not broad filesystem permissions.

RetroAchievements and the controller manager come from the Companion.Launcher.RetroAchievements
and Companion.Launcher.Input packages; the runtime awards achievements and reads companion-input.ini.
Preserve released save/settings namespaces when migrating an existing game.
""" + ("" if platform == "android" else """
RecompLauncher: fill in `repo` and the ROM dumps in recomplauncher.json, then check it with
scripts/check_recomplauncher.py from Companion Launcher. Its setup step runs this launcher with
--recomplauncher-prepare and no window; PrepareAsync in GameAdapter.cs does the work.
""")
    if platform != "android":
        files["recomplauncher.json"] = json.dumps(
            recomplauncher_manifest(game_id, title, platform, repo, rom_extensions, dumps), indent=2, ensure_ascii=False) + "\n"
    output.mkdir(parents=True, exist_ok=False)
    for relative, contents in files.items():
        (output / relative).parent.mkdir(parents=True, exist_ok=True)
        (output / relative).write_text(contents, encoding="utf-8", newline="\n")
    return output


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--id", required=True, help="stable lowercase game ID")
    parser.add_argument("--title", required=True)
    parser.add_argument("--output", required=True, type=Path, help="new directory only")
    parser.add_argument("--feed", type=Path, default=ROOT / "packages")
    parser.add_argument("--platform", choices=("windows", "desktop", "android"), default="windows")
    parser.add_argument("--repo", help="GitHub OWNER/NAME whose releases RecompLauncher installs")
    parser.add_argument("--rom-extension", action="append", dest="rom_extensions", help="accepted ROM extension (repeatable; default sfc and smc)")
    parser.add_argument("--dump", action="append", default=[], help="supported dump as NAME:SIZE:CRC32 of the unheadered data (repeatable)")
    args = parser.parse_args()
    try:
        result = create(args.id, args.title, args.output, args.feed, args.platform, repo=args.repo,
                        rom_extensions=tuple(args.rom_extensions or ("sfc", "smc")),
                        dumps=tuple(parse_dump(value) for value in args.dump))
    except (ValueError, OSError) as error:
        parser.exit(1, str(error) + "\n")
    print(json.dumps({"created": str(result), "launcherVersion": VERSION, "gameId": args.id}))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
