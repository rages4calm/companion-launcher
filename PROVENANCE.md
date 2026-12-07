# Provenance

The Companion-specific UI and workflows were created for Carl Prewitt Jr.'s game projects.
This extraction follows the existing EarthBound Companion purple layout and the shared
patterns used in Zelda's custom Companion UI. It is a new generic library boundary, not
a copy of any game's engine, ROM hack, artwork or setup pipeline.

Read-only sources used to establish that boundary:

- EarthBound Companion `Companion/Program.cs`, `Settings.cs`, `GameLaunch.cs`,
  `HostRuntime.cs`, `AchievementProfiles.cs` and `Ports/UI/MainView.cs`.
- Zelda Companion `Companion/Theme.cs`, `MainForm.cs` and `Install.cs`.
- The separate CompanionAchievements native C library and schema-v1 tooling.

Zelda's older repaired RadzPrower launcher is a separate historical component of that
game project; it is not included in this new template. No third-party launcher GUI was
imported. Windows Forms and .NET are the platform frameworks used by this first host.

The demo's three catalog entries and static progress fixture are synthetic examples from
CompanionAchievements/examples/trail (MIT), included to verify interchange without game
content. SampleEngine is a newly written process fixture.

The initial extraction did not modify an existing game repository, installed launcher,
save or asset. The shared source is now public at https://github.com/rages4calm/companion-launcher.
Portable UI and Android activity support are additive; the Windows Forms implementation is retained.

## 0.4.0

The RetroAchievements, controller and recomp-helper additions were designed after reading
these projects **read-only**: Illusion of Gaia, Lagoon (SNES and X68000 editions) and
EarthBound. None of them was edited. The rcheevos request shapes follow the public
RetroAchievements client protocol; no rcheevos source is included. Controller diagrams are
original vector paths drawn for this kit. No Kenney, Xelu or platform-holder artwork is
included. The 8BitDo SN30 Pro USB behaviour was checked on a real pad through SDL3 and
against public sources listed in [CONTROLLERS.md](CONTROLLERS.md). All test data
(controllers, the RetroAchievements server, saves and ROM bytes) is synthetic.
