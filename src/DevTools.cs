using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // Developer-only level select, off unless [Developer] Enabled = true. The release build
    // gates the game's own level select off; this turns it back on:
    //   F10  opens level select (the main menu's level button is also forced on)
    // Only the level-select flag is forced. Forcing the cheats flags as well unsettled the
    // game, and the developer cheats panel did not work, so both were dropped.
    static class DevTools
    {
        static Type _cheatsType;
        static Type _menuType;
        static MemberRef _levelSelectField;
        static MemberRef _levelButtonField;
        static float _nextSearch;
        static Component _cheats;
        static Component _menu;

        public static void Apply(Harmony harmony)
        {
            if (!Plugin.DevEnabled.Value)
                return;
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

            if (_menuType != null)
                _levelButtonField = Il2.Field(_menuType, "selectLevelButton");
            Plugin.Log.LogWarning("Developer tools are ON: F10 opens level select.");
        }

        static bool ReturnTrue(ref bool __result)
        {
            __result = true;
            return false;
        }

        public static void Tick()
        {
            if (!Plugin.DevEnabled.Value)
                return;
            try
            {
                Find();
                ForceLevelSelect();
                if (Input.GetKeyDown(KeyCode.F10))
                    OpenLevelSelect();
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
        // field and show the main menu's level button.
        static void ForceLevelSelect()
        {
            if (_cheats != null)
                _levelSelectField?.SetValue(_cheats, true);
            if (_menu != null && _levelButtonField?.GetValue(_menu) is Component button && button != null
                && _menu.gameObject.activeInHierarchy && !button.gameObject.activeSelf)
                button.gameObject.SetActive(true);
        }

        static void OpenLevelSelect()
        {
            if (_menu != null && _menu.gameObject.activeInHierarchy)
            {
                Invoke(_menu, "ShowLevelSelection");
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
