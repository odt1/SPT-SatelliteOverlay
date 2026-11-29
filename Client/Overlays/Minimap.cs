using System;
using System.Collections.Concurrent;
using System.Globalization;
using BepInEx.Configuration;
using SatelliteOverlay.Client.Controls;
using SatelliteOverlay.Client.Game;
using SatelliteOverlay.Client.Proxy;
using UnityEngine;
using WebOverlay;

namespace SatelliteOverlay.Client.Overlays;

/// <summary>
/// Satellite's map of the raid in a corner of the screen: a click-through glass HUD with Satellite's own page in it.
/// </summary>
/// <remarks>
/// The HUD covers the game picture and the page (adapter-mini.js) makes Satellite's map the box in its corner; the
/// window is cut down to that box. It is shown for the whole raid and hidden for real only after it. In the raid it is
/// "live" or "parked": parked hides the box and lets Satellite draw a few times a second, so the map is current
/// whenever it comes back (an overlay that was really hidden draws nothing, and opens on an old picture that slides).
/// A HUD never takes the keyboard, so none of this touches the game's input.
/// </remarks>
internal sealed class Minimap : IDisposable
{
    private const string Title = "Satellite minimap";

    // Each press of a zoom key shows this much less or more of the map.
    private const float ZoomStep = 1.25f;

    private readonly SatelliteProxy proxy;
    private readonly Settings settings;
    private readonly Flyout flyout;
    private readonly ConcurrentQueue<Action> inbox = new();
    private IWebOverlay hud;
    private bool shownForRaid;
    private bool? live;
    private bool toggleWasHeld;
    private bool zoomInWasHeld;
    private bool zoomOutWasHeld;
    private string adapterNote;

    internal Minimap(SatelliteProxy proxy, Settings settings, Flyout flyout)
    {
        this.proxy = proxy;
        this.settings = settings;
        this.flyout = flyout;
    }

    /// <summary>Creates the HUD, hidden, with Satellite loading in it. Call after the flyout's panel was created.</summary>
    internal void Create()
    {
        if (hud != null)
            return;
        IWebOverlay created = WebOverlays.Create(
            Title,
            new OverlayOptions
            {
                Transparent = true,
                Interactive = false,
                Frame = false,
                RememberBounds = false,
                CloseKeys = new int[0],
                AllowedOrigins = new[] { proxy.Origin },
            }
        );
        if (created == null)
        {
            Plugin.Log.LogWarning("WebOverlay can't make overlays in this session; no minimap.");
            return;
        }

        hud = created;
        created.Failed += () => inbox.Enqueue(() => OnFailed(created));
        created.ChannelMessage += (channel, payload) =>
        {
            if (channel == "minimap")
                inbox.Enqueue(() => OnPage(payload));
        };

        foreach (
            ConfigEntryBase entry in new ConfigEntryBase[]
            {
                settings.MinimapShape,
                settings.MinimapCorner,
                settings.MinimapSize,
                settings.OffsetX,
                settings.OffsetY,
                settings.MinimapOpacity,
                settings.BorderWidth,
            }
        )
            settings.SettingChangedFor(entry, PostBox);
        settings.SettingChangedFor(settings.SpanOutdoors, PostSpans);
        settings.SettingChangedFor(settings.SpanIndoors, PostSpans);
        settings.SettingChangedFor(settings.FrameCap, PostFps);

        PostBox();
        PostSpans();
        PostFps();
        SetLive(false);
        created.Navigate(proxy.PageUrl("mini"));
        created.Hide();
        Plugin.Log.LogInfo($"minimap created, loading {proxy.PageUrl("mini")}");
    }

    /// <summary>What the minimap's adapter starts from, put into the page by the proxy before its scripts run.</summary>
    internal string ConfigJson() =>
        "{\"mode\":\"mini\",\"state\":\"parked\",\"fps\":"
        + settings.FrameCap.Value
        + ",\"box\":"
        + BoxJson()
        + ",\"prefs\":{\"follow\":true,\"autoZoom\":true,\"keepZoom\":false,\"panel\":false,\"side\":false,\"spanIn\":"
        + settings.SpanIndoors.Value
        + ",\"spanOut\":"
        + settings.SpanOutdoors.Value
        + "}}";

    private string BoxJson() =>
        "{\"corner\":\""
        + settings.MinimapCorner.Value
        + "\",\"size\":"
        + settings.MinimapSize.Value
        + ",\"x\":"
        + settings.OffsetX.Value
        + ",\"y\":"
        + settings.OffsetY.Value
        + ",\"circle\":"
        + (settings.MinimapShape.Value == Settings.Shape.Circle ? "true" : "false")
        + ",\"border\":"
        + settings.BorderWidth.Value
        + ",\"opacity\":"
        + settings.MinimapOpacity.Value.ToString("0.###", CultureInfo.InvariantCulture)
        + "}";

    private void PostBox() => hud?.Post("box", BoxJson(), PostOptions.Retain);

    private void PostSpans() =>
        hud?.Post(
            "spans",
            "{\"in\":"
                + settings.SpanIndoors.Value
                + ",\"out\":"
                + settings.SpanOutdoors.Value
                + "}",
            PostOptions.Retain
        );

    private void PostFps() =>
        hud?.Post(
            "fps",
            settings.FrameCap.Value.ToString(CultureInfo.InvariantCulture),
            PostOptions.Retain
        );

    /// <summary>Call once per frame, after the flyout's Update.</summary>
    internal void Update()
    {
        while (inbox.TryDequeue(out Action action))
            action();
        if (hud == null)
            return;

        if (!RaidState.InRaid)
        {
            if (shownForRaid)
            {
                shownForRaid = false;
                SetLive(false);
                hud.Hide();
                Plugin.Log.LogInfo("minimap hidden (out of the raid)");
            }

            toggleWasHeld = zoomInWasHeld = zoomOutWasHeld = false;
            return;
        }

        if (!shownForRaid)
        {
            shownForRaid = true;
            hud.Show();
            Plugin.Log.LogInfo("minimap shown for the raid");
        }

        // The game's keys only while the game has the keyboard: typing in the flyout is not a command.
        bool gameFront = ForegroundProbe.GameInFront;
        if (Pressed(settings.ToggleKey.Value, ref toggleWasHeld, gameFront))
        {
            settings.ShowMinimap.Value = !settings.ShowMinimap.Value;
            Plugin.Log.LogInfo($"minimap turned {(settings.ShowMinimap.Value ? "on" : "off")}");
        }

        bool wanted =
            settings.ShowMinimap.Value
            && RaidState.GameplayVisible
            && !(settings.HideWithFlyout.Value && flyout != null && flyout.Shown);
        if (Pressed(settings.ZoomInKey.Value, ref zoomInWasHeld, gameFront && wanted))
            Zoom(1f / ZoomStep);
        if (Pressed(settings.ZoomOutKey.Value, ref zoomOutWasHeld, gameFront && wanted))
            Zoom(ZoomStep);
        SetLive(wanted);
    }

    private static bool Pressed(KeyboardShortcut shortcut, ref bool wasHeld, bool listening)
    {
        bool held = listening && Keys.Held(shortcut, wasHeld);
        bool pressed = held && !wasHeld;
        wasHeld = held;
        return pressed;
    }

    /// <summary>Both spans by the same factor, saved to the settings (which clamp them to Satellite's ranges).</summary>
    private void Zoom(float factor)
    {
        settings.SpanOutdoors.Value = Mathf.RoundToInt(settings.SpanOutdoors.Value * factor);
        settings.SpanIndoors.Value = Mathf.RoundToInt(settings.SpanIndoors.Value * factor);
        Plugin.Log.LogInfo(
            $"minimap zoom: {settings.SpanOutdoors.Value} m outdoors, {settings.SpanIndoors.Value} m indoors"
        );
    }

    private void SetLive(bool on)
    {
        if (live == on)
            return;
        live = on;
        hud?.Post("state", on ? "live" : "parked", PostOptions.Retain);
    }

    private void OnPage(string payload)
    {
        if (!payload.StartsWith("hello", StringComparison.Ordinal) || payload == adapterNote)
            return;
        adapterNote = payload;
        if (payload == "hello")
            Plugin.Log.LogInfo("minimap: Satellite's page is up with the adapter");
        else
            Plugin.Log.LogWarning(
                "minimap: Satellite's page lacks elements the adapter uses ("
                    + payload.Substring(6)
                    + "); a Satellite update may have changed them."
            );
    }

    private void OnFailed(IWebOverlay failed)
    {
        Plugin.Log.LogWarning($"minimap failed: {failed.Failure}: {failed.FailureMessage}");
        shownForRaid = false;
        live = null;
        if (ReferenceEquals(hud, failed))
            hud = null;
        failed.Dispose();
    }

    public void Dispose()
    {
        hud?.Dispose();
        hud = null;
    }
}
