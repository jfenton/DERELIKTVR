using System;
using System.Reflection;
using Gameplay;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // The game's tutorial prompts ("Press Shift to sprint") in VR.
    //
    // Completing: the game clears a prompt inside its own input callbacks
    // (InputFeature.OnSprint and friends) when the action it waits for comes in. The VR
    // controls call the player's handlers directly (OnSprintOn, OnJump...), so those checks
    // never run. Performed() is called wherever the mod triggers a game action and does what
    // the keyboard path does: store the prompt's progress key, announce completion, reset the
    // input feature's tutorial state, and hide the prompt if it is still up shortly after.
    //
    // Text: prompts name their key through TutorialConfig.GetActionString; in VR that
    // returns the controller button instead.
    static class Tutorial
    {
        static object _input;
        static MemberRef _showingField;
        static MemberRef _actionField;
        static MemberRef _saveKeyField;
        static MethodInfo _reset;
        static float _hideCheckAt = -1f;
        static float _lookStartYaw = float.NaN;

        public static void Apply(Harmony harmony)
        {
            Type input = Il2.FindType("Core.InputFeature");
            if (input != null)
            {
                _showingField = Il2.Field(input, "_showingTutorialPrompt");
                _actionField = Il2.Field(input, "_tutorialAction");
                _saveKeyField = Il2.Field(input, "_tutorialSaveKey");
                _reset = AccessTools.Method(input, "ResetTutorial");
            }

            if (_showingField == null || _actionField == null)
                Plugin.Log.LogWarning("InputFeature tutorial state was not found. VR controls cannot complete tutorial prompts.");

            MethodInfo text = AccessTools.Method(typeof(TutorialConfig), "GetActionString");
            if (text != null)
                harmony.Patch(text, postfix: new HarmonyMethod(typeof(Tutorial), nameof(ActionStringPostfix)));
            MethodInfo show = AccessTools.Method(typeof(UI.TutorialPrompt), "ShowPrompt");
            if (show != null)
                harmony.Patch(show, postfix: new HarmonyMethod(typeof(Tutorial), nameof(ShowPromptPostfix)));
            Plugin.Log.LogInfo("Patched tutorial prompts for VR controls.");
        }

        // From Locomotion's InputFeature.Update prefix, every frame.
        public static void Remember(object input)
        {
            _input = input;
            try
            {
                if (!Showing(out InputActionType waiting))
                {
                    _lookStartYaw = float.NaN;
                    HideIfStale();
                    return;
                }

                // "Look around": the headset is how you look in VR.
                if (waiting == InputActionType.Look)
                {
                    float yaw = HeadPosePatch.HeadYaw;
                    if (float.IsNaN(_lookStartYaw))
                        _lookStartYaw = yaw;
                    else if (Mathf.Abs(Mathf.DeltaAngle(_lookStartYaw, yaw)) > 25f)
                        Performed(InputActionType.Look);
                }
            }
            catch (Exception)
            {
            }
        }

        static bool Showing(out InputActionType waiting)
        {
            waiting = InputActionType.AnyButton;
            if (_input == null || _showingField == null || _actionField == null)
                return false;
            if (!(_showingField.GetValue(_input) is bool showing) || !showing)
                return false;
            waiting = (InputActionType)_actionField.GetValue(_input);
            return true;
        }

        // A game action the VR controls just triggered.
        public static void Performed(InputActionType action)
        {
            try
            {
                if (!OpenXr.OpenXrRuntime.IsRunning || !Showing(out InputActionType waiting))
                    return;
                if (!Matches(waiting, action))
                    return;

                string key = _saveKeyField?.GetValue(_input) as string;
                if (!string.IsNullOrEmpty(key))
                    MessageSystem.MessageManager.SendMessage(new MessageSystem.SetProgressVariableMessage().SetData(key));
                MessageSystem.MessageManager.SendMessage(new MessageSystem.OnTutorialPromptCompleteMessage());
                if (_reset != null)
                    _reset.Invoke(_input, null);
                else
                    _showingField.SetValue(_input, false);
                _hideCheckAt = Time.unscaledTime + 0.5f;
                Plugin.Log.LogInfo("Tutorial prompt for " + waiting + " completed by the VR controls" + (string.IsNullOrEmpty(key) ? "." : " (" + key + ")."));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Completing the tutorial prompt failed: " + ex.Message);
            }
        }

        static bool Matches(InputActionType waiting, InputActionType action)
        {
            if (waiting == action || waiting == InputActionType.AnyButton)
                return true;
            bool movement = action == InputActionType.Forward || action == InputActionType.Backward
                || action == InputActionType.Left || action == InputActionType.Right;
            return waiting == InputActionType.Move && movement;
        }

        // If nothing hid the prompt after completing it, hide it.
        static void HideIfStale()
        {
            if (_hideCheckAt < 0f || Time.unscaledTime < _hideCheckAt)
                return;
            _hideCheckAt = -1f;
            var prompt = UnityEngine.Object.FindFirstObjectByType<UI.TutorialPrompt>();
            if (prompt != null && prompt.promptText != null && prompt.promptText.gameObject.activeInHierarchy
                && !string.IsNullOrWhiteSpace(prompt.promptText.text))
            {
                MessageSystem.MessageManager.SendMessage(new MessageSystem.HideTutorialPromptMessage());
                Plugin.Log.LogInfo("Tutorial prompt was still showing after completion; hid it.");
            }
        }

        static void ActionStringPostfix(InputActionType actionType, ref string __result)
        {
            try
            {
                if (!OpenXr.OpenXrRuntime.IsRunning)
                    return;
                string vr = ControlName(actionType);
                if (vr != null)
                    __result = vr;
            }
            catch (Exception)
            {
            }
        }

        static void ShowPromptPostfix(UI.TutorialPrompt __instance, string prompt, InputActionType actionType)
        {
            try
            {
                // In VR the reload button only drops the magazine; new rounds come from the hip.
                if (actionType == InputActionType.Reload && OpenXr.OpenXrRuntime.IsRunning && __instance.promptText != null)
                    __instance.promptText.text = "Press " + (Plugin.SwapHands.Value ? "A" : "X") + " to reload or grab ammo from your hip";
                string shown = __instance.promptText != null ? __instance.promptText.text : prompt;
                Plugin.Log.LogInfo("Tutorial prompt (" + actionType + "): " + shown);
            }
            catch (Exception)
            {
            }
        }

        // The VR control for each game action, following SwapHands and RightStickMove.
        static string ControlName(InputActionType action)
        {
            bool swap = Plugin.SwapHands.Value;
            string gunSide = swap ? "left" : "right";
            string offSide = swap ? "right" : "left";
            string moveSide = Plugin.RightStickMove.Value ? gunSide : offSide;
            string turnSide = Plugin.RightStickMove.Value ? offSide : gunSide;
            switch (action)
            {
                case InputActionType.Move:
                case InputActionType.Forward:
                case InputActionType.Backward:
                case InputActionType.Left:
                case InputActionType.Right:
                    return Cap(moveSide) + " stick";
                case InputActionType.Look:
                    return "your headset";
                case InputActionType.Sprint:
                    return Cap(moveSide) + " stick click";
                case InputActionType.Crouch:
                    return Cap(turnSide) + " stick click";
                case InputActionType.Fire:
                    return Cap(gunSide) + " trigger";
                case InputActionType.Aim:
                    return Cap(offSide) + " grip on the barrel";
                case InputActionType.Jump:
                    return swap ? "X" : "A";
                case InputActionType.Inventory:
                    return swap ? "X (hold)" : "A (hold)";
                case InputActionType.Action:
                    return swap ? "Y" : "B";
                case InputActionType.Reload:
                    return swap ? "A" : "X";
                case InputActionType.NextWeapon:
                case InputActionType.PreviousWeapon:
                    return swap ? "B" : "Y";
                case InputActionType.Flashlight:
                    return swap ? "B (hold)" : "Y (hold)";
                default:
                    return null;
            }
        }

        static string Cap(string side)
        {
            return char.ToUpperInvariant(side[0]) + side.Substring(1);
        }
    }
}
