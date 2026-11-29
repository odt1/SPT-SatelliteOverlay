using System;
using System.Collections.Concurrent;
using System.IO;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using SatelliteOverlay.Client.Controls;
using SatelliteOverlay.Client.Overlays;
using SatelliteOverlay.Client.Proxy;
using SPT.Common.Http;
using SPT.Reflection.Patching;

namespace SatelliteOverlay.Client;

/// <summary>
/// Satellite's live map in the game, through WebOverlay. Phase 0: the local proxy and the flyout, to settle whether a
/// peek can be the full page (design A of docs/PLAN.md).
/// </summary>
[BepInPlugin(ModInfo.Guid, ModInfo.Name, ModInfo.Version)]
[BepInDependency("com.SPT.core", "4.1.0")]
[BepInDependency("com.anvil.weboverlay", "1.12.0")]
[BepInDependency("com.fums.satellite")]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log;

    internal static Plugin Instance { get; private set; }

    private readonly ConcurrentDictionary<string, byte[]> assets = new();
    private Settings settings;
    private SatelliteProxy proxy;
    private Flyout flyout;
    private Minimap minimap;

    private void Awake()
    {
        Log = Logger;
        Instance = this;
        settings = new Settings(Config);
        new PatchManager(this, autoPatch: true).EnablePatches();
        GameInputBlocker.Apply();

        Uri backend;
        try
        {
            backend = new Uri(RequestHandler.Host);
        }
        catch (Exception ex)
        {
            Log.LogError(
                $"the SPT server's address is not known ({ex.Message}); {ModInfo.Name} stays off."
            );
            return;
        }

        proxy = new SatelliteProxy(
            backend,
            settings.Port.Value,
            "127.0.0.1",
            ModInfo.Version,
            Asset,
            PageConfig,
            message => Log.LogInfo("proxy: " + message),
            message => Log.LogWarning("proxy: " + message)
        );
        if (!proxy.Start())
        {
            proxy.Dispose();
            proxy = null;
            Log.LogError($"the local proxy could not start; {ModInfo.Name} stays off.");
            return;
        }

        settings.FlyoutKey.SettingChanged += (_, _) => flyout?.PostConfig();
        Log.LogInfo($"{ModInfo.Name} {ModInfo.Version} loaded");
    }

    private void Start()
    {
        if (proxy == null)
            return;
        if (Chainloader.PluginInfos.ContainsKey("com.mpstark.dynamicmaps"))
            Log.LogWarning(
                "DynamicMaps is installed. Its minimap and its map key (M by default) overlap with this mod's; turn them off in its"
                    + " settings, or remove it."
            );
        // Found on the main thread, which owns the game window; the overlay thread uses the answer later.
        _ = ForegroundProbe.GameWindow;
        // The panel first, then the HUD: a panel created while a HUD exists starts a second browser (WebOverlay).
        flyout = new Flyout(proxy, settings);
        flyout.Create();
        minimap = new Minimap(proxy, settings, flyout);
        minimap.Create();
    }

    private void Update()
    {
        flyout?.Update();
        minimap?.Update();
    }

    private void OnApplicationFocus(bool focused) => flyout?.OnApplicationFocus(focused);

    internal void OnRaidEnded() => flyout?.Close("raid ended");

    private void OnDestroy()
    {
        minimap?.Dispose();
        flyout?.Dispose();
        proxy?.Dispose();
    }

    // Asked on the proxy's threads; the two only read settings.
    private string PageConfig(string mode) =>
        mode == "panel" && flyout != null ? flyout.ConfigJson()
        : mode == "mini" && minimap != null ? minimap.ConfigJson()
        : "{\"mode\":\"" + mode + "\"}";

    /// <summary>A file of Web/, embedded in this assembly; null when there is none by that name.</summary>
    private byte[] Asset(string name) =>
        assets.GetOrAdd(
            name,
            key =>
            {
                using Stream stream = typeof(Plugin).Assembly.GetManifestResourceStream(
                    "Web/" + key
                );
                if (stream == null)
                    return null;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return copy.ToArray();
            }
        );
}
