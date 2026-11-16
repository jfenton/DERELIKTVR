DERELIKT VR
===========

An unofficial VR mod for DERELIKT (Steam release). Full 6DoF head tracking in stereo 3D,
motion-controller aiming with one or two hands, controller haptics when you fire (a
heavier kick for heavier guns, felt in both hands when you hold the gun two-handed), a
holster at your side and thumbstick movement. The HUD floats in front of you and the crosshair sits where your gun points;
with no gun drawn a dot shows where your hand points. You use things (buttons, pickups,
terminals) by pointing the crosshair or dot at them and pressing A.
Menus, inventory, pause screens and cutscenes appear on a large floating screen.

Not affiliated with or endorsed by the developers of DERELIKT.


REQUIREMENTS
------------
- DERELIKT, full release on Steam, for Windows.
- A PC VR headset with an OpenXR runtime set as active. SteamVR works, which includes
  Quest headsets over Steam Link, Air Link or Virtual Desktop when routed through SteamVR.
  Start SteamVR (or your runtime) before the game.


INSTALL
-------
1. In Steam, right-click DERELIKT > Manage > Browse local files.
2. Extract everything in this zip into that folder, so winhttp.dll sits next to
   DERELIKT.exe. Allow it to merge into any existing BepInEx folder.
3. Launch the game from Steam with your headset connected.

The FIRST launch takes a few minutes before the game appears, while the mod loader
prepares the game. Later launches are quick, and it repeats this only after game updates.


CONTROLS (Quest / Touch layout; other controllers map to the nearest equivalents)
--------
Right trigger ............. Fire
Left grip near the barrel . Hold the gun with both hands
Right grip at your side ... Let go to holster the gun (it hangs on your hip); grip
                            again there to draw it
Either grip on a ladder ... Anchors that hand to the ladder: pull down to climb up,
                            push up to climb down, move sideways to shift across;
                            climb hand over hand. To get off, pull yourself
                            over the ledge at the top, or off to the side. Grip
                            a ladder you have used to climb back on
Left stick ................ Move (in the direction you are looking)
Left stick click .......... Sprint (until you stop moving, or click again)
Right stick left/right .... Turn
Right stick up/down ....... Next / previous weapon
Right stick click ......... Crouch
A ......................... Use / interact / advance dialogue
B ......................... Jump
Y (tap) ................... Switch weapon
Y (hold) .................. Flashlight on / off (it shines where your left hand points)
X ......................... Reload
Left menu button .......... VR options menu

Menus and floating screen:
  Point a controller at the screen and pull the trigger to click there (it also presses
  E, which loading screens wait for). Pulling the trigger while pointing away from the
  screen presses Enter instead. Pull the other hand's trigger to switch hands.
  Either thumbstick moves through menu items; A confirms (and advances dialogue),
  B goes back.

Keyboard:
  F7 ....... Open / close the VR options menu
  F8 ....... Recenter the view (and move the floating screen in front of you). Your
             headset's own recenter (hold the Meta / system button) works too.
  [  ] ..... Lower / raise your in-game head height
  {  } ..... Lower / raise the game's render resolution (PSX look) in steps of 50
  -  = ..... Move the gun back / forward in your hand (1 cm steps)
  ,  . ..... Shrink / grow the HUD panel; with Shift, bring it nearer / push it away
  ;  ' ..... Lower / raise the stereo separation (IPD scale, steps of 0.05)
  F9 ....... Toggle right-stick movement: the right stick moves you where you look,
             the left stick turns and flicks weapons


SETTINGS
--------
Most settings can be changed in game from the VR options menu (F7, the left
controller's menu button, or VR Options in the game's own Options menu): eye height, IPD, gun position, turning, HUD size and more.
It pauses the game while open. All settings are also in this file after the first launch:
  BepInEx\config\derelikt.vr.cfg
Edit it while the game is closed. Useful entries:
  [Controllers] SwapHands ..... true for left-handed play
  [Controllers] GunPitch ...... tilt of the gun relative to the controller
  [Controllers] FireHaptics ... vibration strength when firing (0 turns it off)
  [Controllers] HolsterDrop ... how low (m below your head) counts as "at your side"
  [Controllers] WeaponSmoothing  smoothing of gun tracking (0 off)
  [HUD] Distance / Width ...... size and distance of the HUD panel
  [HUD] Reticle / ReticleScale  the in-world crosshair
  [HUD] FlipVertical ......... true if the HUD appears upside down
  [Graphics] IpdScale ......... stereo separation (1 = your headset's IPD)
  [Locomotion] SnapTurnDegrees  e.g. 30 for snap turning instead of smooth turning
  [Screen] Distance / Width ... size and distance of the floating screen
  [Screen] MenuTrigger ........ Click, for menus that need a mouse click
  [Tracking] RoomScale ........ false to stop real-world walking moving your character


TROUBLESHOOTING
---------------
- Flat game, nothing in the headset: start SteamVR (or your OpenXR runtime) first, and
  check that it is the active OpenXR runtime.
- Something wrong: send BepInEx\LogOutput.log from the game folder with your report.
- If a game update breaks the mod, the loader rebuilds itself on the next launch; if it
  still fails, check for a new version of this mod.


UNINSTALL
---------
Delete these from the game folder: winhttp.dll, doorstop_config.ini, .doorstop_version,
the dotnet folder, the BepInEx folder and DereliktVR-README.txt. Then verify the game's
files in Steam if you like (Properties > Installed Files > Verify).
