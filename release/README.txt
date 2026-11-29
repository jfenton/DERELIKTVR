DERELIKT VR (Unofficial)
========================

An unofficial VR mod for DERELIKT (Steam release). Full 6DoF head tracking in stereo 3D,
motion-controller aiming with one or two hands, controller haptics when you fire (a
heavier kick for heavier guns, felt in both hands when you hold the gun two-handed), a
holster at your side, physical reloading (magazines from your hip, a pump shotgun loaded a
shell at a time) and thumbstick movement. The HUD floats in front of you and the crosshair sits where your gun points;
with no gun drawn a dot shows where your hand points. You use things (buttons, pickups,
terminals) by pointing the crosshair or dot at them and pressing B.
Menus, inventory, pause screens and cutscenes appear on a large floating screen.

Not affiliated with or endorsed by the developers of DERELIKT.


REQUIREMENTS
------------
- DERELIKT, full release on Steam, for Windows.
- A PC VR headset with an OpenXR runtime set as active: SteamVR (including ALVR and
  Steam Link), Meta Quest Link / Air Link, or Virtual Desktop. Start your runtime
  before the game.


INSTALL
-------
1. In Steam, right-click DERELIKT > Manage > Browse local files.
2. Extract everything in this zip into that folder, so winhttp.dll sits next to
   DERELIKT.exe. Allow it to merge into any existing BepInEx folder.
3. Launch the game from Steam with your headset connected.

The FIRST launch takes a few minutes before the game appears, while the mod loader
prepares the game. Later launches are quick, and it repeats this only after game updates.


FIRST SETUP
-----------
Two settings depend on you and your headset; check them in the first few minutes:
- IPD scale: how large the world feels (default 1.9). Lower it if the world feels like
  a toy, raise it if it feels huge or your eyes strain. 1 is your headset's own IPD.
- Eye height: how tall you stand (default 1, the game's own height).
In game: hold X to pause, then Options > VR Options, Section "Tracking", and use the
arrows on IPD scale and Eye height. Changes save straight away. With a keyboard,
;  ' change the IPD scale and [  ] the eye height while you play.


CONTROLS (Quest / Touch layout; other controllers map to the nearest equivalents)
--------
Right trigger ............. Fire
Left grip near the barrel . Hold the gun with both hands
Right grip at your side ... Let go to holster the gun (it hangs on your hip); grip
                            again there to draw it
Left grip on the magazine . Pull the magazine out
Left grip at your side .... Take a fresh magazine or shotgun shell; let go there to
                            put one back. Dropped magazines stay on the floor: grip
                            next to one, or point at it, grip and flick back
Left grip on the fore-end . Shotgun pump: pull back to cock, push forward
Either grip on a ladder ... Anchors that hand to the ladder: pull down to climb up,
                            push up to climb down, move sideways to shift across;
                            climb hand over hand. To get off, pull yourself
                            over the ledge at the top, or off to the side. Grip
                            a ladder you have used to climb back on
Left stick ................ Move (in the direction you are looking)
Left stick click .......... Sprint (until you stop moving, or click again)
Right stick left/right .... Turn
Right stick click ......... Crouch
A (tap) ................... Jump
A (hold) .................. Inventory
B ......................... Use / interact / advance dialogue
Y (tap) ................... Switch weapon
Y (hold) .................. Flashlight on / off (it shines where your left hand points)
X (tap) ................... Drop the magazine (other guns reload as normal)
X (hold) .................. Pause menu (its Options has VR Options)

Menus and floating screen:
  Point a controller at the screen and pull the trigger to click there (it also presses
  E, which loading screens wait for). Pulling the trigger while pointing away from the
  screen presses Enter instead. Pull the other hand's trigger to switch hands.
  Either thumbstick moves through menu items; A confirms (and advances dialogue),
  B goes back.

Keyboard:
  F8 ....... Recenter the view (and move the floating screen in front of you). Your
             headset's own recenter (hold the Meta / system button) works too.
  F9 ....... Spectator camera on / off (smoothed view on the desktop window, for
             recording); Shift+F9 switches Follow / Tripod
  [  ] ..... Lower / raise your in-game head height
  {  } ..... Lower / raise the game's render resolution (PSX look) in steps of 50
  -  = ..... Move the gun back / forward in your hand (1 cm steps)
  ,  . ..... Shrink / grow the HUD panel; with Shift, bring it nearer / push it away
  ;  ' ..... Lower / raise the stereo separation (IPD scale, steps of 0.05)


SETTINGS
--------
Most settings can be changed in game from VR Options, in the game's own Options menu:
eye height, IPD, weapon size, turning, HUD, gamma, reverb and more. All settings are
also in this file after the first launch:
  BepInEx\config\derelikt.vr.cfg
Edit it while the game is closed. Useful entries:
  [Controllers] SwapHands ..... true for left-handed play
  [Controllers] GunPitch ...... tilt of the gun relative to the controller
  [Controllers] TriggerHaptics  vibration strength when firing (0 turns it off)
  [Controllers] HolsterDrop ... how low (m below your head) counts as "at your side"
  [Controllers] WeaponSmoothing  smoothing of gun tracking (0 off)
  [HUD] Distance / Width ...... size and distance of the HUD panel
  [Graphics] IpdScale ......... stereo separation (1 = your headset's IPD)
  [Graphics] Gamma ............ above 1 brightens the darks, below 1 darkens them
  [Controllers] WeaponScale ... size of the guns (default 1.3)
  [Audio] DefaultReverb ....... room reverb (Off turns it off)
  [Locomotion] SnapTurnDegrees  e.g. 30 for snap turning instead of smooth turning
  [Screen] Distance / Width ... size and distance of the floating screen
  [Spectator] Enabled ......... smoothed spectator view on the desktop window (F9)
  [Spectator] Mode ............ Follow (trails your head) or Tripod (stays put)
  [Spectator] Fov ............. horizontal field of view, degrees (default 80)
  [Spectator] PositionSmoothing / RotationSmoothing  seconds; 0.15 to 0.4 suits video
  [Spectator] LockRoll ........ keep the horizon level (default true)


RECORDING FOOTAGE
-----------------
Turn on the spectator camera (F9, or VR Options > Camera). During gameplay the game
window then shows a steady, smoothed view instead of your raw head movement; menus and
cutscenes look as normal. Shift+F9 switches to Tripod, which drops the camera where you
stand; press it twice to drop it somewhere new.
Suggested capture: OBS Studio with Game Capture on the DERELIKT window, a 16:9 window
(e.g. 2560x1440), 60 fps, NVENC with CQP 18 to 20.


TROUBLESHOOTING
---------------
- Flat game, nothing in the headset: start SteamVR (or your OpenXR runtime) first, and
  check that it is the active OpenXR runtime. With no VR runtime or headset when the game
  starts, the mod switches itself off and the game plays as normal; restart the game
  once your headset is connected.
- Something wrong: send BepInEx\LogOutput.log from the game folder with your report.
- If a game update breaks the mod, the loader rebuilds itself on the next launch; if it
  still fails, check for a new version of this mod.


DISCLAIMER
----------
- Unofficial fan-made mod. Not affiliated with, endorsed by or supported by the
  developers or publishers of DERELIKT. Don't report mod problems to them; uninstall the
  mod before reporting a problem with the game.
- DERELIKT and its names, logos and characters belong to their respective owners. Other
  product names (Steam, SteamVR, Meta Quest, Valve Index, OpenXR) are trademarks of their
  owners and are used only to describe compatibility.
- The mod does not include or redistribute the game's code, assets or files, and needs a
  legitimately owned copy of the game. It changes the running game in memory and does
  not modify the game's files on disk.
- The VR gun models in BepInEx\plugins\DereliktVR\guns were made from scratch for this
  mod. They contain no textures: the mod uses the texture and material from your own
  installed copy of the game.
- USE AT YOUR OWN RISK. Provided "as is", without warranty of any kind (see LICENSE.txt).
  Back up your saves first. VR can cause motion sickness, disorientation or eye strain:
  clear your play space, take breaks, and stop if you feel unwell. The authors are not
  liable for any damage, injury or loss arising from its use.


UNINSTALL
---------
Delete these from the game folder: winhttp.dll, doorstop_config.ini, .doorstop_version,
the dotnet folder, the BepInEx folder and DereliktVR-README.txt. Then verify the game's
files in Steam if you like (Properties > Installed Files > Verify).
