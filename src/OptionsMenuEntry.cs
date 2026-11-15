using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace DereliktVR
{
    // A "VR Options" entry in the game's own Options menu (main menu and pause menu). It is a
    // clone of the Credits button, so it has the game's look, sound and highlight, placed
    // just above Credits and wired into the up/down navigation. Choosing it opens the VR
    // options menu on top; the game's panel ignores input until that closes.
    static class OptionsMenuEntry
    {
        static global::UI.UiButton _entry;
        static IntPtr _entryPanel;
        static global::UI.UiOptionsPanel _openedFrom;
        static bool _loggedAdded;
        static bool _loggedFailure;

        public static void Apply(Harmony harmony)
        {
            Patch(harmony, "SetupButtons");
            Patch(harmony, "OnEnable");
        }

        static void Patch(Harmony harmony, string name)
        {
            var method = AccessTools.Method(typeof(global::UI.UiOptionsPanel), name);
            if (method == null)
            {
                Plugin.Log.LogWarning("UiOptionsPanel." + name + " was not found; no VR entry in the game's options.");
                return;
            }

            try
            {
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(OptionsMenuEntry), nameof(Postfix)));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not patch UiOptionsPanel." + name + ": " + ex.Message);
            }
        }

        static void Postfix(global::UI.UiOptionsPanel __instance)
        {
            try
            {
                AddEntry(__instance);
            }
            catch (Exception ex)
            {
                if (_loggedFailure)
                    return;
                _loggedFailure = true;
                Plugin.Log.LogWarning("Could not add VR Options to the game's options menu: " + ex.Message);
            }
        }

        static void AddEntry(global::UI.UiOptionsPanel panel)
        {
            global::UI.UiButton template = panel.creditsButton ?? panel.languageButton;
            if (template == null)
                return;

            if (_entry == null || _entryPanel != panel.Pointer)
            {
                GameObject clone = UnityEngine.Object.Instantiate(template.gameObject, template.transform.parent, false);
                clone.name = "VR Options Button";

                // The Credits label is localized and its click is serialized to Credits;
                // strip both so it shows our text and only runs our action.
                var behaviours = clone.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < behaviours.Length; i++)
                {
                    MonoBehaviour behaviour = behaviours[i];
                    if (behaviour != null && Il2.ClassName(behaviour).Contains("Localize"))
                        UnityEngine.Object.DestroyImmediate(behaviour);
                }

                UnityEngine.UI.Button unityButton = clone.GetComponent<UnityEngine.UI.Button>();
                if (unityButton != null)
                    unityButton.onClick = new UnityEngine.UI.Button.ButtonClickedEvent();

                _entry = clone.GetComponent<global::UI.UiButton>();
                clone.transform.SetSiblingIndex(template.transform.GetSiblingIndex());
                _entryPanel = panel.Pointer;
            }

            if (_entry == null)
                return;
            _entry.gameObject.SetActive(true);
            global::UI.UiOptionsPanel owner = panel;
            _entry.Init(
                DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() => OpenFrom(owner))),
                DelegateSupport.ConvertDelegate<Il2CppSystem.Action<global::UI.UiNavigateElement>>(
                    new Action<global::UI.UiNavigateElement>(element => owner.OnHighlighted(element))));

            string templateText = template.buttonLabel != null ? template.buttonLabel.text : null;
            bool upper = !string.IsNullOrEmpty(templateText) && templateText == templateText.ToUpperInvariant();
            _entry.SetLabel(upper ? "VR OPTIONS" : "VR Options", false);

            // Up/down: insert between Credits and whatever was above it.
            global::UI.UiNavigateElement above = template.TopNeighbour;
            if (above != null && above.Pointer == _entry.Pointer)
                above = _entry.TopNeighbour;
            _entry.SetTopNeighbour(above);
            _entry.SetBottomNeighbour(template);
            if (above != null)
                above.SetBottomNeighbour(_entry);
            template.SetTopNeighbour(_entry);

            if (!_loggedAdded)
            {
                _loggedAdded = true;
                Plugin.Log.LogInfo("Added VR Options to the game's options menu.");
            }
        }

        static void OpenFrom(global::UI.UiOptionsPanel panel)
        {
            _openedFrom = panel;
            if (panel != null)
                panel._ignoreInput = true;
            VrOptions.OpenMenu();
        }

        // Called when the VR options menu closes.
        public static void Closed()
        {
            if (_openedFrom != null)
                _openedFrom._ignoreInput = false;
            _openedFrom = null;
        }
    }
}
