# SatelliteOverlay: Satellite's live map, right in your raid

[Satellite](https://github.com/mrfums/satellite) by Fums draws your raid live on real map scans: you, the bots, the loot, the extracts. Normally that lives in a browser on your second screen or your phone. **SatelliteOverlay puts it in the game**: a minimap in the corner, and the full Satellite on a key.

No alt-tab. No device to find and carry. Native sharpness. *Just the map.*

---

## SatelliteOverlay 0.4.5 · Built for SPT 4.1.6 · Client mod

**The short version:**
- **Minimap**: Satellite's map in a corner of the screen. It follows you, stays north-up, and zooms itself between indoors and outdoors. Square or circle, any size, any corner.
- **Peek**: **hold M** and the full Satellite comes up over the game *while you keep running*. Let go and it's gone.
- **Use it**: **tap M** for the full Satellite with the mouse: open marker cards, switch floors, search the loot. Your keys work Satellite too, typing included, while the game keeps the keyboard the whole time. **M**, **Esc** or **Tab** closes it.
- **Zoom on the fly**: **Numpad +** and **Numpad −** zoom the minimap, and it settles back to your zoom **10 seconds** later.
- **Out of your way**: hidden in the inventory, the menu, the hideout, after death, and while the big map is open. Out of the raid both overlays are off for real and cost nothing.
- **One set of map settings**: the minimap shows whatever you set in Satellite's own menu in the flyout (markers, names, loot filters, language). Set it once.

---

## Requirements

- **SPT 4.1.x**.
- **[Satellite](https://github.com/mrfums/satellite) 1.1** (tested with 1.1.0 beta 7), client and server parts. This mod only shows it; Satellite does all the work.
- **[Anvil-WebOverlay](https://github.com/maschine34675/WebOverlay) 1.12.0** or newer, the library that draws web pages over the game.
- **Borderless or windowed mode**. In exclusive fullscreen a window over the game would minimise it, so WebOverlay refuses to show anything.
- **The WebView2 runtime**, already on current Windows 10/11 and on any PC that has run the SPT launcher.

## Installation

1. Install Satellite and WebOverlay first.
2. Extract the ZIP into your SPT folder (next to `EscapeFromTarkov.exe`), so you end up with `BepInEx/plugins/ODT-SatelliteOverlay/`.
3. Start the game, load into a raid, **hold M**.

---

## Keys

| Key | What it does |
|---|---|
| **Hold M** | Peek: the full Satellite over the game. Movement and mouse-look keep working; let go to close it. |
| **Tap M** | Use it: the cursor comes up and the game's controls pause, and your keys work Satellite: its shortcuts (`/` search, `[` `]` floors, `;` follow, `+` `-` zoom...) and typing in its search box. **M**, **Esc** or **Tab** closes it; Esc first closes whatever Satellite has open (a search, its menu, the map picker, a marker card), M types an m while you're in the search box, and Tab always closes it without opening your inventory. **F** (or Satellite's fullscreen button) hides Satellite's interface so the flyout shows only the map; **F** again brings it back. |
| **End** | Minimap on or off. |
| **Numpad + / −** | Zoom the minimap in or out, **1.25×** per press. It goes back to your zoom 10 s after the last press (or at the end of the raid if you set the reset to 0). |

Every key can be changed in F12. The flyout key can be a mouse button too (middle or side buttons). *Pro tip: stay away from the numpad's digits for anything. With NumLock on, Windows lets go of Shift when you press one, and your sprint stops.*

## Settings (F12)

| Section | Setting | Default | What it does |
|---|---|---|---|
| 1. Minimap | Show the minimap | on | The End key flips this. |
| | Shape / Corner / Size | Square / top right / 275 px | Square or circle, any corner, 120 to 900 px. |
| | Offsets | 10 / 10 px | Distance from the screen's edges. |
| | Metres across outdoors / indoors | 250 / 80 | **Your zoom**: how much of the map the minimap shows. Satellite's auto zoom switches between the two as you walk in and out of buildings. |
| | Zoom keys, Reset the zoom after | Numpad + / − , 10 s | Zoom for a while without touching your zoom. 0 keeps it until the raid ends. |
| | Opacity, Border, Border colour | 1, 2 px, Satellite's blue | Looks. |
| | Frame rate cap | 30 fps | How often the minimap is drawn. Lower is cheaper; 0 draws it as often as your monitor refreshes. |
| | Hide while the flyout is open | on | The flyout shows the same map, bigger. |
| 2. Flyout | Flyout key | M | Hold to peek, tap to use. |
| | Hold longer than this to peek | 200 ms | Shorter is a tap. |
| | Size, Opacity | 85 % of the screen, 1 | Live. |
| 3. Advanced | Local port | 46969 | See *Under the hood*. 0 picks any free port. |
| | Redraws while hidden | 4 per second | How often the minimap and the flyout draw while out of sight, so they come back showing where you are. Lower it on a slow PC; below 1 is fine (0.5 is every 2 s). 0 stops it, and the flyout then opens on its last picture and slides over to you. |
| | Draw map tiles once decoded | on | No black patches on the map in fast pans and zooms. Off is Satellite's own way, which leaves them while the game keeps the graphics card busy. |
| | Log input and focus state, Developer tools | off | For bug hunting. |
| | Measure the cost of the minimap | off | See *Performance*. |

---

## Performance

- **Off the game's main thread**: the overlays are drawn by WebOverlay's own browser in its own processes. Your GPU draws them alongside the game, though, so in a GPU-bound game they cost frames.
- **The minimap is capped at 30 fps** by default, which is plenty for a map. While it's hidden in the inventory or under the flyout it ticks over at 4 fps, so it's current the moment it's back (**Advanced → Redraws while hidden** sets that, down to none).
- **Measured** (Ryzen 7 9800X3D, RTX 4080 SUPER, 2560×1440, Customs at ~180 fps and fully GPU-bound, standing still): **no frame time cost the measurement could see**, at any cap (within ±0.1 ms). It takes about **1 % of the GPU** in the browser and **2 %** in Windows' compositor while it's shown. Moving costs more, since the map then pans and redraws every frame up to the cap.
- **The flyout keeps the keyboard with the game**: up to 0.3, using it handed the keyboard to the flyout and back, and the game hitched for about 100 ms each way. Since 0.4 it never does; peeks never did. Measured with ModProfiler: four uses with 27 clicks and three peeks in a minute, and not one frame over 30 ms came from the flyout; the mod's own cost on the game's main thread was 0.02 ms a frame. (0.4.0 got this wrong: a click in the flyout could take the keyboard and leave you with no controls, and peeks took the mouse; 0.4.1 fixed that but dropped every click in the flyout; 0.4.2 takes them, and 0.4.3 brings back Satellite's own cursor in the flyout.)
- **Out of the raid: zero.** Both overlays are hidden for real and draw nothing.
- **Satellite's own side**: with the map watched all raid, Satellite's reports cost the game about 0.1 ms each. Satellite says so in the log when that ever gets slow.
- **Measure it yourself**: in a raid, switch on **Advanced → Measure the cost of the minimap**, close F12 and stand still for about three minutes. The minimap goes through hidden, parked and live at several caps, and `BepInEx/LogOutput.log` gets the frame time of each, with a summary line at the end.
- **Frame generation**: driver-level frame generation (AMD Fluid Motion Frames, Lossless Scaling, NVIDIA Smooth Motion) can stutter while any overlay window is up, at an unchanged frame rate. That's how Windows presents a game with a window over it (see WebOverlay's troubleshooting guide). If you use one of them, turn the minimap off with **End** and peek when you need the map.

## Plays well with others

- **DynamicMaps**: same job, and its default keys are M and End too. Turn off its mini-map and change its keys, or remove it. The log names every one of its keys that clashes with this mod's.
- **TSD Technologies**: with its device it shows a Satellite minimap of its own, enlarged with M. Both work side by side; give one of them another key, or turn one minimap off.
- **ModProfiler**: fine together. Each of the two blocks the game's controls only while its own window is in use.
- **Satellite updates**: this version was written for Satellite 1.1. Another version gets a warning in the log, and if the minimap or the flyout looks wrong, this mod needs an update.

## Troubleshooting

- **Nothing shows up**: is the game in borderless or windowed mode? Then look for `SatelliteOverlay` lines in `BepInEx/LogOutput.log`.
- **"the local proxy could not start"**: something else has port 46969. Set **Local port** to another number, or 0.
- **"Satellite's page lacks elements the adapter uses"**: a Satellite update changed its page; this mod needs an update.
- **The flyout shows the Windows arrow instead of Satellite's cursor**: the log says why. The flyout reads Satellite's cursor from inside WebOverlay, and a WebOverlay update can move it; everything else keeps working.
- **The overlays don't have the map settings of my browser**: they're kept apart by address (and the overlays' address includes the port). Set them once in the flyout.

## Under the hood

WebView2 won't open the SPT server's self-signed HTTPS address, so the mod runs a tiny web server on **127.0.0.1:46969** that passes Satellite's pages through from your own SPT server and adds the mod's scripts to them. It answers only to your own PC, only for Satellite's pages, and never to another website open in your browser. Satellite's page only looks: nothing in the game can be changed from it.

## Build from source

You need the **.NET 10 SDK** and an **SPT 4.1.x install** with Satellite and WebOverlay in it: the mod compiles against the game's, BepInEx's, SPT's and WebOverlay's own DLLs from there. Everything else the build needs is in this repository.

- **Build**: `dotnet build Client -c Release -p:SptPath="D:\Games\SPT"`. Without `SptPath` the build takes the `SPT_PATH` environment variable, then `C:\Games\SPT`.
- **Set the path once**: put a `Spt.User.props` next to `Directory.Build.props` (git ignores it): `<Project><PropertyGroup><SptPath>D:\Games\SPT</SptPath></PropertyGroup></Project>`.
- **Debug builds install themselves** into that SPT's `BepInEx/plugins/ODT-SatelliteOverlay/`, and only into a folder they made themselves (it holds a `.spt-toolchain` marker). `-p:SptDeploy=false`, or `<SptDeploy>false</SptDeploy>` in `Spt.User.props`, turns that off.
- **Release ZIP**: `pwsh tools/package.ps1 -SptPath "D:\Games\SPT"` writes it to `dist/`.

---

## Credits

- **Satellite** by **Fums**: the map, the scans, the markers, everything you see. *Map scans by Fums (Satellite), CC BY-NC 4.0.* Satellite isn't included here; you install it yourself.
- **WebOverlay** by **maschine**: the windows over the game.
- **ModProfiler** (maschine), **TSD Technologies** (NomadTribals) and **DynamicMaps** (mpstark): code and ideas, credited in [THIRD-PARTY.md](THIRD-PARTY.md).

## License

MIT, see [LICENSE](LICENSE). Satellite is under CC BY-NC 4.0 and is not part of this mod.
