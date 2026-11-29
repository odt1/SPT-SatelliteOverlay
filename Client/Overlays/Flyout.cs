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
/// Design A of the plan: the peek is the same panel as the interactive window. WebOverlay's Show() always takes the
/// keyboard, so for a peek the keyboard goes straight back to the game from the overlay thread, in the Show's own
/// answer, and ClickThroughWhenUnfocused then lets the mouse through. Unity may forget keys held across that moment;
/// <see cref="Keys.RepressDropped"/> hands them back. Every peek is logged so the in-game test can tell whether it
/// worked.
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

    private const string Title = "Satellite";

    private readonly SatelliteProxy proxy;
    private readonly Settings settings;
    private readonly ConcurrentQueue<Action> inbox = new();
    private IWebOverlay panel;
    private Mode mode;
    private bool keyWasHeld;
    private float pressedAt = -1f;
    private bool adapterAlive;
    private string adapterNote;

    // Interactive: the keyboard has been seen in the panel since the tap. Until then the game being in front is the
    // Show still on its way, not a click outside.
    private bool panelSeenInFront;
    private float interactiveAt;

    // Read and written by the overlay thread in the peek's Show answer.
    private volatile bool peekWantsGame;
    private volatile int refocusTicks;
    private volatile bool refocusDone;
    private volatile bool refocusOk;
    private volatile string showOutcome;

    // The peek being logged.
    private int peekNumber;
    private int peekShowTicks;
    private int peekFrame;
    private string heldAtPeek;
    private string unityAtPeek;
    private bool peekReported;
    private bool unityLostFocus;
    private readonly HashSet<KeyCode> repressed = new();
    private float panelFrontSince = -1f;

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
        // Another program in front: whatever the keys do there is not meant for the game.
        bool held = ForegroundProbe.OursInFront && Keys.Held(key, keyWasHeld);
        bool pressed = held && !keyWasHeld;
        bool released = !held && keyWasHeld;
        keyWasHeld = held;

        if (mode != Mode.Hidden && !RaidState.GameplayVisible)
        {
            Close("the raid is no longer on screen");
            return;
        }

        float tap = settings.HoldThreshold.Value / 1000f;
        switch (mode)
        {
            case Mode.Hidden:
                if (pressed && RaidState.GameplayVisible)
                {
                    pressedAt = now;
                    Peek();
                }

                break;
            case Mode.PeekHeld:
                WatchPeek(now);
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
                // The page sees keyboard keys itself; a mouse button as the flyout key never reaches it.
                if (pressed && Keys.TryGet(key.MainKey, out Keys.Key k) && k.Code == null)
                {
                    Close("flyout key (mouse button)");
                    break;
                }

                if (ForegroundProbe.OverlayInFront)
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

        GameInputBlocker.Blocked = mode == Mode.Interactive && ForegroundProbe.OverlayInFront;
    }

    internal void OnApplicationFocus(bool focused)
    {
        if (mode == Mode.PeekHeld && !focused)
            unityLostFocus = true;
        Diag($"unity focus={focused} mode={mode} frame={Time.frameCount}");
    }

    private void Peek()
    {
        mode = Mode.PeekHeld;
        peekNumber++;
        peekFrame = Time.frameCount;
        peekShowTicks = Environment.TickCount;
        heldAtPeek = string.Join(",", Keys.PhysicallyHeld());
        unityAtPeek = string.Join(",", Keys.UnityHeld());
        peekReported = false;
        unityLostFocus = false;
        repressed.Clear();
        refocusDone = false;
        refocusOk = false;
        showOutcome = null;
        panelFrontSince = -1f;
        peekWantsGame = true;
        int number = peekNumber;
        panel.Show(outcome =>
        {
            // The overlay thread, right after the panel took the foreground: hand it straight back.
            showOutcome = outcome.ToString();
            if (peekWantsGame && number == peekNumber)
            {
                refocusOk = ForegroundProbe.FocusGame();
                refocusTicks = Environment.TickCount;
                refocusDone = true;
            }
        });
    }

    /// <summary>The peek's first frames: hands back keys Unity dropped, retakes the keyboard if it stuck in the panel, logs.</summary>
    private void WatchPeek(float now)
    {
        if (!refocusDone)
            return;
        int frames = Time.frameCount - peekFrame;
        int sinceRefocus = Environment.TickCount - refocusTicks;
        if (settings.RepressKeys.Value && sinceRefocus < 500 && frames >= 2)
        {
            List<KeyCode> again = Keys.RepressDropped(ExceptKeys(), repressed);
            if (again.Count > 0)
                Diag(
                    $"peek {peekNumber}: pressed again {string.Join(",", again)} (frame +{frames}, {sinceRefocus} ms after the refocus)",
                    always: true
                );
        }

        // The keyboard should be the game's again; if the panel kept it, take it back once more.
        if (ForegroundProbe.OverlayInFront)
        {
            if (panelFrontSince < 0f)
                panelFrontSince = now;
            else if (now - panelFrontSince > 0.15f)
            {
                bool ok = ForegroundProbe.FocusGame();
                Plugin.Log.LogWarning(
                    $"peek {peekNumber}: the panel still had the keyboard; refocused the game again ({ok})."
                );
                panelFrontSince = now;
            }
        }
        else
            panelFrontSince = -1f;

        if (!peekReported && frames >= 6)
        {
            peekReported = true;
            Plugin.Log.LogInfo(
                $"peek {peekNumber}: show={showOutcome} refocus={(refocusOk ? "ok" : "FAILED")} after {refocusTicks - peekShowTicks} ms;"
                    + $" unity lost focus={unityLostFocus}; held at the peek [{heldAtPeek}] unity had [{unityAtPeek}];"
                    + $" now held [{string.Join(",", Keys.PhysicallyHeld())}] unity has [{string.Join(",", Keys.UnityHeld())}];"
                    + $" pressed again [{string.Join(",", repressed)}]; game in front={ForegroundProbe.GameInFront}"
            );
        }
    }

    private ICollection<KeyCode> ExceptKeys()
    {
        KeyboardShortcut key = settings.FlyoutKey.Value;
        var except = new HashSet<KeyCode>(key.Modifiers) { key.MainKey };
        return except;
    }

    private void Interact(string why)
    {
        mode = Mode.Interactive;
        peekWantsGame = false;
        panelSeenInFront = false;
        interactiveAt = Time.unscaledTime;
        panel.Show();
        Plugin.Log.LogInfo($"flyout interactive ({why})");
    }

    private void Latch()
    {
        mode = Mode.PeekLatched;
        pressedAt = -1f;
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
        peekWantsGame = false;
        pressedAt = -1f;
        GameInputBlocker.Blocked = false;
        panel?.Hide();
        Plugin.Log.LogInfo($"flyout closed from {was} ({why})");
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

        if (payload == "close" && mode == Mode.Interactive)
            Close("page: flyout key or Esc");
    }

    private void OnKey(int vk)
    {
        // Without the adapter nothing in the page closes the flyout; Esc still does.
        if (vk == 0x1B && mode == Mode.Interactive && !adapterAlive)
            Close("Esc (no adapter in the page)");
    }

    private void OnFailed(IWebOverlay failed)
    {
        Plugin.Log.LogWarning($"flyout failed: {failed.Failure}: {failed.FailureMessage}");
        mode = Mode.Hidden;
        GameInputBlocker.Blocked = false;
        if (ReferenceEquals(panel, failed))
            panel = null;
        failed.Dispose();
    }

    private void Diag(string message, bool always = false)
    {
        if (always || settings.LogInput.Value)
            Plugin.Log.LogInfo("flyout: " + message);
    }

    public void Dispose()
    {
        GameInputBlocker.Blocked = false;
        panel?.Dispose();
        panel = null;
    }
}
