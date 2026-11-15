using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // Developer-only overrides, off unless [Developer] Enabled = true. They unlock the game's
    // own testing tools, which the release build gates off:
    //   F10        level select (main menu button forced on; the key opens it directly)
    //   Shift+F10  unlock every player cheat (the save folder is backed up first)
    //   F11        the developer cheats panel (spawn weapons/enemies, free camera,
    //              invulnerability, endless ammo, insights, documents, map download)
    static class DevTools
    {
        static Type _cheatsType;
        static Type _menuType;
        static MemberRef _cheatsEnabledField;
        static MemberRef _levelSelectField;
        static MemberRef _cheatUiField;
        static MemberRef _levelButtonField;
        static float _nextSearch;
        static Component _cheats;
        static Component _menu;
        static bool _loggedForced;
        static GameObject _panel;

        // True while the developer cheats panel is showing.
        public static bool PanelOpen
        {
            get
            {
                try
                {
                    return Plugin.DevEnabled.Value && _panel != null && _panel.activeInHierarchy;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public static void Apply(Harmony harmony)
        {
            if (!Plugin.DevEnabled.Value)
                return;
            _cheatsType = Il2.FindType("Testing.CheatsUi");
            _menuType = Il2.FindType("UI.MainMenuController");
            if (_cheatsType != null)
            {
                _cheatsEnabledField = Il2.Field(_cheatsType, "_AreCheatsEnabled_k__BackingField");
                _levelSelectField = Il2.Field(_cheatsType, "_IsLevelSelectEnabled_k__BackingField");
                _cheatUiField = Il2.Field(_cheatsType, "cheatUi");
                Patch(harmony, AccessTools.Method(_cheatsType, "DetermineCheatsAvailability"));
                Patch(harmony, AccessTools.PropertyGetter(_cheatsType, "AreCheatsEnabled"));
                Patch(harmony, AccessTools.PropertyGetter(_cheatsType, "IsLevelSelectEnabled"));
            }

            if (_menuType != null)
                _levelButtonField = Il2.Field(_menuType, "selectLevelButton");
            Plugin.Log.LogWarning("Developer tools are ON: F10 level select, Shift+F10 unlock all cheats, F11 developer cheats panel.");
        }

        static void Patch(Harmony harmony, MethodInfo method)
        {
            if (method == null)
                return;
            try
            {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(DevTools), nameof(ReturnTrue)));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Developer tools could not patch " + method.Name + ": " + ex.Message);
            }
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
                ForceFlags();
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                if (Input.GetKeyDown(KeyCode.F10))
                {
                    if (shift)
                        UnlockAllCheats();
                    else
                        OpenLevelSelect();
                }

                if (Input.GetKeyDown(KeyCode.F11))
                    ToggleCheatsPanel();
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

        // IL2CPP inlines the auto-property getters at most call sites, so the patches alone
        // are not enough: also set the backing fields and show the menu's level button.
        static void ForceFlags()
        {
            if (_cheats != null)
            {
                _cheatsEnabledField?.SetValue(_cheats, true);
                _levelSelectField?.SetValue(_cheats, true);
            }

            if (_menu != null && _levelButtonField?.GetValue(_menu) is Component button && button != null
                && _menu.gameObject.activeInHierarchy && !button.gameObject.activeSelf)
                button.gameObject.SetActive(true);

            if (!_loggedForced && (_cheats != null || _menu != null))
            {
                _loggedForced = true;
                Plugin.Log.LogInfo("Developer tools: cheats UI " + (_cheats != null) + ", main menu " + (_menu != null) + ".");
            }
        }

        static void OpenLevelSelect()
        {
            if (_menu != null && _menu.gameObject.activeInHierarchy)
            {
                Invoke(_menu, "ShowLevelSelection");
                Plugin.Log.LogInfo("Developer tools: level select opened from the main menu.");
                return;
            }

            if (_cheats != null)
            {
                Invoke(_cheats, "OpenLevelSelection");
                Plugin.Log.LogInfo("Developer tools: level select opened from the cheats UI.");
                return;
            }

            Plugin.Log.LogInfo("Developer tools: no main menu or cheats UI to open level select from.");
        }

        static void ToggleCheatsPanel()
        {
            if (_cheats == null)
            {
                Plugin.Log.LogInfo("Developer tools: the cheats UI is not in this scene.");
                return;
            }

            GameObject panel = _cheatUiField?.GetValue(_cheats) as GameObject;
            _panel = panel;
            bool open = panel == null || !panel.activeSelf;
            if (open)
            {
                if (!_cheats.gameObject.activeSelf)
                    _cheats.gameObject.SetActive(true);
                panel?.SetActive(true);
                Invoke(_cheats, "EnableUi");
            }
            else
            {
                Invoke(_cheats, "DisableUi");
                panel.SetActive(false);
            }

            Plugin.Log.LogInfo("Developer tools: cheats panel " + (open ? "opened" : "closed") + ".");
        }

        static void UnlockAllCheats()
        {
            Type cheatType = Il2.FindType("GameData.CheatType");
            Type container = Il2.FindType("GameData.GameDataContainer");
            Type message = Il2.FindType("MessageSystem.UnlockCheatMessage");
            Type manager = Il2.FindType("MessageSystem.MessageManager");
            object settings = container != null ? AccessTools.Property(container, "GameSettings")?.GetValue(null, null) : null;
            if (cheatType == null || settings == null || message == null || manager == null)
            {
                Plugin.Log.LogWarning("Developer tools: cheat types or settings were not found; nothing unlocked.");
                return;
            }

            BackupSaves();
            MethodInfo isUnlocked = AccessTools.Method(settings.GetType(), "IsCheatUnlocked");
            MethodInfo setData = AccessTools.Method(message, "SetData");
            MethodInfo send = AccessTools.Method(manager, "SendMessage");
            int unlocked = 0;
            foreach (object value in Enum.GetValues(cheatType))
            {
                if (isUnlocked != null && isUnlocked.Invoke(settings, new[] { value }) is bool already && already)
                    continue;
                // The game's own path, as entering the cheat code does: it records and saves it.
                object instance = Activator.CreateInstance(message);
                object filled = setData?.Invoke(instance, new[] { value }) ?? instance;
                send?.Invoke(null, new[] { filled });
                unlocked++;
            }

            Plugin.Log.LogInfo("Developer tools: unlocked " + unlocked + " cheats (" + Enum.GetValues(cheatType).Length + " in total).");
        }

        static void BackupSaves()
        {
            try
            {
                string data = Path.Combine(Application.persistentDataPath, "PersistentData");
                if (!Directory.Exists(data))
                    data = Application.persistentDataPath;
                string backup = data.TrimEnd('\\', '/') + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                Copy(data, backup);
                Plugin.Log.LogInfo("Developer tools: saves backed up to " + backup);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Developer tools: save backup failed (" + ex.Message + "); unlocking anyway.");
            }
        }

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (string directory in Directory.GetDirectories(from))
            {
                if (Path.GetFileName(directory).Contains("-backup-"))
                    continue;
                Copy(directory, Path.Combine(to, Path.GetFileName(directory)));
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
