# DERELIKT VR

An unofficial PC VR mod for [DERELIKT](https://store.steampowered.com/app/3810510/) (the
full Steam release, Windows). It adds full 6DoF stereo head tracking, motion-controller
aiming with one or two hands, haptic feedback when you fire, a holster at your side,
thumbstick locomotion, a HUD and an in-world crosshair. Menus, inventory, pause screens and cutscenes appear on a large
floating screen you can point at with a laser.

It is a [BepInEx 6](https://github.com/BepInEx/BepInEx) plugin that talks to the headset
directly through the OpenXR loader, so it works with any OpenXR runtime (SteamVR, including
Quest over Steam Link, Air Link or Virtual Desktop routed through SteamVR) without the game
having any VR support of its own.

Not affiliated with or endorsed by the developers of DERELIKT. The mod contains none of the
game's files.

## Features

**Rendering**
- True stereo rendering through the game's own PSX render pipeline: two eye cameras per
  game camera, with per-eye asymmetric projections from OpenXR, the sky corrected to the
  headset's field of view, and images handed to the OpenXR compositor through shared D3D11
  textures.
- Each eye is submitted with the exact pose it was rendered from, so the compositor's
  reprojection does not make the image swim.
- The game's PSX rasterization resolution can be raised or lowered live, which matters
  more in a headset than on a monitor.
- Adjustable stereo separation (IPD scale).

**Tracking**
- 6DoF head tracking with recentering on F8, and the headset's own recenter (for example
  holding the Meta button) is followed automatically.
- Room scale: walking in your room moves the character through the game's own collision,
  so you cannot walk through walls and the body stays under the headset.
- Adjustable in-game eye height.

**Weapons**
- The gun follows the right controller's grip, with light smoothing, an adjustable pitch
  and a forward/back offset you can dial in while playing.
- Two-handed hold: grab near the barrel with the left grip and the gun points from your
  right hand towards your left. Works with every gun except the wrench, the artifact and
  remote charges.
- Shots follow the gun barrel, for both hitscan and projectile weapons, and the game's
  crosshair is placed in the world where the barrel points. The game's own screen-centre
  crosshair is removed.
- Interacting (buttons, pickups, terminals, doors) uses the same reticle: whatever the
  barrel points at, or with no gun drawn, whatever your right hand points at, marked by a
  dot. The game's interact crosshair appears on things you can use.
- Holster and draw: let go of the grip with your hand at your side to holster (the gun
  hangs on your hip and cannot fire); grip at your side to draw. Uses each weapon's own
  holster and raise sounds.
- Controller haptics on firing (stronger for heavier guns, and on the steadying hand when
  two-handed) and for the game's own haptic events.
- The flashlight shines from the left hand; hold Y to switch it on and off.
- Ladders climb VR style: a held grip anchors your hand to the ladder, so pulling down
  lifts you, pushing up lowers you and moving sideways shifts you across the ladder. Climb
  hand over hand. To get off, pull yourself over the ledge at the top (or away from the
  ladder, or out past its side) and you let go there. Grip the ladder again to climb back
  on. The stick still climbs too.

**Movement**
- Thumbstick movement in the direction you look, smooth or snap turning, sprint, crouch
  and jump. F9 swaps to moving with the right stick.

**Interface**
- A VR options menu (F7, the left controller's menu button, or VR Options in the game's
  own Options menu) with every setting below:
  eye height, IPD, gun pitch and offset, smoothing, haptics, holster height, turning, HUD
  and reticle size, menu screen size, render resolution and more. It pauses the game and
  saves as you change things.
- The HUD (health, ammo, prompts) is drawn at full resolution into its own head-locked
  layer, so small text stays sharp. It hides during the game's screen fades.
- Menus, inventory, pause, loading screens and cutscenes show on a floating screen. Either
  controller's laser points and clicks; the thumbsticks, A and B also navigate, which covers
  screens that ignore the mouse.

**Packaging**
- Ships as an overlay zip that is extracted into the game folder. It bundles BepInEx
  unmodified and a small preloader patcher that works around an Il2CppInterop bug with
  Unity 6000.4 (see below).

## Install

**Requirements**
- DERELIKT, full release on Steam, for Windows.
- A PC VR headset with an OpenXR runtime set as active. SteamVR works, which includes
  Quest headsets over Steam Link, Air Link or Virtual Desktop when routed through SteamVR.
  Start SteamVR (or your runtime) before the game.

**Steps**
1. In Steam, right-click DERELIKT > Manage > Browse local files.
2. Extract everything in the release zip into that folder, so `winhttp.dll` sits next to
   `DERELIKT.exe`. Allow it to merge into any existing `BepInEx` folder.
3. Launch the game from Steam with your headset connected.

The first launch takes a few minutes before the game appears, while the mod loader
prepares the game. Later launches are quick, and it repeats this only after game updates.

**Uninstall:** delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, the
`dotnet` folder, the `BepInEx` folder and `DereliktVR-README.txt` from the game folder.
Then verify the game's files in Steam if you like (Properties > Installed Files > Verify).

## Controls

Quest / Touch layout; Valve Index and Windows Mixed Reality controllers map to the nearest
equivalents.

| Control | Action |
|---|---|
| Right trigger | Fire |
| Left grip near the barrel | Hold the gun with both hands |
| Right grip at your side | Let go to holster the gun; grip again there to draw it |
| Either grip on a ladder | Anchors that hand to the ladder: pull down to climb up, push up to climb down, move sideways to shift across; pull yourself over the top or off to the side to get off |
| Left stick | Move, in the direction you are looking |
| Left stick click | Sprint, until you stop moving or click again |
| Right stick left / right | Turn |
| Right stick up / down | Next / previous weapon |
| Right stick click | Crouch |
| A | Use / interact / advance dialogue |
| Left menu button | VR options menu |
| B | Jump |
| X | Reload |
| Y (tap) | Switch weapon |
| Y (hold) | Flashlight on / off (shines where your left hand points) |

**Menus and the floating screen:** point a controller at the screen and pull the trigger
to click there (it also presses E, which loading screens wait for). Pulling the trigger
while pointing away from the screen presses Enter instead. Pull the other hand's trigger to
switch hands. Either thumbstick moves through menu items; A confirms and advances dialogue,
B goes back.

**Keyboard**

| Key | Action |
|---|---|
| F7 | Open / close the VR options menu |
| F8 | Recenter the view and move the floating screen in front of you |
| `[` / `]` | Lower / raise your in-game eye height |
| `{` / `}` | Lower / raise the game's render resolution (PSX look), in steps of 50 |
| `-` / `=` | Move the gun back / forward in your hand, 1 cm steps |
| `,` / `.` | Shrink / grow the HUD panel; with Shift, bring it nearer / push it away |
| `;` / `'` | Lower / raise the stereo separation (IPD scale), steps of 0.05 |
| F9 | Toggle right-stick movement: the right stick moves you, the left stick turns |

Keys that change a setting save it immediately.

**Developer option:** with `[Developer] Enabled = true` in the settings file, F10 opens
the game's level select (from the main menu or in game). It is off by default.

## Settings

Most settings can be changed in game from the VR options menu (F7, the left menu
button, or VR Options in the game's Options menu). All of them are in `BepInEx\config\derelikt.vr.cfg` after the first launch; edit
that file while the game is closed. Every entry is documented in the file; the useful ones:

| Section | Entry | Default | What it does |
|---|---|---|---|
| Tracking | RoomScale | true | Real-world walking moves your character |
| Tracking | HeightScale | 0.75 | In-game eye height; 1 is the game's own |
| Controllers | SwapHands | false | Left-handed play |
| Controllers | GunPitch | 90 | Tilt of the gun relative to the controller grip |
| Controllers | GunOffsetZ | 0 | Gun forward/back in the hand, metres |
| Controllers | FireHaptics | 0.8 | Vibration when firing; 0 turns it off |
| Controllers | HolsterDrop | 0.5 | How far below your head (m) counts as "at your side" |
| Controllers | HolsterOnHip | true | Holstered gun hangs on your hip; false hides it |
| Controllers | WeaponSmoothing | 0.03 | Gun tracking smoothing time constant (s); 0 is off |
| Controllers | FlashlightInHand | true | Flashlight in the left hand; false keeps it on the head |
| Locomotion | SnapTurnDegrees | 0 | e.g. 30 for snap turning; 0 is smooth turning |
| Locomotion | RightStickMove | false | Move with the right stick (also F9) |
| HUD | Enabled | true | HUD panel in the headset |
| HUD | Distance / Width | 1.0 / 0.9 | HUD panel size and distance, metres |
| HUD | Reticle / ReticleScale | true / 1 | In-world crosshair and its size |
| HUD | FlipVertical | false | Set true if the HUD appears upside down |
| Screen | Distance / Width | 2.5 / 3 | Floating screen size and distance, metres |
| Screen | MenuTrigger | Enter | `Click` makes the trigger only ever click |
| Graphics | RasterizationHeight | 0 | PSX render height; 0 keeps the game's own |
| Graphics | IpdScale | 1 | Stereo separation; 1 is your headset's IPD |
| Developer | Enabled | false | F10 opens the game's level select |

## How it integrates

The game is a Unity 6000.4 IL2CPP build using the HauntedPSX scriptable render pipeline,
with no VR support. The mod is loaded by BepInEx 6 (IL2CPP, .NET 6 / CoreCLR) and works
alongside the game rather than replacing any of it:

- **OpenXR without Unity XR.** `src/OpenXr/` binds the OpenXR loader directly (D3D11
  graphics binding) and runs the session, frame loop, swapchains, action sets and haptics
  on its own thread, which is attached to the IL2CPP domain. Unity's XR plug-ins are not
  used.
- **Stereo rendering** (`StereoRig.cs`). For the game's player camera and weapon camera it
  creates left/right eye cameras that render through the game's own pipeline into render
  textures, patching the pipeline's projection and sky setup for per-eye frustums. On the
  render thread the finished eyes are copied into keyed-mutex shared textures, which the
  OpenXR thread copies into its swapchains with the pose each was rendered from.
- **Head tracking** (`HeadPosePatch.cs`). A postfix on `PlayerController.LateUpdate` puts
  the headset pose on the player camera, folds room-scale steps into the game's own
  `CharacterController.Move`, and publishes the tracking origin that the controllers map
  through.
- **Weapons** (`ControllerPose.cs`). Patches on `WeaponsController` place the weapon root at
  the controller grip and suppress the flat-screen camera bob, sway and zoom. The weapons'
  aim, hitscan ray and projectile spawn are redirected to the gun barrel, and fire,
  reload and weapon switching go through `PlayerController`'s own input handlers.
- **Locomotion** (`Locomotion.cs`). The stick is written into the game's
  `InputFeature._movementVector`, so speed, collision and animation stay the game's own;
  use, crouch, jump and sprint go to the game's current control receiver.
- **Virtual screen and laser** (`OpenXrRuntime.cs`, `OpenXrRuntime.Pointer.cs`,
  `MenuPointer.cs`). Outside live gameplay the finished flat frame is captured and shown
  on a world-locked quad layer. Laser hits become Input System mouse and keyboard events,
  so the game's menus react as they would to a real mouse.
- **HUD and reticle** (`VrHud.cs`). The game's screen-space overlay UI is drawn a second
  time into a transparent texture and shown on a head-locked quad layer at full
  resolution. A copy of the game's crosshair is placed in the world at the gun's aim
  point.
- **Interop repair patcher** (`patcher/`). Il2CppInterop as shipped with BepInEx be.793
  writes the `NestedClass` metadata table of some generated assemblies out of order for
  Unity 6000.4 games, and `UnityEngine.CoreModule` then fails to load ("Duplicate type with
  name '<>O'"), which stops every plugin. The preloader patcher finds the broken assemblies
  with System.Reflection.Metadata and writes repaired copies with Mono.Cecil to
  `BepInEx/cache/DereliktVR-interop`. A load-context resolver then hands those copies out,
  because the originals are locked by the time patchers run.

## Building

The project builds against the game's own generated interop assemblies, so it expects to
live inside the game folder.

1. Install the [.NET SDK](https://dotnet.microsoft.com/download) (6.0 or newer).
2. Clone this repository into the game folder as `DereliktVR`:
   `...\steamapps\common\DERELIKT\DereliktVR`.
3. Install the release zip once (or BepInEx be.793 plus the built patcher) and launch the
   game once, so BepInEx generates `BepInEx\interop` and the patcher writes
   `BepInEx\cache\DereliktVR-interop`.
4. Build:

   ```
   dotnet build patcher\DereliktVR.InteropFix.csproj -c Release
   dotnet build src\DereliktVR.csproj -c Release
   ```

   Output goes to `build\patchers` and `build\plugins`. For a quick test, copy
   `build\plugins\DereliktVR.dll` into `BepInEx\plugins\DereliktVR\`.

**Packaging a release:** put the BepInEx zip in `vendor/` (see `vendor/README.md`), then
run `powershell -ExecutionPolicy Bypass -File package.ps1`. It builds both projects and
writes `dist\DERELIKT-VR-<version>.zip`, laid out relative to the game root. It refuses to
package anything generated per machine (interop, cache, config, logs) or any game file.

## Repository layout

| Path | Contents |
|---|---|
| `src/` | The plugin: entry point and settings (`Plugin.cs`), stereo, tracking, weapons, locomotion, HUD, menus |
| `src/OpenXr/` | OpenXR bindings, session and frame loop, controllers, virtual screen and laser |
| `patcher/` | The BepInEx preloader patcher that repairs the broken interop assemblies |
| `native/` | `openxr_loader.dll` (Khronos OpenXR loader 1.1.53) and the OpenXR headers |
| `layoutcheck/` | A small tool that checks the managed OpenXR struct layouts against the C headers |
| `release/` | The player README and third-party notices that go in the zip |
| `vendor/` | Where the BepInEx zip goes for packaging (not committed) |
| `package.ps1` | Builds and packages a release zip |

## Troubleshooting

- **Flat game, nothing in the headset:** start SteamVR (or your OpenXR runtime) first and
  check that it is the active OpenXR runtime.
- **Something wrong:** `BepInEx\LogOutput.log` in the game folder says what the mod did;
  include it with any report.
- **After a game update:** the loader regenerates its interop on the next launch and the
  patcher repairs it again. If the mod still fails, the game's code may have changed in a
  way that needs a new version.

## Licence

DERELIKT VR is released under the [MIT License](LICENSE).

Third-party components bundled in the release are listed in
`release/THIRD-PARTY-NOTICES.txt`: BepInEx and its components (LGPL-2.1, LGPL-3.0, MIT,
Apache-2.0) and the Khronos OpenXR loader (Apache-2.0).
