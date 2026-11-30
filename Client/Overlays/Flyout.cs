using System;
using System.Collections.Concurrent;
using System.Text;
using BepInEx.Configuration;
using SatelliteOverlay.Client.Controls;
using SatelliteOverlay.Client.Game;
using SatelliteOverlay.Client.Proxy;
using UnityEngine;
using WebOverlay;

namespace SatelliteOverlay.Client.Overlays;

/// <summary>
/// Satellite's full page over the raid: held, a peek the game keeps playing through; tapped, a window the mouse works
/// in while the game keeps the keyboard.
/// </summary>
/// <remarks>
/// <para>
/// The flyout is an interactive WebOverlay HUD over the whole game picture. A HUD takes the mouse and never the
/// keyboard, so using the flyout never changes which window has the keyboard. (0.2 and 0.3 used a WebOverlay panel,
/// which takes the keyboard each time it is used; each handover cost the game a frame of about 100 ms, both ways:
/// ModProfiler, 2026-11-29.) Its page is the mod's flyout.html, with Satellite in an iframe of the flyout's size in the
/// middle; the window is cut down to that box while shown, and to nothing between uses (parked), when Satellite draws as
/// often as "Redraws while hidden" says, so it opens on where the player is now.
/// </para>
/// <para>
/// A peek lets the mouse through (<see cref="ClickThrough"/>), so the player can turn and shoot. Tapped, the flyout
/// takes the mouse, the game frees its cursor (<see cref="CursorRequest"/>) and hears none of its own controls
/// (<see cref="GameInputBlocker"/>), and the keys pressed go to the page instead: Satellite's shortcuts, Esc, and typing
/// for its search (adapter-panel.js). The flyout key closes it, unless the page says a text field has the focus; Tab
/// always does, and the game doesn't hear that Tab.
/// </para>
/// <para>
/// The browser asks for the keyboard on every click in the page, and would get it from the game (WebOverlay's thread
/// shares the game's keyboard focus); <see cref="FocusShield"/> refuses that, and gives the keyboard back should it get
/// there anyway.
/// </para>
/// </remarks>
internal sealed class Flyout : IDisposable
{
    internal enum Mode
    {
        Hidden,
        PeekHeld,
        Interactive,
    }

    // Also how ClickThrough finds the window (WebOverlay names it after its overlay), so it must be this mod's own.
    private const string Title = "SatelliteOverlay flyout";

    // A zero-sized rectangle: WebOverlay turns it into an empty window region, which clips the picture and the mouse.
    private static readonly OverlayRegion[] Nothing = { new OverlayRegion(0, 0, 0, 0) };

    private readonly SatelliteProxy proxy;
    private readonly Settings settings;
    private readonly ConcurrentQueue<Action> inbox = new();
    private readonly ClickThrough clickThrough = new(Title);
    private readonly StringBuilder relayed = new();
    private IWebOverlay hud;
    private Mode mode;
    private bool keyWasHeld;
    private float pressedAt = -1f;

    // The key that closed the flyout is still down: it isn't a new press until it has been let go.
    private bool waitRelease;

    // Tab closed the flyout and is still down: the game doesn't hear it, or it would open the inventory as well.
    private bool tabClosed;

    // Shown (by WebOverlay) for this raid, and whether its shape is the box; null until a shape was set.
    private bool shownForRaid;
    private bool? live;
    // Since when the window's style has been waited for (from Show, or from a peek or a use asking for another); -1
    // while it is in place.
    private float unsettledSince = -1f;
    private float clickThroughAskedAt;
    private bool clickThroughWarned;
    private IntPtr guardedWindow;

    // The flyout's box in the HUD's pixels, and the game picture it was laid out for.
    private OverlayRegion[] box = Nothing;
    private int laidOutWidth;
    private int laidOutHeight;

    // The page has a text field focused: the flyout key types there instead of closing (adapter-panel.js).
    private bool pageTyping;

    // Mouse presses the page saw while in use, for the log line when it closes.
    private int pagePresses;
    private float interactedAt;

    // The floor keys: held last frame (whether or not the flyout was up), and presses since the flyout opened.
    private bool floorUpWasHeld;
    private bool floorDownWasHeld;
    private int floorPresses;

    private string adapterNote;
    private bool devToolsOpened;
    private int peekNumber;

    internal Flyout(SatelliteProxy proxy, Settings settings)
    {
        this.proxy = proxy;
        this.settings = settings;
    }

    /// <summary>Peeked at or in use: on screen.</summary>
    internal bool Shown => mode != Mode.Hidden;

    /// <summary>In use with the mouse: the game's keys go to the page.</summary>
    internal bool InUse => mode == Mode.Interactive;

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
                Interactive = true,
                Frame = false,
                RememberBounds = false,
                CloseKeys = new int[0],
                AllowedOrigins = new[] { proxy.Origin },
                DevTools = settings.DevTools.Value,
            }
        );
        if (created == null)
        {
            Plugin.Log.LogWarning("WebOverlay can't make overlays in this session; no flyout.");
            return;
        }

        hud = created;
        created.Failed += () => inbox.Enqueue(() => OnFailed(created));
        created.ChannelMessage += (channel, payload) =>
        {
            if (channel == "flyout")
                inbox.Enqueue(() => OnPage(payload));
        };
        created.PageLoaded += () => inbox.Enqueue(OnPageLoaded);
        // Export and Import of Satellite's settings, asked for by adapter-panel.js, kept in the mod's own folder (where
        // this dll is); answered on WebOverlay's thread, so the log lines go through the inbox.
        var files = new PageFiles(
            System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location),
            m => inbox.Enqueue(() => Plugin.Log.LogInfo("flyout: " + m)),
            m => inbox.Enqueue(() => Plugin.Log.LogWarning("flyout: " + m))
        );
        created.OnRequest("save-file", files.Save);
        created.OnRequest("list-files", _ => files.List());
        created.OnRequest("open-file", files.Open);
        settings.SettingChangedFor(settings.FlyoutSize, Layout);
        settings.SettingChangedFor(settings.FlyoutOpacity, Layout);
        settings.SettingChangedFor(settings.HiddenFps, PostDrawing);
        settings.SettingChangedFor(settings.SyncTiles, PostDrawing);
        settings.SettingChangedFor(settings.FloorUpKey, FloorKeysChanged);
        settings.SettingChangedFor(settings.FloorDownKey, FloorKeysChanged);
        GameKeyMute.SetKeys(settings.FloorUpKey.Value.MainKey, settings.FloorDownKey.Value.MainKey);

        PostConfig();
        PostState();
        Layout();
        created.Navigate(proxy.AssetUrl("flyout.html"));
        created.Hide();
        Plugin.Log.LogInfo($"flyout created, loading {proxy.AssetUrl("flyout.html")}");
        KeyCode flyoutKey = settings.FlyoutKey.Value.MainKey;
        Plugin.Log.LogInfo(
            $"flyout: {Keys.Relayed.Count} keys go to the page while it is in use; the flyout key is {Keys.CodeOf(flyoutKey) ?? (Keys.IsMouse(flyoutKey) ? "a mouse button" : flyoutKey + ", which the page can't see")}; floor keys {settings.FloorUpKey.Value} (up) and {settings.FloorDownKey.Value} (down)"
        );
    }

    internal void PostConfig() => hud?.Post("config", ConfigJson(), PostOptions.Retain);

    private void PostState() =>
        hud?.Post("state", live == true ? "live" : "parked", PostOptions.Retain);

    private void PostDrawing() => hud?.Post("drawing", settings.DrawingJson());

    /// <summary>What the page's adapter is told, also put into Satellite's page by the proxy before its scripts run.</summary>
    internal string ConfigJson()
    {
        string drawing = settings.DrawingJson();
        return "{\"mode\":\"panel\",\"key\":"
            + Keys.PageJson(settings.FlyoutKey.Value)
            + ",\"floorButtons\":"
            + FloorButtonsJson()
            + ","
            + drawing.Substring(1);
    }

    /// <summary>
    /// The mouse buttons among the floor keys, as the page numbers them: the page keeps them from Satellite, which takes
    /// any button for a press on the map, and from the browser (back, forward).
    /// </summary>
    private string FloorButtonsJson()
    {
        int up = Keys.PageButton(settings.FloorUpKey.Value.MainKey);
        int down = Keys.PageButton(settings.FloorDownKey.Value.MainKey);
        var buttons = new StringBuilder("[");
        foreach (int button in new[] { up, down })
        {
            if (button < 0)
                continue;
            if (buttons.Length > 1)
                buttons.Append(',');
            buttons.Append(button);
        }

        return buttons.Append(']').ToString();
    }

    private void FloorKeysChanged()
    {
        GameKeyMute.SetKeys(settings.FloorUpKey.Value.MainKey, settings.FloorDownKey.Value.MainKey);
        PostConfig();
    }

    /// <summary>The game picture in the HUD's pixels: the game window's inside, which WebOverlay sizes the HUD to.</summary>
    private static void PictureSize(out int width, out int height)
    {
        if (ForegroundProbe.TryGameSize(out width, out height))
            return;
        width = Screen.width;
        height = Screen.height;
    }

    /// <summary>The box: centred, its size a share of the game picture; for the window's shape and for the page.</summary>
    private void Layout()
    {
        PictureSize(out laidOutWidth, out laidOutHeight);
        float share = settings.FlyoutSize.Value / 100f;
        int width = Mathf.RoundToInt(laidOutWidth * share);
        int height = Mathf.RoundToInt(laidOutHeight * share);
        int x = (laidOutWidth - width) / 2;
        int y = (laidOutHeight - height) / 2;
        box = new[] { new OverlayRegion(x, y, width, height) };
        hud?.Post(
            "box",
            FormattableString.Invariant(
                $"{{\"x\":{x},\"y\":{y},\"w\":{width},\"h\":{height},\"opacity\":{settings.FlyoutOpacity.Value:0.###}}}"
            ),
            PostOptions.Retain
        );
        if (live == true)
            hud?.SetShape(box);
    }

    /// <summary>Runs the key state machine. Call once per frame.</summary>
    internal void Update()
    {
        while (inbox.TryDequeue(out Action action))
            action();
        if (hud == null)
            return;

        float now = Time.unscaledTime;
        KeyboardShortcut key = settings.FlyoutKey.Value;
        if (waitRelease && !Keys.Held(key.MainKey))
            waitRelease = false;
        // Another program or another mod's overlay in front: whatever the keys do there is not meant for us.
        bool held = !waitRelease && ForegroundProbe.GameInFront && Keys.Held(key, keyWasHeld);
        bool pressed = held && !keyWasHeld;
        bool released = !held && keyWasHeld;
        keyWasHeld = held;

        if (!RaidState.InRaid)
        {
            if (shownForRaid)
                TakeDown("out of the raid");
            // (a Tab that closed the flyout as the raid ended must not keep the game's controls blocked out here)
            tabClosed = false;
            GameInputBlocker.Blocked = false;
            GameKeyMute.FlyoutUp = false;
            floorUpWasHeld = floorDownWasHeld = false;
            return;
        }

        bool visible = RaidState.GameplayVisible;
        if (mode != Mode.Hidden && !visible)
            Close("the raid is no longer on screen");
        if (!shownForRaid && visible)
            ShowForRaid(now);
        PictureSize(out int pictureWidth, out int pictureHeight);
        if (pictureWidth != laidOutWidth || pictureHeight != laidOutHeight)
            Layout();
        if (shownForRaid)
        {
            KeepClickThrough(now);
            IntPtr window = clickThrough.Window;
            if (window != IntPtr.Zero && window != guardedWindow)
            {
                guardedWindow = window;
                FocusShield.Guard(window, hud);
            }

            FocusShield.Watch();
        }

        switch (mode)
        {
            case Mode.Hidden:
                if (pressed && visible)
                {
                    pressedAt = now;
                    Peek();
                }

                break;
            case Mode.PeekHeld:
                if (released)
                {
                    if (now - pressedAt < settings.HoldThreshold.Value / 1000f)
                        Interact();
                    else
                        Close("key released");
                    pressedAt = -1f;
                }

                break;
            case Mode.Interactive:
                // The flyout key closes it, unless it is a keyboard key and the page has a text field focused: then
                // it goes to the page with the other keys and types there.
                if (pressed && (Keys.IsMouse(key.MainKey) || !pageTyping))
                {
                    Close("flyout key");
                    break;
                }

                // Tab, the game's way out of its screens, closes it too, even from a text field. Alt+Tab is Windows'.
                if (TabPressed())
                {
                    tabClosed = true;
                    Close("Tab");
                    break;
                }

                RelayKeys();
                break;
        }

        FloorKey(settings.FloorUpKey.Value, ref floorUpWasHeld, "up");
        FloorKey(settings.FloorDownKey.Value, ref floorDownWasHeld, "down");
        GameKeyMute.FlyoutUp = mode != Mode.Hidden;

        if (tabClosed && !Input.GetKey(KeyCode.Tab))
            tabClosed = false;
        GameInputBlocker.Blocked = mode == Mode.Interactive || tabClosed;
    }

    /// <summary>
    /// A floor key pressed while the flyout is up: Satellite's floor step (adapter-panel.js). A keyboard key types
    /// instead while the page has a text field focused.
    /// </summary>
    private void FloorKey(KeyboardShortcut shortcut, ref bool wasHeld, string direction)
    {
        // Followed while the flyout is away too, so a key already down when it opens is no press.
        bool held = ForegroundProbe.GameInFront && Keys.Held(shortcut, wasHeld);
        bool pressed = held && !wasHeld;
        wasHeld = held;
        if (!pressed || mode == Mode.Hidden)
            return;
        if (mode == Mode.Interactive && pageTyping && !Keys.IsMouse(shortcut.MainKey))
            return;
        floorPresses++;
        hud.Post("floor", direction);
    }

    private static bool TabPressed() =>
        Input.GetKeyDown(KeyCode.Tab)
        && ForegroundProbe.GameInFront
        && !Input.GetKey(KeyCode.LeftAlt)
        && !Input.GetKey(KeyCode.RightAlt)
        && !Input.GetKey(KeyCode.LeftControl)
        && !Input.GetKey(KeyCode.RightControl);

    /// <summary>Shown once per raid, parked: WebOverlay never gives a HUD the keyboard, so this costs the game nothing.</summary>
    private void ShowForRaid(float now)
    {
        shownForRaid = true;
        unsettledSince = now;
        clickThroughWarned = false;
        SetLive(false);
        hud.Show();
        clickThrough.Want(true);
        clickThroughAskedAt = now;
        Plugin.Log.LogInfo("flyout shown for the raid, parked");
    }

    /// <summary>
    /// Asks again until the window's style is in place: the window appears a moment after Show, and a peek that takes
    /// the mouse would stop the player turning.
    /// </summary>
    private void KeepClickThrough(float now)
    {
        if (clickThrough.Settled)
        {
            unsettledSince = -1f;
            return;
        }

        // Counted from the request, not from the raid's start: a close from the page asks for the mouse to pass
        // through again in the same frame this runs, before the worker is done, and that is no reason to warn.
        if (unsettledSince < 0f)
            unsettledSince = now;
        if (now - clickThroughAskedAt >= 0.25f)
        {
            clickThroughAskedAt = now;
            clickThrough.Want(mode != Mode.Interactive);
        }

        if (!clickThroughWarned && now - unsettledSince > 5f)
        {
            clickThroughWarned = true;
            Plugin.Log.LogWarning(
                "flyout: its window was not found to let the mouse through; a peek may stop the mouse turning the player."
            );
        }
    }

    private void Peek()
    {
        mode = Mode.PeekHeld;
        peekNumber++;
        floorPresses = 0;
        SetLive(true);
        if (!settings.LogInput.Value)
            return;
        int number = peekNumber;
        hud.Request(
            "stats",
            "",
            answer =>
                inbox.Enqueue(() =>
                    Diag($"peek {number}: page since the last peek {answer ?? "(no answer)"}")
                )
        );
    }

    private void Interact()
    {
        mode = Mode.Interactive;
        pageTyping = false;
        pagePresses = 0;
        interactedAt = Time.unscaledTime;
        FocusShield.TakeReport();
        SetLive(true);
        clickThrough.Want(false);
        CursorRequest.Want(true);
        GameInputBlocker.Blocked = true;
        Plugin.Log.LogInfo("flyout in use (tap)");
    }

    internal void Close(string why)
    {
        if (mode == Mode.Hidden)
            return;
        Mode was = mode;
        mode = Mode.Hidden;
        pressedAt = -1f;
        GameInputBlocker.Blocked = false;
        if (was == Mode.Interactive)
        {
            // The press that closed it is not the start of the next peek.
            waitRelease = true;
            CursorRequest.Want(false);
            clickThrough.Want(true);
        }

        pageTyping = false;
        SetLive(false);
        FocusShield.Watch();
        string floors = floorPresses > 0 ? $"; floor key presses: {floorPresses}" : "";
        floorPresses = 0;
        if (was == Mode.Interactive)
        {
            string shield = FocusShield.TakeReport();
            Plugin.Log.LogInfo(
                FormattableString.Invariant(
                    $"flyout closed from {was} ({why}) after {Time.unscaledTime - interactedAt:0.0} s; the page saw {pagePresses} mouse presses"
                )
                    + (shield == null ? "" : "; " + shield)
                    + floors
            );
        }
        else
            Plugin.Log.LogInfo($"flyout closed from {was} ({why}){floors}");
    }

    /// <summary>The raid is over: the HUD is hidden for real, and shown again in the next raid.</summary>
    private void TakeDown(string why)
    {
        Close(why);
        shownForRaid = false;
        hud.Hide();
        live = null;
        Plugin.Log.LogInfo($"flyout hidden ({why})");
    }

    private void SetLive(bool on)
    {
        if (live == on)
            return;
        live = on;
        hud.SetShape(on ? box : Nothing);
        PostState();
    }

    /// <summary>
    /// The keys that went down and up this frame, with the modifiers held and the text they typed, for the page: one
    /// message a frame, and none when nothing was pressed.
    /// </summary>
    private void RelayKeys()
    {
        if (!ForegroundProbe.GameInFront)
            return;
        relayed.Length = 0;
        KeyCode floorUp = settings.FloorUpKey.Value.MainKey;
        KeyCode floorDown = settings.FloorDownKey.Value.MainKey;
        foreach (Keys.Key k in Keys.Relayed)
        {
            // A keyboard floor key is the flyout's own (FloorKey), unless it types into a text field: sent on as well,
            // Satellite would act on it a second time (on ] or [) or do something else.
            if (!pageTyping && (k.Unity == floorUp || k.Unity == floorDown))
                continue;
            if (Input.GetKeyDown(k.Unity))
                Relay('d', k.Code);
            if (Input.GetKeyUp(k.Unity))
                Relay('u', k.Code);
        }

        string typed = Input.inputString;
        if (relayed.Length == 0 && string.IsNullOrEmpty(typed))
            return;
        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
        hud.Post(
            "keys",
            "{\"k\":["
                + relayed
                + "],\"s\":"
                + Bool(shift)
                + ",\"c\":"
                + Bool(ctrl)
                + ",\"a\":"
                + Bool(alt)
                + ",\"t\":"
                + Json.String(typed ?? "")
                + "}"
        );
    }

    private void Relay(char kind, string code)
    {
        if (relayed.Length > 0)
            relayed.Append(',');
        relayed.Append("[\"").Append(kind).Append("\",\"").Append(code).Append("\"]");
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private void OnPage(string payload)
    {
        if (payload.StartsWith("hello", StringComparison.Ordinal))
        {
            // Satellite's page in the iframe loads after flyout.html, where the retained messages were replayed: it
            // gets what it has missed again.
            PostConfig();
            PostState();
            PostDrawing();
            if (payload == adapterNote)
                return;
            adapterNote = payload;
            if (payload == "hello")
                Plugin.Log.LogInfo("flyout: Satellite's page is up with the adapter");
            else
                Plugin.Log.LogWarning(
                    "flyout: Satellite's page lacks elements the adapter uses ("
                        + payload.Substring(6)
                        + "); a Satellite update may have changed them."
                );
            return;
        }

        if (payload == "press")
            pagePresses++;
        else if (payload == "typing")
            pageTyping = true;
        else if (payload == "not typing")
            pageTyping = false;
        else if (payload == "close" && mode == Mode.Interactive)
            Close("page: Esc or the flyout key");
    }

    private void OnPageLoaded()
    {
        Diag("page loaded");
        if (settings.DevTools.Value && !devToolsOpened)
        {
            devToolsOpened = true;
            hud.OpenDevTools();
        }
    }

    private void OnFailed(IWebOverlay failed)
    {
        Plugin.Log.LogWarning($"flyout failed: {failed.Failure}: {failed.FailureMessage}");
        if (mode == Mode.Interactive)
            CursorRequest.Want(false);
        mode = Mode.Hidden;
        shownForRaid = false;
        live = null;
        GameInputBlocker.Blocked = false;
        // (Update stops here once the HUD is gone: the game must have its keys back for good)
        GameKeyMute.FlyoutUp = false;
        clickThrough.Forget();
        FocusShield.Forget();
        guardedWindow = IntPtr.Zero;
        if (ReferenceEquals(hud, failed))
            hud = null;
        failed.Dispose();
    }

    private void Diag(string message)
    {
        if (settings.LogInput.Value)
            Plugin.Log.LogInfo("flyout: " + message);
    }

    public void Dispose()
    {
        GameInputBlocker.Blocked = false;
        GameKeyMute.FlyoutUp = false;
        FocusShield.Remove();
        hud?.Dispose();
        hud = null;
    }
}
