using BepInEx.Configuration;
using UnityEngine;

namespace SatelliteOverlay.Client;

/// <summary>The F12 settings, in com.odt.satelliteoverlay.cfg.</summary>
internal sealed class Settings
{
    private const string Flyout = "2. Flyout";
    private const string Advanced = "3. Advanced";

    internal Settings(ConfigFile config)
    {
        FlyoutKey = config.Bind(
            Flyout,
            "Flyout key",
            new KeyboardShortcut(KeyCode.M),
            "Hold to peek at Satellite while you keep playing; tap to use it with the mouse and keyboard. In use, this key or Esc closes it."
        );
        HoldThreshold = config.Bind(
            Flyout,
            "Hold longer than this to peek (ms)",
            200,
            new ConfigDescription(
                "A press shorter than this is a tap and opens the flyout for use; a longer one is a peek that closes on release.",
                new AcceptableValueRange<int>(80, 1000)
            )
        );
        FlyoutSize = config.Bind(
            Flyout,
            "Size (% of the screen)",
            85,
            new ConfigDescription(
                "Width and height of the flyout. Takes effect at the next game start.",
                new AcceptableValueRange<int>(40, 100)
            )
        );
        FlyoutOpacity = config.Bind(
            Flyout,
            "Opacity",
            1f,
            new ConfigDescription(
                "1 is solid. Takes effect at the next game start.",
                new AcceptableValueRange<float>(0.3f, 1f)
            )
        );
        RepressKeys = config.Bind(
            Flyout,
            "Keep held keys through a peek",
            true,
            "Opening the flyout briefly takes the keyboard from the game, which can make it forget keys you are holding (walking with W stops). This presses them again for the game."
        );

        Port = config.Bind(
            Advanced,
            "Local port",
            46969,
            new ConfigDescription(
                "The overlays load Satellite through http://127.0.0.1:<port>. Its settings in the overlays are kept per port. 0 picks any free port. Takes effect at the next game start.",
                new AcceptableValueRange<int>(0, 65535)
            )
        );
        LogInput = config.Bind(
            Advanced,
            "Log input and focus state",
            false,
            "Writes the flyout's focus and visibility changes to the BepInEx log."
        );
        DevTools = config.Bind(
            Advanced,
            "Developer tools",
            false,
            "F12 in the flyout, while it has the keyboard, opens the browser's developer tools. Takes effect at the next game start."
        );
    }

    internal ConfigEntry<KeyboardShortcut> FlyoutKey { get; }

    internal ConfigEntry<int> HoldThreshold { get; }

    internal ConfigEntry<int> FlyoutSize { get; }

    internal ConfigEntry<float> FlyoutOpacity { get; }

    internal ConfigEntry<bool> RepressKeys { get; }

    internal ConfigEntry<int> Port { get; }

    internal ConfigEntry<bool> LogInput { get; }

    internal ConfigEntry<bool> DevTools { get; }
}
