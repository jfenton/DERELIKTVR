using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace DereliktVR
{
    // A "VR Options" entry in the game's own Options menu (from the main menu and the pause
    // menu), just above Credits. It is a clone of a neighbouring button, so it has the game's
    // look, sound and highlight, wired into the up/down navigation. Choosing it opens the VR options menu on
    // top; the game's panel ignores input until that closes.
    static class OptionsMenuEntry
    {
        static readonly Dictionary<IntPtr, global::UI.UiButton> _entries = new Dictionary<IntPtr, global::UI.UiButton>();
        static global::UI.UiPanelWithButtonNavigation _openedFrom;
        static readonly HashSet<string> _loggedAdded = new HashSet<string>();
        static bool _loggedFailure;

        public static void Apply(Harmony harmony)
        {
            Patch(harmony, typeof(global::UI.UiOptionsPanel), "SetupButtons", nameof(OptionsPostfix));
            Patch(harmony, typeof(global::UI.UiOptionsPanel), "OnEnable", nameof(OptionsPostfix));
        }

        static void Patch(Harmony harmony, Type type, string name, string postfix)
        {
            var method = AccessTools.Method(type, name);
            if (method == null)
            {
                Plugin.Log.LogWarning(type.Name + "." + name + " was not found; no VR entry there.");
                return;
            }

            try
            {
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(OptionsMenuEntry), postfix));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not patch " + type.Name + "." + name + ": " + ex.Message);
            }
        }

        static void OptionsPostfix(global::UI.UiOptionsPanel __instance)
        {
            Guard(() => AddEntry(__instance, __instance.creditsButton ?? __instance.languageButton, true, "options menu"));
        }

        static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                if (_loggedFailure)
                    return;
                _loggedFailure = true;
                Plugin.Log.LogWarning("Could not add VR Options to the game's menu: " + ex.Message);
            }
        }

        // above: the entry goes just above `template` (Credits); otherwise just below it
        // (the pause menu's Options).
        static void AddEntry(global::UI.UiPanelWithButtonNavigation panel, global::UI.UiButton template, bool above, string where)
        {
            if (panel == null || template == null)
                return;

            _entries.TryGetValue(panel.Pointer, out global::UI.UiButton entry);
            if (entry == null)
            {
                GameObject clone = UnityEngine.Object.Instantiate(template.gameObject, template.transform.parent, false);
                clone.name = "VR Options Button";

                // The template's label is localized and its click is serialized to its own
                // action; strip both so it shows our text and only runs ours.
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

                entry = clone.GetComponent<global::UI.UiButton>();
                int index = template.transform.GetSiblingIndex();
                clone.transform.SetSiblingIndex(above ? index : index + 1);
                _entries[panel.Pointer] = entry;
            }

            if (entry == null)
                return;
            entry.gameObject.SetActive(true);
            global::UI.UiPanelWithButtonNavigation owner = panel;
            entry.Init(
                DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() => OpenFrom(owner))),
                DelegateSupport.ConvertDelegate<Il2CppSystem.Action<global::UI.UiNavigateElement>>(
                    new Action<global::UI.UiNavigateElement>(element => owner.OnHighlighted(element))));

            string templateText = template.buttonLabel != null ? template.buttonLabel.text : null;
            bool upper = !string.IsNullOrEmpty(templateText) && templateText == templateText.ToUpperInvariant();
            entry.SetLabel(upper ? "VR OPTIONS" : "VR Options", false);

            // Up/down: in between the template and its neighbour on that side.
            if (above)
            {
                global::UI.UiNavigateElement neighbour = template.TopNeighbour;
                if (neighbour != null && neighbour.Pointer == entry.Pointer)
                    neighbour = entry.TopNeighbour;
                entry.SetTopNeighbour(neighbour);
                entry.SetBottomNeighbour(template);
                if (neighbour != null)
                    neighbour.SetBottomNeighbour(entry);
                template.SetTopNeighbour(entry);
            }
            else
            {
                global::UI.UiNavigateElement neighbour = template.BottomNeighbour;
                if (neighbour != null && neighbour.Pointer == entry.Pointer)
                    neighbour = entry.BottomNeighbour;
                entry.SetBottomNeighbour(neighbour);
                entry.SetTopNeighbour(template);
                if (neighbour != null)
                    neighbour.SetTopNeighbour(entry);
                template.SetBottomNeighbour(entry);
            }

            if (_loggedAdded.Add(where))
                Plugin.Log.LogInfo("Added VR Options to the game's " + where + ".");
        }

        static CanvasGroup _hiddenGroup;
        static float _hiddenAlpha = 1f;

        static void OpenFrom(global::UI.UiPanelWithButtonNavigation panel)
        {
            if (panel != null && panel.TryCast<global::UI.UiOptionsPanel>() != null)
            {
                // A submenu of the game's own, opened and closed as its Sound menu is.
                NativeVrOptions.Open(panel);
                return;
            }

            _openedFrom = panel;
            if (panel != null)
            {
                panel._ignoreInput = true;
                // VR Options is a screen of its own: the game's options panel is hidden behind
                // it until it closes.
                try
                {
                    CanvasGroup group = panel.GetComponent<CanvasGroup>() ?? panel.gameObject.AddComponent<CanvasGroup>();
                    _hiddenGroup = group;
                    _hiddenAlpha = group.alpha;
                    group.alpha = 0f;
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning("Could not hide the options menu behind VR Options: " + ex.Message);
                }
            }
            VrOptions.OpenMenu();
        }

        // Called when the VR options menu closes.
        public static void Closed()
        {
            global::UI.UiPanelWithButtonNavigation panel = _openedFrom;
            _openedFrom = null;
            if (_hiddenGroup != null)
            {
                _hiddenGroup.alpha = _hiddenAlpha < 0.5f ? 1f : _hiddenAlpha;
                _hiddenGroup = null;
            }
            if (panel == null)
                return;
            panel._ignoreInput = false;
            try
            {
                // Choosing the entry runs the game's own "chosen" handling, which can hide the
                // panel as for any submenu; nothing brought it back when ours closed, which
                // left a blank screen. Shown again here.
                CanvasGroup group = panel.GetComponent<CanvasGroup>();
                if (!panel.gameObject.activeInHierarchy || (group != null && group.alpha < 0.5f))
                {
                    if (!panel.gameObject.activeSelf)
                        panel.gameObject.SetActive(true);
                    panel.ShowPanel();
                    Plugin.Log.LogInfo("Options menu shown again after VR Options.");
                }
                else
                {
                    Plugin.Log.LogInfo("Options menu still showing after VR Options (active, alpha "
                        + (group != null ? group.alpha.ToString("0.00") : "n/a") + ").");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not show the options menu again: " + ex.Message);
            }
        }
    }
}
