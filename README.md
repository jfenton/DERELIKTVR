# DERELIKT VR (Unofficial)

An unofficial PC VR mod for the excellent old-school survival horror game
[DERELIKT](https://store.steampowered.com/app/3810510/)). It was already a fantastic
title, taking inspiration from System Shock 2, Alien Resurrection and Doom 3 and now you
can experience it in VR! This mod  includes 6-DoF stereo head tracking, steroscopy/depth,
full motion-controller support, two-handed gun wielding, haptic feedback, gun holstering,
a HUD and an in-world crosshair. It also includes gravity glove style magazine pickup, 
"physical" gun reloading, and more!

This VR mod is not in any way affiliated with or endorsed by the incredible developers, publishers or
artists behind DERELIKT. The mod contains none of the game's files.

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
- Gamma for the 3D world, through the game's own tonemapper.
- Correct colours on every runtime: the headset images use an sRGB swapchain, and on
  runtimes that convert colours (Meta Link, Virtual Desktop) the picture is declared as
  Rec.709, so they match what SteamVR shows.

**Tracking**

- 6DoF head tracking with recentering on F8, and the headset's own recenter (for example
  holding the Meta button) is followed automatically.
- Room scale: walking in your room moves the character through the game's own collision,
  so you cannot walk through walls and the body stays under the headset.
- Adjustable in-game eye height.

**Weapons**

- The gun follows the right controller's grip, with light smoothing, an adjustable pitch
  and a forward/back offset you can dial in while playing. Weapon size is adjustable
  (1.3x by default), magazines included.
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
- Physical reloading. Pull the seated magazine out with your other hand, or press X to
  drop it; take a fresh one from your hip (grip with your off hand down at your side) and
  push it into the well. A magazine keeps the rounds it holds, in your hand or on the floor.
- Dropped magazines stay where they fall. Grip next to one to pick it up, or point your
  open hand at it, grip and flick back to pull it to you (gravity glove). Let go of a
  magazine or shell at your hip to put it back in the pouch.
- Shotgun: pump it by hand (grip the fore-end, pull back to cock, push forward); load it a
  shell at a time from your hip into the port under the receiver.
- The grenade launcher's drum turns as you fire and can be spun by hand.
- An optional overlay shows the grab zones (VR Options > Weapons > Show grab zones).
- Controller haptics on firing (stronger for heavier guns, and on the steadying hand when
  two-handed) and for the game's own haptic events.
- The flashlight shines from the left hand; hold Y to switch it on and off.
- Ladders climb VR style: a held grip anchors your hand to the ladder, so pulling down
  lifts you, pushing up lowers you and moving sideways shifts you across the ladder. Climb
  hand over hand. To get off, pull yourself over the ledge at the top (or away from the
  ladder, or out past its side) and you let go there. Grip the ladder again to climb back
  on. The stick still climbs too.

**Audio**

- A default room reverb under the game's own sound (VR Options > Audio), kept off music,
  menus and dialogue.
- Explosions play at full volume within 8 m instead of fading from 1 m.

**Movement**

- Thumbstick movement in the direction you look, smooth or snap turning, sprint, crouch
  and jump. "Swap thumbsticks" in VR Options moves you with the gun-hand stick instead.

**Interface**

- VR Options, a submenu of the game's own Options menu (from the main menu or the pause
  menu), in the game's own style: eye height, IPD, weapon size, grab zones, holster
  height, turning, HUD, menu screen, render resolution, gamma, reverb and the spectator
  camera. Settings save as you change them.
- The HUD (health, ammo, prompts) is drawn at full resolution into its own head-locked
  layer, so small text stays sharp. It hides during the game's screen fades.
- Menus, inventory, pause, loading screens and cutscenes show on a floating screen. Either
  controller's laser points and clicks; the thumbsticks, A and B also navigate, which
  covers screens that ignore the mouse.
- A spectator camera for recording: the desktop window shows a smoothed, level view that
  follows your head, or a fixed tripod view, at a set field of view. It re-aims the game's
  own window cameras only while they render, so it costs no extra render
  (`Spectator.cs`).

**Packaging**

- Ships as an overlay zip that is extracted into the game folder. It bundles BepInEx
  unmodified and a small preloader patcher that works around an Il2CppInterop bug with
  Unity 6000.4 (see below).

## Install

**Requirements**

- DERELIKT, full release on Steam, for Windows.
- A PC VR headset with an OpenXR runtime set as active: SteamVR (including ALVR and Steam
  Link), Meta Quest Link / Air Link, or Virtual Desktop's own runtime. Start your runtime
  before the game; the game waits a few seconds for the headset.

**Steps**

1. In Steam, right-click DERELIKT > Manage > Browse local files.
2. Extract everything in the release zip into that folder, so `winhttp.dll` sits next to
   `DERELIKT.exe`. Allow it to merge into any existing `BepInEx` folder.
3. Launch the game from Steam with your headset connected.

The first launch may take a few minutes before the game appears, while the mod loader
prepares the game. Later launches are quick, and it repeats this only after game updates.

**Uninstall:** delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, the
`dotnet` folder, the `BepInEx` folder and `DereliktVR-README.txt` from the game folder.
Then verify the game's files in Steam if you like (Properties > Installed Files > Verify).

## First setup

Two settings depend on you and your headset, so check them in the first few minutes:

- **IPD scale** (stereo separation): how large the world feels. The default is 1.9,
  which suits the game's scale for most people. If the world feels like a toy, lower it;
  if it feels huge or your eyes strain, raise it. 1 uses your headset's own IPD.
- **Eye height**: how tall you stand in the game. The default is 1, the game's own
  height. Lower it if doorways and railings feel too low for you, raise it if you feel
  short.

To change them in game: press **X (hold)** to pause, then **Options > VR Options**. Use
the Section dial at the top to pick **Tracking**, then the arrows on **IPD scale** and
**Eye height**. Changes apply as you make them and are saved straight away. With a
keyboard, `;` / `'` lower and raise the IPD scale and `[` / `]` the eye height while
you play.

## Controls

Quest / Touch layout; Valve Index and Windows Mixed Reality controllers map to the nearest
equivalents.

| Control | Action |
|---|---|
| Right trigger | Fire |
| Left grip near the barrel | Hold the gun with both hands |
| Right grip at your side | Let go to holster the gun; grip again there to draw it |
| Left grip on the seated magazine | Pull the magazine out |
| Left grip at your side | Take a fresh magazine (or a shotgun shell); let go there to put one back |
| Left grip on the shotgun's fore-end | Pump: pull back to cock, push forward |
| Left hand pointed at a dropped magazine, grip, flick back | Pull it to your hand |
| Either grip on a ladder | Anchors that hand to the ladder: pull down to climb up, push up to climb down, move sideways to shift across; pull yourself over the top or off to the side to get off |
| Left stick | Move, in the direction you are looking |
| Left stick click | Sprint, until you stop moving or click again |
| Right stick left / right | Turn |
| Right stick click | Crouch |
| B | Use / interact / advance dialogue |
| A (tap) | Jump |
| A (hold) | Inventory |
| X (tap) | Drop the magazine (guns without one reload as normal) |
| X (hold) | Pause menu (its Options has VR Options) |
| Y (tap) | Switch weapon |
| Y (hold) | Flashlight on / off (shines where your left hand points) |

**Menus and the floating screen:** point a controller at the screen and pull the trigger
to click there (it also presses E, which loading screens wait for). Pulling the trigger
while pointing away from the screen presses Enter instead. Pull the other hand's trigger
to switch hands. Either thumbstick moves through menu items; A confirms and advances
dialogue, B goes back.

**Keyboard**

| Key | Action |
|---|---|
| F8 | Recenter the view and move the floating screen in front of you |
| F9 | Spectator camera on / off (smoothed desktop view for recording); Shift+F9 switches Follow / Tripod |
| `[` / `]` | Lower / raise your in-game eye height |
| `{` / `}` | Lower / raise the game's render resolution (PSX look), in steps of 50 |
| `-` / `=` | Move the gun back / forward in your hand, 1 cm steps |
| `,` / `.` | Shrink / grow the HUD panel; with Shift, bring it nearer / push it away |
| `;` / `'` | Lower / raise the stereo separation (IPD scale), steps of 0.05 |

Keys that change a setting save it immediately.

## Settings

Most settings can be changed in game from VR Options (in the game's Options menu). All of
them are in
`BepInEx\config\derelikt.vr.cfg` after the first launch; edit that file while the game is
closed. Every entry is documented in the file; the useful ones:

| Section | Entry | Default | What it does |
|---|---|---|---|
| Tracking | HeightScale | 1 | In-game eye height; 1 is the game's own |
| Controllers | SwapHands | false | Left-handed play |
| Controllers | GunPitch | 90 | Tilt of the gun relative to the controller grip |
| Controllers | GunOffsetZ | -0.26 | Gun forward/back in the hand, metres |
| Controllers | TriggerHaptics | 0.8 | Vibration in the gun hand when firing; 0 turns it off |
| Controllers | HolsterDrop | 0.5 | How far below your head (m) counts as "at your side" |
| Controllers | WeaponSmoothing | 0.03 | Gun tracking smoothing time constant (s); 0 is off |
| Controllers | WeaponScale | 1.3 | Size of the guns and their magazines |
| Controllers | ShowGrabZones | false | Draw the off-hand grab zones on the gun, for tuning |
| Locomotion | SnapTurnDegrees | 0 | e.g. 30 for snap turning; 0 is smooth turning |
| Locomotion | RightStickMove | false | Swap thumbsticks: move with the gun-hand stick |
| HUD | Enabled | true | HUD panel in the headset |
| HUD | Distance / Width | 0.8 / 1.3 | HUD panel size and distance, metres |
| Screen | Distance / Width | 2.5 / 3 | Floating screen size and distance, metres |
| Graphics | RasterizationHeight | 1850 | PSX render height; 0 keeps the game's own |
| Graphics | IpdScale | 1.9 | Stereo separation; 1 is your headset's IPD |
| Graphics | Gamma | 1 | Above 1 lifts the darks of the 3D world, below 1 lowers them |
| Graphics | ColorSpace | 2 | Colour space declared to Meta Link / Virtual Desktop; 2 is Rec.709, 0 leaves it to the runtime |
| Audio | DefaultReverb | Hallway | Room reverb under the game's sounds; Off turns it off |
| Audio | ExplosionFullVolumeDistance | 8 | Explosions play at full volume within this many metres; 0 keeps the game's |
| Spectator | Enabled | false | Smoothed spectator view on the desktop window (F9) |
| Spectator | Mode | Follow | Follow trails your head; Tripod stays where it was dropped |
| Spectator | Fov | 80 | Horizontal field of view of the spectator view, degrees |
| Spectator | PositionSmoothing | 0.25 | Follow position smoothing time constant (s); 0 follows exactly |
| Spectator | RotationSmoothing | 0.3 | Follow rotation smoothing (s); looking up/down is smoothed twice as much |
| Spectator | LockRoll | true | Keep the horizon level, ignoring head tilt |

## Recording footage

Turn on the spectator camera with F9 (or VR Options > Camera). During gameplay the game
window then shows a steady view that trails your head with smoothing and a level horizon,
instead of the raw head-locked mirror. Menus, pauses and cutscenes look as normal (that frame
is also what the floating screen in the headset shows). Shift+F9 switches to Tripod, which
drops the camera where you stand; press it twice to drop it somewhere new.

Suggested capture: OBS Studio with Game Capture on the DERELIKT window, sized 16:9 (for
example 2560x1440), 60 fps, NVENC with CQP 18 to 20.

## How it integrates

This mod is a [BepInEx 6](https://github.com/BepInEx/BepInEx) plugin that talks to the
headset directly through the OpenXR loader, so it works with any OpenXR runtime (SteamVR,
ALVR, Steam Link, Meta Quest Link and Air Link, Virtual Desktop)
without the game having any VR support of its own.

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
- **Weapons** (`ControllerPose.cs`). Patches on `WeaponsController` place the weapon root
  at the controller grip and suppress the flat-screen camera bob, sway and zoom. The
  weapons' aim, hitscan ray and projectile spawn are redirected to the gun barrel, and
  fire, reload and weapon switching go through `PlayerController`'s own input handlers.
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
  Unity 6000.4 games, and `UnityEngine.CoreModule` then fails to load ("Duplicate type
  with name '<>O'"), which stops every plugin. The preloader patcher finds the broken
  assemblies with System.Reflection.Metadata and writes repaired copies with Mono.Cecil to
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
  check that it is the active OpenXR runtime. With no runtime or headset at startup, the mod
  disables itself (no patches at all) and the game runs unmodified; restart the game once
  the headset is connected.
- **Something wrong:** `BepInEx\LogOutput.log` in the game folder says what the mod did;
  include it with any report.
- **After a game update:** the loader regenerates its interop on the next launch and the
  patcher repairs it again. If the mod still fails, the game's code may have changed in a
  way that needs a new version.

## Disclaimer

- **Unofficial.** DERELIKT VR (Unofficial) is a fan-made mod. It is not affiliated with,
  endorsed by or supported by the developers or publishers of DERELIKT. Please don't send
  bug reports about the mod to them; uninstall the mod before reporting a problem with the
  game.
- **Trademarks.** DERELIKT and its names, logos and characters belong to their respective
  owners. Steam, SteamVR, Meta Quest, Valve Index, OpenXR and other product names are
  trademarks of their respective owners and are used only to describe compatibility.
- **No game content.** The mod does not include or redistribute the game's code, assets or
  files, and it needs a legitimately owned copy of the game to do anything. It works by
  modifying the running game in memory. It never modifies or replaces the game's files on
  disk.
- **VR gun models.** The gun models in `release/guns/` that required modification in order
  to separate gun and magazine were (almost) perfectly re-created for this mod to preserve
  the artist's intent, and ease distribution of this mod. Their texture coordinates and
  vertex shading were fitted to the game's own texture so that it maps onto them. They
  include no textures: at runtime the mod uses the texture and material from your own
  installed copy of the game.
- **Rights holders.** If you hold rights in DERELIKT and object to anything in this
  project, open an issue or contact the maintainers and it will be addressed or removed
  promptly.
- **Use at your own risk.** The software is provided "as is", without warranty of any kind
  (see the [licence](LICENSE)). Modding can break saves or stop the game working, so back
  up your saves first. VR can cause motion sickness, disorientation or eye strain. Clear
  your play space, take breaks, and stop if you feel unwell. The authors are not liable
  for any damage, injury or loss arising from its use.

## Licence

DERELIKT VR (Unofficial) is released under the [MIT License](LICENSE).

Third-party components bundled in the release are listed in
`release/THIRD-PARTY-NOTICES.txt`: BepInEx and its components (LGPL-2.1, LGPL-3.0, MIT,
Apache-2.0) and the Khronos OpenXR loader (Apache-2.0).
