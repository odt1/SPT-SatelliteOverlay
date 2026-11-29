using BepInEx.Configuration;
using UnityEngine;

namespace SatelliteOverlay.Client;

/// <summary>The F12 settings, in com.odt.satelliteoverlay.cfg.</summary>
internal sealed class Settings
{
    private const string Minimap = "1. Minimap";
    private const string Flyout = "2. Flyout";
    private const string Advanced = "3. Advanced";

    internal enum Corner
    {
        TopRight,
        TopLeft,
        BottomRight,
        BottomLeft,
    }

    internal enum Shape
    {
        Square,
        Circle,
    }

    private readonly ConfigFile config;

    /// <summary>Runs the action whenever this one setting changes (F12, or the mod itself).</summary>
    internal void SettingChangedFor(ConfigEntryBase entry, System.Action action) =>
        config.SettingChanged += (_, e) =>
        {
            if (ReferenceEquals(e.ChangedSetting, entry))
                action();
        };

    internal Settings(ConfigFile config)
    {
        this.config = config;
        ShowMinimap = config.Bind(
            Minimap,
            "Show the minimap",
            true,
            "Satellite's map of the raid in a corner of the screen. Hidden in the inventory, the menu, the hideout and after death."
        );
        ToggleKey = config.Bind(
            Minimap,
            "Show or hide key",
            new KeyboardShortcut(KeyCode.End),
            "Turns the minimap on and off in the raid."
        );
        MinimapShape = config.Bind(Minimap, "Shape", Shape.Square, "Square or circle.");
        MinimapCorner = config.Bind(
            Minimap,
            "Corner",
            Corner.TopRight,
            "Which corner of the screen it sits in."
        );
        MinimapSize = config.Bind(
            Minimap,
            "Size (px)",
            275,
            new ConfigDescription(
                "Width and height, in screen pixels.",
                new AcceptableValueRange<int>(120, 900)
            )
        );
        OffsetX = config.Bind(
            Minimap,
            "Offset from the side (px)",
            10,
            new ConfigDescription(
                "Distance from the left or right edge of the screen.",
                new AcceptableValueRange<int>(0, 2000)
            )
        );
        OffsetY = config.Bind(
            Minimap,
            "Offset from the top or bottom (px)",
            10,
            new ConfigDescription(
                "Distance from the top or bottom edge of the screen.",
                new AcceptableValueRange<int>(0, 2000)
            )
        );
        SpanOutdoors = config.Bind(
            Minimap,
            "Metres across outdoors",
            250,
            new ConfigDescription(
                "How much of the map the minimap shows outdoors, in metres across. Satellite's auto zoom switches between this and the indoor value. The zoom keys change what is shown for a while, not this setting.",
                new AcceptableValueRange<int>(40, 900)
            )
        );
        SpanIndoors = config.Bind(
            Minimap,
            "Metres across indoors",
            80,
            new ConfigDescription(
                "How much of the map the minimap shows inside buildings, in metres across. The zoom keys change what is shown for a while, not this setting.",
                new AcceptableValueRange<int>(10, 120)
            )
        );
        ZoomInKey = config.Bind(
            Minimap,
            "Zoom in key",
            new KeyboardShortcut(KeyCode.KeypadPlus),
            "Shows less of the map, indoors and outdoors alike, until the zoom is reset. Avoid the numpad's digits: with NumLock on, Windows lets go of Shift when one is pressed, which stops a sprint."
        );
        ZoomOutKey = config.Bind(
            Minimap,
            "Zoom out key",
            new KeyboardShortcut(KeyCode.KeypadMinus),
            "Shows more of the map, indoors and outdoors alike, until the zoom is reset."
        );
        ZoomReset = config.Bind(
            Minimap,
            "Reset the zoom after (s)",
            10,
            new ConfigDescription(
                "Seconds after the last press of a zoom key, the minimap goes back to the metres set above. 0 keeps the zoom until the raid ends.",
                new AcceptableValueRange<int>(0, 600)
            )
        );
        MinimapOpacity = config.Bind(
            Minimap,
            "Opacity",
            1f,
            new ConfigDescription("1 is solid.", new AcceptableValueRange<float>(0.2f, 1f))
        );
        BorderWidth = config.Bind(
            Minimap,
            "Border (px)",
            2,
            new ConfigDescription("0 for none.", new AcceptableValueRange<int>(0, 10))
        );
        BorderColour = config.Bind(
            Minimap,
            "Border colour",
            new Color(123 / 255f, 156 / 255f, 1f, 0.55f),
            "The default is Satellite's own, a see-through blue. Alpha below 1 makes the border see-through."
        );
        FrameCap = config.Bind(
            Minimap,
            "Frame rate cap",
            30,
            new ConfigDescription(
                "How often the minimap is drawn, at most, per second. Lower costs less; 0 draws it as often as the screen.",
                new AcceptableValueRange<int>(0, 144)
            )
        );
        HideWithFlyout = config.Bind(
            Minimap,
            "Hide while the flyout is open",
            true,
            "The flyout shows the same map, bigger."
        );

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
        MeasureCost = config.Bind(
            Advanced,
            "Measure the cost of the minimap",
            false,
            "Turn on in a raid, close this window and stand still, looking at one spot, for about three minutes. The minimap goes through hidden, parked, and live at 15, 30 and 60 fps and uncapped, and the game's frame times in each go to the BepInEx log. Switches itself off when done; opening the flyout, the inventory or this window stops it."
        );
    }

    internal ConfigEntry<bool> ShowMinimap { get; }

    internal ConfigEntry<KeyboardShortcut> ToggleKey { get; }

    internal ConfigEntry<Shape> MinimapShape { get; }

    internal ConfigEntry<Corner> MinimapCorner { get; }

    internal ConfigEntry<int> MinimapSize { get; }

    internal ConfigEntry<int> OffsetX { get; }

    internal ConfigEntry<int> OffsetY { get; }

    internal ConfigEntry<int> SpanOutdoors { get; }

    internal ConfigEntry<int> SpanIndoors { get; }

    internal ConfigEntry<KeyboardShortcut> ZoomInKey { get; }

    internal ConfigEntry<KeyboardShortcut> ZoomOutKey { get; }

    internal ConfigEntry<int> ZoomReset { get; }

    internal ConfigEntry<float> MinimapOpacity { get; }

    internal ConfigEntry<int> BorderWidth { get; }

    internal ConfigEntry<Color> BorderColour { get; }

    internal ConfigEntry<int> FrameCap { get; }

    internal ConfigEntry<bool> HideWithFlyout { get; }

    internal ConfigEntry<KeyboardShortcut> FlyoutKey { get; }

    internal ConfigEntry<int> HoldThreshold { get; }

    internal ConfigEntry<int> FlyoutSize { get; }

    internal ConfigEntry<float> FlyoutOpacity { get; }

    internal ConfigEntry<bool> RepressKeys { get; }

    internal ConfigEntry<int> Port { get; }

    internal ConfigEntry<bool> LogInput { get; }

    internal ConfigEntry<bool> DevTools { get; }

    internal ConfigEntry<bool> MeasureCost { get; }
}
