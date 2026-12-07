# SatelliteOverlay
**Fums' live Satellite map, right in your raid.**

**SatelliteOverlay** brings [Satellite](https://github.com/mrfums/satellite) directly onto your screen—giving you a crisp, live minimap in the corner and the full interactive map on a single keypress.

No second monitor. No in-raid GPS item to haul around. Just the map.

> **Version 1.0.0** · Built for **SPT 4.1.6** and **Satellite 1.1.1** · Client Mod

![SatelliteOverlay](media/banner.png)

![SatelliteOverlay](media/ml.webp)

---

## What It Does

* **Live Minimap:** Sits in any corner (square or circle), tracks your PMC, and auto-zooms when you duck indoors or step outside, with your Satellite settings.
* **Hold to Peek (`M`):** Hold **M** to flash the full Satellite map over your screen *without stopping your sprint or mouse-look*. Let go and it's gone.
* **Tap to Use (`M`):** Tap **M** to pop the cursor and use Satellite normally—search for loot, switch floors, click markers, and type in the search bar. Close it anytime with **M**, **Esc**, or **Tab**.
* **Floor Flip (Mouse Side Buttons):** While the map is up, peeking or in use, the side buttons step through the floors of the building you're looking at. Hold **M** and thumb up to check the floor above, or thumb back past the lowest floor for the whole map. Tushonka doesn't hear those presses while the map is up, and the map goes back to your own floor when you close it.
* **Quick Zoom (`Numpad + / −`):** Zoom the minimap in or out on the fly; it automatically snaps back to your default zoom after 10 seconds.
* **Stays Out of Your Way:** Automatically hides in your stash, hideout, menus, inventory, death screen, and whenever the big map is open. Out of raid, both overlays shut down completely.
* **One Setup:** Any filters, markers, or language settings you tweak in the full map automatically carry over to the minimap.
* **Presets & Settings Files:** Save your own presets right in the full map. **Export** saves Satellite's settings into the mod's own folder (`BepInEx/plugins/ODT-SatelliteOverlay/`), and **Import** picks a file from there. Saved settings from Satellite in your browser? Copy the file into that folder and import it.

---

## Requirements & Installation

**You will need:**
* **SPT 4.1.x**
* **[Satellite](https://github.com/mrfums/satellite) 1.1** (client + server) — *Satellite does the heavy lifting; this mod just displays it.*
* **[Anvil-WebOverlay](https://github.com/maschine34675/WebOverlay) 1.13.0+**
* **Borderless or Windowed mode** — *Exclusive fullscreen will minimize the game when an overlay appears, so WebOverlay blocks it.*

**Install:**
1. Install **Satellite** + its Maps and **Anvil-WebOverlay** first.
2. Extract the ZIP into your root SPT folder (next to `EscapeFromTushonka.exe`) so you end up with `BepInEx/plugins/ODT-SatelliteOverlay/`.
3. Launch Tushonka, load into a raid, and **hold M**.

---

## Controls

| Key | Action |
| :--- | :--- |
| **Hold M** | **Peek:** Shows the full map while you keep moving and looking around. Release to close. |
| **Tap M** | **Interact:** Unlocks the cursor for full Satellite controls (`/` search, `[` `]` floors, `;` follow, `+`/`-` zoom). Press **F** to toggle Satellite's UI. Close with **M**, **Esc**, or **Tab**. |
| **Mouse Forward / Back** | **Floor up / down** while the map is up (peek or use); down past the lowest floor shows the whole map, up goes back in. Tushonka doesn't hear them then; the rest of the time they're Tushonka's (by default, Forward is Left stance). Closing the map goes back to your own floor. |
| **End** | Toggles the minimap on/off. |
| **Numpad + / −** | Zooms the minimap 1.25× per press (resets after 10s by default). |

*All keys are rebindable in **F12** (including mouse side/middle buttons). **Pro tip:** Avoid binding numpad digits—with NumLock on, Windows drops your `Shift` input and kills your sprint.*

---

## Configuration (F12)

Everything is customizable live in-raid via the BepInEx Config Manager (**F12**):
* **Minimap:** Toggle on/off, shape (square/circle), corner, size (120–900 px), screen offsets, outdoor/indoor zoom distance (250m / 80m default), manual zoom reset timer, opacity, border color/width, and FPS cap (30 fps default).
* **Flyout:** Rebind key, floor up/down keys (mouse forward/back by default), peek hold threshold (200 ms default), screen size (85% default), and opacity.
* **Advanced:** Local proxy port (`46969` default, `0` for auto), redraws while hidden (4 per second default; lower it, even below 1, or set `0` to save performance on low-end PCs), drawing map tiles once decoded (off by default, Satellite's own snappier way; turn it on if fast pans and zooms flash black patches, at the cost of a slower feel), debug logging/DevTools, and a built-in minimap performance benchmark.

---

## Performance & Compatibility

* **Light on your rig:** Runs off the game's main thread via WebOverlay's separate browser process (~0.02 ms main-thread cost, ~1–3% GPU while visible, **0% out of raid**). The minimap caps at 30 fps, and both overlays redraw at 4 fps while hidden (adjustable, or off) so they're always ready without burning frames.
* **Zero-hitch flyout:** Opening or clicking the map never steals keyboard focus from Tushonka, eliminating the classic overlay stutter.
* **Frame Generation Note:** Driver-level frame gen (AFMF, Lossless Scaling, NVIDIA Smooth Motion) can stutter whenever a Windows overlay is active. If you use these, toggle the minimap off with **End** and just **hold M** to peek.
* **Mod Compatibility:**
  * **DynamicMaps:** Same job. Shares the same default keys (`M` and `End`). Disable its minimap/rebind its keys, or remove it (check the log for exact conflicts).
  * **Fika:**
    * The minimap always follows you, never a friend in the same raid. If the full map shows a friend, pick your name once in the player list at its top.
    * **Headless:** Install SatelliteOverlay on the players' PCs only, never on the headless. Nobody looks at the headless's screen, so the mod would only run its hidden browsers there for nothing. Satellite itself does belong on the headless (see its own install notes).
    * **Host:** While anyone in the raid has Satellite's map open, Satellite has the game hosting the raid (a friend's PC, or the headless) send the whole map 10 times a second, and this mod keeps the map open all raid. A friend who hosts pays for that in frame rate; if it hurts, they can lower **Updates per second** in Satellite's F12 settings.

---

## Troubleshooting

* **Nothing shows up:** Make sure Tushonka is in **Borderless** or **Windowed** mode, then check `BepInEx/LogOutput.log` for `SatelliteOverlay` entries.
* **"port 46969 is taken" in the log / map settings back to defaults:** Another app is using port `46969`, so the mod picked a free one, and the overlays' map settings belong to the port. Change **Local port** in F12 to a free number and keep it.
* **Missing map elements / broken layout:** A Satellite update likely changed its page structure—check for a SatelliteOverlay update.
* **Map settings don't match my browser:** Browser and overlay settings are stored separately by port. Set your preferences once in the flyout and you're good to go.

*(Under the hood: To get around WebView2 blocking SPT's self-signed HTTPS cert, the mod runs a tiny local proxy on `127.0.0.1:46969` that answers only your own PC and refuses requests from other websites open in your browser. Nothing in the game can be changed through it.)*

## Build from source

You need the **.NET 10 SDK** and an **SPT 4.1.x install** with Satellite and WebOverlay in it: the mod compiles against the game's, BepInEx's, SPT's and WebOverlay's own DLLs from there. Everything else the build needs is in this repository.

- **Build**: `dotnet build Client -c Release -p:SptPath="D:\Games\SPT"`. Without `SptPath` the build takes the `SPT_PATH` environment variable, then `C:\Games\SPT`.
- **Set the path once**: put a `Spt.User.props` next to `Directory.Build.props` (git ignores it): `<Project><PropertyGroup><SptPath>D:\Games\SPT</SptPath></PropertyGroup></Project>`.
- **Debug builds install themselves** into that SPT's `BepInEx/plugins/ODT-SatelliteOverlay/`, and only into a folder they made themselves (it holds a `.spt-toolchain` marker). `-p:SptDeploy=false`, or `<SptDeploy>false</SptDeploy>` in `Spt.User.props`, turns that off.
- **Release ZIP**: `pwsh tools/package.ps1 -SptPath "D:\Games\SPT"` writes it to `dist/`.

---

## Credits & License

* **[Satellite](https://github.com/mrfums/satellite)** by **Fums** — The map, scans, and markers (*Map scans by Fums, CC BY-NC 4.0; not bundled with this mod*).
* **[Anvil-WebOverlay](https://github.com/maschine34675/WebOverlay)** & **ModProfiler** by **maschine** — In-game web rendering and inspiration.
* **TSD Technologies** (NomadTribals) & **DynamicMaps** (mpstark) — Code and ideas (see [THIRD-PARTY.md](THIRD-PARTY.md)).
* **License:** MIT (see [LICENSE](LICENSE)).
