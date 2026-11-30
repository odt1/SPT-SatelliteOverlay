using System;
using System.Collections.Generic;
using EFT.InputSystem;
using HarmonyLib;
using UnityEngine;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// Keeps the flyout's floor keys from the game while the flyout is up.
/// </summary>
/// <remarks>
/// The floor keys default to the mouse's side buttons, which Tarkov binds too (Left stance on the forward one by
/// default; players put leans there). EFT reads each bound key in <c>InputKey.Update</c> with <c>Input.GetKey</c>; a
/// prefix there makes a floor key read as not pressed for as long as a press that started while the flyout was up
/// lasts, so a press is the flyout's or the game's from start to end: one already held when the flyout opens stays the
/// game's (a lean held through a peek), and one that outlasts the flyout reaches the game only once let go and pressed
/// again. A key Tarkov doesn't bind has no InputKey and never comes through here.
/// </remarks>
internal static class GameKeyMute
{
    /// <summary>Set every frame by the flyout: whether it is on screen.</summary>
    internal static bool FlyoutUp;

    private static KeyCode first = KeyCode.None;
    private static KeyCode second = KeyCode.None;

    // The keys whose press is the flyout's until they are let go.
    private static readonly HashSet<KeyCode> Muted = new();

    private static bool attempted;

    /// <summary>The flyout's floor keys (their main keys; modifiers stay the game's).</summary>
    internal static void SetKeys(KeyCode up, KeyCode down)
    {
        first = up;
        second = down;
    }

    internal static void Apply()
    {
        if (attempted)
            return;
        attempted = true;
        try
        {
            new Harmony(ModInfo.Guid + ".keymute").Patch(
                AccessTools.Method(typeof(InputKey), nameof(InputKey.Update))
                    ?? throw new MissingMethodException("EFT.InputSystem.InputKey.Update not found"),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(GameKeyMute), nameof(Prefix)))
            );
            Plugin.Log.LogInfo("floor keys: the game doesn't hear them while the flyout is up");
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning(
                "could not keep the floor keys from the game; while the flyout is up they also do what the game binds to them: "
                    + e.Message
            );
        }
    }

    private static bool Prefix(InputKey __instance)
    {
        KeyCode key = __instance.Key;
        bool muted = Muted.Contains(key);
        if (!muted && (key == KeyCode.None || (key != first && key != second)))
            return true;
        if (!Input.GetKey(key))
        {
            // Let go: the game's again, and it hears the release of a press it heard.
            Muted.Remove(key);
            return true;
        }

        if (!muted)
        {
            // A press the game already heard (held before the flyout opened) stays the game's.
            if (!FlyoutUp || __instance.Press is EKeyPress.Down or EKeyPress.Hold)
                return true;
            Muted.Add(key);
        }

        // As EFT's own update with the key up: Down or Hold turn to Up, then None.
        __instance.Press = InputManager.UpdateInputMatrix[0, (int)__instance.Press];
        return false;
    }
}
