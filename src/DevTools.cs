using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // Developer level select. The release build gates the game's own level select off; F10
    // pressed five times in quick succession turns it back on for the session and opens it
    // (the main menu's own level button stays hidden). Five presses keep a stray F10 from
    // opening it in normal play.
    // Only the level-select flag is forced. Forcing the cheats flags as well unsettled the
    // game, and the developer cheats panel did not work, so both were dropped.
    static class DevTools
    {
        const int Presses = 5;
        const float PressWindow = 0.6f;     // seconds allowed between presses

        static Type _cheatsType;
        static Type _menuType;
        static MemberRef _levelSelectField;
        static float _nextSearch;
        static Component _cheats;
        static Component _menu;
        static bool _unlocked;
        static int _pressCount;
        static float _lastPressAt;

        public static void Apply(Harmony harmony)
        {
            _cheatsType = Il2.FindType("Testing.CheatsUi");
            _menuType = Il2.FindType("UI.MainMenuController");
            if (_cheatsType != null)
            {
                _levelSelectField = Il2.Field(_cheatsType, "_IsLevelSelectEnabled_k__BackingField");
                MethodInfo getter = AccessTools.PropertyGetter(_cheatsType, "IsLevelSelectEnabled");
                if (getter != null)
                {
                    try
                    {
                        harmony.Patch(getter, prefix: new HarmonyMethod(typeof(DevTools), nameof(ReturnTrue)));
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning("Developer tools could not patch IsLevelSelectEnabled: " + ex.Message);
                    }
                }
            }
        }

        // Level select reads as enabled only once unlocked; until then the game's own value.
        static bool ReturnTrue(ref bool __result)
        {
            if (!_unlocked)
                return true;
            __result = true;
            return false;
        }

        public static void Tick()
        {
            try
            {
                if (Input.GetKeyDown(KeyCode.F10))
                {
                    float now = Time.unscaledTime;
                    _pressCount = now - _lastPressAt <= PressWindow ? _pressCount + 1 : 1;
                    _lastPressAt = now;
                    if (_pressCount >= Presses)
                    {
                        _pressCount = 0;
                        if (!_unlocked)
                        {
                            _unlocked = true;
                            Plugin.Log.LogInfo("Developer tools: level select unlocked for this session.");
                        }

                        _nextSearch = 0f;
                        Find();
                        ForceLevelSelect();
                        OpenLevelSelect();
                    }
                }

                if (!_unlocked)
                    return;
                Find();
                ForceLevelSelect();
                if (Input.GetKeyDown(KeyCode.F11))
                    NextPuzzle(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? -1 : 1);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Developer tools failed: " + ex.Message);
            }
        }

        static void Find()
        {
            if (Time.unscaledTime < _nextSearch)
                return;
            _nextSearch = Time.unscaledTime + 1f;
            if (_cheatsType != null && _cheats == null)
                _cheats = Il2.As(UnityEngine.Object.FindFirstObjectByType(Il2.TypeOf(_cheatsType), FindObjectsInactive.Include), _cheatsType) as Component;
            if (_menuType != null && _menu == null)
                _menu = Il2.As(UnityEngine.Object.FindFirstObjectByType(Il2.TypeOf(_menuType), FindObjectsInactive.Include), _menuType) as Component;
        }

        // IL2CPP inlines the auto-property getter at most call sites, so also set its backing
        // field.
        // Since the 26 Nov 2026 update the flag is static, so it is set even before a CheatsUi
        // instance exists.
        static void ForceLevelSelect()
        {
            try
            {
                Testing.CheatsUi._IsLevelSelectEnabled_k__BackingField = true;
            }
            catch (Exception)
            {
                if (_cheats != null)
                    _levelSelectField?.SetValue(_cheats, true);
            }
        }

        static void OpenLevelSelect()
        {
            if (_menu != null && _menu.gameObject.activeInHierarchy)
            {
                // Older builds had MainMenuController.ShowLevelSelection; the 26 Nov 2026
                // update removed it, but the level panel still opens on its message.
                if (_menu.GetType().GetMethod("ShowLevelSelection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null, Type.EmptyTypes, null) != null)
                    Invoke(_menu, "ShowLevelSelection");
                else
                    MessageSystem.MessageManager.SendMessage(new MessageSystem.ShowDemoLoadLevelPanelMessage().SetData(false));
                Plugin.Log.LogInfo("Developer tools: level select opened from the main menu.");
            }
            else if (_cheats != null)
            {
                Invoke(_cheats, "OpenLevelSelection");
                Plugin.Log.LogInfo("Developer tools: level select opened in game.");
            }
            else
            {
                Plugin.Log.LogInfo("Developer tools: nothing to open level select from here.");
            }
        }

        // ---- Puzzle teleport (unlocked only) ----------------------------------------------
        // F11 moves the player in front of the next puzzle in the loaded level (Shift+F11 the
        // previous one), facing it, to test the puzzles without playing up to them.

        static readonly string[] PuzzleTypes =
        {
            "Interactables.Keypad", "Interactables.SafeLock", "Interactables.ReactorPuzzleTrigger",
            "Interactables.GlyphPuzzleTrigger", "Interactables.ApcBatteryHatch", "Interactables.Terminal"
        };

        const float StandOff = 1.1f;        // metres from the puzzle to stand

        static int _puzzleIndex = -1;

        static void NextPuzzle(int step)
        {
            if (!HeadPosePatch.InGameplayNow())
            {
                Plugin.Log.LogInfo("Developer tools: load a level and be in gameplay to jump to puzzles.");
                return;
            }

            var puzzles = new System.Collections.Generic.List<KeyValuePair<string, Component>>();
            for (int t = 0; t < PuzzleTypes.Length; t++)
            {
                Type type = Il2.FindType(PuzzleTypes[t]);
                if (type == null)
                    continue;
                var found = UnityEngine.Object.FindObjectsByType(Il2.TypeOf(type), FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                var ofType = new System.Collections.Generic.List<Component>();
                for (int i = 0; i < found.Length; i++)
                {
                    if (Il2.As(found[i], type) is Component c && c != null)
                        ofType.Add(c);
                }

                // A stable order within each kind, so F11 walks the same way every time.
                ofType.Sort((a, b) => string.CompareOrdinal(PathOf(a.transform), PathOf(b.transform)));
                string kind = PuzzleTypes[t].Substring(PuzzleTypes[t].IndexOf('.') + 1);
                for (int i = 0; i < ofType.Count; i++)
                    puzzles.Add(new KeyValuePair<string, Component>(kind, ofType[i]));
            }

            if (puzzles.Count == 0)
            {
                Plugin.Log.LogInfo("Developer tools: no puzzles in this level.");
                return;
            }

            _puzzleIndex = ((_puzzleIndex + step) % puzzles.Count + puzzles.Count) % puzzles.Count;
            KeyValuePair<string, Component> target = puzzles[_puzzleIndex];
            bool moved = TeleportTo(target.Value.transform);
            string given = GiveRequiredItems(target.Value);
            Plugin.Log.LogInfo("Developer tools: puzzle " + (_puzzleIndex + 1) + "/" + puzzles.Count + ": " + target.Key
                + " '" + PathOf(target.Value.transform) + "'" + (moved ? "" : " (no clear spot found; not moved)")
                + (given.Length > 0 ? "; gave " + given : "") + Code(target.Value) + ".");
        }

        // The code it opens with, where it has one, to test it without finding the note.
        static string Code(Component puzzle)
        {
            try
            {
                var keypad = puzzle.TryCast<Interactables.Keypad>();
                if (keypad != null)
                    return "; code " + keypad.digit1 + keypad.digit2 + keypad.digit3 + keypad.digit4;
                var terminal = puzzle.TryCast<Interactables.Terminal>();
                if (terminal != null && terminal.isLockedByPin)
                    return "; PIN " + terminal.digit1 + terminal.digit2 + terminal.digit3 + terminal.digit4;
                var safe = puzzle.TryCast<Interactables.SafeLock>();
                if (safe != null && safe.combination != null)
                {
                    var parts = new List<string>();
                    for (int i = 0; i < safe.combination.Count; i++)
                        parts.Add(safe.combination[i].ToString());
                    return "; combination " + string.Join("-", parts);
                }
            }
            catch (Exception)
            {
            }

            return "";
        }

        // What the puzzle needs to be used, put in the inventory if it is not there already:
        // a reactor's access item, and for a locked terminal the hacking tools.
        static string GiveRequiredItems(Component puzzle)
        {
            var needed = new List<string>();
            try
            {
                var reactor = puzzle.TryCast<Interactables.ReactorPuzzleTrigger>();
                if (reactor != null && !string.IsNullOrEmpty(reactor.requiredItemToAccess))
                    needed.Add(reactor.requiredItemToAccess);

                var terminal = puzzle.TryCast<Interactables.Terminal>();
                if (terminal != null && (terminal._isLocked || terminal.isLockedByPin))
                {
                    var popups = UnityEngine.Object.FindObjectsByType(Il2CppInterop.Runtime.Il2CppType.Of<global::UI.UiHackingToolSelectPopup>(),
                        FindObjectsInactive.Include, FindObjectsSortMode.None);
                    for (int i = 0; i < popups.Length; i++)
                    {
                        var popup = popups[i].TryCast<global::UI.UiHackingToolSelectPopup>();
                        if (popup == null || popup.items == null)
                            continue;
                        for (int k = 0; k < popup.items.Count; k++)
                        {
                            string id = popup.items[k]?.ItemId;
                            if (!string.IsNullOrEmpty(id) && !needed.Contains(id))
                                needed.Add(id);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Developer tools: could not read what the puzzle needs: " + ex.Message);
            }

            var given = new List<string>();
            try
            {
                var inventory = GameData.GameDataContainer.PlayerInventory;
                if (inventory == null)
                    return "";
                for (int i = 0; i < needed.Count; i++)
                {
                    if (inventory.HasItem(needed[i]))
                        continue;
                    if (inventory.TryAddItem(needed[i], 1, true))
                        given.Add(needed[i]);
                    else
                        Plugin.Log.LogWarning("Developer tools: could not add " + needed[i] + " to the inventory.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Developer tools: could not give items: " + ex.Message);
            }

            return string.Join(", ", given);
        }

        static string PathOf(Transform t)
        {
            string path = t.name;
            for (Transform p = t.parent; p != null; p = p.parent)
                path = p.name + "/" + path;
            return path;
        }

        // Stands the player on the floor a little way from the puzzle, on whichever side has
        // floor, room for the body and a clear line to it, and turns them to face it.
        static bool TeleportTo(Transform puzzle)
        {
            Transform body = ControllerPose.PlayerBody;
            CharacterController character = body != null ? body.GetComponent<CharacterController>() : null;
            if (character == null)
                return false;

            Vector3 at = puzzle.position;
            // A keypad is part of its door: the door and its frame are not in the way.
            Transform own = puzzle;
            for (Transform t = puzzle; t != null; t = t.parent)
            {
                if (t.name.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0)
                    own = t;
            }

            float radius = character.radius;
            float height = character.height;
            float[] distances = { StandOff, 0.8f, 1.5f };
            for (int d = 0; d < distances.Length; d++)
            {
                for (int i = 0; i < 8; i++)
                {
                    Vector3 side = Quaternion.AngleAxis(i * 45f, Vector3.up) * puzzle.forward;
                    side.y = 0f;
                    if (side.sqrMagnitude < 1e-4f)
                        side = Quaternion.AngleAxis(i * 45f, Vector3.up) * Vector3.forward;
                    side.Normalize();
                    if (TryStand(at, side * distances[d], body, own, radius, height, out Vector3 floorPoint))
                        return Place(body, character, floorPoint, at);
                }
            }

            return false;
        }

        static bool Ignored(Collider c, Transform body, Transform own)
        {
            return c == null || c.transform == body || c.transform.IsChildOf(body) || c.transform.IsChildOf(own);
        }

        static bool TryStand(Vector3 at, Vector3 offset, Transform body, Transform own, float radius, float height, out Vector3 floorPoint)
        {
            floorPoint = default;
            Vector3 spot = at + offset;
            var walls = Physics.RaycastAll(at, offset.normalized, offset.magnitude, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < walls.Length; k++)
            {
                if (!Ignored(walls[k].collider, body, own))
                    return false;
            }

            var floors = Physics.RaycastAll(spot + Vector3.up * 0.5f, Vector3.down, 3f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            bool found = false;
            for (int k = 0; k < floors.Length; k++)
            {
                if (Ignored(floors[k].collider, body, own) || floors[k].normal.y < 0.7f || floors[k].distance >= best)
                    continue;
                best = floors[k].distance;
                floorPoint = floors[k].point;
                found = true;
            }

            if (!found)
                return false;
            Vector3 bottom = floorPoint + Vector3.up * (radius + 0.05f);
            Vector3 top = floorPoint + Vector3.up * (height - radius);
            var overlaps = Physics.OverlapCapsule(bottom, top, radius, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < overlaps.Length; k++)
            {
                if (!Ignored(overlaps[k], body, own))
                    return false;
            }

            return true;
        }

        static bool Place(Transform body, CharacterController character, Vector3 floorPoint, Vector3 at)
        {
            // The capsule's bottom on the floor.
            Vector3 position = floorPoint - body.TransformVector(character.center) + Vector3.up * (character.height * 0.5f + character.skinWidth);
            Vector3 face = at - floorPoint;
            face.y = 0f;
            character.enabled = false;
            body.position = position;
            if (face.sqrMagnitude > 1e-4f)
                body.rotation = Quaternion.LookRotation(face.normalized, Vector3.up);
            character.enabled = true;
            // Look straight at it as well: the view's forward becomes the body's.
            HeadPosePatch.Recenter();
            return true;
        }

        static void Invoke(object target, string name)
        {
            MethodInfo method = AccessTools.Method(target.GetType(), name);
            if (method == null)
                Plugin.Log.LogWarning("Developer tools: " + target.GetType().Name + "." + name + " was not found.");
            else
                method.Invoke(target, null);
        }
    }
}
