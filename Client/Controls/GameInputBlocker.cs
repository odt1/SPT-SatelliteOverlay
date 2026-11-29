using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// Keeps the game from acting on input while the flyout has the keyboard and mouse.
/// </summary>
/// <remarks>
/// From ModProfiler's GameInputBlocker (maschine34675, MIT). A prefix on the method through which EFT's InputManager
/// hands each frame's commands and axes to the input tree clears both while <see cref="Blocked"/> is set, so the
/// camera doesn't turn and the player doesn't walk while the mouse is used on the page. Each mod's prefix clears only
/// on its own flag, so ModProfiler's copy and this one live side by side.
/// </remarks>
internal static class GameInputBlocker
{
    internal static volatile bool Blocked;

    private static bool attempted;

    internal static void Apply()
    {
        if (attempted)
            return;
        attempted = true;
        try
        {
            Type type =
                AccessTools.TypeByName("EFT.InputSystem.InputManager")
                ?? throw new TypeLoadException("EFT.InputSystem.InputManager not found");
            MethodInfo target = FindDeliverMethod(type);
            new Harmony(ModInfo.Guid + ".inputblock").Patch(
                target,
                prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(GameInputBlocker), nameof(Prefix))
                )
            );
            Plugin.Log.LogInfo($"game input blocker on InputManager.{target.Name}");
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning(
                "could not install the game input blocker; the flyout will free the cursor, but the"
                    + " game will still hear the mouse and keys while it is used: "
                    + e.Message
            );
        }
    }

    private static MethodInfo FindDeliverMethod(Type type)
    {
        foreach (
            MethodInfo method in type.GetMethods(
                BindingFlags.Instance
                    | BindingFlags.Public
                    | BindingFlags.NonPublic
                    | BindingFlags.DeclaredOnly
            )
        )
        {
            if (method.ReturnType != typeof(void))
                continue;
            ParameterInfo[] p = method.GetParameters();
            if (
                p.Length == 2
                && p[0].ParameterType.IsGenericType
                && p[0].ParameterType.GetGenericTypeDefinition() == typeof(List<>)
                && p[0].ParameterType.GetGenericArguments()[0].Name == "ECommand"
                && p[1].ParameterType == typeof(float[])
            )
                return method;
        }

        throw new MissingMethodException(
            "no delivery method with signature (List<ECommand>, float[]) on EFT.InputSystem.InputManager"
        );
    }

    private static void Prefix(IList __0, float[] __1)
    {
        if (!Blocked)
            return;
        __0?.Clear();
        if (__1 != null)
            Array.Clear(__1, 0, __1.Length);
    }
}
