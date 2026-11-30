# SatelliteOverlay: notes for working on it

A BepInEx client plugin for SPT 4.1 (`com.odt.satelliteoverlay`, folder `BepInEx/plugins/ODT-SatelliteOverlay/`) that puts Fums' [Satellite](https://github.com/mrfums/satellite) live map into the raid through [Anvil-WebOverlay](https://github.com/maschine34675/WebOverlay) 1.12.0: a minimap in a corner, and the full Satellite page as a flyout on a key (hold to peek, tap to use). There is no server part: Satellite's own server mod serves the page, and this mod shows it. `README.md` is the player-facing description; this file is for whoever changes the code.

## Ground rules

- **No forks.** Stock WebOverlay and stock Satellite. Everything this mod needs from Satellite's page it gets by injecting its own scripts through its proxy; everything it needs from WebOverlay it gets through the public API, plus the few Win32 and private-field reaches listed under *Facts that took digging*.
- **Never disable a feature of Satellite's page.** Odd-looking behaviour inside the overlay can be something players use: Satellite's fullscreen (F or its button) hides its interface in the flyout and leaves only the map, and that is a feature (a first 0.4.4 build removed it and had to put it back).
- **The game keeps the keyboard, always.** The flyout is a HUD that takes the mouse only; keys reach the page because the mod relays them. Any design that hands the keyboard to a window costs the game a ~100 ms hitch each way (0.2 and 0.3 did, measured with ModProfiler).
- **KISS.** Settings are set once in F12 (corner plus offsets, no move mode). Don't add options the maintainer didn't ask for; propose them.
- **Scope.** Fix what was asked. If a wider change looks better, propose it and wait.
- **Satellite's files are CC BY-NC 4.0 and not ours.** Never copy any of them (scripts, cursors, map scans) into this repository; the focus probe draws its own cursor image for that reason.

## Layout

| Path | What it is |
|---|---|
| `Client/Plugin.cs` | The plugin: settings, the proxy, the two overlays and the cost meter; per-frame `Update` (flyout first, then the meter, then the minimap). |
| `Client/Settings.cs` | Every F12 setting (`com.odt.satelliteoverlay.cfg`), sections `1. Minimap`, `2. Flyout`, `3. Advanced`; `DrawingJson()` for the pages. |
| `Client/Proxy/SatelliteProxy.cs` | The loopback HTTP proxy to Satellite on the SPT server. No Unity or BepInEx types, so it also compiles into a desktop test host. |
| `Client/Overlays/Minimap.cs` | The minimap HUD: creation, box, spans, zoom keys, End toggle, live/parked. |
| `Client/Overlays/Flyout.cs` | The flyout HUD: the key state machine, layout, click-through, key relay, page messages. |
| `Client/Overlays/PageFiles.cs` | The flyout's file requests: Satellite's settings saved to and opened from the mod's own folder. No Unity or BepInEx types (the test host compiles it). |
| `Client/Overlays/Json.cs` | The JSON string escaping the hand-built payloads use. |
| `Client/Overlays/CostMeter.cs` | "Measure the cost of the minimap": steps the minimap through hidden/parked/live at several caps and logs frame times. |
| `Client/Controls/ClickThrough.cs` | Switches `WS_EX_TRANSPARENT` on the flyout's window (on a worker thread) so peeks let the mouse through. |
| `Client/Controls/FocusShield.cs` | Keeps the keyboard with the game when the flyout is clicked (CBT hook plus window subclass), and shows the page's own cursor. |
| `Client/Controls/CursorRequest.cs` | Asks EFT's input tree for the cursor while the flyout is in use (from ModProfiler). |
| `Client/Controls/GameInputBlocker.cs` | Harmony prefix that clears EFT's commands and axes while the flyout is in use (from ModProfiler). |
| `Client/Controls/GameKeyMute.cs` | Harmony prefix on EFT's `InputKey.Update` that keeps the floor keys from the game while the flyout is up. |
| `Client/Controls/ForegroundProbe.cs` | Finds the game window; whether it is in front; its client size (from ModProfiler). |
| `Client/Controls/Keys.cs` | Unity `KeyCode` ↔ virtual key ↔ `KeyboardEvent.code`; the keys relayed to the page; physical key state. |
| `Client/Game/RaidState.cs` | Raid start and end (`GameWorld` hooks), and whether gameplay is on screen. |
| `Client/Game/Coexistence.cs` | Log warnings at start about DynamicMaps, TSD Technologies and an unexpected Satellite version. Changes nothing of theirs. |
| `Client/Web/adapter-common.js` | Injected first into both pages: the `requestAnimationFrame` pacing, the tile decoding option, the page side of the message channels. |
| `Client/Web/adapter-mini.js` | The minimap's adapter: hides all but `#stage`, makes it the box, read-only settings shim, spans. |
| `Client/Web/adapter-panel.js` | The flyout's adapter: the flyout key and Esc, the relayed keys and typing, focus reporting, Satellite's questions asked in the page, Export and Import through the mod. |
| `Client/Web/flyout.html` | The flyout HUD's own page: Satellite in an iframe sized to the box. |
| `Directory.Build.props`, `Directory.Build.targets`, `build/` | The self-contained build: mod identity and version, SPT references, deploy, staging. |
| `tests/web/` | The browser checks: `run.ps1`, `checks.js`, and the test host in `host/`. |
| `tools/package.ps1` | Release build and ZIP into `dist/`. |
| `tools/check-log.ps1` | Reads the game's `LogOutput.log` after a session: the lines every start and raid must have, each use of the flyout, every warning. |
| `tools/focus-probe/` | Desktop probe of WebOverlay's focus, click-through and cursor behaviour with the mod's `FocusShield.cs`. |
| `tools/sample-usage.ps1` | Samples CPU and GPU use of the game, WebView2 and DWM into a CSV, to pair with the cost meter. |
| `docs/` | The maintainer's local work log (`docs/PLAN.md`), excluded through `.git/info/exclude`. Never commit it. |

## How it works

### The proxy

WebView2 refuses the SPT server's self-signed certificate and WebOverlay can't accept it, so `SatelliteProxy` listens on plain `http://127.0.0.1:<port>` (setting "Local port", default 46969) and forwards to the server the game talks to (`RequestHandler.Host`, normally `https://127.0.0.1:6969`), accepting that server's certificate for that one authority only.

- **Paths:** `/satellite/*` is forwarded (GET, POST and HEAD; anything else is 405). `/ov/<name>` serves this mod's files from the embedded `Web/` resources (html, js, css, svg, png). Everything else is 403.
- **Who may ask:** loopback clients only, `Host` must be `127.0.0.1:<port>` or `localhost:<port>` (against DNS rebinding), and `FromOurPages` refuses requests a page of another website sends (`Sec-Fetch-Site` other than `same-origin`/`none`, or a foreign `Origin`). Satellite's own routes have no such checks and some of them write (deleting all raid history is a POST), so this matters: any page in the player's browser can reach the loopback.
- **Injection:** the index page asked for with `?ov=mini` or `?ov=panel` gets, before `</head>`: `<script>window.SatelliteOverlay=<config JSON></script>`, then `adapter-common.js`, then `adapter-<mode>.js` (and `adapter-<mode>.css` if one existed). Satellite's own scripts load at the end of the body, so the adapters run first. Injected pages go out `no-store`; assets get `?v=<version>` and `no-cache`.
- **Streaming:** responses go out chunked with a flush after every read, so Satellite's SSE `api/stream` (it sends `: quiet` every 2 s) arrives live. Cache headers pass through, bodies arrive decompressed.
- **Limits:** 48 concurrent forwarded requests (tiles come in bursts; the stream doesn't count), 15 s timeout, 30 s read timeout. Proxy warnings are capped at 20 per session.
- **Ports:** a taken port, or one Chromium refuses to load from (`UnusablePorts`, Chromium's list plus 80), falls back to a free port with a warning. The overlays' Satellite settings live in `localStorage` of the origin, so a different port starts them from defaults; that is why the port is fixed by default. Satellite in the player's own browser (port 6969) keeps separate settings for the same reason.
- **Server down:** a 503 page "Satellite is not reachable" that reloads itself every 5 s.

### The two overlays

Both are WebOverlay **HUDs** created in `Start` (flyout first, then minimap), hidden right after `Create`, shown at the raid's start and hidden for real when it ends (an overlay hidden for real draws nothing). In a raid each is **live** (its box on screen) or **parked** (cut to nothing, still drawing a few frames a second so it comes back current). Both use `AllowedOrigins = { proxy origin }`, `Transparent`, no frame, no close keys, `RememberBounds = false`.

- **Minimap** (`Interactive = false`, title "Satellite minimap"): loads `/satellite/?ov=mini` directly. `adapter-mini.js` hides everything but `#stage` and turns `#stage` into the box (corner, offsets, size, border, circle, opacity; sizes arrive in screen pixels and are divided by `devicePixelRatio`), then calls `overlay.setShape([stage])` so only the box is composed over the game. The page keeps the full screen as its viewport, so Satellite never switches to its phone layout (below 700×520). The window is shaped to nothing at creation until the adapter has done that, so an adapter-less page (the "not reachable" page) never covers the game.
  - Settings are the flyout's, read only: both pages share the origin and Satellite's `localStorage['livemap']`. A `Storage.prototype` shim returns the saved settings with the minimap's own on top (`follow`, `autoZoom` on, `keepZoom`, `panel`, `side` off, `spanIn`/`spanOut` from the mod, and `player`, whose game to show, set to this game's own SPT session: see *Fika*) and drops every write from the minimap. A `storage` event reloads the minimap 1 s after a real setting changed in the flyout; keys that only record use (`VOLATILE`: zoom, map, floor, panel, tab...) don't count.
  - Zoom is Satellite's own auto zoom (indoors/outdoors) at the spans the mod sends: the adapter sets the hidden sliders `optSpanIn`/`optSpanOut` (step `any`) and dispatches `input`. The zoom keys multiply both spans by 1.25 per step on top of the settings, which never change; steps that would change neither span (Satellite's limits: indoors 10–120 m, outdoors 40–900 m) aren't counted, and "Reset the zoom after" returns to the settings.
  - Live when "Show the minimap" is on, `RaidState.GameplayVisible`, and the flyout isn't shown (unless "Hide while the flyout is open" is off). End and the zoom keys count only while the game is in front and the flyout isn't in use.
- **Flyout** (`Interactive = true`, title "SatelliteOverlay flyout"; `ClickThrough` finds the window by this title, so it must stay unique): loads `/ov/flyout.html`, whose iframe loads `/satellite/?ov=panel`. The HUD covers the whole game picture; the box (centred, "Size" % of the picture) is both the iframe's rect and the window's shape while shown. The picture size comes from the game window's client rect (`ForegroundProbe.TryGameSize`), as WebOverlay sizes HUDs, with Unity's `Screen` size only as a fallback (they differ in borderless below the desktop resolution).
  - **States** (`Flyout.Mode`): `Hidden` → key down while gameplay is visible → `PeekHeld`. Released within "Hold longer than this to peek" (200 ms) → `Interactive`, else back to `Hidden`. `Interactive` closes on the flyout key (unless the page reports a focused text field and the key is a keyboard key: then it types), on Tab (also from a text field; not with Alt or Ctrl), on the page's `close` (Esc with nothing of Satellite's open, or the flyout key), and whenever gameplay leaves the screen. After a close from use the key must be released before it counts again; after a Tab close the input blocker stays on until Tab is up, so the same press doesn't open the inventory.
  - **Peek:** the mouse passes through (`ClickThrough.Want(true)`, `WS_EX_LAYERED` + `WS_EX_TRANSPARENT`), so the player keeps turning and shooting: an interactive window under the screen centre would otherwise take the mouse movement.
  - **In use:** the window takes the mouse, `CursorRequest` frees the game's cursor, `GameInputBlocker.Blocked` keeps the game still, and every frame the keys that went down and up (Unity `GetKeyDown`/`GetKeyUp` over `Keys.Relayed`), the modifiers and `Input.inputString` go to the page as one `keys` message. `adapter-panel.js` turns them into synthetic `keydown`/`keyup` events (with `key` as a US keyboard has it, which Satellite matches its shortcuts on) aimed at the focused text field or else the body, and types `t` into the focused text field with `setRangeText` plus an `input` event (Backspace arrives as `\b`; AltGr is Ctrl and Alt together and types; Ctrl or Alt alone doesn't). Only text fields count as typing (text, search, url, tel, password, textarea), so after a click on a checkbox the flyout key still closes.
  - **Floor keys** ("Floor up key" Mouse4, the forward side button; "Floor down key" Mouse3, the back one; maintainer's decisions, 2026-11-30): only while the flyout is up (peek or in use). `Flyout.FloorKey` reads them like the flyout key (physical state, game in front, followed while hidden too so a key held when the flyout opens is no press) and posts `floor` `up`/`down`; `adapter-panel.js` clicks Satellite's badge arrows `#floorUp`/`#floorDown` (its `stepFloor`, the same as its `]`/`[`: through the floors of the building shown; nothing outdoors). A floor picked with them is dropped when the flyout is put away (`#floorText` clicked: Satellite's "back to the floor it would show by itself"), so each peek opens on the player's floor; a later pick with Satellite's own badge (a real click) or its `[ ] PageUp PageDown` keys is kept, as Satellite keeps it. In use, a keyboard floor key types into a focused text field instead and is otherwise not relayed (Satellite would act on it twice). Mouse buttons among the floor keys go to the page as `floorButtons` (page `button` numbers); the adapter cancels and stops their pointer and mouse events, since Satellite takes any button for a press on the map and the browser goes back on the back button. `GameKeyMute` keeps a floor-key press that started while the flyout was up from the game until it is let go, because Tarkov binds the side buttons too (see *Facts*). The minimap has no floor keys: outside the flyout the keys are the game's.
  - **Focus:** `FocusShield` guards the window (see *Facts that took digging*); `FocusShield.Watch` runs every frame in a raid and gives the keyboard back to the game should it reach the flyout anyway, and the close log line says what the shield did.
  - **Satellite's questions:** WebOverlay turns the browser's dialogs off, so `prompt()` and `confirm()` answered "cancel" at once and saving a preset, deleting one and "reset every setting" did nothing (0.4.7). `adapter-panel.js` replaces `alert`, `confirm` and `prompt` with a dialog in the page (`#ovDialog`). A browser dialog holds the script and this one can't, so the first call answers "cancel" and shows the question; once answered, the event that asked (`window.event`, a click) is made again with the answers queued in order, so a prompt followed by a confirm (a preset name that exists) takes two rounds. While it is up its keys are its own (Enter OK, Esc declines, typing into its field), and putting the flyout away declines it.
  - **Export and Import:** WebOverlay blocks downloads (a warning in the log), and the browser's file picker would be a window over the game that takes the keyboard. The adapter catches a script's click on an `a[download]` to a `blob:` or `data:` URL of a `.json` file and on an `input[type=file]` that accepts `.json`, and asks the mod: `PageFiles` saves into the mod's own folder, where its dll is (the player's Downloads folder until 0.4.9, changed by the maintainer: the mod's files belong with the mod; never over a file there, `name (1).json` as a browser does) and lists that folder's `.json` files, newest first, for a picker in the page; the file picked goes into the input through a `DataTransfer`, with its `change` event. Only `.json` names, never a path, at most 4 MB. Satellite's raid exports (zips from its server) are untouched.

### Messages between C# and the pages

C# uses `IWebOverlay.Post(channel, payload, PostOptions.Retain)`, `ChannelMessage`, `Request`, `OnRequest` and `SetShape`; pages use `window.overlay.send/on/off/request/onRequest/setShape`. In the flyout, Satellite's page lives in an iframe and uses the top document's `window.overlay` (same origin; `SatelliteOverlayKit.overlay` resolves it). WebOverlay replays retained messages when a page loads, but the iframe loads after that and messages for channels nobody listens to yet are dropped, so the flyout re-sends `config`, `state` and `drawing` when its adapter says `hello`. `kit.on` registers handlers on the top document's overlay and removes them on `pagehide`, because Satellite reloads itself (language, presets) and the old page's handlers would otherwise keep running.

| Channel | Direction | Payload |
|---|---|---|
| `window.SatelliteOverlay` (not a channel) | proxy → page, before Satellite's scripts | mini: `{"mode":"mini","state","fps","box":{...},"prefs":{...},"hiddenFps","syncTiles"}`; panel: `{"mode":"panel","key":{"code","ctrl","shift","alt"},"floorButtons":[n,...],"hiddenFps","syncTiles"}` |
| `config` | C# → flyout (retained) | the panel config above, again on hello and when the flyout key or a floor key changes |
| `state` | C# → both (retained) | `live` or `parked` |
| `box` | C# → minimap (retained) | `{"corner","size","x","y","circle","border","borderColor":"#RRGGBBAA","opacity"}` |
| `box` | C# → `flyout.html` (retained) | `{"x","y","w","h","opacity"}` in screen pixels |
| `spans` | C# → minimap (retained) | `{"in":m,"out":m}` |
| `fps` | C# → minimap (retained) | the frame rate cap, 0 for every frame |
| `drawing` | C# → both | `{"hiddenFps":n,"syncTiles":bool}`; retained for the minimap, re-sent on hello for the flyout |
| `keys` | C# → flyout | `{"k":[["d"|"u","KeyM"],...],"s":shift,"c":ctrl,"a":alt,"t":"typed text"}` once a frame while in use and something was pressed |
| `floor` | C# → flyout | `up` or `down`: a floor key pressed while the flyout is up |
| `minimap` | minimap → C# | `hello`, or `hello missing=<ids>` when Satellite's page lacks an element the adapter needs |
| `flyout` | flyout → C# | `hello` / `hello missing=<ids>`, `press` (a mouse press, counted for the log), `typing` / `not typing`, `close` |
| request `stats` | C# → page | `{"frames","parkedFrames","parked","focused","visibility"}` since the last ask |
| request `save-file` | flyout → C# (answered on WebOverlay's thread) | `name\ntext`; answer `{"path"}` or `{"error"}` |
| request `list-files` | flyout → C# | answer `{"folder","files":[{"name","time":ms,"size"}]}` (at most 50, newest first) or `{"error"}` |
| request `open-file` | flyout → C# | a name from the list; answer `{"name","text"}` or `{"error"}` |

### Frame pacing and tiles (`adapter-common.js`)

Satellite draws in one `requestAnimationFrame` loop. The adapter replaces `requestAnimationFrame`/`cancelAnimationFrame` before Satellite's script loads: while parked a frame opens only every `1000 / hiddenFps` ms ("Redraws while hidden", default 4; waits over 50 ms are a timer instead of a frame-by-frame wait; 0 holds the loop until the page is live again), and while live at most the frame rate cap (minimap: 30; flyout: every frame). Every callback of an open frame runs. Satellite's own "Performance mode" (`prefs.lowPower`) is deliberately not used: it only skips some redraws, the loop still runs, and toggling it would rewrite the player's saved choice.

Satellite marks its map tiles `img.decoding = 'async'`. Over a GPU-bound game the browser then draws frames before a tile is decoded for the new zoom, and fast pans and zooms flash black patches (not seen in a normal browser; cause inferred). "Draw map tiles once decoded" (`syncTiles`) overrides the `decoding` setter on `HTMLImageElement.prototype` to turn Satellite's `async` into `sync`, live both ways. It is off by default since 0.4.6: sync makes each frame wait for its tiles, which felt sluggish in game.

## Settings

All in `Client/Settings.cs`. Changes apply live through `Settings.SettingChangedFor(entry, action)` and the channels above; only "Local port" and "Developer tools" need a game restart.

- **BepInEx refuses these characters in setting names:** `= \n \t \ " ' [ ]`. One apostrophe made 0.3.2 throw in `Awake` and stay off. Check every new name.
- **A changed default doesn't reach existing players:** BepInEx keeps a value already saved in the `.cfg`. Say so in release notes when a default changes.
- **Numpad digits as keys:** with NumLock on, Windows turns Shift + a numpad digit into a navigation key and releases Shift, which stops the player's sprint. The zoom keys are Numpad + and − for that reason, and the descriptions warn against digits.
- **Readable names:** the names are what players see in F12, so they are plain sentences ("Hold longer than this to peek (ms)").

## Build, deploy, package

You need the .NET 10 SDK and an SPT 4.1.x install with Satellite and WebOverlay in it: the plugin compiles against the install's `EscapeFromTarkov_Data/Managed/*.dll` (SPT-remapped `Assembly-CSharp`, publicized at build time by `BepInEx.AssemblyPublicizer.MSBuild` 0.4.3), `BepInEx/core`, `BepInEx/plugins/spt/spt-*.dll` and `BepInEx/plugins/Anvil-WebOverlay/Anvil-WebOverlay.dll`, all `Private=false`. Target is `netstandard2.1`.

- **Where SPT is:** `-p:SptPath=...`, else `SptPath` in a git-ignored `Spt.User.props` next to `Directory.Build.props`, else the `SPT_PATH` environment variable, else `C:\Games\SPT`. Targets use the normalized `SptRoot`, never `SptPath` (a `-p:` property can't be rewritten inside the project).
- **Build:** `dotnet build Client` (Debug). Debug builds deploy themselves into `<SPT>/BepInEx/plugins/ODT-SatelliteOverlay/`, but only into a folder that holds the `.spt-toolchain` marker the build writes; a folder of that name without it belongs to someone else and the build refuses to touch it. `-p:SptDeploy=false` (or `<SptDeploy>false</SptDeploy>` in `Spt.User.props`) builds without deploying. A running game locks the dll and the deploy fails with MSB3021. `dotnet build Client -t:SptUndeploy` removes the deployed folder.
- **Release ZIP:** `pwsh tools/package.ps1 [-SptPath <path>]` builds Release, stages `bin/package/BepInEx/plugins/ODT-SatelliteOverlay/` (dll, README, LICENSE, THIRD-PARTY.md) and zips it to `dist/SatelliteOverlay-<version>.zip` (GitHub release asset name). Only the ZIP drops the `ODT-`: the plugin folder keeps it, so an update lands on the old install.
- **Version:** `<Version>` in `Directory.Build.props` is the only source; the build generates `ModInfo` (Guid, Name, Version...) for `[BepInPlugin]`, and asset URLs carry it so a new build is never served from the browser cache. Also bump the README's "Version" line. The SDK appends the commit to the dll's ProductVersion (`0.4.6+<sha>`), so build after committing, or the dll names the previous commit.
- **Satellite version:** `Coexistence.WrittenFor` (1.1.0) is the Satellite the adapters were checked against; another major.minor logs a warning.
- **Web files** are embedded resources (`Web/*`, logical names `Web/<file>`), so a change to a `.js` or `.html` needs a rebuild to reach the game.

## Testing

### Out of the game: the browser checks

`pwsh tests/web/run.ps1` checks the pages in headless Edge against the real proxy code, without the game or an SPT server, in about a minute. It ends with `N of N checks passed` and exits 1 on any failure.

- **How:** it builds `tests/web/host`, a stand-in SPT server that serves a Satellite `web` folder under `/satellite/` (its `api/*` answers 404, as with no game reporting) with the mod's `SatelliteProxy` in front, reading the adapters straight from `Client/Web` (edits there need no rebuild), plus a second proxy with no server behind it. The host also answers the flyout's file requests (`POST /files/<request>`) with the mod's `PageFiles` over a scratch folder, which `run.ps1` deletes afterwards. `checks.js` then drives the installed Edge through `puppeteer-core` (installed into `tests/web/node_modules` on the first run), and the host is stopped by its own process handle.
- **Satellite's page:** the installed one (`<SPT>/SPT_Runtime/user/mods/Satellite/web`, SPT as the build finds it), or `-SatelliteWeb <folder>`. It is read in place and never copied into the repository. After a Satellite update, run the checks against the new `web` folder: a `hello missing=` failure or a broken check shows what changed.
- **Only some:** `pwsh tests/web/run.ps1 flyout` runs the checks whose names contain "flyout".
- **The stand-in for WebOverlay:** `window.overlay` lives in the top document only, as in the game, so the flyout's iframe has to find the top one. `send` records messages, `on`/`off` keep handlers, `setShape` and `onRequest` record calls, `request` goes to the host's file requests, and `__test.post(channel, payload)` plays a post from C#. `EventSource` is wrapped in every document to record the streams opened. Each check runs in a browser context of its own, so its `localStorage` starts empty.
- **Page configs:** `host/Program.cs` holds the JSON `Minimap.ConfigJson()` and `Flyout.ConfigJson()` would build, with fixed values the checks expect; keep them in step with the C#.
- **Covered:** the proxy's injection, refusals and "not reachable" page; the minimap's box, shape, border, parking, spans, read-only settings, reloads and frame cap; the flyout's box, key relay, typing (AltGr too), the order of Esc, the flyout key (also changed), clicks, the map picker, Satellite's fullscreen and Satellite reloading itself; Satellite's questions in the page (a preset saved, written over and deleted, Esc, putting the flyout away), Export and Import through `PageFiles`, and what `PageFiles` refuses; the floor keys (which of Satellite's floor controls they press, and when the pick is dropped; with no maps in the host, not the floor drawn) and side buttons kept from the map and from going back; redraws while hidden; tile decoding. A broken adapter was checked to fail them.
- **Not covered:** anything of WebOverlay's windows (composition, shapes, focus, click-through, the cursor), Mono's `HttpListener` (it differs from .NET's), the C# defaults (the configs are the host's), following the player, and frame cost.
- **A new check:** `check('area: what it shows', async ({ context }) => { ... expect(ok, 'what went wrong') })` with `openMini(context)` or `openFlyout(context)`. A fix to the pages gets a check where one can see it.

### The tools

- **Focus probe:** `dotnet run --project tools/focus-probe -c Release -- [onscreen|guardfirst|realclick|cursor]` runs the installed WebOverlay in a .NET host with a stand-in game window (set as WebOverlay's internal `OverlayHost.GameWindow`) and the mod's own `FocusShield.cs` (`Stubs.cs` stands in for the plugin's log). No argument keeps it off screen; `onscreen` also samples pixels; `guardfirst` guards before the first click as the game does; `realclick` and `cursor` move the real mouse for a moment, so never run them while someone plays. With the game running, set `WEBVIEW2_USER_DATA_FOLDER` to a scratch folder first: WebOverlay's browser profile (`%LOCALAPPDATA%\WebOverlay\BrowserData`) is shared.
- **Cost:** in a raid, switch on Advanced → "Measure the cost of the minimap", close F12 and stand still about three minutes; the log gets the frame time of each step against the hidden steps around it. Run `pwsh -NoProfile -File tools/sample-usage.ps1 -Out <csv> -Seconds 300` alongside for the browser's own CPU and GPU (matched by wall-clock time). On a GPU-bound RTX 4080 SUPER at 1440p the minimap cost no measurable frame time at any cap, about 1 % GPU in WebView2 and 2 % in DWM while shown (0.3.3); moving costs more, since the map then redraws up to the cap.
- **ModProfiler** (maschine) is the tool for main-thread hitches; it counts the proxy's threads in its totals.

### In the game

The maintainer launches the game; tests use a throwaway test profile, never a real playthrough. Afterwards, `pwsh tools/check-log.ps1` reads `BepInEx/LogOutput.log` (of the SPT the build finds, or `-Log <file>`; also while the game still runs) and checks the lines below: it lists the start lines, each raid with its peeks and uses and what the focus guard did in each, the cost meter's summary, and every warning, and ends with the problems it found (exit code 1) or "Nothing wrong." What it looks for:

- At start: `SatelliteOverlay <version> loaded`, `proxy: serving Satellite from ... at http://127.0.0.1:46969/satellite/`, `game input blocker on InputManager.DispatchInput`.
- At the first page load: `flyout: Satellite's page is up with the adapter` and the same for the minimap. `lacks elements the adapter uses (<ids>)` means a Satellite update changed its page.
- In a raid: `raid started on <map>`, `flyout shown for the raid, parked`, `minimap shown for the raid`, `flyout: clicks in it don't take the keyboard from the game ... it shows the page's own cursor`.
- Each use: `flyout closed from Interactive (<why>) after N s; the page saw P mouse presses; P clicks taken without activating, P focus and 0 activation requests refused`. Presses without "taken without activating", or any `keyboard had gone to` warning, mean the focus guard failed.
- Any `Warning: SatelliteOverlay` line deserves a look. Satellite logs its own `Slow for the game` warnings about its reports; those are Satellite's.

Things to try after a change to the flyout: peeks while sprinting and turning; tap, click and drag the map, the wheel, typing in the search (also AltGr characters), `/`, Esc with a marker card, the menu or the map picker open, M and Tab closes, and the controls working right after each close. For the floor keys: in a building with floors, a side button during a peek and in use (the floor changes, the player doesn't lean or change stance), the next peek back on the player's floor, and the side buttons doing the game's binding again once the flyout is closed.

## Facts that took digging

Observed with WebOverlay 1.12.0, Satellite 1.1.0 beta 7, EFT 0.16.9 with SPT 4.1.6 and Unity 2022.3.43 unless noted.

### WebOverlay

- **Dialogs and downloads:** WebOverlay sets `AreDefaultScriptDialogsEnabled` false and handles no `ScriptDialogOpening`, so `alert`, `confirm` and `prompt` return at once as cancelled. Downloads are cancelled with a log warning unless `OverlayOptions.AllowDownloads`. The `<input type=file>` picker is left to WebView2 (never tried in game: the adapter doesn't open it).
- **HUD vs panel:** a HUD never takes the keyboard (`WS_EX_NOACTIVATE`); an interactive HUD takes the mouse. A panel's `Show()` always calls `SetForegroundWindow`, which is the 100 ms hitch. Almost every option is fixed at `Create` (Transparent, Interactive, CloseKeys...); `Opacity` is ignored for composed HUDs (the flyout's opacity is CSS on its iframe). A new overlay shows itself unless `Hide()` follows `Create`.
- **Sizing:** a HUD is sized to the game window's client rect (`GetClientRect`); a sized HUD is pinned to the picture's top-left, so both overlays cover the whole picture and lay themselves out in the page.
- **Shapes:** C#'s `SetShape` and the page's `overlay.setShape` go through the same call, the last one wins, and a shape is never cleared on navigation. A zero-size region is an empty window region: it clips picture and mouse.
- **Windows:** composed HUDs have class `WebOverlayWindow` (`WebOverlayHudWindow` is only the chroma-key fallback's; 0.4.0 looked for that one and never found the window) and are titled after the overlay. `ClickThroughWhenUnfocused` skips HUDs, hence `ClickThrough`. Changing a window's style sends messages to WebOverlay's thread and waits, so it runs on a worker thread.
- **Keyboard and clicks:** WebOverlay's windows are owned by the game window, so Windows joins the input state of WebOverlay's thread and the game's main thread: one focus, one active window. Chromium asks for the focus on every mouse press (for its `Chrome_WidgetWin_0` child), and a click also makes Windows activate the HUD (`WM_MOUSEACTIVATE` goes to `DefWindowProc`, which answers `MA_ACTIVATE` despite `WS_EX_NOACTIVATE`). Either takes the keyboard from the game and leaves the player without controls (0.4.0). `FocusShield` subclasses the window to answer `WM_MOUSEACTIVATE` with `MA_NOACTIVATE`, and a `WH_CBT` hook on WebOverlay's thread refuses `HCBT_SETFOCUS` and non-click activations. Never refuse an activation by a click (`fMouse`): Windows then drops the click (0.4.1 took no clicks at all). The hook and subclass are installed from the main thread (a hook ends with the thread that set it), and their delegates live in static fields.
- **Cursor:** in a composed HUD the browser has no window to set a cursor on; WebOverlay sets it from `get_SystemCursorId`, so CSS image cursors (all of Satellite's) show as the Windows arrow. The subclass answers `WM_SETCURSOR` with `ICoreWebView2CompositionController.get_Cursor` (vtable slot 7), read through WebOverlay's private fields `OverlayHandle.window` and `OverlayWindow.compositionController`; it only works on WebOverlay's thread (`UI_E_WRONG_THREAD` elsewhere). If the fields are gone, the flyout falls back to the arrow and logs it once.
- **Side buttons:** an interactive HUD forwards `WM_XBUTTONDOWN`/`UP` to the browser (`forwardMouse`), so the page sees them as `button` 3 (back) and 4 (forward). Unity's `KeyCode.Mouse3`/`Mouse4` are `VK_XBUTTON1`/`2`, the same back and forward. In headless Edge the back button takes a page, or an iframe, back unless its `pointerup` or `mouseup` is cancelled (cancelling `auxclick` doesn't help); not tried in WebView2.
- **Mouse-look:** a window under the screen centre takes mouse movement from the game while the game holds the cursor there, so peeks must be click-through.
- **Browsers:** all overlays share one browser and its persistent profile; a panel created after HUDs exist starts a second browser (~258 MB). Display mode must be borderless or windowed; exclusive fullscreen is refused. Driver frame generation (AFMF, Lossless Scaling, Smooth Motion) can stutter while any overlay window is up.

### Satellite's page

- **What the adapters rely on:** the ids `stage` (holding only `#layers` and the `canvas#markers`), `panel` (its menu), `findClear` (the search's clear button, shown while there's a search), `mapMenu` (the map picker), `optSpanIn`/`optSpanOut` (auto zoom sliders, holding minus the metres); `</head>` in the index; scripts at the end of the body; the CSS variables `--bg` and `--line-strong`; the storage key `livemap` (the Raid history page uses `satelliteHistory`); `prompt`/`confirm` called from a click handler before it changes anything; the floor badge `#floorBadge` with `#floorUp`/`#floorDown` (disabled when there's no floor that way) and `#floorText`, whose `onclick` drops a picked floor; Export as a script's click on an `a[download]` with a `blob:` URL, Import as a script's click on the hidden `input#prefsPick` (accept `.json`), read on `change`; the resize handler measuring `#stage`; one `requestAnimationFrame` loop; tiles with `decoding = 'async'`; all requests under `/satellite/` with GET and POST.
- **Keys:** its main keydown handler ignores events aimed at inputs and selects, and keys with Ctrl or Alt; Esc first closes a marker card, then the search, then the menu (the map picker has its own capture listener). `adapter-panel.js` runs its own capture listener on `window` first, which is why the flyout key and the final Esc are the mod's. With the flyout key on M (the default), the mod closes the flyout before Satellite's own M (its menu) can see the key; its menu button still works.
- **Floors:** `stepFloor` (its `]`/`[` and PageUp/PageDown, the badge's arrows) steps among the floors that look different of the building shown (`floorShown.place`; none outdoors) and keeps the pick (`floorPick`) until another building is shown or `#floorText` is pressed. Its stage's pointer handlers don't check `e.button`: a side or middle button is a press on the map (in a browser the back button then also goes back).
- **Drawing:** markers are redrawn only when something changed (and a few times a second for what fades by the clock); the map moves by CSS transform. So the frame cap matters little standing still and a lot while moving.
- **Its own reloads** (a preset, Import, the language) set `sessionStorage.swap`, and its index.html then keeps the page invisible (`html.swap`) until a map shows, at most 3 s: a click in that time lands on nothing.
- **Fullscreen:** F and the fullscreen button call `requestFullscreen()`; in the flyout the iframe then fills `flyout.html`'s viewport (the whole picture) while the window stays cut to the box, so Satellite's interface falls outside the box and only the map shows. Players use it; keep it.
- **Its client mod** reports at "Updates per second" (default 10) while a page watches, so an always-on minimap keeps it at full rate all raid; Satellite logs `Slow for the game` itself if that ever costs too much.

### EFT, Unity, Windows

- **Raid lifetime:** `GameWorld.OnGameStarted` (postfix) and `GameWorld.OnDestroy` (prefix); the hideout is a `HideoutGameWorld` and doesn't count. "Gameplay visible" is TSD Technologies' condition set: alive, `EftBattleUIScreen` shown, none of the inventory, scav inventory, weapon modding, edit build, settings, transfer or menu screens, hands not in the inventory.
- **Input:** EFT's `InputManager` delivers each frame's commands and axes through one `(List<ECommand>, float[])` method (`DispatchInput`); `GameInputBlocker` prefixes it and clears both while blocked, under its own Harmony id, so ModProfiler's identical prefix coexists. The cursor is asked for through a node in the `___Input` GameObject's `InputTree` (`ShouldLockCursor => ShowCursor`); setting `Cursor.visible` directly flickers. EFT reads keys with `Input.GetKey` every frame; Tab opens the inventory.
- **Keys EFT reads:** each bound key is one pooled `EFT.InputSystem.InputKey`, whose `Update` reads `Input.GetKey` and steps `Press` through `InputManager.UpdateInputMatrix` (row 0 key up: Down/Hold → Up → None); a key Tarkov doesn't bind has none. Tarkov's default bindings (the JSON in `resources.assets`, 0.16.9): Mouse4 (forward side button) is Left stance, Mouse3 is free, PageUp/PageDown are optic calibration, `[` `]` and Numpad `*` `/` are free; players move leans to the side buttons. Settings live in `SPT_Runtime/user/sptSettings/Control.ini`.
- **Keys the mod reads:** the flyout key's hold and release use the physical key state (`GetAsyncKeyState`), counted only while the game window is in front (`ForegroundProbe.GameInFront`). The game window is the visible, unowned `UnityWndClass` window of the main thread, so the first lookup must happen on the main thread (`Plugin.Start` does it).
- **The namespace is `Controls`, not `Input`:** a `SatelliteOverlay.Client.Input` namespace would hide `UnityEngine.Input` inside the mod.
- **Mono's `HttpListener`** works for the proxy (TSD Technologies' bridge proved it first), but differs from .NET's; only the game is the final word on proxy behaviour. `HttpWebRequest` is used because both Mono and the desktop host have it.

### Fika

Read from the source of Fika 2.4.6 and Satellite 1.1.0 beta 7; never run with Fika.

- **Raids:** Fika's game worlds (`FikaHostGameWorld`, `FikaClientGameWorld`) are `ClientLocalGameWorld`s and override neither `OnGameStarted` nor `OnDestroy`, and Fika calls `gameWorld.OnGameStarted()` itself once the player is set up (`TarkovApplication_LocalGameCreator_Patch`). So `RaidState` works unchanged, with the local player as `MainPlayer`. The proxy forwards to the server the game joined (`RequestHandler.Host`), like any other.
- **Whose game:** Satellite's page shows the game picked in its player list (`prefs.player`, by the SPT session Satellite's client mod reports under, its PHPSESSID), and with none picked the first game it hears from (`take` in `livemap.js`). In a Fika raid every player is a game on the same server, so the minimap forces `player` to `RequestHandler.SessionId` (`Minimap.OwnGameJson`) and always follows its own player; the flyout keeps Satellite's choice. A browser check covers it.
- **Headless:** nothing in the mod keeps it off on a Fika headless; the README tells players not to install it there. Satellite and DynamicMaps detect the headless by `Chainloader.PluginInfos.ContainsKey("com.fika.headless")`, the way to do it should the mod ever need to.
- **The host's cost:** Satellite has the game hosting a raid report in full while anyone watches a player in it (`HostWatchers` in Satellite's `FikaHost.cs`), so the overlays keep the host's Satellite at full rate all raid; the README says so.
- **Fika's keys** are read straight from Unity's input, which the input blocker doesn't hold, and they were left as they are (maintainer, 2026-11-30): Give Up while downed is End (held 3 s; the press also toggles the minimap, and that is saved), Ping is `;` (Satellite's Follow in the flyout, so it pings too), and while Fika's chat (Right Ctrl) takes text, the mod's keys still count.

## When Satellite or WebOverlay updates

- **Satellite:** diff the new tag's `web/` (`index.html`, `livemap.js`, `livemap.css`) against the last checked one for everything under *What the adapters rely on*, plus new settings keys the live page saves (a setting not in `VOLATILE` reloads the minimap when changed in the flyout, which is what should happen). Then run `pwsh tests/web/run.ps1 -SatelliteWeb <the new web folder>`, and check in game for the two `page is up with the adapter` lines. Bump `Coexistence.WrittenFor` and the README's "tested with" only when the major.minor changes or the check is done.
- **WebOverlay:** check the private fields and vtable slot `FocusShield` reads, the window class names and titles `ClickThrough` matches, `OverlayHost.GameWindow` (the probe), HUD sizing and shape semantics, and the page API (`send`, `on`, `off`, `onRequest`, `setShape`). The focus probe answers most of it out of the game. `[BepInDependency("com.anvil.weboverlay", "1.12.0")]` is the minimum version.

## Known limits

- The border colour's alpha shows no effect in game: the box's own background is painted under the border (inferred); the maintainer chose not to fix it.
- The overlays' Satellite settings are separate from the player's browser and tied to the port.
- Fast pans and zooms can flash black patches unless "Draw map tiles once decoded" is on, which feels slower.
- No inventory Map tab integration: dropped by decision; the vanilla map screen stays.

## Version control and conventions

- **jj or git:** the maintainer's checkout is jj-colocated (`jj` with `working-copy.eol-conversion = "input-output"` in its repo config, or jj sees every CRLF checkout as changed). jj leaves git's HEAD detached, so commit with `jj commit -m "..."` and then `jj bookmark set main -r @-`; a plain `git commit` there doesn't move `main`. A plain git clone works with git as usual.
- **Commits:** one change per commit, a message that says what changed for the player or the code. No AI attribution trailers (`Co-Authored-By`) or session links. Push and release only when the maintainer asks.
- **Never commit** `docs/PLAN.md` (local work log), `Spt.User.props`, `bin/`, `obj/` or `dist/`.
- **Markdown:** one paragraph or list item per line, never hard-wrapped.
- **Code comments** explain why, in full sentences, and name the version or observation behind a non-obvious choice (`0.4.1 took no clicks at all`). Claims about third-party behaviour say whether they were observed or inferred.
- **Credits:** code adapted from another mod gets a line in `THIRD-PARTY.md` (project, author, what, where) and its licence notice; `GameInputBlocker`, `CursorRequest` and `ForegroundProbe` come from ModProfiler, the proxy design and the visibility conditions from TSD Technologies, the raid hooks from DynamicMaps (all MIT).
