using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;

namespace SatelliteOverlay.Client.Game;

/// <summary>
/// Lines in the log at game start about installed mods that overlap with this one. Nothing of theirs is changed.
/// </summary>
internal static class Coexistence
{
    private const string DynamicMaps = "com.mpstark.dynamicmaps";
    private const string Satellite = "com.fums.satellite";
    private static readonly string[] Tsd =
    {
        "com.nomadtribals.tsdtechnologies",
        "com.nomadtribals.tsdtechnologies.overlay",
    };

    // The Satellite whose page the adapters (Web/adapter-*.js) were written against.
    private static readonly Version WrittenFor = new(1, 1, 1);

    /// <summary>Call from Start, when every plugin has been loaded.</summary>
    internal static void Check(Settings settings)
    {
        CheckSatellite();
        CheckDynamicMaps(settings);
        CheckTsd();
    }

    private static void CheckSatellite()
    {
        if (!Chainloader.PluginInfos.TryGetValue(Satellite, out PluginInfo info))
            return;
        Version installed = info.Metadata.Version;
        if (installed.Major == WrittenFor.Major && installed.Minor == WrittenFor.Minor)
            return;
        Plugin.Log.LogWarning(
            $"Satellite {installed} is installed; this {ModInfo.Name} was written for Satellite {WrittenFor.Major}.{WrittenFor.Minor}."
                + " If the minimap or the flyout look wrong, it needs an update."
        );
    }

    /// <summary>Its mini-map, and any of its keys that is one of ours.</summary>
    private static void CheckDynamicMaps(Settings settings)
    {
        if (
            !Chainloader.PluginInfos.TryGetValue(DynamicMaps, out PluginInfo info)
            || info.Instance == null
        )
            return;

        var ours = new (string Name, KeyboardShortcut Key)[]
        {
            ("flyout key", settings.FlyoutKey.Value),
            ("floor up key", settings.FloorUpKey.Value),
            ("floor down key", settings.FloorDownKey.Value),
            ("minimap show or hide key", settings.ToggleKey.Value),
            ("minimap zoom in key", settings.ZoomInKey.Value),
            ("minimap zoom out key", settings.ZoomOutKey.Value),
        };
        var overlaps = new List<string>();
        foreach (KeyValuePair<ConfigDefinition, ConfigEntryBase> pair in info.Instance.Config)
        {
            object value = pair.Value.BoxedValue;
            if (value is bool on && pair.Key.Key == "Mini-map enabled")
            {
                if (on)
                    overlaps.Insert(0, "its mini-map is on");
            }
            else if (value is KeyboardShortcut theirs && theirs.MainKey != KeyCode.None)
            {
                foreach ((string name, KeyboardShortcut key) in ours)
                {
                    if (Same(theirs, key))
                        overlaps.Add($"its \"{pair.Key.Key}\" is this mod's {name} ({key})");
                }
            }
        }

        if (overlaps.Count == 0)
            return;
        Plugin.Log.LogWarning(
            "DynamicMaps is installed and overlaps with this mod: "
                + string.Join("; ", overlaps)
                + ". Change those in its settings or this mod's (F12), or remove it."
        );
    }

    private static void CheckTsd()
    {
        if (!Tsd.Any(Chainloader.PluginInfos.ContainsKey))
            return;
        Plugin.Log.LogWarning(
            "TSD Technologies is installed. With its device it shows Satellite as a minimap of its own, enlarged with"
                + " its MapToggleKey (M by default): the two minimaps are drawn side by side, and a shared key opens"
                + " both maps. Give one of them another key, or turn one minimap off."
        );
    }

    private static bool Same(KeyboardShortcut a, KeyboardShortcut b) =>
        a.MainKey == b.MainKey
        && new HashSet<KeyCode>(a.Modifiers).SetEquals(b.Modifiers);
}
