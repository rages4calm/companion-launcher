# Controllers

Package `Companion.Launcher.Input` (0.4.0) adds a Controller page to both shells. It shows a
large drawing of the player's controller, lights it up live and lets the player change what
each button does. It has no GUI dependency, so shells and tests share one engine. The game's
own runtime reads the result. The launcher does not need to be running, and nothing creates
virtual controllers, installs drivers or depends on Steam Input.

## Four separate things

| Concept | Example | Where it lives |
| --- | --- | --- |
| Physical position | `South` (bottom face button) | `PhysicalControl`; values equal SDL3 `SDL_GamepadButton`, plus 100/101 for triggers and 110–117 for stick directions |
| Printed label | `A` on Xbox, `B` on SNES, `✕` on PlayStation | `ControllerLayout` and `PromptSets`; visual only |
| Original button | the game's `snes.b` | `InputActionDefinition` declared by the adapter |
| Action binding | `snes.b = south` | `ControllerProfile.Bindings` |

Choosing a layout or a set of button labels never changes a binding. The 8BitDo SN30 Pro USB
case below depends on this.

## Identification (not a whitelist)

`ControllerIdentifier.Identify` uses evidence in order of trust:

1. A **manual choice** saved for this device. Its confidence is `Manual`.
2. A **known VID:PID**. This is `Exact`, except for IDs that many products share.
3. A **name** pattern, such as "8BitDo", "SN30 Pro", "DualSense" or "Pro Controller". This is `Likely`.
4. The **controller type SDL3 reports**, such as XBOX360, PS5 or NINTENDO_SWITCH_PRO. This is `Likely`.
5. A **generic, position-based** layout. This is `Unknown`.

When identification is `Ambiguous` or `Unknown`, the page says so in the accent colour and
explains why. Players can always pick their real controller from the layout menu. Steam
Input's virtual pad (28de:11ff) is reported as `Ambiguous` and explained.

The device key is `vid:pid:name-slug`, for example `045e:028e:xbox-360-controller`. It is
shown as "USB ID 045e:028e" together with the SDL3 type and connection. Identical controllers
share a key; different models never collide. The C header's `ci_slug` matches the C#
`Slug` exactly, and both are tested against `tests/runtime/slug-vectors.txt`.

## 8BitDo SN30 Pro USB

Investigated with the actual pad on this machine. Through SDL3 it reports **045e:028e
"Xbox 360 Controller"**, which is the same ID and name as a genuine Microsoft Xbox 360 pad.
Public sources agree that in X-input mode 8BitDo pads present Microsoft's ID:

- the fwupd 8BitDo wiki;
- 8BitDo's product page and FAQ for the SN30 Pro USB;
- Dolphin issue 13329;
- RetroArch's `8Bitdo_Pro_SN30_USB.cfg` autoconfig;
- SDL commit a3a8fcef, which handles 8BitDo pads by name.

Nothing in the data tells them apart, so the kit does not guess:

- The pad starts with Xbox labels and is flagged *Uncertain*, with the reason given.
- The player chooses **8BitDo SN30 Pro USB** from the layout menu. That choice is saved for
  this device key only, and it relabels the diagram and prompts to SNES positions (B bottom,
  A right, Y left, X top).
- Bindings stay the same, because they are physical positions. A genuine Xbox 360 pad on
  another machine is unaffected, and an Xbox user who never opens the menu sees no change.
- If a firmware reports a name containing "8BitDo"/"SN30", identification moves to `Likely`
  automatically. In D-input mode the pad uses 8BitDo's own vendor ID (2dc8), which is
  identified as an 8BitDo pad directly.

## The page

- **Device menu and connection details.** Hot-plug is supported. "No controller" edits the
  default profile.
- **Layout menu:** Automatic, Xbox, Xbox 360, PlayStation (DualSense, DualShock 4,
  DualShock 3, DualSense Edge), Nintendo Switch, Joy-Con pair, Switch 2, SNES / Retro
  Nintendo, 8BitDo SN30 Pro USB, SN30 Pro / Pro+, SN30, Steam Deck, ROG Ally, AYN Odin 3, Generic
  and Custom. Custom lets the player pick the diagram and the labels separately.
- **Button labels:** Match layout, Xbox, PlayStation, Nintendo, SNES or Generic.
- **Test mode** never edits anything. **Remap** mode edits.
- **The diagram.** One family drawing per layout: Xbox, PlayStation, Switch, SNES, SN30 Pro,
  Generic and Handheld. Each has a top/rear inset for shoulders, triggers and paddles.
  - Controls the pad does not have are hidden. For example, Switch 2 and DualSense Edge
    show two rear buttons, not four.
  - Presses light up by physical position. Sticks show a live dot and triggers fill.
  - Click a control, or use the arrow keys and Enter, to open a compact editor.
  - The drawing scales uniformly, so hit regions stay aligned at any window size or DPI.
  - The binding list beside it stays in sync.
- **Capture.** Press a button, or hold a modifier then another button for a chord. Esc
  cancels, and so does the row's own button. It ends after 12 seconds without a press, and at once when a hat or
  button is one the game does not read on a plain joystick; the reason is shown at the row.
- **Guided setup (0.24.0)**, only for a game that loads mappings (`GamepadMappingsPath`). It is offered first for a
  controller SDL does not know, and as "Buttons mixed up?" for the others. See below.
- **Conflicts** ask: Swap (the other action takes the old button), Replace (the other action
  loses it) or Cancel.
- **Analog settings:** inner/outer deadzone and sensitivity per stick, axis inversion, stick
  swap, trigger deadzone and press point, and vibration on/off with strength and a test.
  Each setting appears only when the game's runtime says it implements it
  (`ControllerRuntimeFeatures`). A runtime that has no rumble shows no rumble switch.
- **Restore defaults** works per action or for the whole profile. "Use the default profile"
  forgets a device's own profile.
- **Player seats** appear only when the game declares `MaxPlayers > 1`.

Every edit is part of the launcher draft. Play and profile switches are blocked until the
player applies or reverts it, exactly like options.

## Storage and migration

- `controllers.json` sits under the adapter's data root, usually one file per game. It holds
  the default profile, one profile per device key and player seats. Writes are atomic and
  revision-checked, and unknown fields are preserved.
- A device profile is created only by the first edit made while that device is selected.
  The kit never overwrites another device's profile.
- On first run there is no file yet. The adapter's `ImportExisting` builds the document from
  the runtime's current files, for example snesrecomp's `[GamepadMap] Controls`, so existing
  players keep their exact mapping.
- Actions a game adds later get their defaults. Saved choices are never removed.
- Documents from a newer schema are refused rather than overwritten.

## Reaching the game

On Apply the adapter's `ExportToRuntime` writes what the runtime actually reads:

- **snesrecomp ports:** `SnesRecompGamepadMap.Write` produces the 12-name `Controls` line,
  and the samples also write `GamepadDeadzone` from the default profile. Only the default
  profile reaches those keys, because that runtime has no per-device concept.
- **psxrecomp ports:** `PsxRecompInput.Write` writes `input.ini`: `[mapping]` from the default profile, and
  `[mapping.<guid>]` for a controller whose SDL GUID is known (`ControllerProfile.DeviceGuid`). Write `[mapping]` first,
  because the runtime starts a controller's own section from it. Set `OneDeadzone`: that runtime has one stick deadzone.
  If the game comes with another deadzone than 10%, give it in `ControllerRuntimeFeatures.DefaultStick`.
- **Any runtime:** `CompanionInputIni.WriteFile` writes `companion-input.ini`, a flat INI
  holding every profile, device key and seat. `runtime/companion_input.h` is a
  single-header C99 reader with no allocation, threads or launcher dependency.
  - `ci_load`, `ci_profile_for(vid, pid, name)`, `ci_find_action`, `ci_apply_stick` and
    `ci_apply_trigger` use the same maths as the launcher preview.
  - Define `COMPANION_INPUT_SDL3` to get helpers that work directly on an `SDL_Gamepad`.

`tests/runtime/companion-input.golden.ini` is produced by the C# writer and read by the C
test, which keeps the two sides in step.

## Live input backends

- **SDL3** (`Sdl3ControllerBackend`) is loaded at run time from the game's own SDL3 library
  (`Sdl3SearchDirectories`), so the launcher identifies controllers exactly as the game
  will. It needs SDL 3.2 or newer. Without SDL3 the page still edits layouts and bindings,
  and it says live testing is off.
- **Plain joysticks (0.16.0).** A controller SDL3 has no gamepad mapping for is still played by a snesrecomp game
  as a *raw joystick*, so the page lists it too, as "Plain joystick (button numbers)". The game reads its raw button
  N (0–14) as this kit's control N, axes 0–1 as the left stick, 2–3 as the right stick and 4–5 as the triggers, so
  the page labels each control by that number ("Button 3", "Axis 0−") and bindings mean the same in game. Buttons
  above 14, axes above 5 and hats are not read by the game; the page names them when a joystick has any. Hot-plug
  works as for gamepads. The player can still pick another layout for its labels. Tested with an SDL virtual
  joystick that SDL does not map as a gamepad (`COMPANION_TEST_SDL3=<folder with SDL3>` runs it; CI skips it).
- **Guided setup (0.24.0).** For a game that plays controllers only through SDL's gamepad API, a controller without a
  mapping does nothing. The setup asks for up to 21 controls in turn, skipping the ones the joystick cannot have, and reads
  the raw joystick (`IGamepadMappingBackend`): an answer counts when the control is let go, measured against where it
  rests. The result is one line in SDL's own format, the format of `gamecontrollerdb.txt`:
  `GUID,name,a:b2,dpup:h0.1,lefttrigger:a4,leftx:a0,…,crc:xxxx,platform:Windows,`. The GUID has its checksum bytes set to
  zero and carries them as `crc:`, as SDL expects. Lines for other controllers and platforms, and comments, are kept. The
  launcher uses the file at once, and that controller's bindings start from the defaults, since the old ones meant
  other buttons. "Remove its setup" takes the line out. Android's own input has no raw joysticks, so it is not offered there.
  Tested with an SDL virtual joystick, up to SDL reading the written file; not with a real unknown controller.
- **Simulated** (`SimulatedControllerBackend`) is for tests and `--smoke-test` only. The
  page labels it *SIMULATED CONTROLLERS*.
- **Android** (0.14.0, `AndroidControllers` in `Companion.Launcher.Android`) reads controllers
  through Android's own input: device add/remove, key events and stick/trigger/hat axes, fed into
  a `FedControllerBackend`. The page lists connected pads, tests buttons live and rumbles where
  the pad has a motor. Pads are identified by their USB IDs, so a DualSense still shows ✕ ○.
  Android names face buttons by position (its `BUTTON_A` is the bottom button), which matches
  this kit's South/East/West/North; a few Nintendo-layout pads report theirs by label instead,
  depending on the driver. The game reads the profiles at start-up as on desktop.

## Verified vs expected

| Device | Status |
| --- | --- |
| 8BitDo SN30 Pro USB (X-input, 045e:028e) | **Seen on real hardware** through SDL3: ID, name and type confirmed. Labels, override and export verified with the simulated pad that reports the same data |
| Xbox 360 / One / Series, Elite | Expected from documented IDs and SDL3 types; simulated only |
| DualShock 3/4, DualSense, DualSense Edge | Expected; simulated only |
| Switch Pro, Joy-Con, Switch 2 Pro | Expected. Switch 2 has no fixed ID in the table, so name and type are used. Not verified on hardware |
| 8BitDo D-input (2dc8:*) | Expected; simulated only |
| Steam Deck, ROG Ally | Expected; simulated only |
| AYN Odin 3 (2020:0111, 2020:0112) | Expected from [another project's fix](https://github.com/Droid-Deck/DroidDeck/pull/4431); simulated only. Other handhelds share these IDs, so the device model must be "Odin3" too |
| Other Android handhelds with back buttons | Expected: two extra buttons, "C" and "Z"; simulated only |
| Unknown pads | Generic position-based layout; covered by tests |

Hardware testing still needed: pads other than the SN30 Pro USB, rumble strength on real
motors, Bluetooth connections, more than one pad at once, and the Linux/macOS SDL3 builds.

## Button prompt artwork

All diagrams are original vector paths drawn for this kit; no third-party art is included.
Kenney's input prompts and Xelu's controller prompts were **not bundled**. If a game wants
them, check the licence file inside the exact download first and record it in that game's
provenance notes.
