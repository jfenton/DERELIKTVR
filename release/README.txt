DERELIKT VR
===========

An unofficial VR mod for DERELIKT (Steam release). Full 6DoF head tracking in stereo 3D,
motion-controller aiming and thumbstick movement. Menus, inventory, pause screens and
cutscenes appear on a large floating screen.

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
Right grip ................ Aim
Left grip (two-handed gun)  Steady the gun with your left hand
Left stick ................ Move (in the direction you are looking)
Right stick left/right .... Turn
Right stick up/down ....... Next / previous weapon
Right stick click ......... Crouch
A ......................... Use / interact
B / Y ..................... Next / previous weapon
X ......................... Reload

Menus and floating screen:
  Point a controller at the screen to move the cursor; the trigger presses Enter
  (and E, which loading screens wait for).
  Pull the other hand's trigger to switch the pointer to that hand.

Keyboard:
  F8 ....... Recenter the view (and move the floating screen in front of you)
  [  ] ..... Lower / raise your in-game head height
  {  } ..... Lower / raise the game's render resolution (PSX look) in steps of 50
  -  = ..... Move the gun back / forward in your hand (1 cm steps)
  F9 ....... Toggle right-stick movement: the right stick moves you where you look,
             the left stick turns and flicks weapons


SETTINGS
--------
After the first launch, settings are in:
  BepInEx\config\visuwyg.derelikt.vr.cfg
Edit it while the game is closed. Useful entries:
  [Controllers] SwapHands ..... true for left-handed play
  [Controllers] GunPitch ...... tilt of the gun relative to the controller
  [Controllers] FireHaptics ... vibration strength when firing (0 turns it off)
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
