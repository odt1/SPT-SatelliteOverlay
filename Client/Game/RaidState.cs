using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace SatelliteOverlay.Client.Game;

/// <summary>
/// Whether a raid is on and the player is looking at it: alive, on the battle screen, no inventory or menu open.
/// </summary>
/// <remarks>
/// The conditions are TSD Technologies' MinimapVisibility (NomadTribals, MIT); raid start and end come from the
/// GameWorld hooks DynamicMaps uses. The hideout is a game world too, and doesn't count.
/// </remarks>
internal static class RaidState
{
    private static GameWorld started;

    /// <summary>The raid's world from its start until it is destroyed; null otherwise.</summary>
    internal static GameWorld World =>
        started != null
        && Singleton<GameWorld>.Instantiated
        && ReferenceEquals(Singleton<GameWorld>.Instance, started)
            ? started
            : null;

    internal static bool InRaid => World is ClientGameWorld and not HideoutGameWorld;

    /// <summary>The raid is on screen and nothing covers it: where the flyout may open.</summary>
    internal static bool GameplayVisible
    {
        get
        {
            if (!InRaid)
                return false;
            Player player = started.MainPlayer;
            if (player == null || !player.IsYourPlayer || player.HealthController?.IsAlive != true)
                return false;
            CommonUI ui = CommonUI.Instance;
            if (ui == null || !Shown(ui.EftBattleUIScreen))
                return false;
            if (
                Shown(ui.InventoryScreen)
                || Shown(ui.ScavengerInventoryScreen)
                || Shown(ui.WeaponModdingScreen)
                || Shown(ui.EditBuildScreen)
                || Shown(ui.SettingsScreen)
                || Shown(ui.TransferItemsInRaidScreen)
                || Shown(ui.MenuScreen)
            )
                return false;
            return player.HandsController == null || !player.HandsController.IsInventoryOpen();
        }
    }

    private static bool Shown(Component screen) =>
        screen != null && screen.gameObject.activeInHierarchy;

    internal class StartedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnGameStarted));

        [PatchPostfix]
        private static void Postfix(GameWorld __instance)
        {
            if (__instance is HideoutGameWorld)
                return;
            started = __instance;
            Plugin.Log.LogInfo($"raid started on {__instance.LocationId}");
        }
    }

    internal class DestroyPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnDestroy));

        [PatchPrefix]
        private static void Prefix(GameWorld __instance)
        {
            if (ReferenceEquals(__instance, started))
            {
                started = null;
                Plugin.Instance?.OnRaidEnded();
            }
        }
    }
}
