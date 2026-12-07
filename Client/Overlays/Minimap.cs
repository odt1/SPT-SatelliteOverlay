using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using SatelliteOverlay.Client.Controls;
using SatelliteOverlay.Client.Game;
using SatelliteOverlay.Client.Proxy;
using SPT.Common.Http;
using UnityEngine;
using WebOverlay;

namespace SatelliteOverlay.Client.Overlays;

/// <summary>
/// Satellite's map of the raid in a corner of the screen: a click-through glass HUD with Satellite's own page in it.
/// </summary>
/// <remarks>
/// The HUD covers the game picture and the page (adapter-mini.js) makes Satellite's map the box in its corner; the
/// window is cut down to that box, and to nothing until the page has done so. It is shown for the whole raid and hidden
/// for real only after it. In the raid it is "live" or "parked": parked hides the box and lets Satellite draw as often as
/// "Redraws while hidden" says, so the map is current whenever it comes back (an overlay that was really hidden draws
/// nothing, and opens on an old picture that slides).
/// A HUD never takes the keyboard, so none of this touches the game's input.
/// </remarks>
internal sealed class Minimap : IDisposable
{
    private const string Title = "Satellite minimap";

    // A zero-sized rectangle: WebOverlay turns it into an empty window region, which clips the picture and the mouse.
    private static readonly OverlayRegion[] Nothing = { new OverlayRegion(0, 0, 0, 0) };

    /// <summary>How the cost measurement shows the minimap, whatever its settings say.</summary>
    internal enum Test
    {
        Hidden,
        Parked,
        Live,
    }

    // Each press of a zoom key shows this much less or more of the map.
    private const double ZoomStep = 1.25;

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

    // The zoom keys' zoom, on top of the span settings: steps out (in when below 0), and when the last press was.
    private int zoomSteps;
    private float zoomedAt;

    // Set by the cost measurement (CostMeter); testHidden: it hid the HUD, which still counts as shown for the raid.
    private Test? test;
    private bool testHidden;
    private string adapterNote;

    internal Minimap(SatelliteProxy proxy, Settings settings, Flyout flyout)
    {
        this.proxy = proxy;
        this.settings = settings;
        this.flyout = flyout;
    }

    /// <summary>Creates the HUD, hidden, with Satellite loading in it.</summary>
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
                StartHidden = true,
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
        created.ChannelsFailed += () =>
            inbox.Enqueue(() =>
                Plugin.Log.LogWarning(
                    "minimap: WebOverlay's channel shim could not be installed; settings and visibility updates will not reach the page."
                )
            );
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
                settings.BorderColour,
            }
        )
            settings.SettingChangedFor(entry, PostBox);
        settings.SettingChangedFor(settings.SpanOutdoors, PostSpans);
        settings.SettingChangedFor(settings.SpanIndoors, PostSpans);
        settings.SettingChangedFor(settings.FrameCap, PostFps);
        settings.SettingChangedFor(settings.HiddenFps, PostDrawing);
        settings.SettingChangedFor(settings.SyncTiles, PostDrawing);

        PostBox();
        PostSpans();
        PostFps();
        PostDrawing();
        SetLive(false);
        // Nothing of the window shows until the page's adapter cuts it to the box (WebOverlay 1.13.0 keeps this shape
        // before the window is first shown): a page without the adapter (the proxy's "Satellite is not reachable")
        // would otherwise cover the whole game picture.
        created.SetShape(Nothing);
        created.Navigate(proxy.PageUrl("mini"));
        Plugin.Log.LogInfo($"minimap created, loading {proxy.PageUrl("mini")}");
    }

    /// <summary>What the minimap's adapter starts from, put into the page by the proxy before its scripts run.</summary>
    internal string ConfigJson() =>
        "{\"mode\":\"mini\",\"state\":\"parked\",\"fps\":"
        + settings.FrameCap.Value
        + ",\"box\":"
        + BoxJson()
        + ",\"prefs\":{\"follow\":true,\"autoZoom\":true,\"keepZoom\":false,\"panel\":false,\"side\":false,\"spanIn\":"
        + Span(settings.SpanIndoors, zoomSteps)
        + ",\"spanOut\":"
        + Span(settings.SpanOutdoors, zoomSteps)
        + OwnGameJson()
        + "},"
        + settings.DrawingJson().Substring(1);

    /// <summary>
    /// Satellite's "whose game to show", set to this game's own player. Unless a player is picked, Satellite's page shows
    /// the first game it hears from, and in a Fika raid every player is a game on the same server: the minimap would
    /// follow a friend. Satellite's client mod reports under the SPT session (its PHPSESSID), the id the page picks a
    /// game by. The flyout keeps Satellite's own choice, which its player list sets.
    /// </summary>
    private static string OwnGameJson()
    {
        string id = RequestHandler.SessionId;
        return !string.IsNullOrEmpty(id) && id.All(char.IsLetterOrDigit)
            ? ",\"player\":{\"sid\":\"" + id + "\",\"name\":\"\"}"
            : "";
    }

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
        + ",\"borderColor\":\"#"
        + ColorUtility.ToHtmlStringRGBA(settings.BorderColour.Value)
        + "\",\"opacity\":"
        + settings.MinimapOpacity.Value.ToString("0.###", CultureInfo.InvariantCulture)
        + "}";

    private void PostBox() => hud?.Post("box", BoxJson(), PostOptions.Retain);

    private void PostDrawing() => hud?.Post("drawing", settings.DrawingJson(), PostOptions.Retain);

    private void PostSpans() =>
        hud?.Post(
            "spans",
            "{\"in\":"
                + Span(settings.SpanIndoors, zoomSteps)
                + ",\"out\":"
                + Span(settings.SpanOutdoors, zoomSteps)
                + "}",
            PostOptions.Retain
        );

    private void PostFps() => PostFps(settings.FrameCap.Value);

    private void PostFps(int fps) =>
        hud?.Post("fps", fps.ToString(CultureInfo.InvariantCulture), PostOptions.Retain);

    /// <summary>
    /// The cost measurement takes the minimap over (a mode and a frame rate cap), or hands it back (null). While it
    /// has it, the settings and keys don't show or hide it.
    /// </summary>
    internal void SetTest(Test? mode, int fps)
    {
        if (hud == null || (mode == null && test == null))
            return;
        test = mode;
        if (mode == Test.Hidden)
        {
            if (!testHidden)
            {
                testHidden = true;
                hud.Hide();
            }
        }
        else
        {
            if (testHidden)
            {
                testHidden = false;
                if (shownForRaid && RaidState.InRaid)
                    hud.Show();
            }

            if (mode != null)
                SetLive(mode == Test.Live);
        }

        PostFps(mode == null ? settings.FrameCap.Value : fps);
    }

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
                ResetZoom("the raid ended");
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

        if (test != null)
            return;

        // The game's keys only while the game has the keyboard, and not while the flyout is in use: its keys are the
        // flyout's then (End moves the cursor in its search box).
        bool gameFront = ForegroundProbe.GameInFront && (flyout == null || !flyout.InUse);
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
            Zoom(-1);
        if (Pressed(settings.ZoomOutKey.Value, ref zoomOutWasHeld, gameFront && wanted))
            Zoom(1);
        int resetAfter = settings.ZoomReset.Value;
        if (zoomSteps != 0 && resetAfter > 0 && Time.realtimeSinceStartup - zoomedAt >= resetAfter)
            ResetZoom(resetAfter + " s after the last zoom key");
        SetLive(wanted);
    }

    private static bool Pressed(KeyboardShortcut shortcut, ref bool wasHeld, bool listening)
    {
        bool held = listening && Keys.Held(shortcut, wasHeld);
        bool pressed = held && !wasHeld;
        wasHeld = held;
        return pressed;
    }

    /// <summary>
    /// The metres across the minimap shows: the setting, zoomed by the zoom keys' steps and kept to its range (which
    /// is Satellite's).
    /// </summary>
    private static int Span(ConfigEntry<int> setting, int steps)
    {
        var range = (AcceptableValueRange<int>)setting.Description.AcceptableValues;
        double metres = setting.Value * Math.Pow(ZoomStep, steps);
        return (int)Math.Round(Math.Min(range.MaxValue, Math.Max(range.MinValue, metres)));
    }

    /// <summary>
    /// One step out (1) or in (-1), indoors and outdoors alike. The settings stay as they are; steps that change
    /// neither span (both at Satellite's limit) are not counted, so the other key always undoes the last press.
    /// </summary>
    private void Zoom(int direction)
    {
        zoomedAt = Time.realtimeSinceStartup;
        int steps = zoomSteps + direction;
        int outdoors = Span(settings.SpanOutdoors, steps);
        int indoors = Span(settings.SpanIndoors, steps);
        if (outdoors == Span(settings.SpanOutdoors, zoomSteps) && indoors == Span(settings.SpanIndoors, zoomSteps))
            return;
        zoomSteps = steps;
        PostSpans();
        Plugin.Log.LogInfo(
            $"minimap zoom {zoomSteps:+0;-0;0}: {outdoors} m outdoors, {indoors} m indoors"
        );
    }

    private void ResetZoom(string why)
    {
        if (zoomSteps == 0)
            return;
        zoomSteps = 0;
        PostSpans();
        Plugin.Log.LogInfo($"minimap zoom reset ({why})");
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
