using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using BepInEx.Configuration;
using SatelliteOverlay.Client.Controls;
using SatelliteOverlay.Client.Game;
using SatelliteOverlay.Client.Proxy;
using UnityEngine;
using WebOverlay;

namespace SatelliteOverlay.Client.Overlays;

/// <summary>
/// Satellite's full page in a WebOverlay panel over the raid: held, a peek the game keeps playing through; tapped,
/// a window the mouse and keyboard work in.
/// </summary>
/// <remarks>
/// <para>
/// Design A of the plan: the peek is the same panel as the interactive window. WebOverlay's Show() always takes the
/// keyboard, and the 0.1.0 spike showed what that costs a peek: Show answered 250-600 ms after the key went down,
/// Unity dropped every held key each time, and the page opened on its last picture and then slid to the player.
/// </para>
/// <para>
/// So the panel is shown once per raid, as soon as the raid is on screen, with its window shape cut to nothing
/// (parked); the keyboard goes straight back to the game. A peek only gives the window its shape back: no Show, no
/// focus change. Tapping for use calls Show, which takes the keyboard; closing parks the panel again and hands the
/// keyboard to the game. Keys Unity dropped across a focus change are pressed again (<see cref="Keys.RepressDropped"/>).
/// The panel is really hidden only when the raid ends.
/// </para>
/// </remarks>
internal sealed class Flyout : IDisposable
{
    internal enum Mode
    {
        Hidden,
        PeekHeld,
        Interactive,
        PeekLatched,
    }

    // Also how the panel's window is told from other overlays (ForegroundProbe.InFront), so it must be this mod's own.
    private const string Title = "SatelliteOverlay flyout";

    private static bool PanelInFront => ForegroundProbe.InFront(Title);

    // A zero-sized rectangle: WebOverlay turns it into an empty window region, which clips the picture and the mouse.
    private static readonly OverlayRegion[] Nothing = { new OverlayRegion(0, 0, 0, 0) };

    private readonly SatelliteProxy proxy;
    private readonly Settings settings;
    private readonly ConcurrentQueue<Action> inbox = new();
    private IWebOverlay panel;
    private Mode mode;
    private bool keyWasHeld;
    private float pressedAt = -1f;
    private bool adapterAlive;
    private string adapterNote;

    // Shown (by WebOverlay) for this raid, and whether its shape is the whole window; null until a shape was set.
    // (0.2.0 started at false, so priming's SetLive(false) did nothing and the panel came up whole.)
    private bool primed;
    private bool? live;
    private float visibleSince = -1f;

    // The key that closed the flyout is still down: it isn't a new press until it has been let go.
    private bool waitRelease;

    // Interactive: the keyboard has been seen in the panel since the tap. Until then the game being in front is the
    // Show still on its way, not a click outside.
    private bool panelSeenInFront;
    private float interactiveAt;

    // Whether the page itself has the keyboard, as its adapter reports. Until it is clicked, the panel's window holds
    // the keyboard and WebOverlay hands the mod every key through KeyPressed.
    private bool pageFocused;

    // Set by the overlay thread in Show's answer, right after the panel took the keyboard.
    private volatile bool showWantsGame;
    private volatile bool refocusDone;
    private volatile bool refocusOk;
    private volatile int refocusTicks;
    private volatile string showOutcome;
    private int showTicks;

    // Pressing again the keys Unity dropped when the panel had the keyboard for a moment.
    private float repressUntil = -1f;
    private int repressFrame;
    private string repressWhy;
    private readonly HashSet<KeyCode> repressed = new();
    private float panelFrontSince = -1f;

    private int peekNumber;

    internal Flyout(SatelliteProxy proxy, Settings settings)
    {
        this.proxy = proxy;
        this.settings = settings;
    }

    internal Mode Current => mode;

    internal bool Shown => mode != Mode.Hidden;

    /// <summary>Creates the panel, hidden, with Satellite loading in it.</summary>
    internal void Create()
    {
        if (panel != null)
            return;
        int width = Mathf.RoundToInt(Screen.width * settings.FlyoutSize.Value / 100f);
        int height = Mathf.RoundToInt(Screen.height * settings.FlyoutSize.Value / 100f);
        IWebOverlay created = WebOverlays.Create(
            Title,
            new OverlayOptions
            {
                Width = width,
                Height = height,
                Frame = false,
                // The page hands the flyout key and Esc over itself (adapter-panel.js); a close key here would also take
                // Esc away from Satellite's own search and menu.
                CloseKeys = new int[0],
                FreeCursorWhileShown = true,
                ClickThroughWhenUnfocused = true,
                RememberBounds = false,
                Opacity = settings.FlyoutOpacity.Value,
                AllowedOrigins = new[] { proxy.Origin },
                DevTools = settings.DevTools.Value,
            }
        );
        if (created == null)
        {
            Plugin.Log.LogWarning("WebOverlay can't make overlays in this session; no flyout.");
            return;
        }

        panel = created;
        created.Failed += () => inbox.Enqueue(() => OnFailed(created));
        created.ChannelMessage += (channel, payload) =>
        {
            if (channel == "flyout")
                inbox.Enqueue(() => OnPage(payload));
        };
        created.KeyPressed += vk => inbox.Enqueue(() => OnKey(vk));
        created.VisibilityChanged += visible =>
            inbox.Enqueue(() => Diag($"panel visible={visible}"));
        created.PageLoaded += () => inbox.Enqueue(() => Diag("page loaded"));
        PostConfig();
        created.Post("state", "parked", PostOptions.Retain);
        created.Navigate(proxy.PageUrl("panel"));
        created.Hide();
        Plugin.Log.LogInfo($"flyout created, {width}x{height}, loading {proxy.PageUrl("panel")}");
    }

    internal void PostConfig() => panel?.Post("config", ConfigJson(), PostOptions.Retain);

    /// <summary>What the panel's adapter is told, also put into the page by the proxy before its scripts run.</summary>
    internal string ConfigJson() =>
        "{\"mode\":\"panel\",\"key\":" + Keys.PageJson(settings.FlyoutKey.Value) + "}";

    /// <summary>Runs the key state machine. Call once per frame.</summary>
    internal void Update()
    {
        while (inbox.TryDequeue(out Action action))
            action();
        if (panel == null)
            return;

        float now = Time.unscaledTime;
        KeyboardShortcut key = settings.FlyoutKey.Value;
        if (waitRelease && !Keys.Held(key.MainKey))
            waitRelease = false;
        // Another program or another mod's overlay in front: whatever the keys do there is not meant for us.
        bool held =
            !waitRelease
            && (ForegroundProbe.GameInFront || PanelInFront)
            && Keys.Held(key, keyWasHeld);
        bool pressed = held && !keyWasHeld;
        bool released = !held && keyWasHeld;
        keyWasHeld = held;

        if (!RaidState.InRaid)
        {
            if (primed)
                TakeDown("out of the raid");
            visibleSince = -1f;
            return;
        }

        bool visible = RaidState.GameplayVisible;
        if (visible && visibleSince < 0f)
            visibleSince = now;
        if (mode != Mode.Hidden && !visible)
            Close("the raid is no longer on screen");
        // Shown once, with nothing of it on screen, as soon as the raid is: at a moment no key is held if there is one
        // in the first few seconds, so the keyboard's trip to the panel and back goes unnoticed.
        if (!primed && visible && (Keys.PhysicallyHeld().Count == 0 || now - visibleSince > 3f))
            Prime(false, "the raid is on screen");

        AfterRefocus(now);

        float tap = settings.HoldThreshold.Value / 1000f;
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
                    if (now - pressedAt < tap)
                        Interact("tap");
                    else
                        Close("key released");
                    pressedAt = -1f;
                }

                break;
            case Mode.PeekLatched:
                if (pressed)
                    pressedAt = now;
                else if (released && pressedAt >= 0f)
                {
                    if (now - pressedAt < tap)
                        Interact("tap from the latched peek");
                    else
                        Close("key released from the latched peek");
                    pressedAt = -1f;
                }

                break;
            case Mode.Interactive:
                // A mouse button as the flyout key never reaches the page or the panel's window.
                if (pressed && Keys.TryGet(key.MainKey, out Keys.Key k) && k.Code == null)
                {
                    Close("flyout key (mouse button)");
                    break;
                }

                if (PanelInFront)
                    panelSeenInFront = true;
                else if (panelSeenInFront && ForegroundProbe.GameInFront)
                    Latch();
                else if (!panelSeenInFront && now - interactiveAt > 1f)
                {
                    Plugin.Log.LogWarning(
                        "flyout: the panel did not take the keyboard within a second of the tap; latching."
                    );
                    Latch();
                }

                break;
        }

        KeepKeyboardWithGame(now);
        RunRepress(now);
        GameInputBlocker.Blocked = mode == Mode.Interactive && PanelInFront;
    }

    internal void OnApplicationFocus(bool focused) =>
        Diag($"unity focus={focused} mode={mode} frame={Time.frameCount}");

    /// <summary>Shows the panel for this raid and gives the keyboard straight back to the game.</summary>
    private void Prime(bool liveNow, string why)
    {
        primed = true;
        // Always set before the Show, whatever was set last: the window must come up with the shape asked for.
        live = null;
        SetLive(liveNow);
        showWantsGame = true;
        refocusDone = false;
        showOutcome = null;
        showTicks = Environment.TickCount;
        panel.Show(outcome =>
        {
            // The overlay thread, right after the panel took the foreground: hand it straight back.
            showOutcome = outcome.ToString();
            if (showWantsGame)
            {
                refocusOk = ForegroundProbe.FocusGame();
                refocusTicks = Environment.TickCount;
                refocusDone = true;
            }
        });
        Plugin.Log.LogInfo(
            $"flyout shown for the raid, {(liveNow ? "on screen" : "parked")} ({why})"
        );
    }

    private void AfterRefocus(float now)
    {
        if (!refocusDone)
            return;
        refocusDone = false;
        Plugin.Log.LogInfo(
            $"flyout: show={showOutcome}, keyboard back to the game {(refocusOk ? "ok" : "FAILED")} after {refocusTicks - showTicks} ms"
        );
        StartRepress(now, "the flyout was shown");
    }

    private void Peek()
    {
        mode = Mode.PeekHeld;
        peekNumber++;
        if (!primed)
            Prime(true, "peek before the raid was on screen");
        else
            SetLive(true);
        int number = peekNumber;
        panel.Request(
            "stats",
            "",
            answer =>
                inbox.Enqueue(() =>
                    Plugin.Log.LogInfo(
                        $"peek {number}: page since the last peek {answer ?? "(no answer)"}"
                    )
                )
        );
    }

    private void Interact(string why)
    {
        mode = Mode.Interactive;
        showWantsGame = false;
        panelSeenInFront = false;
        pageFocused = false;
        interactiveAt = Time.unscaledTime;
        SetLive(true);
        panel.Show();
        Plugin.Log.LogInfo($"flyout interactive ({why})");
    }

    private void Latch()
    {
        mode = Mode.PeekLatched;
        pressedAt = -1f;
        pageFocused = false;
        GameInputBlocker.Blocked = false;
        Plugin.Log.LogInfo(
            "flyout latched: the game has the keyboard, the flyout stays up click-through"
        );
    }

    internal void Close(string why)
    {
        if (mode == Mode.Hidden)
            return;
        Mode was = mode;
        mode = Mode.Hidden;
        showWantsGame = false;
        pressedAt = -1f;
        pageFocused = false;
        GameInputBlocker.Blocked = false;
        SetLive(false);
        if (was == Mode.Interactive)
        {
            // The press that closed it is not the start of the next peek.
            waitRelease = true;
            if (PanelInFront)
            {
                bool ok = ForegroundProbe.FocusGame();
                if (!ok)
                    Plugin.Log.LogWarning("flyout: could not give the keyboard back to the game");
                StartRepress(Time.unscaledTime, "the flyout was closed");
            }
        }

        Plugin.Log.LogInfo($"flyout closed from {was} ({why})");
    }

    /// <summary>The raid is over: the panel is hidden for real, and shown again in the next raid.</summary>
    private void TakeDown(string why)
    {
        mode = Mode.Hidden;
        primed = false;
        showWantsGame = false;
        pressedAt = -1f;
        GameInputBlocker.Blocked = false;
        SetLive(false);
        panel.Hide();
        Plugin.Log.LogInfo($"flyout hidden ({why})");
    }

    private void SetLive(bool on)
    {
        if (live == on)
            return;
        live = on;
        panel.SetShape(on ? null : Nothing);
        panel.Post("state", on ? "live" : "parked", PostOptions.Retain);
    }

    // Only Interactive may keep the keyboard in the panel. Anything else holding it there for more than a moment
    // (a Show whose answer was lost, a stray click) would leave the player unable to move.
    private void KeepKeyboardWithGame(float now)
    {
        if (mode == Mode.Interactive || !primed || !PanelInFront)
        {
            panelFrontSince = -1f;
            return;
        }

        if (panelFrontSince < 0f)
            panelFrontSince = now;
        else if (now - panelFrontSince > 0.15f)
        {
            bool ok = ForegroundProbe.FocusGame();
            Plugin.Log.LogWarning(
                $"flyout: the panel had the keyboard outside use; gave it back to the game ({ok})."
            );
            panelFrontSince = now;
            StartRepress(now, "the panel had the keyboard");
        }
    }

    private void StartRepress(float now, string why)
    {
        repressUntil = now + 0.5f;
        repressFrame = Time.frameCount;
        repressWhy = why;
        repressed.Clear();
    }

    private void RunRepress(float now)
    {
        if (repressUntil < 0f)
            return;
        if (now > repressUntil)
        {
            repressUntil = -1f;
            return;
        }

        if (!settings.RepressKeys.Value || mode == Mode.Interactive || !ForegroundProbe.GameInFront)
            return;
        int frames = Time.frameCount - repressFrame;
        if (frames < 2)
            return;
        List<KeyCode> again = Keys.RepressDropped(ExceptKeys(), repressed);
        if (again.Count > 0)
            Plugin.Log.LogInfo(
                $"flyout: pressed {string.Join(",", again)} again for the game ({repressWhy}; frame +{frames})"
            );
    }

    private ICollection<KeyCode> ExceptKeys()
    {
        KeyboardShortcut key = settings.FlyoutKey.Value;
        return new HashSet<KeyCode>(key.Modifiers) { key.MainKey, KeyCode.Escape };
    }

    private void OnPage(string payload)
    {
        if (payload.StartsWith("hello", StringComparison.Ordinal))
        {
            adapterAlive = true;
            if (payload != adapterNote)
            {
                adapterNote = payload;
                if (payload == "hello")
                    Plugin.Log.LogInfo("flyout: Satellite's page is up with the adapter");
                else
                    Plugin.Log.LogWarning(
                        "flyout: Satellite's page lacks elements the adapter uses ("
                            + payload.Substring(6)
                            + "); a Satellite update may have changed them."
                    );
            }

            return;
        }

        switch (payload)
        {
            case "focus":
                pageFocused = true;
                Diag("page has the keyboard");
                break;
            case "blur":
                pageFocused = false;
                Diag("page lost the keyboard");
                break;
            case "close" when mode == Mode.Interactive:
                Close("page: flyout key or Esc");
                break;
        }
    }

    /// <summary>
    /// A key the panel's window heard: every key while the window itself holds the keyboard (before the page is
    /// clicked), and only keys that type nothing while the page does.
    /// </summary>
    private void OnKey(int vk)
    {
        Diag($"key {vk:X2} mode={mode} pageFocused={pageFocused}");
        if (mode != Mode.Interactive || (adapterAlive && pageFocused))
            return;
        KeyboardShortcut key = settings.FlyoutKey.Value;
        if (vk == 0x1B)
            Close("Esc");
        else if (Keys.TryGet(key.MainKey, out Keys.Key main) && main.Vk == vk && ModifiersHeld(key))
            Close("flyout key");
    }

    private static bool ModifiersHeld(KeyboardShortcut key)
    {
        foreach (KeyCode modifier in key.Modifiers)
        {
            if (!Keys.Held(modifier))
                return false;
        }

        return true;
    }

    private void OnFailed(IWebOverlay failed)
    {
        Plugin.Log.LogWarning($"flyout failed: {failed.Failure}: {failed.FailureMessage}");
        mode = Mode.Hidden;
        primed = false;
        live = null;
        GameInputBlocker.Blocked = false;
        if (ReferenceEquals(panel, failed))
            panel = null;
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
        panel?.Dispose();
        panel = null;
    }
}
